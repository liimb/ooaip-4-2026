using SpaceBattle.Lib;

namespace SpaceBattle.Tests;

public class MatchSessionValidationTests
{
    [Fact]
    public void BotTurnsTowardOpponentThroughRecordedCommands()
    {
        var initial = Initial();
        initial = initial with { Match = initial.Match! with { Second = initial.Match.Second with { IsBot = true } } };
        var rules = new GameplayOptions();
        var options = new MatchResultsOptions();
        var world = new GameWorld(initial, rules, () => { });
        var session = new MatchSession(initial, world, rules,
            new MatchResults(options, new EloRatingPolicy(32, 0, 5000)), options, TimeProvider.System);
        session.StepCommand().Execute();
        var state = session.Snapshot();
        Assert.Equal(1, state.Objects.Single(item => item.Id == initial.Match.Second.ShipId).Direction);
        Assert.Equal(new[] { "Clockwise", "Tick" }, state.Progress!.Commands.Select(item => item.Order.Operation));
        Assert.Null(session.Outcome);
    }

    [Fact]
    public async Task RetirementCleanupFailureCanBeRetried()
    {
        var worker = new Worker(0, 8);
        var scheduler = new GameScheduler(worker);
        var scope = new GameScope();
        scope.RegisterOwned("test.resource", _ => new object(), _ => throw new IOException("Cleanup failed"));
        var activation = scope.Activate();
        try { App.Ioc.Resolve<object>("test.resource"); }
        finally { activation.Restore(); }
        var game = new Game(Guid.NewGuid(), scope);
        scheduler.Assign(game);
        var dispatcher = new Dispatcher();
        dispatcher.Register(game, scheduler);
        worker.Start();
        try
        {
            await Assert.ThrowsAsync<AggregateException>(() => dispatcher.Retire(game.Id).WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(await dispatcher.Retire(game.Id));
            Assert.Equal(0, scheduler.GameCount);
        }
        finally
        {
            worker.Complete();
            Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
        }
    }

    [Fact]
    public async Task MatchmakingReportsArchiveFailureAndContinues()
    {
        var root = Path.Combine(Path.GetTempPath(), "SpaceBattle-retry-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "matches.json");
        await File.WriteAllTextAsync(path, "null");
        var reported = new TaskCompletionSource<GameDiagnostic>(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new GameServer(new ServerOptions
        {
            Results = new() { StoragePath = path },
            Matchmaking = new() { PollIntervalMilliseconds = 10 }
        }, diagnostic => reported.TrySetResult(diagnostic));
        try
        {
            var initial = Initial();
            var world = new GameWorld(initial, new GameplayOptions(), () => { });
            var session = new MatchSession(initial, world, new GameplayOptions(), server.Results,
                new MatchResultsOptions(), TimeProvider.System);
            world.Command(new WorldOrder("Finish", Reason: MatchEndReason.Requested)).Execute();
            server.Matchmaking.Start();
            var diagnostic = await reported.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotNull(diagnostic);
            File.Delete(path);
            await server.Results.FlushAsync();
            Assert.NotNull(await server.Results.GetAsync(initial.GameId));
        }
        finally
        {
            await server.Matchmaking.StopAsync();
            server.Stop();
            Directory.Delete(root, true);
        }
    }

    private static WorldSnapshot Initial()
    {
        var first = new MatchPlayer(Guid.NewGuid(), 1000, Guid.NewGuid());
        var second = new MatchPlayer(Guid.NewGuid(), 1000, Guid.NewGuid());
        var match = new MatchDefinition(Guid.NewGuid(), MatchKind.Duel, first, second);
        return new(1, match.Id, 0, false,
            [new(first.ShipId, "Ship", 0, 0, Owner: first.Id), new(second.ShipId, "Ship", 30, 0, Owner: second.Id)], match);
    }

    [Theory]
    [InlineData("commands")]
    [InlineData("rules")]
    [InlineData("match")]
    [InlineData("initial-size")]
    [InlineData("history-count")]
    [InlineData("history-size")]
    public void InvalidCheckpointIsRejected(string scenario)
    {
        var initial = Initial();
        var rules = new GameplayOptions();
        var progress = new MatchProgress(initial, rules, DateTimeOffset.UtcNow, [], true);
        var options = new MatchResultsOptions();
        var sessionOptions = options;
        switch (scenario)
        {
            case "commands": progress = progress with { Commands = null! }; break;
            case "rules": progress = progress with { Rules = null! }; break;
            case "match": progress = progress with { Initial = initial with { Match = initial.Match! with { Kind = MatchKind.Training } } }; break;
            case "initial-size": sessionOptions = new() { MaxReplayBytes = 1 }; break;
            case "history-count":
                sessionOptions = new() { MaxCommands = 0 };
                progress = progress with { Commands = [new(1, 0, 0, new("Tick"), null)] };
                break;
            case "history-size":
                sessionOptions = new() { RecordHistory = false, MaxReplayBytes = 1 };
                progress = progress with { Commands = [new(1, 0, 0, new("Tick"), null)] };
                break;
        }
        var world = new GameWorld(initial, rules, () => { });
        var results = new MatchResults(options, new EloRatingPolicy(32, 0, 5000));
        Assert.Throws<ArgumentException>(() => new MatchSession(initial with { Progress = progress }, world, rules, results, sessionOptions, TimeProvider.System));
    }

    [Theory]
    [InlineData("reason")]
    [InlineData("operation")]
    [InlineData("object")]
    [InlineData("player")]
    [InlineData("departed")]
    [InlineData("fleets")]
    public void InvalidOrdersDoNotFinishMatch(string scenario)
    {
        var initial = Initial();
        var rules = new GameplayOptions();
        var options = new MatchResultsOptions();
        var world = new GameWorld(initial, rules, () => { });
        var session = new MatchSession(initial, world, rules,
            new MatchResults(options, new EloRatingPolicy(32, 0, 5000)), options, TimeProvider.System);
        var order = scenario switch
        {
            "reason" => new WorldOrder("Finish", Reason: (MatchEndReason)999),
            "operation" => new WorldOrder("Tick", Reason: MatchEndReason.Requested),
            "object" => new WorldOrder("Finish", Object: initial.Objects[0]),
            "player" => new WorldOrder("Finish", PlayerId: Guid.NewGuid()),
            "departed" => new WorldOrder("Finish", Reason: MatchEndReason.PlayerLeft),
            _ => new WorldOrder("Finish", Reason: MatchEndReason.FleetDestroyed)
        };
        Assert.ThrowsAny<Exception>(() => world.Command(order).Execute());
        Assert.Null(session.Outcome);
        Assert.False(world.Snapshot().Finished);
        Assert.Single(session.Snapshot().Progress!.Commands);
    }

    [Fact]
    public void StepFailureFinishesMatchAndReleasesStepReservation()
    {
        var initial = Initial();
        var rules = new GameplayOptions();
        var options = new MatchResultsOptions();
        var fail = true;
        var world = new GameWorld(initial, rules, () =>
        {
            if (fail) { fail = false; throw new InvalidOperationException("Context unavailable"); }
        });
        var session = new MatchSession(initial, world, rules,
            new MatchResults(options, new EloRatingPolicy(32, 0, 5000)), options, TimeProvider.System);
        Assert.True(session.ReserveStep());
        Assert.Throws<InvalidOperationException>(() => session.StepCommand().Execute());
        Assert.True(session.ReserveStep());
        Assert.NotNull(session.Outcome);
        Assert.Equal(MatchEndReason.TechnicalError, session.Snapshot().Progress!.Reason);
    }

    [Fact]
    public void ArchiveAndSnapshotCannotSharePath()
    {
        var options = new ServerOptions();
        options = new ServerOptions { Results = new() { StoragePath = options.Lifecycle.SnapshotPath } };
        Assert.Throws<ArgumentException>(options.Validate);
    }

    [Fact]
    public void ResultFailureDiagnosticsCannotThrowIntoServer()
    {
        var server = new GameServer(new ServerOptions(), _ => throw new InvalidOperationException("Diagnostic failed"));
        server.ReportResultFailure(new IOException("Archive unavailable"));
        server.Stop();
    }

    [Fact]
    public async Task RetiringCompletedGameRemovesRouteExactlyOnce()
    {
        var worker = new Worker(0, 1);
        var scheduler = new GameScheduler(worker);
        var game = new Game(Guid.NewGuid(), new GameScope());
        scheduler.Assign(game);
        var dispatcher = new Dispatcher();
        dispatcher.Register(game, scheduler);
        game.Close();
        Assert.True(await dispatcher.Retire(game.Id));
        Assert.True(await dispatcher.Retire(game.Id));
        Assert.Equal(0, scheduler.GameCount);
    }

    [Fact]
    public async Task RetiringWithUnavailableWorkerReleasesReservationAndPause()
    {
        var worker = new Worker(0, 1);
        var scheduler = new GameScheduler(worker);
        var game = new Game(Guid.NewGuid(), new GameScope());
        scheduler.Assign(game);
        var dispatcher = new Dispatcher();
        dispatcher.Register(game, scheduler);
        worker.Complete();
        Assert.False(await dispatcher.Retire(game.Id));
        Assert.False(await dispatcher.Retire(game.Id));
        Assert.Equal(0, game.PendingCount);
        game.Close();
        Assert.True(await dispatcher.Retire(game.Id));
    }
}
