using System.Net;
using System.Net.Http.Json;
using SpaceBattle.Lib;
using SpaceBattle.Server;

namespace SpaceBattle.Tests;

public class LobbyTests
{
    private static LobbySettings Settings() => new("Дуэль", 80, 4, 7, 42, 2, 4, 2, ShotFuel: 5);

    [Fact]
    public void ExpiryAndCancellationReleaseOnlyTheHost()
    {
        var clock = new AccountTests.Clock();
        var server = new GameServer(new ServerOptions(), clock: clock);
        var queue = server.Matchmaking;
        var host = Guid.NewGuid();
        try
        {
            var lobby = queue.CreateLobby(host, Settings());
            Assert.Equal(SearchState.InLobby, queue.Status(host).State);
            Assert.Throws<InvalidOperationException>(() => queue.JoinLobby(host, lobby.Code));
            Assert.Throws<InvalidOperationException>(() => queue.Join(host, 1000, MatchKind.Duel));
            Assert.Throws<InvalidOperationException>(() => queue.CreateLobby(host, Settings()));
            Assert.False(queue.CloseLobby(Guid.NewGuid(), lobby.Code));
            Assert.True(queue.CloseLobby(host, lobby.Code));
            Assert.False(queue.CloseLobby(host, lobby.Code));
            var second = queue.CreateLobby(host, Settings());
            clock.Advance(TimeSpan.FromMinutes(15));
            Assert.Throws<KeyNotFoundException>(() => queue.JoinLobby(Guid.NewGuid(), second.Code));
            Assert.Equal(SearchState.NotSearching, queue.Status(host).State);
            Assert.Throws<ArgumentException>(() => queue.Join(host, 1000, MatchKind.Private));
            queue.Join(host, 1000, MatchKind.Training);
            Assert.Throws<InvalidOperationException>(() => queue.CreateLobby(host, Settings()));
        }
        finally { server.Stop(); }
    }

    [Fact]
    public async Task OnlyOneConcurrentGuestConsumesTheCode()
    {
        var server = new GameServer(new ServerOptions());
        var queue = server.Matchmaking;
        try
        {
            var room = queue.CreateLobby(Guid.NewGuid(), Settings());
            var guests = Enumerable.Range(0, 20).Select(_ => Guid.NewGuid()).ToArray();
            var results = await Task.WhenAll(guests.Select(guest => Task.Run(() =>
            {
                try { return queue.JoinLobby(guest, room.Code); }
                catch (KeyNotFoundException) { return null; }
            })));
            var winner = Assert.Single(results.OfType<MatchFound>());
            Assert.Equal(winner, queue.Status(room.Host).Match);
            Assert.Single(guests, guest => queue.Status(guest).State == SearchState.InGame);
            Assert.False(queue.CloseLobby(room.Host, room.Code));
        }
        finally { server.Stop(); }
    }

    [Fact]
    public async Task PrivateWorldsKeepIndependentRulesOnTheSameWorker()
    {
        var server = new GameServer(new ServerOptions
        {
            Workers = new() { WorkerCount = 1 },
            Matchmaking = new() { PollIntervalMilliseconds = 60000 }
        });
        var queue = server.Matchmaking;
        try
        {
            server.Start();
            var one = queue.CreateLobby(Guid.NewGuid(), Settings());
            var two = queue.CreateLobby(Guid.NewGuid(), Settings() with { Fuel = 60, ShotFuel = 3, RocketSpeed = 4 });
            var a = queue.JoinLobby(Guid.NewGuid(), one.Code);
            var b = queue.JoinLobby(Guid.NewGuid(), two.Code);
            Assert.Equal(a.WorkerId, b.WorkerId);
            foreach (var match in new[] { a.Match, b.Match })
            {
                var args = System.Text.Json.JsonSerializer.SerializeToElement(new WorldOrder("Shoot", match.First.ShipId));
                Assert.Equal(DispatchResult.Accepted, server.CreateGameplayEndpoint().Accept(new GameMessage(match.Id, "World", args)));
            }
            var first = await server.SnapshotAsync(a.Match.Id);
            var second = await server.SnapshotAsync(b.Match.Id);
            Assert.Equal(75, first.Objects.Single(o => o.Id == a.Match.First.ShipId).Fuel);
            Assert.Equal(57, second.Objects.Single(o => o.Id == b.Match.First.ShipId).Fuel);
            Assert.Equal(7, first.Objects.Single(o => o.Kind == "Rocket").Speed);
            Assert.Equal(4, second.Objects.Single(o => o.Kind == "Rocket").Speed);
        }
        finally { server.Stop(); }
    }

