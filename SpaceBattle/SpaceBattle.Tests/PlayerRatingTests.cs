using System.Text.Json;
using SpaceBattle.Lib;

namespace SpaceBattle.Tests;

public class PlayerRatingTests
{
    [Fact]
    public async Task InitialRatingWriteFailureDoesNotPublishUnsavedRating()
    {
        var fixture = new Fixture();
        try
        {
            var results = new MatchResults(fixture.Options, new EloRatingPolicy(32, 0, 5000),
                new FailingStore(fixture.Options.StoragePath));
            var id = Guid.NewGuid();
            await Assert.ThrowsAsync<IOException>(() => results.EnsureRatingAsync(id));
            Assert.Null(await results.GetRatingAsync(id));
            Assert.Equal(-1, results.Rating(id, -1));
            Assert.Equal(1000, (await results.EnsureRatingAsync(id)).Rating);
        }
        finally { fixture.Close(); }
    }

    [Fact]
    public async Task InitialRatingPersistsAndConcurrentRegistrationIsIdempotent()
    {
        var fixture = new Fixture();
        try
        {
            var id = Guid.NewGuid();
            Assert.Null(await fixture.Results.GetRatingAsync(id));
            var other = fixture.Open();
            await Task.WhenAll(Enumerable.Range(0, 12).Select(i => (i % 2 == 0 ? fixture.Results : other).EnsureRatingAsync(id)));
            var player = await fixture.Results.GetRatingAsync(id);
            Assert.Equal(1000, player!.InitialRating);
            Assert.Equal(1000, player.Rating);
            Assert.Equal(1, player.Position);
            Assert.Null(player.UpdatedAt);
            await other.InitializeAsync();
            Assert.Equal(1000, other.Rating(id, -1));
            Assert.Equal(player, await other.EnsureRatingAsync(id));
            Assert.Single((await other.LeaderboardAsync(0, 10)).Players);
        }
        finally { fixture.Close(); }
    }

