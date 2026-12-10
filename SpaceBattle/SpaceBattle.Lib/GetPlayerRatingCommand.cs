using App;

namespace SpaceBattle.Lib;

public class GetPlayerRatingCommand(MatchResults results, Guid playerId, CancellationToken token = default) : ICommand
{
    private readonly MatchResults _results = results ?? throw new ArgumentNullException(nameof(results));
    private Task<RatingStanding?>? _result;
    public Task<RatingStanding?> Result => _result ?? throw new InvalidOperationException("Command has not been executed.");
    public void Execute() => _result = _results.GetRatingAsync(playerId, token);
}
