using App;

namespace SpaceBattle.Lib;

public class GetLeaderboardCommand(MatchResults results, int offset, int limit, CancellationToken token = default) : ICommand
{
    private readonly MatchResults _results = results ?? throw new ArgumentNullException(nameof(results));
    private Task<RatingPage>? _result;
    public Task<RatingPage> Result => _result ?? throw new InvalidOperationException("Command has not been executed.");
    public void Execute() => _result = _results.LeaderboardAsync(offset, limit, token);
}
