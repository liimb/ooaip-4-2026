using SpaceBattle.Lib;


namespace SpaceBattle.Server;

public static class WebRegistrator
{
    public static void Register(
        WebApplication app,
        Matchmaker matchmaking)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(matchmaking);

        RegisterMatchmaking(app, matchmaking);
        LobbyEndpoints.Map(app, matchmaking);
    }

    private static void RegisterMatchmaking(
        WebApplication app,
        Matchmaker matchmaking)
    {
        var join = new JoinMatchmakingEndpoint(matchmaking);
        var status = new GetMatchmakingStatusEndpoint(matchmaking);
        var cancel = new CancelMatchmakingEndpoint(matchmaking);
        var wait = new WaitForMatchEndpoint(matchmaking);

        app.MapPost(
            "/matchmaking",
            join.Handle).WithMetadata(new HttpPermission("matchmaking/self", "join"));

        app.MapGet(
            "/matchmaking/{playerId:guid}",
            status.Handle).WithMetadata(new HttpPermission("matchmaking/self", "search"));

        app.MapDelete(
            "/matchmaking/{playerId:guid}/{searchId:guid}",
            cancel.Handle).WithMetadata(new HttpPermission("matchmaking/self", "search"));

        app.MapGet(
            "/matchmaking/{playerId:guid}/{searchId:guid}/wait",
            wait.HandleAsync).WithMetadata(new HttpPermission("matchmaking/self", "search"));
    }
}
