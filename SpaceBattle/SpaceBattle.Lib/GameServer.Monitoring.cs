using System.Collections.Concurrent;

namespace SpaceBattle.Lib;

public partial class GameServer
{
    private record Activity(DateTimeOffset At, Guid GameId, MatchDefinition? Match, long Tick,
        string Operation, Guid ObjectId, string? Error, int? Worker);
    private readonly ConcurrentQueue<Activity> _activity = new();

    private void RecordEvent(Guid id, MatchDefinition? match, string operation, long tick = 0,
        Guid objectId = default, Exception? error = null)
    {
        _activity.Enqueue(new(_clock.GetUtcNow(), id, match, tick, operation, objectId,
            error?.GetType().Name, _games.TryGetValue(id, out var game) ? game.WorkerId : null));
        while (_activity.Count > 128) _activity.TryDequeue(out _);
    }

    private void RecordActivity(Guid id, MatchDefinition? match, WorldOrder order, long tick, Exception? error)
    {
        if (error == null && (order.Operation == "Tick" ||
            order.Operation == "StopRotation" && match?.Second.IsBot == true && order.ObjectId == match.Second.ShipId)) return;
        var operation = order.Operation is { Length: <= 32 } ? order.Operation : "Invalid";
        RecordEvent(id, match, operation, tick, order.ObjectId, error);
    }

    private static bool Visible(AccountIdentity user, MatchDefinition? match) =>
        user.Role == AccountRole.Administrator || match?.First.Id == user.UserId || match?.Second.Id == user.UserId;

    internal object Monitor(AccountIdentity user)
    {
        var search = Matchmaking.MonitorSearch(user.UserId);
        if (user.Role != AccountRole.Administrator) return new { search };
        var workers = _pool.Workers.Select(worker => new
        {
            worker.Id,
            worker.PendingCount,
            worker.Processed,
            Scheduled = _schedulers[worker.Id].PendingCount,
            Games = _schedulers[worker.Id].GameCount
        }).ToArray();
        var games = _games.Values.Select(game =>
        {
            var match = _sessions.TryGetValue(game.Id, out var session) ? session.Definition : null;
            return new
            {
                Id = Visible(user, match) ? (Guid?)game.Id : null,
                game.WorkerId,
                game.PendingCount,
                game.Peak,
                game.Delivered,
                game.Processed,
                State = game.State.ToString(),
                match?.Kind
            };
        }).ToArray();
        var events = _activity.ToArray().Reverse().Where(item => Visible(user, item.Match)).Take(30)
            .Select(item => new { item.At, item.GameId, item.Tick, item.Operation, item.ObjectId, item.Error, item.Worker });
        var storage = new { Results.PendingCount, Results.SavedCount, Failed = Results.LastError != null };
        return new { search, workers, games, events, storage };
    }

    internal Task<WorldSnapshot> ObserveAsync(Guid id, AccountIdentity user, CancellationToken token)
    {
        if (!_worlds.ContainsKey(id))
        {
            var result = Results.Committed(id) ?? throw new KeyNotFoundException();
            if (!Visible(user, result.Match)) throw new UnauthorizedAccessException();
            return Task.FromResult(result.Final);
        }
        if (!Visible(user, _sessions.TryGetValue(id, out var session) ? session.Definition : null))
            throw new UnauthorizedAccessException();
        return InvokeAsync(id, () =>
        {
            var state = _worlds[id].Snapshot();
            if (!Visible(user, state.Match)) throw new UnauthorizedAccessException();
            return state;
        }, token);
    }
}
