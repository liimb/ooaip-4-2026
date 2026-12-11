using SpaceBattle.Lib;
using Microsoft.AspNetCore.RateLimiting;

namespace SpaceBattle.Server;

public class AccountEndpoint(AccountService accounts, AccountOperation operation)
{
    public async Task<IResult> HandleAsync(AccountRequest request, HttpContext context)
    {
        var command = new AccountCommand(accounts, operation, request, HttpAuthorization.Bearer(context), context.RequestAborted);
        command.Execute();
        var result = await command.Result;
        context.Response.Headers.CacheControl = "no-store";
        return result == null ? Results.NoContent() : Results.Ok(result);
    }

    public static void Map(WebApplication app, AccountService accounts)
    {
        foreach (var (path, operation, permission) in new[]
        {
            ("register", AccountOperation.Register, ""),
            ("login", AccountOperation.Login, ""),
            ("logout", AccountOperation.Logout, "account/self"),
            ("sessions", AccountOperation.Sessions, "account/self"),
            ("sessions/revoke", AccountOperation.RevokeSession, "account/self"),
            ("sessions/revoke-all", AccountOperation.RevokeAll, "account/self"),
            ("password/request", AccountOperation.RequestReset, ""),
            ("password/reset", AccountOperation.ResetPassword, ""),
            ("ban", AccountOperation.Ban, "accounts/ban"),
            ("unban", AccountOperation.Unban, "accounts/unban"),
            ("delete", AccountOperation.Delete, "account/self")
        })
        {
            var route = app.MapPost("/account/" + path, new AccountEndpoint(accounts, operation).HandleAsync)
                .WithMetadata(new HttpPermission(permission));
            if (permission.Length == 0) route.RequireRateLimiting("accounts");
        }
    }
}
