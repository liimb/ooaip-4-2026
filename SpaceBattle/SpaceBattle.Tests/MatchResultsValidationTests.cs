using System.Text.Json;
using SpaceBattle.Lib;

namespace SpaceBattle.Tests;

public partial class MatchResultsTests
{
    [Theory]
    [InlineData("null")]
    [InlineData("commands-null")]
    [InlineData("commands-limit")]
    [InlineData("commands-empty")]
    [InlineData("rules-null")]
    [InlineData("result-null")]
    [InlineData("initial-null")]
    [InlineData("final-null")]
    [InlineData("match-null")]
    [InlineData("initial-progress")]
    [InlineData("final-progress")]
    [InlineData("initial-finished")]
    [InlineData("final-unfinished")]
    [InlineData("initial-id")]
    [InlineData("final-id")]
    [InlineData("match-id")]
    [InlineData("initial-match")]
    [InlineData("final-match")]
    [InlineData("dates")]
    [InlineData("reason-enum")]
    [InlineData("item-null")]
    [InlineData("order-null")]
    [InlineData("elapsed-negative")]
    [InlineData("elapsed-limit")]
    [InlineData("after-finish")]
    [InlineData("objects-limit")]
    [InlineData("fuel-limit")]
    [InlineData("loser")]
    [InlineData("first-rating-null")]
    [InlineData("second-rating-null")]
    [InlineData("first-owner")]
    [InlineData("second-owner")]
    [InlineData("first-before")]
    [InlineData("first-after")]
    [InlineData("second-before")]
    [InlineData("second-after")]
    [InlineData("departed")]
    public async Task ReplayRejectsInvalidMetadataAndHistory(string change)
    {
        var arena = new Arena();
        try
        {
            var match = await arena.CreateAsync();
            await arena.Server.FinishMatchAsync(match.Id);
            var replay = (await arena.Server.Results.LoadReplayAsync(match.Id))!;
            var result = replay.Result;
            var progress = new MatchProgress(result.Initial, replay.Rules, result.StartedAt, replay.Commands, true);
            replay = change switch
            {
                "commands-null" => replay with { Commands = null! },
                "commands-limit" => replay with { Commands = new CommandRecord[arena.Options.Results.MaxCommands + 1] },
                "commands-empty" => replay with { Commands = Array.Empty<CommandRecord>() },
                "rules-null" => replay with { Rules = null! },
                "result-null" => replay with { Result = null! },
                "initial-null" => replay with { Result = result with { Initial = null! } },
                "final-null" => replay with { Result = result with { Final = null! } },
                "match-null" => replay with { Result = result with { Match = null! } },
                "initial-progress" => replay with { Result = result with { Initial = result.Initial with { Progress = progress } } },
                "final-progress" => replay with { Result = result with { Final = result.Final with { Progress = progress } } },
                "initial-finished" => replay with { Result = result with { Initial = result.Initial with { Finished = true } } },
                "final-unfinished" => replay with { Result = result with { Final = result.Final with { Finished = false } } },
                "initial-id" => replay with { Result = result with { Initial = result.Initial with { GameId = Guid.NewGuid() } } },
                "final-id" => replay with { Result = result with { Final = result.Final with { GameId = Guid.NewGuid() } } },
                "match-id" => replay with { Result = result with { Match = match with { Id = Guid.NewGuid() } } },
                "initial-match" => replay with { Result = result with { Initial = result.Initial with { Match = null } } },
                "final-match" => replay with { Result = result with { Final = result.Final with { Match = null } } },
                "dates" => replay with { Result = result with { EndedAt = result.StartedAt.AddSeconds(-1) } },
                "reason-enum" => replay with { Result = result with { Reason = (MatchEndReason)999 } },
                "objects-limit" => replay with { Rules = new GameplayOptions { MaxObjects = 1 } },
                "fuel-limit" => replay with { Rules = new GameplayOptions { MaxFuel = 99 } },
                "loser" => replay with { Result = result with { LoserId = match.First.Id } },
                "first-rating-null" => replay with { Result = result with { FirstRating = null! } },
                "second-rating-null" => replay with { Result = result with { SecondRating = null! } },
                "first-owner" => replay with { Result = result with { FirstRating = result.FirstRating with { PlayerId = Guid.NewGuid() } } },
                "second-owner" => replay with { Result = result with { SecondRating = result.SecondRating with { PlayerId = Guid.NewGuid() } } },
                "first-before" => replay with { Result = result with { FirstRating = result.FirstRating with { Before = -1 } } },
                "first-after" => replay with { Result = result with { FirstRating = result.FirstRating with { After = -1 } } },
                "second-before" => replay with { Result = result with { SecondRating = result.SecondRating with { Before = -1 } } },
                "second-after" => replay with { Result = result with { SecondRating = result.SecondRating with { After = -1 } } },
                "departed" => replay with { Result = result with { DepartedPlayerId = match.First.Id } },
                _ => replay
            };
            if (change == "item-null") replay.Commands[0] = null!;
            if (change == "order-null") replay.Commands[0] = replay.Commands[0] with { Order = null! };
            if (change == "elapsed-negative") replay.Commands[0] = replay.Commands[0] with { ElapsedTicks = -1 };
            if (change == "elapsed-limit") replay.Commands[0] = replay.Commands[0] with { ElapsedTicks = long.MaxValue };
            if (change == "after-finish")
                replay = replay with { Commands = replay.Commands.Append(replay.Commands[^1]).ToArray() };
            replay = replay with { Digest = ReplayVerifier.Digest(replay) };
            await Assert.ThrowsAsync<InvalidDataException>(() => new ReplayVerifier(arena.Options.Results).PlayAsync(change == "null" ? null! : replay));
        }
        finally { await arena.CloseAsync(); }
    }

