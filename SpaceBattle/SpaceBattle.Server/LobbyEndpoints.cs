using SpaceBattle.Lib;

namespace SpaceBattle.Server;

public static class LobbyEndpoints
{
    public record Invitation(string Code);

    private static Guid Player(HttpContext context) => ((AccountIdentity)context.Items[typeof(AccountIdentity)]!).UserId;

    public static void Map(WebApplication app, Matchmaker matchmaking)
    {
        var routes = app.MapGroup("/lobbies").WithMetadata(new HttpPermission("matchmaking/self", "lobby"));
        routes.MapPost("/", (LobbySettings settings, HttpContext context) =>
            Respond(() => matchmaking.CreateLobby(Player(context), settings)));
        routes.MapPost("/join", (Invitation invitation, HttpContext context) =>
            Respond(() => matchmaking.JoinLobby(Player(context), invitation.Code)));
        routes.MapPost("/close", (Invitation invitation, HttpContext context) =>
            matchmaking.CloseLobby(Player(context), invitation.Code) ? Results.NoContent() : Results.NotFound());
    }

    private static IResult Respond(Func<object> action)
    {
        try { return Results.Ok(action()); }
        catch (ArgumentException error) { return Results.BadRequest(new { error.Message }); }
        catch (KeyNotFoundException error) { return Results.NotFound(new { error.Message }); }
        catch (InvalidOperationException) { return Results.Conflict(new { Message = "Не удалось открыть матч. Проверьте текущий поиск, лобби и доступность сервера." }); }
    }
}
