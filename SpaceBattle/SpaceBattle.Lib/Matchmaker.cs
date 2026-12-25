namespace SpaceBattle.Lib;

public partial class Matchmaker
{
    private readonly object _gate = new();
    private readonly GameServer _server;
    private readonly MatchmakingOptions _options;
    private readonly TimeProvider _clock;
    private readonly Dictionary<Guid, SearchTicket> _searches = new();
    private readonly Dictionary<Guid, MatchSession> _players = new();
    private readonly Dictionary<Guid, MatchSession> _matches = new();
    private readonly Dictionary<Guid, Guid> _tickets = new();
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;
    private bool _stopped;
    private int _nextStep;
    private long _nextSearch;

    internal Matchmaker(GameServer server, MatchmakingOptions options, TimeProvider clock)
    {
        _server = server;
        _options = options;
        _clock = clock;
    }

    internal async Task<SearchTicket> JoinAsync(Guid playerId, int rating, MatchKind kind, CancellationToken token)
    {
        if (rating < _options.MinRating || rating > _options.MaxRating || kind is not (MatchKind.Duel or MatchKind.Training))
            throw new ArgumentException("Invalid rating or match kind.");
        var player = await _server.Results.EnsureRatingAsync(playerId, token);
        token.ThrowIfCancellationRequested();
        return Join(playerId, player.Rating, kind, true);
    }

    internal SearchTicket Join(Guid playerId, int rating, MatchKind kind, bool authoritative = false)
    {
        if (playerId == Guid.Empty || rating < _options.MinRating || rating > _options.MaxRating || kind is not (MatchKind.Duel or MatchKind.Training))
            throw new ArgumentException("Invalid player, rating or match kind.");
        lock (_gate)
        {
            if (_stopped) throw new InvalidOperationException("Matchmaking is stopped.");
            if (kind == MatchKind.Duel && !_options.DuelEnabled || kind == MatchKind.Training && !_options.TrainingEnabled)
                throw new InvalidOperationException("Match kind is disabled.");
            ReleaseFinishedPlayers();
            if (!authoritative) rating = _server.Results.Rating(playerId, rating);
            if (Busy(playerId))
                throw new InvalidOperationException("Player is already searching or playing.");
            if (_searches.Count + _lobbies.Count >= _options.QueueCapacity) throw new InvalidOperationException("Search queue is full.");
            var ticket = new SearchTicket(playerId, rating, kind, _clock.GetTimestamp(), _nextSearch++);
            _searches.Add(playerId, ticket);
            return ticket;
        }
    }

    internal bool Cancel(Guid playerId, Guid searchId)
    {
        lock (_gate)
        {
            if (!_searches.TryGetValue(playerId, out var ticket) || ticket.Id != searchId) return false;
            _searches.Remove(playerId);
            ticket.Cancel();
            return true;
        }
    }

    internal object MonitorSearch(Guid playerId)
    {
        lock (_gate)
        {
            var status = Status(playerId);
            var elapsed = _searches.TryGetValue(playerId, out var ticket)
                ? _clock.GetElapsedTime(ticket.Started) : TimeSpan.Zero;
            var range = _options.Range(elapsed);
            return new
            {
                Waiting = _searches.Count,
                Lobby = _lobbies.GetValueOrDefault(playerId),
                LobbyCount = _lobbies.Count,
                Players = _players.Count,
                Matches = _matches.Count,
                Elapsed = (long)elapsed.TotalMilliseconds,
                ticket?.Rating,
                Lower = Math.Max(_options.MinRating, (long)(ticket?.Rating ?? 0) - range),
                Upper = Math.Min(_options.MaxRating, (long)(ticket?.Rating ?? 0) + range),
                Status = status
            };
        }
    }

    internal SearchStatus Status(Guid playerId)
    {
        lock (_gate)
        {
            ReleaseFinishedPlayers();
            if (_lobbies.ContainsKey(playerId)) return new(SearchState.InLobby);
            if (_searches.TryGetValue(playerId, out var ticket))
                return new(SearchState.Searching, ticket.Id, Error: ticket.Error);
            return _players.TryGetValue(playerId, out var match)
                ? new(SearchState.InGame, Match: match.Notification) : new(SearchState.NotSearching);
        }
    }

    internal Task<MatchFound> WaitAsync(Guid playerId, Guid searchId, CancellationToken token)
    {
        lock (_gate)
        {
            if (_searches.TryGetValue(playerId, out var ticket) && ticket.Id == searchId) return ticket.WaitAsync(token);
            if (_players.TryGetValue(playerId, out var match) && _tickets.TryGetValue(searchId, out var owner) && owner == playerId)
                return Task.FromResult(match.Notification);
            throw new KeyNotFoundException("Search was cancelled or does not exist.");
        }
    }

    internal Game Restore(WorldSnapshot snapshot)
    {
        GameWorld.Validate(snapshot);
        if (_server.Results.IsCommitted(snapshot.GameId)) throw new InvalidOperationException("Match result is already committed.");
        var definition = snapshot.Match!;
        lock (_gate)
        {
            if (_stopped) throw new InvalidOperationException("Matchmaking is stopped.");
            var participants = new[] { definition.First, definition.Second };
            var humans = participants.Where(player => !player.IsBot).ToArray();
            ReleaseFinishedPlayers();
            if (participants.Any(player => player.Rating < _options.MinRating || player.Rating > _options.MaxRating) ||
                !snapshot.Finished && humans.Any(player => Busy(player.Id)))
                throw new InvalidOperationException("Restored player is invalid or already searching or playing.");
            var match = _server.RestoreMatch(snapshot);
            _matches.Add(definition.Id, match);
            if (!snapshot.Finished)
                foreach (var player in humans) _players.Add(player.Id, match);
            return match.Game;
        }
    }

