using SpaceBattle.Lib;
using GameEndpoint = SpaceBattle.Lib.Endpoint;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;

namespace SpaceBattle.Server;

public class ServerApplication
{
    public static WebApplication Create(ServerOptions options, GameEndpoint endpoint, MatchResults? results = null,
        AccountService? accounts = null, GameServer? server = null)
    {
        options.Validate();
        ArgumentNullException.ThrowIfNull(endpoint);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddRateLimiter(limits =>
        {
            limits.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limits.AddPolicy("accounts", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
                { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });
        builder.WebHost.UseUrls(options.Endpoint.Url);
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.Limits.MaxRequestBodySize = options.Endpoint.MaxRequestBytes;
            server.Limits.MaxConcurrentConnections = 128;
        });
        var app = builder.Build();
        accounts ??= new AccountService(options.Accounts, new SmtpAccountMail(options.Accounts),
            canDelete: id => server == null || server.Matchmaking.Status(id).State == SearchState.NotSearching);
        ConsoleEndpoints.Files(app);
        app.UseRouting();
        app.UseRateLimiter();
        var authorization = new HttpAuthorization(accounts, results, server);
        app.Use(authorization.InvokeAsync);
        AccountEndpoint.Map(app, accounts);
        if (server != null) ConsoleEndpoints.Map(app, server, options);
        if (results != null)
        {
            MatchResultEndpoints.Map(app, results);
            app.MapGet("/players/{id:guid}/rating", new GetPlayerRatingEndpoint(results).HandleAsync).WithMetadata(new HttpPermission("rating/read"));
            app.MapGet("/ratings", new GetLeaderboardEndpoint(results).HandleAsync).WithMetadata(new HttpPermission("rating/read"));
        }
        app.MapPost("/commands", (GameMessage message, HttpContext context) =>
        {
            var result = endpoint.Accept(message, (AccountIdentity)context.Items[typeof(AccountIdentity)]!);
            var status = result switch
            {
                DispatchResult.Accepted => StatusCodes.Status202Accepted,
                DispatchResult.UnknownGame => StatusCodes.Status404NotFound,
                DispatchResult.Overloaded => StatusCodes.Status429TooManyRequests,
                DispatchResult.Stopped => StatusCodes.Status503ServiceUnavailable,
                _ => StatusCodes.Status400BadRequest
            };
            return Results.Json(new { Status = result.ToString() }, statusCode: status);
        }).WithMetadata(new HttpPermission("game/control", "game"));
        return app;
    }
}
