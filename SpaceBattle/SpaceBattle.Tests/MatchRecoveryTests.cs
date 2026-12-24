using SpaceBattle.Lib;

namespace SpaceBattle.Tests;

public class MatchRecoveryTests
{
    [Fact]
    public void LateNotificationCannotReplaceRecordedOutcome()
    {
        var replay = PlayerRatingTests.Replay("first");
        var world = new GameWorld(replay.Result.Initial, replay.Rules, () => { });
        var options = new MatchResultsOptions();
        var results = new MatchResults(options, new EloRatingPolicy(32, 0, 5000));
        var session = new MatchSession(replay.Result.Initial, world, replay.Rules, results, options, TimeProvider.System);
        world.Command(new("Finish")).Execute();
        var before = session.Snapshot();
        world.AfterOrder!(new("Tick"), 0, null);
        Assert.Equal(before.Progress!.Commands, session.Snapshot().Progress!.Commands);
        Assert.Equal(MatchEndReason.Requested, session.Snapshot().Progress!.Reason);
    }

    [Fact]
    public async Task RestorationRespectsRatingLimitsMembershipAndCommittedResults()
    {
        var f = new PlayerRatingTests.Fixture();
        var server = new GameServer(new() { Results = f.Options });
        try
        {
            var replay = PlayerRatingTests.Replay("second");
            var initial = replay.Result.Initial;
            var match = replay.Result.Match;
            foreach (var rating in new[] { -1, 5001 })
                Assert.Throws<InvalidOperationException>(() => server.CreateWorld(initial with { Match = match with { First = match.First with { Rating = rating } } }));
            var join = new JoinMatchmakingCommand(server.Matchmaking, match.First.Id);
            join.Execute();
            Assert.Throws<InvalidOperationException>(() => server.CreateWorld(initial));
            new CancelMatchmakingCommand(server.Matchmaking, match.First.Id, join.Result.Id).Execute();
            server.CreateWorld(initial);
            Assert.Throws<InvalidOperationException>(() => server.CreateWorld(initial));
            var committed = PlayerRatingTests.Replay("first");
            PlayerRatingTests.Publish(server.Results, committed);
            await server.Results.FlushAsync();
            Assert.Throws<InvalidOperationException>(() => server.CreateWorld(committed.Result.Initial));
            Assert.Equal(committed.Result.WinnerId, server.Matchmaking.Outcome(committed.Result.MatchId)!.WinnerId);
            server.Matchmaking.Stop();
            server.Matchmaking.Process();
            Assert.Throws<InvalidOperationException>(() => server.CreateWorld(initial));
        }
        finally { server.Stop(); f.Close(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FinishedCheckpointRecoversSecondPlayerVictoryAndRejectsLateOrders(bool checkpoint)
    {
        var f = new PlayerRatingTests.Fixture();
        try
        {
            var replay = PlayerRatingTests.Replay("second");
            var result = replay.Result;
            var final = result.Final with
            {
                Progress = checkpoint ? new MatchProgress(result.Initial, replay.Rules,
                result.StartedAt, replay.Commands, true, result.Reason, EndedAt: result.EndedAt) : null
            };
            var world = new GameWorld(final, replay.Rules, () => { });
            var session = new MatchSession(final, world, replay.Rules, f.Results, f.Options, TimeProvider.System);
            Assert.Equal(result.Match.Second.Id, session.Outcome!.WinnerId);
            Assert.Throws<InvalidOperationException>(() => world.Command(new("Tick")).Execute());
            session.StepCommand().Execute();
            await f.Results.FlushAsync();
            var saved = await f.Results.GetAsync(result.MatchId);
            Assert.Equal(result.Match.First.Id, saved!.LoserId);
            Assert.Equal(checkpoint ? MatchEndReason.FleetDestroyed : MatchEndReason.Requested, saved.Reason);
            Assert.Equal(checkpoint ? 1016 : 1000, saved.SecondRating.After);
            Assert.Single(await f.Results.HistoryAsync(result.Match.First.Id));
        }
        finally { f.Close(); }
    }

    [Fact]
    public async Task IncompleteCheckpointDoesNotAwardRatingOrInventMissingCommands()
    {
        var f = new PlayerRatingTests.Fixture();
        try
        {
            var replay = PlayerRatingTests.Replay("first");
            var state = replay.Result.Initial with { Tick = 3 };
            var world = new GameWorld(state, replay.Rules, () => { });
            var session = new MatchSession(state, world, replay.Rules, f.Results, f.Options, TimeProvider.System);
            Assert.False(session.Snapshot().Progress!.CompleteHistory);
            world.Command(new("Finish", Reason: MatchEndReason.TimeLimit)).Execute();
            await f.Results.FlushAsync();
            Assert.Null(await f.Results.LoadReplayAsync(state.GameId));
            Assert.Equal(0, (await f.Results.GetAsync(state.GameId))!.FirstRating.Change);
        }
        finally { f.Close(); }
    }

    [Fact]
    public async Task SecondPlayerCanLeaveAndUnspecifiedFinishMeansRequested()
    {
        var replay = PlayerRatingTests.Replay("time");
        var result = replay.Result;
        var match = result.Match;
        foreach (var id in new[] { match.First.Id, match.Second.Id, Guid.NewGuid() })
        {
            var order = new WorldOrder("Finish", Reason: MatchEndReason.PlayerLeft, PlayerId: id);
            if (id == match.First.Id || id == match.Second.Id) GameWorld.ValidateOrder(order, match);
            else Assert.Throws<ArgumentException>(() => GameWorld.ValidateOrder(order, match));
        }
        var requested = replay with { Commands = [new(1, 0, 0, new("Finish"), null)], Result = result with { Reason = MatchEndReason.Requested } };
        var final = await new ReplayVerifier(new()).PlayAsync(requested with { Digest = ReplayVerifier.Digest(requested) });
        Assert.True(final.Finished);
    }
}
