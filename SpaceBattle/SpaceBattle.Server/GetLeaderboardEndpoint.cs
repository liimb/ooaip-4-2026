using SpaceBattle.Lib;

namespace SpaceBattle.Server;

public class GetLeaderboardEndpoint(MatchResults results)
{
    public async Task<IResult> HandleAsync(int offset = 0, int limit = 20, CancellationToken token = default)
    {
        try
        {
            var command = new GetLeaderboardCommand(results, offset, limit, token);
            command.Execute();
            return Results.Ok(await command.Result);
        }
        catch (ArgumentException error) { return Results.BadRequest(new { error.Message }); }
    }
}
