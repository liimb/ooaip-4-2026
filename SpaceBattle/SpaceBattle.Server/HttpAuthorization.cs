using System.Text.Json;
using SpaceBattle.Lib;

namespace SpaceBattle.Server;

public record HttpPermission(string Name, string Ownership = "");

public class HttpAuthorization(AccountService accounts, MatchResults? results, GameServer? server)
{
    public static string Bearer(HttpContext context)
    {
        var value = context.Request.Headers.Authorization.ToString();
        return value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? value[7..] : "";
    }

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        try
        {
            var endpoint = context.GetEndpoint();
            if (endpoint == null) { await next(context); return; }
            var permission = endpoint.Metadata.GetMetadata<HttpPermission>() ?? throw new UnauthorizedAccessException();
            if (permission.Ownership is "join" or "lobby")
            {
                await accounts.AdmitAsync(Bearer(context), permission.Name, async user =>
                {
                    context.Items[typeof(AccountIdentity)] = user;
                    await CheckOwnership(context, user, permission.Ownership);
                    await next(context);
                }, context.RequestAborted);
                return;
            }
            if (permission.Name.Length != 0)
            {
                var user = await accounts.AuthenticateAsync(Bearer(context), context.RequestAborted);
                accounts.CheckPermission(user, permission.Name);
                context.Items[typeof(AccountIdentity)] = user;
                await CheckOwnership(context, user, permission.Ownership);
            }
            await next(context);
        }
        catch (AccountException error) { await Error(context, error.Status, error.Message); }
        catch (UnauthorizedAccessException) { await Error(context, 403, "Access denied."); }
        catch (BadHttpRequestException error) { await Error(context, error.StatusCode, "Invalid request."); }
        catch (JsonException) { await Error(context, 400, "Invalid request."); }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { context.Response.StatusCode = 499; }
        catch (Exception) { await Error(context, 503, "Operation is temporarily unavailable."); }
    }

    private async Task CheckOwnership(HttpContext context, AccountIdentity user, string ownership)
    {
        if (ownership == "search")
        {
            var id = Guid.Parse(context.Request.RouteValues["playerId"]!.ToString()!);
            if (id != user.UserId) throw new UnauthorizedAccessException();
        }
        if (ownership == "join")
        {
            var request = await ReadBody<SearchRequest>(context);
            if (request.PlayerId != user.UserId) throw new UnauthorizedAccessException();
        }
        if (ownership == "replay")
        {
            var id = Guid.Parse(context.Request.RouteValues["id"]!.ToString()!);
            var match = await results!.GetAsync(id, context.RequestAborted);
            if (user.Role != AccountRole.Administrator && match != null && match.Match.First.Id != user.UserId && match.Match.Second.Id != user.UserId)
                throw new UnauthorizedAccessException();
        }
        if (ownership == "game")
        {
            var message = await ReadBody<GameMessage>(context);
            if (user.Role == AccountRole.Administrator) { accounts.CheckPermission(user, "game/admin"); return; }
            if (message.Command != "World" || server == null) throw new UnauthorizedAccessException();
            var order = message.Arguments.Deserialize<WorldOrder>(new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new AccountException(400, "Order is required.");
            WorldSnapshot snapshot;
            try { snapshot = await server.SnapshotAsync(message.GameId, context.RequestAborted); }
            catch (InvalidOperationException) { throw new AccountException(404, "Game does not exist."); }
            new GameCommandAccess(snapshot, user, order).Execute();
        }
    }

    private static async Task<T> ReadBody<T>(HttpContext context)
    {
        if (!context.Request.HasJsonContentType()) throw new AccountException(415, "JSON content is required.");
        context.Request.EnableBuffering();
        var value = await context.Request.ReadFromJsonAsync<T>(context.RequestAborted)
            ?? throw new AccountException(400, "Request body is required.");
        context.Request.Body.Position = 0;
        return value;
    }

    private static Task Error(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        context.Response.Headers.CacheControl = "no-store";
        return context.Response.WriteAsJsonAsync(new { Message = message });
    }
}
