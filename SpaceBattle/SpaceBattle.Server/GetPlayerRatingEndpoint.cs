using SpaceBattle.Lib;

namespace SpaceBattle.Server;

public class GetPlayerRatingEndpoint(MatchResults results)
{
    public async Task<IResult> HandleAsync(Guid id, CancellationToken token)
    {
        try
        {
            var command = new GetPlayerRatingCommand(results, id, token);
            command.Execute();
            return await command.Result is { } rating ? Results.Ok(rating) : Results.NotFound();
        }
        catch (ArgumentException error) { return Results.BadRequest(new { error.Message }); }
    }
}