    [Theory]
    [InlineData("version")]
    [InlineData("entries")]
    [InlineData("entry")]
    [InlineData("result")]
    [InlineData("duplicate")]
    public async Task InvalidArchiveCannotBeLoadedOrModified(string change)
    {
        var arena = new Arena();
        try
        {
            var match = await arena.CreateAsync();
            await arena.Server.FinishMatchAsync(match.Id);
            var archive = JsonSerializer.Deserialize<MatchArchive>(await File.ReadAllTextAsync(arena.Options.Results.StoragePath))!;
            archive = change switch
            {
                "version" => archive with { Version = 99 },
                "entries" => archive with { Entries = null! },
                "entry" => archive with { Entries = new MatchArchiveEntry[] { null! } },
                "result" => archive with { Entries = new[] { archive.Entries[0] with { Result = null! } } },
                _ => archive with { Entries = new[] { archive.Entries[0], archive.Entries[0] } }
            };
            var text = JsonSerializer.Serialize(archive);
            await File.WriteAllTextAsync(arena.Options.Results.StoragePath, text);
            await Assert.ThrowsAsync<InvalidDataException>(() => arena.Server.Results.InitializeAsync());
            await Assert.ThrowsAsync<InvalidDataException>(() => arena.Server.Results.DeleteReplayAsync(match.Id));
            Assert.Equal(text, await File.ReadAllTextAsync(arena.Options.Results.StoragePath));
        }
        finally { await arena.CloseAsync(); }
    }

    [Fact]
    public async Task DuplicatePublicationAndIndependentWriterPreserveSavedRatingsAndDeletedReplay()
    {
        var arena = new Arena();
        try
        {
            var match = await arena.CreateAsync();
            var result = (await arena.Server.FinishMatchAsync(match.Id))!;
            var replay = (await arena.Server.Results.LoadReplayAsync(match.Id))!;
            await arena.Server.Results.DeleteReplayAsync(match.Id);
            MatchResult? acknowledged = null;
            arena.Server.Results.Publish(result, replay.Rules, replay.Commands, true, saved => acknowledged = saved);
            Assert.Equal(JsonSerializer.Serialize(result), JsonSerializer.Serialize(acknowledged));
            var other = new MatchResults(arena.Options.Results, new EloRatingPolicy(32, 0, 5000));
            acknowledged = null;
            other.Publish(result, replay.Rules, replay.Commands, true, saved => acknowledged = saved);
            await other.FlushAsync();
            Assert.NotNull(acknowledged);
            Assert.Equal(result.FirstRating, acknowledged!.FirstRating);
            Assert.Null(await other.LoadReplayAsync(match.Id));
            Assert.Single(await other.HistoryAsync(match.Second.Id));
            Assert.Empty(await other.HistoryAsync(Guid.NewGuid()));
            Assert.Null(await other.CommandsAsync(Guid.NewGuid()));
            Assert.Null(await other.LoadReplayAsync(Guid.NewGuid()));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => other.ReplayAsync(Guid.NewGuid()));
        }
        finally { await arena.CloseAsync(); }
    }

    [Theory]
    [InlineData(MatchKind.Training, MatchEndReason.FleetDestroyed)]
    [InlineData(MatchKind.Duel, MatchEndReason.Interrupted)]
    [InlineData(MatchKind.Duel, MatchEndReason.FleetDestroyed)]
    [InlineData(MatchKind.Duel, MatchEndReason.TimeLimit)]
    public async Task RatingPolicyHandlesExcludedMatchesSecondWinnerAndLimits(MatchKind kind, MatchEndReason reason)
    {
        var arena = new Arena();
        try
        {
            var match = await arena.CreateAsync();
            var result = (await arena.Server.FinishMatchAsync(match.Id))!;
            result = result with { Match = match with { Kind = kind }, Reason = reason, WinnerId = match.Second.Id, LoserId = match.First.Id };
            var policy = new EloRatingPolicy(32, 0, 5000);
            var ratings = policy.Calculate(result, 1000, 1000);
            Assert.Equal(kind == MatchKind.Duel && reason != MatchEndReason.Interrupted ? (984, 1016) : (1000, 1000), ratings);
            var bounded = policy.Calculate(result, 0, 5000);
            Assert.InRange(bounded.First, 0, 5000);
            Assert.InRange(bounded.Second, 0, 5000);
        }
        finally { await arena.CloseAsync(); }
    }

    [Fact]
    public void NullJsonReplayIsRejected()
    {
        var verifier = new ReplayVerifier(new MatchResultsOptions());
        Assert.Throws<InvalidDataException>(() => verifier.Parse("null"u8.ToArray()));
    }
}
