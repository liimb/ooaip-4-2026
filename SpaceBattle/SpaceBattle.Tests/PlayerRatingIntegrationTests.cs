using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SpaceBattle.Lib;
using SpaceBattle.Server;

namespace SpaceBattle.Tests;

public class PlayerRatingIntegrationTests
{
    [Fact]
    public async Task ConcurrentAsyncJoinsRegisterOnePlayerAndOneSearch()
    {
        var fixture = new PlayerRatingTests.Fixture();
        var server = new GameServer(new ServerOptions { Results = fixture.Options });
        try
        {
            var id = Guid.NewGuid();
            var attempts = Enumerable.Range(0, 20).Select(async _ =>
            {
                try
                {
                    await new JoinMatchmakingCommand(server.Matchmaking, id).ExecuteAsync();
                    return true;
                }
                catch (InvalidOperationException) { return false; }
            });
            Assert.Equal(1, (await Task.WhenAll(attempts)).Count(accepted => accepted));
            Assert.Single((await fixture.Results.LeaderboardAsync(0, 10)).Players);
            Assert.Equal(SearchState.Searching, server.Matchmaking.Status(id).State);
        }
        finally { server.Stop(); fixture.Close(); }
    }

    [Fact]
    public async Task RatingStrategyFailureIsReportedByExistingVerificationEndpoint()
    {
        var policy = new Moq.Mock<IRatingPolicy>();
        policy.Setup(item => item.Calculate(Moq.It.IsAny<MatchResult>(), Moq.It.IsAny<int>(), Moq.It.IsAny<int>()))
            .Throws(new InvalidOperationException("Rating calculation unavailable"));
        var fixture = new PlayerRatingTests.Fixture(policy.Object);
        var options = new ServerOptions { Accounts = new() { StoragePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json") }, Results = fixture.Options, Endpoint = new() { Url = "http://127.0.0.1:0" } };
        var server = new GameServer(options);
        var app = ServerApplication.Create(options, server.CreateGameplayEndpoint(), fixture.Results);
        try
        {
            var replay = PlayerRatingTests.Replay("first");
            await fixture.Seed(replay);
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            await AccountTestClient.AuthorizeAsync(client, options.Accounts);
            using var response = await client.PostAsync($"/replays/{replay.Result.MatchId}/verify", null);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.False((await fixture.Archive()).Entries[0].RatingApplied);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
            server.Stop();
            fixture.Close();
        }
    }

    [Fact]
    public async Task LegacyCommandUsesKnownRatingAndCancelledAsyncJoinDoesNotQueue()
    {
        var fixture = new PlayerRatingTests.Fixture();
        var server = new GameServer(new ServerOptions { Results = fixture.Options });
        try
        {
            var id = Guid.NewGuid();
            await server.Results.EnsureRatingAsync(id);
            var join = new JoinMatchmakingCommand(server.Matchmaking, id, 4000);
            join.Execute();
            Assert.Equal(1000, join.Result.Rating);
            Assert.Throws<ArgumentNullException>(() => new JoinMatchmakingCommand(null!, id));
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            var newcomer = Guid.NewGuid();
            var cancelled = new JoinMatchmakingCommand(server.Matchmaking, newcomer, token: stop.Token);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.ExecuteAsync());
            Assert.Throws<InvalidOperationException>(() => cancelled.Result);
            Assert.Equal(SearchState.NotSearching, server.Matchmaking.Status(newcomer).State);
        }
        finally { server.Stop(); fixture.Close(); }
    }

    [Fact]
    public async Task HttpRatingsAndLeaderboardUseStoredRatingsAndReplayConfirmation()
    {
        var fixture = new PlayerRatingTests.Fixture();
        var options = new ServerOptions
        {
            Accounts = new() { StoragePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json") },
            Results = fixture.Options,
            Endpoint = new() { Url = "http://127.0.0.1:0" },
            Lifecycle = new() { RestoreOnStart = false, SaveOnSoftStop = false },
            Matchmaking = new() { PollIntervalMilliseconds = 60000 }
        };
        var manager = new ServerManager(options);
        try
        {
            await manager.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(manager.Address!), Timeout = TimeSpan.FromSeconds(10) };
            var replay = PlayerRatingTests.Replay("first");
            var id = replay.Result.Match.First.Id;
            await AccountTestClient.AuthorizeAsync(client, options.Accounts, id, AccountRole.User);
            using var unknown = await client.GetAsync($"/players/{id}/rating");
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
            foreach (var route in new[] { $"/players/{Guid.Empty}/rating", "/ratings?offset=-1", "/ratings?limit=0", "/ratings?limit=101" })
            {
                using var response = await client.GetAsync(route);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }
            await fixture.Seed(replay);
            Assert.Equal(1000, (await client.GetFromJsonAsync<RatingStanding>($"/players/{id}/rating"))!.Rating);
            using var confirmation = await client.PostAsync($"/replays/{replay.Result.MatchId}/verify", null);
            Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);
            Assert.Equal(1016, (await client.GetFromJsonAsync<RatingStanding>($"/players/{id}/rating"))!.Rating);
            using var again = await client.PostAsync($"/replays/{replay.Result.MatchId}/verify", null);
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
            var board = (await client.GetFromJsonAsync<RatingPage>("/ratings?offset=0&limit=1"))!;
            Assert.Equal(2, board.Total);
            Assert.Equal(id, Assert.Single(board.Players).PlayerId);
            using var joined = await client.PostAsJsonAsync("/matchmaking", new SearchRequest(id, 4999));
            Assert.Equal(HttpStatusCode.Accepted, joined.StatusCode);
            var second = new JoinMatchmakingCommand(manager.Server.Matchmaking, replay.Result.Match.Second.Id, 1);
            await second.ExecuteAsync();
            Assert.Equal(984, second.Result.Rating);
            manager.Server.Matchmaking.Process();
            var match = await second.Result.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1016, match.Match.First.Rating);
            Assert.Equal(984, match.Match.Second.Rating);
            using var duplicate = await client.PostAsJsonAsync("/matchmaking", new SearchRequest(id, 1000));
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
            using var invalid = await client.PostAsJsonAsync("/matchmaking", new SearchRequest(id, -1));
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            var fresh = Guid.NewGuid();
            await AccountTestClient.AuthorizeAsync(client, options.Accounts, fresh, AccountRole.User);
            using var newPlayer = await client.PostAsJsonAsync("/matchmaking", new { PlayerId = fresh });
            Assert.Equal(HttpStatusCode.Accepted, newPlayer.StatusCode);
            Assert.Equal(1000, (await client.GetFromJsonAsync<RatingStanding>($"/players/{fresh}/rating"))!.Rating);
        }
        finally { await manager.HardStopAsync(); fixture.Close(); }
    }

    [Fact]
    public async Task StoredRatingsKeepRangeExpansionAndCancellationRules()
    {
        var fixture = new PlayerRatingTests.Fixture();
        var clock = new ManualClock();
        var server = new GameServer(new ServerOptions { Results = fixture.Options }, clock: clock);
        try
        {
            var a = Guid.NewGuid();
            var b = Guid.NewGuid();
            await fixture.Write(new MatchArchive(1, [], [new(a, 1000, 1000), new(b, 1150, 1150)]));
            var first = new JoinMatchmakingCommand(server.Matchmaking, a, 3000);
            var second = new JoinMatchmakingCommand(server.Matchmaking, b, 3000);
            await first.ExecuteAsync();
            await second.ExecuteAsync();
            Assert.Equal(1000, first.Result.Rating);
            Assert.Equal(1150, second.Result.Rating);
            server.Matchmaking.Process();
            Assert.False(first.Result.WaitAsync().IsCompleted);
            clock.Advance(29999);
            server.Matchmaking.Process();
            Assert.False(first.Result.WaitAsync().IsCompleted);
            clock.Advance(1);
            server.Matchmaking.Process();
            Assert.Equal((await first.Result.WaitAsync()).Match.Id, (await second.Result.WaitAsync()).Match.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() => first.ExecuteAsync());
            Assert.Throws<InvalidOperationException>(() => first.Result);
            var player = Guid.NewGuid();
            var cancelled = new JoinMatchmakingCommand(server.Matchmaking, player);
            await cancelled.ExecuteAsync();
            var ticket = cancelled.Result;
            var cancel = new CancelMatchmakingCommand(server.Matchmaking, player, ticket.Id);
            cancel.Execute();
            Assert.True(cancel.Result);
            await cancelled.ExecuteAsync();
            Assert.NotEqual(ticket.Id, cancelled.Result.Id);
        }
        finally { await server.Matchmaking.StopAsync(); server.Stop(); fixture.Close(); }
    }

    [Fact]
    public async Task QueueUsesFreshStorageAcrossInstancesAndKeepsSnapshotWhileWaiting()
    {
        var fixture = new PlayerRatingTests.Fixture();
        var server = new GameServer(new ServerOptions { Results = fixture.Options });
        try
        {
            var replay = PlayerRatingTests.Replay("first");
            var id = replay.Result.Match.First.Id;
            await server.Results.EnsureRatingAsync(id);
            await fixture.Seed(replay);
            await fixture.Open().ApplyRatingAsync(replay.Result.MatchId);
            var join = new JoinMatchmakingCommand(server.Matchmaking, id, 1000);
            await join.ExecuteAsync();
            Assert.Equal(1016, join.Result.Rating);
            PlayerRatingTests.Publish(fixture.Results, PlayerRatingTests.Replay("first", id, replay.Result.Match.Second.Id));
            await fixture.Results.FlushAsync();
            Assert.Equal(1016, join.Result.Rating);
            var cancel = new CancelMatchmakingCommand(server.Matchmaking, id, join.Result.Id);
            cancel.Execute();
            await join.ExecuteAsync();
            Assert.Equal(1031, join.Result.Rating);
        }
        finally { await server.Matchmaking.StopAsync(); server.Stop(); fixture.Close(); }
    }

    [Theory]
    [InlineData(-1, MatchKind.Duel)]
    [InlineData(5001, MatchKind.Duel)]
    [InlineData(1000, (MatchKind)99)]
    public async Task AsyncJoinRejectsInvalidRequestBeforeRegistration(int rating, MatchKind kind)
    {
        var fixture = new PlayerRatingTests.Fixture();
        var server = new GameServer(new ServerOptions { Results = fixture.Options });
        try
        {
            var id = Guid.NewGuid();
            await Assert.ThrowsAsync<ArgumentException>(() => new JoinMatchmakingCommand(server.Matchmaking, id, rating, kind).ExecuteAsync());
            Assert.Null(await fixture.Results.GetRatingAsync(id));
        }
        finally { await server.Matchmaking.StopAsync(); server.Stop(); fixture.Close(); }
    }

    [Fact]
    public async Task ConfiguredInitialRatingAndRoundingReachServerServices()
    {
        var fixture = new PlayerRatingTests.Fixture();
        var options = ServerOptions.FromJson(JsonSerializer.Serialize(new
        {
            Results = new { fixture.Options.StoragePath, InitialRating = 1200, RatingK = 1, RatingRounding = MidpointRounding.ToEven },
            Matchmaking = new { PollIntervalMilliseconds = 60000 }
        }));
        var server = new GameServer(options);
        try
        {
            var a = new JoinMatchmakingCommand(server.Matchmaking, Guid.NewGuid(), 4000);
            var b = new JoinMatchmakingCommand(server.Matchmaking, Guid.NewGuid(), 100);
            await a.ExecuteAsync();
            await b.ExecuteAsync();
            Assert.Equal(1200, a.Result.Rating);
            server.Matchmaking.Process();
            server.Start();
            var match = (await a.Result.WaitAsync()).Match;
            var endpoint = server.CreateGameplayEndpoint();
            Assert.Equal(DispatchResult.Accepted, endpoint.Accept(new GameMessage(match.Id, "World",
                JsonSerializer.SerializeToElement(new WorldOrder("Spawn", Object: new(Guid.NewGuid(), "Meteor", 30, 0))))));
            Assert.Equal(DispatchResult.Accepted, endpoint.Accept(new GameMessage(match.Id, "World", JsonSerializer.SerializeToElement(new WorldOrder("Tick")))));
            await server.SnapshotAsync(match.Id);
            await server.Results.FlushAsync();
            var result = (await server.Results.GetAsync(match.Id))!;
            Assert.Equal(1200, result.FirstRating.After);
            Assert.Equal(0, result.FirstRating.Change);
            Assert.Equal(1200, result.SecondRating.After);
        }
        finally { await server.Matchmaking.StopAsync(); server.Stop(); fixture.Close(); }
    }

    private class ManualClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _timestamp;
        public void Advance(int milliseconds) => _timestamp += milliseconds;
    }
}
