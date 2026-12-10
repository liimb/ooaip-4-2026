using System.Text.Json;

namespace SpaceBattle.Lib;

public partial class MatchResults
{
    public async Task<RatingStanding> EnsureRatingAsync(Guid playerId, CancellationToken token = default)
    {
        if (playerId == Guid.Empty) throw new ArgumentException("Player ID is required.", nameof(playerId));
        await using var lease = await _store.LockAsync(token);
        var archive = await ReadAsync(token);
        var players = Standings(archive);
        var player = players.SingleOrDefault(item => item.PlayerId == playerId);
        if (player == null)
        {
            player = new RatingStanding(playerId, _options.InitialRating, _options.InitialRating);
            var registered = players.Append(player).ToArray();
            archive = archive with { Players = registered };
            await _store.WriteDocumentAsync(archive, token);
            player = Standings(archive).Single(item => item.PlayerId == playerId);
        }
        _ratings[playerId] = player.Rating;
        return player;
    }

    public async Task<RatingStanding?> GetRatingAsync(Guid playerId, CancellationToken token = default)
    {
        if (playerId == Guid.Empty) throw new ArgumentException("Player ID is required.", nameof(playerId));
        return Standings(await ReadAsync(token)).SingleOrDefault(item => item.PlayerId == playerId);
    }

    public async Task<RatingPage> LeaderboardAsync(int offset, int limit, CancellationToken token = default)
    {
        if (offset < 0 || limit <= 0 || limit > _options.LeaderboardPageLimit)
            throw new ArgumentOutOfRangeException(nameof(limit), "Invalid leaderboard pagination.");
        var players = Standings(await ReadAsync(token));
        return new RatingPage(players.Skip(offset).Take(limit).ToArray(), players.Length, offset, limit);
    }

    public async Task<MatchResult> ApplyRatingAsync(Guid matchId, CancellationToken token = default)
    {
        await using var lease = await _store.LockAsync(token);
        var archive = await ReadAsync(token);
        var index = Array.FindIndex(archive.Entries, entry => entry.Result.MatchId == matchId);
        if (index < 0) throw new KeyNotFoundException("Completed match does not exist.");
        var entry = archive.Entries[index];
        if (entry.RatingApplied != false) return entry.Result;
        var updated = await CalculateRatingAsync(entry, archive, token);
        var players = UpdatedStandings(archive, updated.Result);
        archive.Entries[index] = updated;
        await _store.WriteDocumentAsync(archive with { Players = players }, token);
        UpdateRatings(updated.Result);
        _committed[matchId] = updated.Result;
        return updated.Result;
    }

    public async Task VerifyReplayAsync(Guid matchId, CancellationToken token = default)
    {
        var archive = await ReadAsync(token);
        var entry = archive.Entries.SingleOrDefault(item => item.Result.MatchId == matchId);
        if (entry?.Replay == null) throw new KeyNotFoundException("Replay does not exist.");
        if (entry.RatingApplied == false) await ApplyRatingAsync(matchId, token);
        else await _verifier.PlayAsync(entry.Replay, token);
    }

    private async Task<MatchArchiveEntry> CalculateRatingAsync(MatchArchiveEntry entry, MatchArchive archive, CancellationToken token)
    {
        var replay = entry.Replay ?? throw new InvalidOperationException("A replay is required to confirm the rating.");
        await _verifier.PlayAsync(replay, token);
        if (JsonSerializer.Serialize(replay.Result) != JsonSerializer.Serialize(entry.Result))
            throw new InvalidDataException("Replay and saved result differ.");
        var result = entry.Result;
        var first = CurrentRating(archive, result.Match.First.Id, result.FirstRating.Before);
        var second = CurrentRating(archive, result.Match.Second.Id, result.SecondRating.Before);
        var ratings = result.Match.IsRanked && result.Reason is MatchEndReason.FleetDestroyed or MatchEndReason.TimeLimit
            ? _ratingPolicy.Calculate(result, first, second) : (first, second);
        if (ratings.Item1 < 0 || ratings.Item2 < 0) throw new InvalidDataException("Rating strategy returned a negative rating.");
        result = result with
        {
            FirstRating = new(result.Match.First.Id, first, ratings.Item1),
            SecondRating = new(result.Match.Second.Id, second, ratings.Item2)
        };
        replay = replay with { Result = result };
        replay = replay with { Digest = ReplayVerifier.Digest(replay) };
        return entry with { Result = result, Replay = replay, RatingApplied = true, ReplayConfirmed = true };
    }

    private static RatingStanding[] Standings(MatchArchive archive)
    {
        var players = new Dictionary<Guid, RatingStanding>();
        foreach (var entry in archive.Entries)
        {
            foreach (var participant in new[] { entry.Result.Match.First, entry.Result.Match.Second }.Where(player => !player.IsBot))
            {
                var rating = participant.Id == entry.Result.Match.First.Id ? entry.Result.FirstRating : entry.Result.SecondRating;
                var previous = players.GetValueOrDefault(participant.Id);
                var initial = previous?.InitialRating ?? rating.Before;
                var updatedAt = rating.Change == 0 ? previous?.UpdatedAt : entry.Result.EndedAt;
                players[participant.Id] = new RatingStanding(participant.Id, initial, rating.After, updatedAt);
            }
        }
        var registered = new HashSet<Guid>();
        foreach (var player in archive.Players ?? [])
        {
            if (player == null || player.PlayerId == Guid.Empty || player.InitialRating < 0 || player.Rating < 0 || !registered.Add(player.PlayerId))
                throw new InvalidDataException("Invalid player ratings.");
            players[player.PlayerId] = player;
        }
        return players.Values.OrderByDescending(player => player.Rating).ThenBy(player => player.PlayerId)
            .Select((player, index) => player with { Position = index + 1 }).ToArray();
    }

    private static RatingStanding[] UpdatedStandings(MatchArchive archive, MatchResult result)
    {
        var players = Standings(archive).ToDictionary(player => player.PlayerId);
        foreach (var participant in new[] { result.Match.First, result.Match.Second }.Where(player => !player.IsBot))
        {
            var rating = participant.Id == result.Match.First.Id ? result.FirstRating : result.SecondRating;
            var previous = players.GetValueOrDefault(participant.Id);
            var initial = previous?.InitialRating ?? rating.Before;
            var updatedAt = rating.Change == 0 ? previous?.UpdatedAt : DateTimeOffset.UtcNow;
            players[participant.Id] = new RatingStanding(participant.Id, initial, rating.After, updatedAt);
        }
        return players.Values.ToArray();
    }
}
