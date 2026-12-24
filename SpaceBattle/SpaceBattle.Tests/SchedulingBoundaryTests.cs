using App;
using SpaceBattle.Lib;

namespace SpaceBattle.Tests;

public class SchedulingBoundaryTests
{
    [Fact]
    public void ReentrantLegacyExecutionIsRejectedWithoutChangingTheOuterState()
    {
        var scope = new GameScope();
        var active = scope.Activate();
        try
        {
            var game = new Game(Guid.NewGuid(), Ioc.Resolve<object>("IoC.Scope.Current"));
            Exception? failure = null;
            GameState? state = null;
            scope.Register("Game.Scheduler.CanContinue", _ =>
            {
                failure = Record.Exception(game.Execute);
                state = game.State;
                return false;
            });
            game.Execute();
            Assert.IsType<InvalidOperationException>(failure);
            Assert.Equal(GameState.Running, state);
            Assert.Equal(GameState.Inactive, game.State);
        }
        finally { active.Restore(); scope.Close(); }
    }

    private class Run(Action action) : ICommand
    {
        public void Execute() => action();
    }

    [Fact]
    public void WorkerAndPoolCannotJoinThemselves()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Worker(0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Worker(0, 1, incomingBatchSize: 0));
        var pool = new WorkerPool(new() { WorkerCount = 1 });
        var worker = pool.Workers.Single();
        Assert.Throws<InvalidOperationException>(() => worker.Join(TimeSpan.Zero));
        Exception? join = null, stop = null;
        worker.Receive(new Run(() =>
        {
            join = Record.Exception(() => worker.Join(TimeSpan.Zero));
            stop = Record.Exception(pool.Stop);
        }));
        pool.Stop();
        Assert.IsType<InvalidOperationException>(join);
        Assert.IsType<InvalidOperationException>(stop);
    }

    [Fact]
    public async Task PausedAndClosedRoutesRejectNewWorkAndDuplicateTransfers()
    {
        var source = new Worker(0, 8);
        var target = new Worker(1, 1);
        var scheduler = new GameScheduler(source);
        var destination = new GameScheduler(target);
        var dispatcher = new Dispatcher();
        var id = Guid.NewGuid();
        var game = new Game(id, new GameScope());
        var action = new Run(() => { });
        scheduler.Assign(game);
        dispatcher.Register(game, scheduler);
        Assert.Throws<InvalidOperationException>(() => dispatcher.Register(game, scheduler));
        Assert.Throws<InvalidOperationException>(() => scheduler.Assign(game));
        Assert.Equal(DispatchResult.InvalidMessage, dispatcher.Dispatch(Guid.Empty, action));
        Assert.Equal(DispatchResult.InvalidMessage, dispatcher.Dispatch(id, null!));
        Assert.Throws<KeyNotFoundException>(() => { _ = dispatcher.Transfer(Guid.NewGuid(), destination); });
        await dispatcher.Transfer(id, scheduler);
        var transfer = dispatcher.Transfer(id, destination);
        Assert.Equal(DispatchResult.Overloaded, dispatcher.Dispatch(id, action));
        Assert.Equal(DispatchResult.Overloaded, dispatcher.Service(id, action));
        Assert.False(await dispatcher.Retire(id));
        Assert.Throws<InvalidOperationException>(() => { _ = dispatcher.Transfer(id, destination); });
        Assert.Throws<InvalidOperationException>(game.Close);
        Assert.Throws<InvalidOperationException>(() => destination.TransferIn(game));
        target.Stop();
        source.Stop();
        await Assert.ThrowsAsync<InvalidOperationException>(() => transfer);
        await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.Transfer(id, destination));
        Assert.Equal(0, game.PendingCount);
        game.Close();
        Assert.False(game.Reserve());
        Assert.Equal(DispatchResult.Stopped, dispatcher.Dispatch(id, action));
        Assert.Equal(DispatchResult.Stopped, dispatcher.Service(id, action));
        Assert.Throws<InvalidOperationException>(() => { _ = dispatcher.Transfer(id, destination); });
        Assert.True(await dispatcher.Retire(id));
        dispatcher.StopAccepting();
        Assert.Throws<InvalidOperationException>(() => { _ = dispatcher.Transfer(id, scheduler); });
    }

    [Fact]
    public async Task TransferFailureAndCancellationLeaveNoUnfinishedTransferTasks()
    {
        foreach (var cancel in new[] { false, true })
        {
            var a = new Worker(0, 4);
            var b = new Worker(1, 4);
            var source = new GameScheduler(a);
            var target = new GameScheduler(b);
            var game = new Game(Guid.NewGuid(), new GameScope());
            var routes = new Dispatcher();
            source.Assign(game);
            routes.Register(game, source);
            var task = routes.Transfer(game.Id, target);
            a.Stop();
            if (cancel) routes.CancelTransfers();
            else game.ReserveControl();
            b.Stop();
            if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
            else
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => task);
                game.Release();
            }
            game.Close();
        }
    }

    [Fact]
    public void ClosedScopeAbortsQueuedCommandsAndReleasesLateDeliveries()
    {
        var worker = new Worker(0, 8, incomingBatchSize: 1);
        var scheduler = new GameScheduler(worker);
        var scope = new GameScope();
        var errors = new List<GameDiagnostic>();
        var game = new Game(Guid.NewGuid(), scope, diagnostics: errors.Add);
        Assert.Null(game.WorkerId);
        Assert.True(game.Reserve());
        game.Release();
        Assert.Equal(0, game.PendingCount);
        Assert.Throws<InvalidOperationException>(game.Execute);
        scheduler.Assign(game);
        scope.Close();
        var ran = false;
        for (var i = 0; i < 2; i++)
        {
            Assert.True(game.Reserve());
            Assert.True(scheduler.TrySend(game, new Run(() => ran = true)));
        }
        Exception? outside = null;
        scheduler.Post(() => outside = Record.Exception(game.AssertContext));
        worker.Stop();
        Assert.IsType<InvalidOperationException>(outside);
        Assert.False(ran);
        Assert.Equal(GameState.Completed, game.State);
        Assert.Equal(0, game.PendingCount);
        Assert.Equal(0, scheduler.PendingCount);
        Assert.IsType<InvalidOperationException>(Assert.Single(errors).Error);
        game.Close();
    }

    [Fact]
    public void LegacyAndAssignedGamesRejectReentry()
    {
        var scope = new GameScope();
        Assert.Throws<ArgumentException>(() => new Game(Guid.Empty, scope));
        var legacy = new Game(Guid.NewGuid(), new object());
        var worker = new Worker(0, 4);
        var scheduler = new GameScheduler(worker);
        Assert.Throws<InvalidOperationException>(() => scheduler.Assign(legacy));
        var game = new Game(Guid.NewGuid(), scope, diagnostics: _ => throw new IOException());
        scheduler.Assign(game);
        var failures = new List<Exception?>();
        game.ReserveControl();
        scheduler.TrySend(game, new Run(() =>
        {
            failures.Add(Record.Exception(game.Execute));
            failures.Add(Record.Exception(() => scheduler.TransferIn(game)));
            failures.Add(Record.Exception(game.Close));
            throw new InvalidOperationException();
        }));
        worker.Stop();
        Assert.Equal(3, failures.Count);
        Assert.All(failures, error => Assert.IsType<InvalidOperationException>(error));
        game.Close();
        legacy.Close();
    }

    [Fact]
    public void ScopeRollsBackConflictingRegistrationAndRejectsLateOwnedResolution()
    {
        var scope = new GameScope();
        var active = scope.Activate();
        var raw = Ioc.Resolve<object>("IoC.Scope.Current");
        Ioc.Resolve<ICommand>("IoC.Register", "Existing", (object[] _) => new object()).Execute();
        Assert.ThrowsAny<Exception>(() => scope.Register("Existing", _ => new object()));
        scope.RegisterOwned("Owned", _ => new object(), _ => { });
        active.Restore();
        scope.Close();
        var restore = Ioc.Resolve<ICommand>("IoC.Scope.Current.Set", Ioc.Resolve<object>("IoC.Scope.Current"));
        try
        {
            Ioc.Resolve<ICommand>("IoC.Scope.Current.Set", raw).Execute();
            Assert.ThrowsAny<Exception>(() => Ioc.Resolve<object>("Owned"));
        }
        finally { restore.Execute(); }
    }

    [Fact]
    public void ServerCollectsCleanupFailuresAndRejectsStopFromWorker()
    {
        var server = new GameServer(new());
        var scope = new GameScope();
        var activation = scope.Activate();
        Exception? stop = null;
        try
        {
            new RegisterIoCDependencyGameCommand().Execute();
            Action<GameScope> configure = local =>
            {
                local.RegisterOwned("Resource", _ => new object(), _ => throw new IOException());
                Ioc.Resolve<object>("Resource");
            };
            var game = Ioc.Resolve<Game>("Game.Create", Guid.NewGuid(), server, configure);
            Assert.Equal(DispatchResult.Accepted, server.Dispatcher.Dispatch(game.Id, new Run(() => stop = Record.Exception(server.Stop))));
            var failure = Assert.Throws<AggregateException>(server.Stop);
            Assert.IsType<IOException>(Assert.Single(failure.Flatten().InnerExceptions));
            Assert.IsType<InvalidOperationException>(stop);
            Assert.Throws<InvalidOperationException>(() => server.CreateGame(Guid.NewGuid()));
        }
        finally { activation.Restore(); scope.Close(); server.Stop(); }
    }
}
