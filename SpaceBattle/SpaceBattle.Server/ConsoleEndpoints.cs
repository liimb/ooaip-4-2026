using SpaceBattle.Lib;

namespace SpaceBattle.Server;

public static class ConsoleEndpoints
{
    public static void Files(WebApplication app)
    {
        foreach (var (name, type) in new[]
        {
            ("index.html", "text/html"), ("style.css", "text/css"), ("app.js", "text/javascript"),
            ("arena.js", "text/javascript"), ("orbit.svg", "image/svg+xml")
        })
        {
            var path = Path.Combine(AppContext.BaseDirectory, "wwwroot", name);
            app.MapGet(name == "index.html" ? "/" : "/" + name, (HttpContext context) =>
            {
                context.Response.Headers.ContentSecurityPolicy =
                    "default-src 'self'; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
                context.Response.Headers.CacheControl = "no-cache";
                return Results.File(path, type + "; charset=utf-8");
            }).WithMetadata(new HttpPermission(""));
        }
        app.MapGet("/reset-password", () => Results.Redirect("/")).WithMetadata(new HttpPermission(""));
    }

    private static AccountIdentity User(HttpContext context) => (AccountIdentity)context.Items[typeof(AccountIdentity)]!;

    public static void Map(WebApplication app, GameServer server, ServerOptions options)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var routes = app.MapGroup("/console").WithMetadata(new HttpPermission("account/self"));
        routes.MapGet("/status", (HttpContext context) =>
        {
            var user = User(context);
            context.Response.Headers.CacheControl = "no-store";
            var data = server.Monitor(user);
            if (user.Role != AccountRole.Administrator) return Results.Ok(new { user.Role, data });
            return Results.Ok(new { user.Role, Uptime = started.Elapsed.TotalSeconds, data });
        });
        routes.MapGet("/gameplay", () =>
        {
            var m = options.Matchmaking;
            return Results.Ok(new
            {
                Matchmaking = new
                {
                    m.DuelEnabled,
                    m.TrainingEnabled,
                    m.AllowDuelBots,
                    m.BotWaitMilliseconds,
                    m.InitialRatingRange,
                    m.RatingRangeStep,
                    m.ExpansionIntervalMilliseconds,
                    m.MaxRatingRange,
                    m.InitialShipFuel,
                    m.InitialShipRockets,
                    m.SpawnDistance,
                    m.PollIntervalMilliseconds
                },
                options.Gameplay,
                options.Results.MatchDurationTicks,
                options.Results.InitialRating,
                options.Results.RatingK,
                options.Results.LeaderboardPageLimit,
                options.Accounts.ModeratorCanBan,
                options.Accounts.ModeratorCanUnban
            });
        });
        routes.MapGet("/rules", () => Results.Ok(new
        {
            options.Workers,
            options.Games,
            options.MaxGames,
            options.Gameplay,
            options.Matchmaking,
            options.Lifecycle.RestoreOnStart,
            options.Lifecycle.SaveOnSoftStop,
            options.Lifecycle.TimeoutMilliseconds,
            options.Results.RecordHistory,
            options.Results.RecordReplays,
            options.Results.ReplayVersion,
            options.Results.RatingK,
            options.Results.InitialRating,
            options.Results.MatchDurationTicks,
            options.Results.LeaderboardPageLimit,
            options.Results.MaxCommands,
            options.Results.MaxReplayBytes,
            options.Accounts.ModeratorCanBan,
            options.Accounts.ModeratorCanUnban
        })).WithMetadata(new HttpPermission("game/admin"));
        routes.MapGet("/games/{id:guid}", async (Guid id, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            try { return Results.Ok(await server.ObserveAsync(id, User(context), token)); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException) { return Results.Conflict(); }
        });
        routes.MapGet("/games/{id:guid}/access/{ship:guid}", async (Guid id, Guid ship, HttpContext context, CancellationToken token) =>
        {
            var user = User(context);
            WorldSnapshot snapshot;
            try { snapshot = await server.ObserveAsync(id, user, token); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException) { return Results.Conflict(); }
            if (!snapshot.Objects.Any(item => item.Id == ship && item.Kind == "Ship")) return Results.NotFound();
            try
            {
                if (user.Role != AccountRole.Administrator)
                    new GameCommandAccess(snapshot, user, new WorldOrder("Shoot", ship)).Execute();
                return Results.Ok(new { Allowed = true });
            }
            catch (UnauthorizedAccessException) { return Results.Ok(new { Allowed = false }); }
        }).WithMetadata(new HttpPermission("game/control"));
        routes.MapPost("/games/{id:guid}/worker/{worker:int}", async (Guid id, int worker) =>
        {
            if (worker < 0 || worker >= server.WorkerCount) return Results.BadRequest();
            try { await server.MigrateAsync(id, worker); return Results.NoContent(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException) { return Results.Conflict(); }
        }).WithMetadata(new HttpPermission("game/admin"));
        routes.MapGet("/frames/{id:guid}", async (Guid id, int offset, CancellationToken token) =>
        {
            var replay = await server.Results.LoadReplayAsync(id, token);
            if (replay == null) return Results.NotFound();
            if (offset < 0 || offset >= replay.Commands.Length) return Results.BadRequest();
            try
            {
                var verifier = new ReplayVerifier(options.Results);
                return Results.Ok(await verifier.FramesAsync(replay, offset, token));
            }
            catch (InvalidDataException) { return Results.BadRequest(); }
        }).WithMetadata(new HttpPermission("results/read"));
    }
}