    [Theory]
    [InlineData("first", 1016, 984)]
    [InlineData("second", 984, 1016)]
    [InlineData("draw", 1000, 1000)]
    [InlineData("time", 1000, 1000)]
    [InlineData("training", 1000, 1000)]
    [InlineData("bot", 1000, 1000)]
    [InlineData("interrupted", 1000, 1000)]
    public async Task OnlyVerifiedCompetitiveResultsChangeBothRatings(string outcome, int firstRating, int secondRating)
    {
        var fixture = new Fixture();
        try
        {
            var replay = Replay(outcome);
            var id = replay.Result.MatchId;
            Assert.Null(await fixture.Results.GetAsync(id));
            Publish(fixture.Results, replay);
            Assert.Null(await fixture.Results.GetRatingAsync(replay.Result.Match.First.Id));
            await fixture.Results.FlushAsync();
            var saved = (await fixture.Results.GetAsync(id))!;
            Assert.Equal(firstRating, saved.FirstRating.After);
            Assert.Equal(secondRating, saved.SecondRating.After);
            Assert.Equal(firstRating - 1000, saved.FirstRating.Change);
            Assert.Equal(secondRating - 1000, saved.SecondRating.Change);
            Assert.Equal(1000, saved.FirstRating.Before);
            Assert.Equal(1000, saved.SecondRating.Before);
            var entry = (await fixture.Archive()).Entries.Single();
            Assert.True(entry.ReplayConfirmed);
            Assert.True(entry.RatingApplied);
            Assert.Equal(firstRating, (await fixture.Results.GetRatingAsync(saved.Match.First.Id))!.Rating);
            var board = await fixture.Results.LeaderboardAsync(0, 10);
            Assert.Equal(saved.Match.Second.IsBot ? 1 : 2, board.Total);
            var before = await File.ReadAllTextAsync(fixture.Options.StoragePath);
            var command = new CalculateMatchRatingCommand(fixture.Results, id);
            Assert.Throws<InvalidOperationException>(() => { _ = command.Result; });
            command.Execute();
            Assert.Equal(firstRating, (await command.Result).FirstRating.After);
            await fixture.Results.DeleteReplayAsync(id);
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => fixture.Open().ApplyRatingAsync(id)));
            Assert.Equal(firstRating, (await fixture.Open().GetRatingAsync(saved.Match.First.Id))!.Rating);
            Assert.Single(await fixture.Results.HistoryAsync(saved.Match.First.Id));
            Assert.NotEmpty(before);
        }
        finally { fixture.Close(); }
    }

    [Fact]
    public async Task RepeatedConfirmationDoesNotRecalculateOrReplay()
    {
        var policy = new CountingPolicy();
        var fixture = new Fixture(policy);
        try
        {
            var replay = Replay("first");
            await fixture.Seed(replay);
            Assert.Equal(1000, (await fixture.Results.GetRatingAsync(replay.Result.Match.First.Id))!.Rating);
            await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => fixture.Open(policy).ApplyRatingAsync(replay.Result.MatchId)));
            Assert.Equal(1, policy.Calls);
            var archive = await fixture.Archive();
            Assert.True(archive.Entries[0].ReplayConfirmed);
            Assert.True(archive.Entries[0].RatingApplied);
            Assert.Equal(1001, archive.Entries[0].Result.FirstRating.After);
            archive.Entries[0] = archive.Entries[0] with { Replay = archive.Entries[0].Replay! with { Digest = "broken" } };
            await fixture.Write(archive);
            await fixture.Results.ApplyRatingAsync(replay.Result.MatchId);
            Assert.Equal(1, policy.Calls);
            var restarted = fixture.Open(policy);
            await restarted.InitializeAsync();
            Assert.Equal(1001, restarted.Rating(replay.Result.Match.First.Id, -1));
        }
        finally { fixture.Close(); }
    }

    [Fact]
    public async Task ConcurrentMatchesAndLateConfirmationUseLatestRatingsWithoutLostUpdates()
    {
        var policy = new CountingPolicy();
        var fixture = new Fixture(policy);
        try
        {
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            var a = Replay("first", first, second);
            var b = Replay("first", first, second);
            await fixture.Write(new MatchArchive(1, [Entry(a), Entry(b)]));
            await fixture.Results.ApplyRatingAsync(b.Result.MatchId);
            await fixture.Open(policy).ApplyRatingAsync(a.Result.MatchId);
            Assert.Equal(1002, (await fixture.Results.GetRatingAsync(first))!.Rating);
            Assert.Equal(998, (await fixture.Results.GetRatingAsync(second))!.Rating);
            var writers = Enumerable.Range(0, 5).Select(_ =>
            {
                var store = fixture.Open(policy);
                Publish(store, Replay("first", first, second));
                return store.FlushAsync();
            });
            await Task.WhenAll(writers);
            Assert.Equal(1007, (await fixture.Results.GetRatingAsync(first))!.Rating);
            Assert.Equal(993, (await fixture.Results.GetRatingAsync(second))!.Rating);
            Assert.Equal(7, policy.Calls);
            var restarted = fixture.Open();
            await restarted.InitializeAsync();
            Assert.Equal(1007, restarted.Rating(first, -1));
            Assert.Equal(7, (await fixture.Results.HistoryAsync(first)).Length);
        }
        finally { fixture.Close(); }
    }

    [Theory]
    [InlineData("digest")]
    [InlineData("version")]
    [InlineData("order")]
    [InlineData("result")]
    [InlineData("unfinished")]
    public async Task InvalidReplayCannotChangeRatingsOrCallStrategy(string fault)
    {
        var policy = new CountingPolicy();
        var fixture = new Fixture(policy);
        try
        {
            var replay = Replay("first");
            var entry = Entry(replay);
            switch (fault)
            {
                case "digest": replay = replay with { Digest = "broken" }; break;
                case "version": replay = replay with { Version = 99 }; break;
                case "order":
                    replay.Commands[0] = replay.Commands[0] with { Order = new("Unknown") };
                    replay = replay with { Digest = ReplayVerifier.Digest(replay) };
                    break;
                case "result": entry = entry with { Result = entry.Result with { EndedAt = entry.Result.EndedAt.AddSeconds(1) } }; break;
                case "unfinished":
                    replay = replay with { Result = replay.Result with { Final = replay.Result.Final with { Finished = false } } };
                    replay = replay with { Digest = ReplayVerifier.Digest(replay) };
                    break;
            }
            await fixture.Write(new MatchArchive(1, [entry with { Replay = replay }]));
            var original = await File.ReadAllTextAsync(fixture.Options.StoragePath);
            await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Results.ApplyRatingAsync(replay.Result.MatchId));
            Assert.Equal(0, policy.Calls);
            Assert.Equal(original, await File.ReadAllTextAsync(fixture.Options.StoragePath));
        }
        finally { fixture.Close(); }
    }

    [Theory]
    [InlineData(-1, 1000)]
    [InlineData(1000, -1)]
    [InlineData(1000, 1000)]
    public async Task StrategyFailureDoesNotPartiallyUpdateArchive(int first, int second)
    {
        var fixture = new Fixture(new FailingPolicy(first, second));
        try
        {
            var replay = Replay("first");
            await fixture.Seed(replay);
            var original = await File.ReadAllTextAsync(fixture.Options.StoragePath);
            await Assert.ThrowsAnyAsync<Exception>(() => fixture.Results.ApplyRatingAsync(replay.Result.MatchId));
            Assert.Equal(original, await File.ReadAllTextAsync(fixture.Options.StoragePath));
            Assert.Equal(1000, (await fixture.Results.GetRatingAsync(replay.Result.Match.First.Id))!.Rating);
            await fixture.Open().ApplyRatingAsync(replay.Result.MatchId);
            Assert.Equal(1016, (await fixture.Results.GetRatingAsync(replay.Result.Match.First.Id))!.Rating);
        }
        finally { fixture.Close(); }
    }

    [Fact]
    public async Task WriteFailureLeavesBothPlayersAndMarkerUnchangedAndCanBeRetried()
    {
        var fixture = new Fixture();
        try
        {
            var replay = Replay("first");
            await fixture.Seed(replay);
            var before = await File.ReadAllTextAsync(fixture.Options.StoragePath);
            var results = new MatchResults(fixture.Options, new EloRatingPolicy(32, 0, 5000),
                new FailingStore(fixture.Options.StoragePath));
            await Assert.ThrowsAsync<IOException>(() => results.ApplyRatingAsync(replay.Result.MatchId));
            Assert.Equal(before, await File.ReadAllTextAsync(fixture.Options.StoragePath));
            Assert.Equal(-1, results.Rating(replay.Result.Match.First.Id, -1));
            Assert.Equal(1016, (await results.ApplyRatingAsync(replay.Result.MatchId)).FirstRating.After);
            Assert.Equal(984, (await fixture.Results.GetRatingAsync(replay.Result.Match.Second.Id))!.Rating);
        }
        finally { fixture.Close(); }
    }

    [Fact]
    public async Task MissingReplayUnfinishedMatchAndCancellationDoNotAwardRating()
    {
        var fixture = new Fixture();
        try
        {
            await Assert.ThrowsAsync<KeyNotFoundException>(() => fixture.Results.ApplyRatingAsync(Guid.NewGuid()));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => fixture.Results.VerifyReplayAsync(Guid.NewGuid()));
            var replay = Replay("first");
            Publish(fixture.Results, replay, false);
            await Assert.ThrowsAsync<KeyNotFoundException>(() => fixture.Results.ApplyRatingAsync(replay.Result.MatchId));
            await fixture.Results.FlushAsync();
            Assert.False((await fixture.Archive()).Entries[0].RatingApplied);
            Assert.Equal(1000, (await fixture.Results.GetRatingAsync(replay.Result.Match.First.Id))!.Rating);
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Results.ApplyRatingAsync(replay.Result.MatchId));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => fixture.Results.VerifyReplayAsync(replay.Result.MatchId));
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Results.EnsureRatingAsync(Guid.NewGuid(), stop.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Results.ApplyRatingAsync(replay.Result.MatchId, stop.Token));
        }
        finally { fixture.Close(); }
    }

    [Fact]
    public async Task LegacyArchiveIsPreservedWithoutRetroactiveRatingChanges()
    {
        var fixture = new Fixture();
        try
        {
            var replay = Replay("first");
            var result = replay.Result with { FirstRating = replay.Result.FirstRating with { After = 1020 } };
            await fixture.Write(new MatchArchive(1, [new(result, replay.Commands, null)]));
            Assert.Equal(1020, (await fixture.Results.ApplyRatingAsync(result.MatchId)).FirstRating.After);
            Assert.Equal(1020, (await fixture.Results.EnsureRatingAsync(result.Match.First.Id)).Rating);
            var newcomer = Guid.NewGuid();
            await fixture.Results.EnsureRatingAsync(newcomer);
            Publish(fixture.Results, Replay("first", result.Match.Second.Id, result.Match.First.Id));
            await fixture.Results.FlushAsync();
            Assert.Equal(3, (await fixture.Results.LeaderboardAsync(0, 10)).Total);
            Assert.Null(await fixture.Results.LoadReplayAsync(result.MatchId));
        }
        finally { fixture.Close(); }
    }

    [Fact]
    public async Task LeaderboardHasStablePositionsAndPaginationAndCommandsUseIt()
    {
        var fixture = new Fixture();
        try
        {
            var ids = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).Order().ToArray();
            foreach (var id in ids.Reverse()) await fixture.Results.EnsureRatingAsync(id);
            var command = new GetLeaderboardCommand(fixture.Results, 2, 2);
            Assert.Throws<InvalidOperationException>(() => { _ = command.Result; });
            command.Execute();
            var page = await command.Result;
            Assert.Equal(6, page.Total);
            Assert.Equal(2, page.Offset);
            Assert.Equal(2, page.Limit);
            Assert.Equal(ids.Skip(2).Take(2), page.Players.Select(player => player.PlayerId));
            Assert.Equal(new[] { 3, 4 }, page.Players.Select(player => player.Position));
            var query = new GetPlayerRatingCommand(fixture.Results, ids[3]);
            Assert.Throws<InvalidOperationException>(() => { _ = query.Result; });
            query.Execute();
            Assert.Equal(4, (await query.Result)!.Position);
            Assert.Empty((await fixture.Results.LeaderboardAsync(int.MaxValue, 1)).Players);
            Assert.Throws<ArgumentNullException>(() => new GetPlayerRatingCommand(null!, ids[0]));
            Assert.Throws<ArgumentNullException>(() => new GetLeaderboardCommand(null!, 0, 1));
            Assert.Throws<ArgumentNullException>(() => new CalculateMatchRatingCommand(null!, ids[0]));
            await Assert.ThrowsAsync<ArgumentException>(() => fixture.Results.EnsureRatingAsync(Guid.Empty));
            await Assert.ThrowsAsync<ArgumentException>(() => fixture.Results.GetRatingAsync(Guid.Empty));
            foreach (var args in new[] { (-1, 1), (0, 0), (0, 101) })
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => fixture.Results.LeaderboardAsync(args.Item1, args.Item2));
        }
        finally { fixture.Close(); }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("empty")]
    [InlineData("initial")]
    [InlineData("rating")]
    [InlineData("duplicate")]
    public async Task MalformedStoredPlayerRatingsAreRejected(string error)
    {
        var fixture = new Fixture();
        try
        {
            var player = new RatingStanding(Guid.NewGuid(), 1000, 1000);
            RatingStanding[] players = error switch
            {
                "null" => [null!],
                "empty" => [player with { PlayerId = Guid.Empty }],
                "initial" => [player with { InitialRating = -1 }],
                "rating" => [player with { Rating = -1 }],
                _ => [player, player]
            };
            await fixture.Write(new MatchArchive(1, [], players));
            await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Results.LeaderboardAsync(0, 1));
            await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Results.InitializeAsync());
        }
        finally { fixture.Close(); }
    }

    [Theory]
    [InlineData("{\"Results\":{\"InitialRating\":-1}}")]
    [InlineData("{\"Results\":{\"InitialRating\":5001}}")]
    [InlineData("{\"Matchmaking\":{\"MinRating\":1001}}")]
    [InlineData("{\"Results\":{\"RatingRounding\":99}}")]
    [InlineData("{\"Results\":{\"LeaderboardPageLimit\":0}}")]
    [InlineData("{\"Results\":{\"LeaderboardPageLimit\":1001}}")]
    public void InvalidRatingConfigurationIsRejected(string json) =>
        Assert.Throws<ArgumentException>(() => ServerOptions.FromJson(json));

    [Fact]
    public void EloRoundingAndBoundsAreConfigurable()
    {
        var result = Replay("first").Result;
        Assert.Equal((1000, 1000), new EloRatingPolicy(1, 0, 5000, MidpointRounding.ToEven).Calculate(result, 1000, 1000));
        Assert.Equal((1001, 999), new EloRatingPolicy(1, 0, 5000).Calculate(result, 1000, 1000));
        Assert.Equal((1000, 1000), new EloRatingPolicy(32, 1000, 1000).Calculate(result, 1000, 1000));
        var draw = Replay("draw").Result;
        var ratings = new EloRatingPolicy(32, 0, 5000).Calculate(draw, 1200, 800);
        Assert.Equal((1187, 813), ratings);
        Assert.Equal((984, 1016), new EloRatingPolicy(32, 0, 5000).Calculate(Replay("second").Result, 1000, 1000));
        Assert.Equal((1000, 1000), new EloRatingPolicy(32, 0, 5000).Calculate(Replay("training").Result, 1000, 1000));
        Assert.Equal((1000, 1000), new EloRatingPolicy(32, 0, 5000).Calculate(Replay("interrupted").Result, 1000, 1000));
    }

    [Fact]
    public async Task DisabledRecordingKeepsResultsWithoutChangingRating()
    {
        var fixture = new Fixture();
        try
        {
            var results = new MatchResults(new MatchResultsOptions
            {
                StoragePath = fixture.Options.StoragePath,
                RecordHistory = false,
                RecordReplays = false
            }, new EloRatingPolicy(32, 0, 5000));
            var replay = Replay("first");
            Publish(results, replay);
            await results.FlushAsync();
            var result = (await results.GetAsync(replay.Result.MatchId))!;
            Assert.Equal(0, result.FirstRating.Change);
            Assert.Equal(0, result.SecondRating.Change);
            Assert.Null(await results.CommandsAsync(result.MatchId));
            Assert.Null(await results.LoadReplayAsync(result.MatchId));
        }
        finally { fixture.Close(); }
    }

    internal static ReplayDocument Replay(string outcome, Guid? firstId = null, Guid? secondId = null)
    {
        var first = new MatchPlayer(firstId ?? Guid.NewGuid(), 1000, Guid.NewGuid());
        var second = new MatchPlayer(secondId ?? Guid.NewGuid(), 1000, Guid.NewGuid(), outcome is "training" or "bot");
        var match = new MatchDefinition(Guid.NewGuid(), outcome == "training" ? MatchKind.Training : MatchKind.Duel, first, second);
        var state = new WorldSnapshot(1, match.Id, 0, false,
            [new(first.ShipId, "Ship", 0, 0, Owner: first.Id), new(second.ShipId, "Ship", 30, 0, Owner: second.Id)], match);
        var rules = new GameplayOptions();
        var world = new GameWorld(state, rules, () => { });
        var initial = world.Snapshot();
        var records = new List<CommandRecord>();
        world.AfterOrder = (order, tick, error) => records.Add(new(records.Count + 1, tick, 0, order, error?.GetType().Name));
        var reason = outcome == "time" ? MatchEndReason.TimeLimit : outcome == "interrupted" ? MatchEndReason.Interrupted : MatchEndReason.FleetDestroyed;
        if (outcome is not ("time" or "interrupted"))
        {
            if (outcome is "second" or "draw") world.Command(new("Spawn", Object: new(Guid.NewGuid(), "Meteor", 0, 0))).Execute();
            if (outcome != "second") world.Command(new("Spawn", Object: new(Guid.NewGuid(), "Meteor", 30, 0))).Execute();
            world.Command(new("Tick")).Execute();
        }
        if (!world.Snapshot().Finished) world.Command(new("Finish", Reason: reason)).Execute();
        var final = world.Snapshot();
        var winner = outcome is "draw" or "time" or "interrupted" ? (Guid?)null : outcome == "second" ? second.Id : first.Id;
        var loser = winner == null ? (Guid?)null : winner == first.Id ? second.Id : first.Id;
        var result = new MatchResult(match.Id, match, initial, final, winner, loser, reason, null,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddSeconds(1), new(first.Id, 1000, 1000), new(second.Id, 1000, 1000));
        var replay = new ReplayDocument(1, rules, records.ToArray(), result, "");
        return replay with { Digest = ReplayVerifier.Digest(replay) };
    }

    internal static MatchArchiveEntry Entry(ReplayDocument replay) => new(replay.Result, replay.Commands, replay, false);

    internal static void Publish(MatchResults results, ReplayDocument replay, bool complete = true) =>
        results.Publish(replay.Result, replay.Rules, replay.Commands, complete, _ => { });

    internal class Fixture
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "SpaceBattle-ratings-" + Guid.NewGuid());
        public MatchResultsOptions Options { get; }
        public MatchResults Results { get; }
        public Fixture(IRatingPolicy? policy = null)
        {
            Directory.CreateDirectory(Root);
            Options = new MatchResultsOptions { StoragePath = Path.Combine(Root, "matches.json") };
            Results = Open(policy);
        }
        public MatchResults Open(IRatingPolicy? policy = null) => new(Options, policy ?? new EloRatingPolicy(32, 0, 5000));
        public Task Write(MatchArchive archive) => File.WriteAllTextAsync(Options.StoragePath, JsonSerializer.Serialize(archive));
        public async Task<MatchArchive> Archive() => JsonSerializer.Deserialize<MatchArchive>(await File.ReadAllTextAsync(Options.StoragePath))!;
        public Task Seed(ReplayDocument replay) => Write(new MatchArchive(1, [Entry(replay)]));
        public void Close() => Directory.Delete(Root, true);
    }

    private class CountingPolicy : IRatingPolicy
    {
        private int _calls;
        public int Calls => _calls;
        public (int First, int Second) Calculate(MatchResult result, int first, int second)
        {
            Interlocked.Increment(ref _calls);
            return (first + 1, second - 1);
        }
    }

    private class FailingPolicy(int first, int second) : IRatingPolicy
    {
        public (int First, int Second) Calculate(MatchResult result, int a, int b) =>
            first == second ? throw new InvalidOperationException("Calculation failed") : (first, second);
    }

    private class FailingStore(string path) : SnapshotStore(path)
    {
        private bool _fail = true;
        internal override Task WriteDocumentAsync<T>(T document, CancellationToken token)
        {
            if (_fail)
            {
                _fail = false;
                throw new IOException("Storage unavailable");
            }
            return base.WriteDocumentAsync(document, token);
        }
    }
}
