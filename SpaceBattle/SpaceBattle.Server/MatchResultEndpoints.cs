using SpaceBattle.Lib;

namespace SpaceBattle.Server;

public class MatchResultEndpoints
{
    public static void Map(WebApplication app, MatchResults results)
    {
        var routes = app.MapGroup("").WithMetadata(new HttpPermission("results/read"));
        routes.MapGet("/matches/{id:guid}", async (Guid id, CancellationToken token) =>
            await results.GetAsync(id, token) is { } result ? Results.Ok(result) : Results.NotFound());
        routes.MapGet("/players/{id:guid}/matches", async (Guid id, CancellationToken token) =>
            Results.Ok(await results.HistoryAsync(id, token)));
        routes.MapGet("/matches/{id:guid}/commands", async (Guid id, CancellationToken token) =>
            await results.CommandsAsync(id, token) is { } history ? Results.Ok(history) : Results.NotFound());
        routes.MapGet("/replays", async (CancellationToken token) => Results.Ok(await results.ListReplaysAsync(token)));
        routes.MapGet("/replays/{id:guid}", async (Guid id, CancellationToken token) =>
            await results.LoadReplayAsync(id, token) is { } replay ? Results.Ok(replay) : Results.NotFound());
        routes.MapGet("/replays/{id:guid}/metadata", async (Guid id, CancellationToken token) =>
            (await results.ListReplaysAsync(token)).SingleOrDefault(item => item.MatchId == id) is { } metadata
                ? Results.Ok(metadata) : Results.NotFound());
        routes.MapPost("/replays/{id:guid}/play", async (Guid id, CancellationToken token) =>
        {
            try { return Results.Ok(await results.ReplayAsync(id, token)); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidDataException) { return Results.BadRequest(new { Message = "Invalid replay." }); }
        });
        routes.MapPost("/replays/{id:guid}/verify", async (Guid id, CancellationToken token) =>
        {
            try
            {
                await results.VerifyReplayAsync(id, token);
                return Results.Ok(new { Valid = true });
            }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidDataException) { return Results.BadRequest(new { Message = "Invalid replay." }); }
            catch (InvalidOperationException) { return Results.Conflict(new { Message = "Replay cannot be confirmed." }); }
        });
        routes.MapDelete("/replays/{id:guid}", async (Guid id, CancellationToken token) =>
            await results.DeleteReplayAsync(id, token) ? Results.NoContent() : Results.NotFound())
            .WithMetadata(new HttpPermission("replay/manage", "replay"));
    }
}
