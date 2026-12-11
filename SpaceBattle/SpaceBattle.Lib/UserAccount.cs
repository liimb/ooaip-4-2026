namespace SpaceBattle.Lib;

public enum AccountRole { User, Moderator, Administrator }
public enum AccountOperation { Register, Login, Logout, Sessions, RevokeSession, RevokeAll, RequestReset, ResetPassword, Ban, Unban, Delete }
public record AccountRequest(string Email = "", string Password = "", string Token = "", Guid Id = default, string Reason = "");
public record AccountView(Guid Id, string Email, AccountRole Role);
public record SessionView(Guid Id, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, bool Revoked);
public record AccountLogin(AccountView User, SessionView Session, string Token);
public record AccountIdentity(Guid UserId, Guid SessionId, AccountRole Role);
public record AccountBan(string Reason, DateTimeOffset At, Guid Issuer);
public record UserAccount(Guid Id, string Email, string PasswordHash, AccountRole Role, DateTimeOffset CreatedAt,
    bool Deleted = false, AccountBan? Ban = null);
public record UserSession(Guid Id, Guid UserId, string TokenHash, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, bool Revoked = false);
public record PasswordReset(Guid UserId, string TokenHash, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);
public record LoginFailure(string EmailHash, int Count, DateTimeOffset Until);
public record AccountArchive(int Version, UserAccount[] Users, UserSession[] Sessions, PasswordReset[] Resets, LoginFailure[] Failures);
public class AccountException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}