    internal MatchOutcome? Outcome(Guid matchId)
    {
        lock (_gate) return _matches.TryGetValue(matchId, out var match) ? match.Outcome :
            _server.Results.Committed(matchId) is { } result ? new MatchOutcome(matchId, result.WinnerId) : null;
    }

    public void Process()
    {
        lock (_gate)
        {
            if (_stopped) return;
            ReleaseFinishedPlayers();
            var now = _clock.GetTimestamp();
            var waiting = _searches.Values.OrderBy(ticket => ticket.Sequence).ToArray();
            var attempted = new HashSet<Guid>();
            foreach (var first in waiting)
            {
                if (!_searches.ContainsKey(first.PlayerId) || attempted.Contains(first.PlayerId)) continue;
                SearchTicket? second = null;
                if (first.Kind == MatchKind.Duel)
                    second = waiting.Where(candidate => candidate.PlayerId != first.PlayerId && candidate.Kind == first.Kind &&
                            _searches.ContainsKey(candidate.PlayerId) && !attempted.Contains(candidate.PlayerId) && Compatible(first, candidate, now))
                        .OrderBy(candidate => Math.Abs((long)candidate.Rating - first.Rating))
                        .ThenBy(candidate => candidate.Sequence).FirstOrDefault();
                var bot = first.Kind == MatchKind.Training || _options.AllowDuelBots &&
                    _clock.GetElapsedTime(first.Started, now) >= TimeSpan.FromMilliseconds(_options.BotWaitMilliseconds);
                if (second == null && !bot) continue;
                attempted.Add(first.PlayerId);
                if (second != null) attempted.Add(second.PlayerId);
                try
                {
                    var definition = new MatchDefinition(Guid.NewGuid(), first.Kind,
                        new MatchPlayer(first.PlayerId, first.Rating, Guid.NewGuid()),
                        new MatchPlayer(second?.PlayerId ?? Guid.NewGuid(), second?.Rating ?? first.Rating, Guid.NewGuid(), second == null));
                    var match = _server.CreateMatch(definition);
                    _matches.Add(definition.Id, match);
                    Admit(first, match);
                    if (second != null) Admit(second, match);
                }
                catch (Exception error)
                {
                    first.Error = error.Message;
                    if (second != null) second.Error = error.Message;
                }
            }
            var active = _matches.Values.Where(match => match.Outcome == null).ToArray();
            var start = active.Length == 0 ? 0 : _nextStep % active.Length;
            _nextStep = active.Length == 0 ? 0 : (start + 1) % active.Length;
            for (var offset = 0; offset < active.Length; offset++)
            {
                var match = active[(start + offset) % active.Length];
                if (!match.ReserveStep()) continue;
                if (_server.Dispatcher.Dispatch(match.Definition.Id, match.StepCommand()) != DispatchResult.Accepted)
                    match.ReleaseStep();
            }
        }
    }

    private bool Compatible(SearchTicket first, SearchTicket second, long now)
    {
        var distance = Math.Abs((long)first.Rating - second.Rating);
        return distance <= _options.Range(_clock.GetElapsedTime(first.Started, now)) &&
               distance <= _options.Range(_clock.GetElapsedTime(second.Started, now));
    }

    private void Admit(SearchTicket ticket, MatchSession match)
    {
        _searches.Remove(ticket.PlayerId);
        _players.Add(ticket.PlayerId, match);
        _tickets.Add(ticket.Id, ticket.PlayerId);
        ticket.Complete(match.Notification);
    }

    private void ReleaseFinishedPlayers()
    {
        var now = _clock.GetUtcNow();
        foreach (var lobby in _lobbies.Values.Where(item => item.ExpiresAt <= now).ToArray())
            _lobbies.Remove(lobby.Host);
        foreach (var player in _players.Where(pair => pair.Value.IsCommitted).Select(pair => pair.Key).ToArray())
        {
            _players.Remove(player);
            foreach (var ticket in _tickets.Where(pair => pair.Value == player).Select(pair => pair.Key).ToArray()) _tickets.Remove(ticket);
        }
        foreach (var id in _matches.Where(pair => pair.Value.IsCommitted).Select(pair => pair.Key).ToArray()) _matches.Remove(id);
    }

    internal void Start()
    {
        lock (_gate)
        {
            if (!_stopped) _loop ??= RunAsync();
        }
    }

    private async Task RunAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_options.PollIntervalMilliseconds), _clock);
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token))
            {
                Process();
                try
                {
                    await _server.Results.FlushAsync(_stop.Token);
                    await _server.RetireCompletedMatchesAsync(_stop.Token);
                }
                catch (Exception error) when (!_stop.IsCancellationRequested) { _server.ReportResultFailure(error); }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }

    internal void Stop()
    {
        lock (_gate)
        {
            _stopped = true;
            _stop.Cancel();
            foreach (var ticket in _searches.Values) ticket.Cancel();
            _searches.Clear();
            _lobbies.Clear();
        }
    }

    public async Task StopAsync()
    {
        Stop();
        if (_loop != null) await _loop;
    }
}