    [Fact]
    public void InvalidSettingsAndFailedMatchDoNotLosePlayers()
    {
        var server = new GameServer(new ServerOptions { MaxGames = 1 });
        var queue = server.Matchmaking;
        var host = Guid.NewGuid();
        var guest = Guid.NewGuid();
        try
        {
            foreach (var invalid in new[] { Settings() with { Name = " " }, Settings() with { Fuel = 1001 },
                Settings() with { Meteors = -1 }, Settings() with { DurationTicks = 0 }, Settings() with { RocketSpeed = 1001 } })
                Assert.Throws<ArgumentException>(() => queue.CreateLobby(host, invalid));
            server.CreateGame(Guid.NewGuid());
            var room = queue.CreateLobby(host, Settings());
            Assert.Throws<InvalidOperationException>(() => queue.JoinLobby(guest, room.Code));
            Assert.Equal(SearchState.NotSearching, queue.Status(guest).State);
            Assert.True(queue.CloseLobby(host, room.Code));
        }
        finally { server.Stop(); }
    }

    [Fact]
    public async Task HttpLobbyKeepsRulesAcrossRestartAndReplayWithoutChangingElo()
    {
        var folder = Directory.CreateTempSubdirectory();
        var options = new ServerOptions
        {
            Endpoint = new() { Url = "http://127.0.0.1:0" },
            Matchmaking = new() { PollIntervalMilliseconds = 60000 },
            Accounts = new() { StoragePath = Path.Combine(folder.FullName, "accounts.json") },
            Results = new() { StoragePath = Path.Combine(folder.FullName, "matches.json") },
            Lifecycle = new() { SnapshotPath = Path.Combine(folder.FullName, "worlds.json") }
        };
        var manager = new ServerManager(options);
        try
        {
            await manager.StartAsync();
            using var host = new HttpClient { BaseAddress = new Uri(manager.Address!) };
            using var guest = new HttpClient { BaseAddress = host.BaseAddress };
            Assert.Equal(HttpStatusCode.Unauthorized, (await host.PostAsJsonAsync("/lobbies", Settings())).StatusCode);
            var first = await AccountTestClient.AuthorizeAsync(host, options.Accounts, role: AccountRole.User);
            var second = await AccountTestClient.AuthorizeAsync(guest, options.Accounts, role: AccountRole.User);
            Assert.Equal(HttpStatusCode.BadRequest, (await host.PostAsJsonAsync("/lobbies", Settings() with { Fuel = 0 })).StatusCode);
            var response = await host.PostAsJsonAsync("/lobbies", Settings());
            var lobby = await response.Content.ReadFromJsonAsync<Lobby>();
            Assert.NotNull(lobby);
            Assert.Equal(first.User.Id, lobby.Host);
            Assert.DoesNotContain(lobby.Code, await guest.GetStringAsync("/console/status"));
            var invitation = new { lobby.Code };
            Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsJsonAsync("/lobbies/close", invitation)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await host.PostAsJsonAsync("/lobbies/join", invitation)).StatusCode);
            var joined = await guest.PostAsJsonAsync("/lobbies/join", new { Code = lobby.Code.ToLowerInvariant() });
            var found = await joined.Content.ReadFromJsonAsync<MatchFound>();
            Assert.NotNull(found);
            Assert.Equal(second.User.Id, found.Match.Second.Id);
            Assert.False(found.Match.IsRanked);
            var id = found.Match.Id;
            var order = new WorldOrder("Shoot", found.Match.First.ShipId);
            var shot = await host.PostAsJsonAsync("/commands", new { gameId = id, command = "World", arguments = order });
            Assert.Equal(HttpStatusCode.Accepted, shot.StatusCode);
            await manager.RestartAsync();
            var server = manager.Server;
            var state = await server.SnapshotAsync(id);
            Assert.Equal(Settings(), state.Match!.Settings);
            Assert.Equal(75, state.Objects.Single(o => o.Id == order.ObjectId).Fuel);
            Assert.Equal(7, state.Objects.Single(o => o.Kind == "Rocket").Speed);
            Assert.Equal(4, state.Objects.Count(o => o.Kind == "Meteor"));
            Assert.Equal(2, state.Objects.Count(o => o.Kind == "Bonus"));
            Assert.Equal(3, options.Gameplay.RocketSpeed);
            for (var i = 0; i < 3; i++)
            {
                server.Matchmaking.Process();
                await server.SnapshotAsync(id);
            }
            await server.Results.FlushAsync();
            var result = await server.Results.GetAsync(id);
            Assert.NotNull(result);
            Assert.Equal(MatchEndReason.TimeLimit, result.Reason);
            Assert.Equal(2, result.Final.Tick);
            Assert.Equal(0, result.FirstRating.Change);
            Assert.Equal(0, result.SecondRating.Change);
            Assert.True(ReplayVerifier.SameState(result.Final, await server.Results.ReplayAsync(id)));
            Assert.Equal(SearchState.NotSearching, server.Matchmaking.Status(first.User.Id).State);
            using var fresh = new HttpClient { BaseAddress = new Uri(manager.Address!) };
            fresh.DefaultRequestHeaders.Authorization = guest.DefaultRequestHeaders.Authorization;
            Assert.Equal(HttpStatusCode.NotFound, (await fresh.PostAsJsonAsync("/lobbies/join", invitation)).StatusCode);
        }
        finally
        {
            await manager.HardStopAsync();
            folder.Delete(true);
        }
    }
}
