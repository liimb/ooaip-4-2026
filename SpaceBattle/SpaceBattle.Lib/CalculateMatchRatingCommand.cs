using App;

namespace SpaceBattle.Lib;

public class CalculateMatchRatingCommand(MatchResults results, Guid matchId, CancellationToken token = default) : ICommand
{
    private readonly MatchResults _results = results ?? throw new ArgumentNullException(nameof(results));
    private Task<MatchResult>? _result;
    public Task<MatchResult> Result => _result ?? throw new InvalidOperationException("Command has not been executed.");
    public void Execute() => _result = _results.ApplyRatingAsync(matchId, token);
}
