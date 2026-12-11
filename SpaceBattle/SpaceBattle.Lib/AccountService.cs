using System.Net.Mail;

namespace SpaceBattle.Lib;

public class AccountService
{
    private readonly AccountOptions _options;
    private readonly SnapshotStore _store;
    private readonly IAccountMail _mail;
    private readonly TimeProvider _clock;
    private readonly AccountSecrets _secrets = new();
    private readonly Func<Guid, bool> _canDelete;
    public bool MailDeliveryFailed { get; private set; }

    public AccountService(AccountOptions options, IAccountMail mail, TimeProvider? clock = null, SnapshotStore? store = null,
        Func<Guid, bool>? canDelete = null)
    {
        options.Validate();
        _options = options;
        _mail = mail;
        _clock = clock ?? TimeProvider.System;
        _store = store ?? new SnapshotStore(options.StoragePath);
        _canDelete = canDelete ?? (_ => true);
    }

    public async Task AdmitAsync(string sessionToken, string permission, Func<AccountIdentity, Task> action, CancellationToken token = default)
    {
        await using var lease = await _store.LockAsync(token);
        var identity = Identity(await ReadAsync(token), sessionToken);
        CheckPermission(identity, permission);
        await action(identity);
    }

    public async Task<AccountIdentity> AuthenticateAsync(string token, CancellationToken cancellation = default)
    {
        var archive = await ReadAsync(cancellation);
        return Identity(archive, token);
    }

    private AccountIdentity Identity(AccountArchive archive, string token)
    {
        if (string.IsNullOrEmpty(token) || token.Length != 64) throw new AccountException(401, "Authentication required.");
        var hash = _secrets.TokenHash(token);
        var session = archive.Sessions.SingleOrDefault(item => item.TokenHash == hash);
        if (session == null || session.Revoked || session.ExpiresAt <= _clock.GetUtcNow())
            throw new AccountException(401, "Authentication required.");
        var user = archive.Users.Single(item => item.Id == session.UserId);
        if (user.Deleted || user.Ban != null) throw new AccountException(401, "Authentication required.");
        return new AccountIdentity(user.Id, session.Id, user.Role);
    }

    public void CheckPermission(AccountIdentity identity, string permission)
    {
        var tree = new PrefixTree<string, bool>();
        foreach (var allowed in new[] { "account/self", "matchmaking/self", "game/control", "results/read", "replay/manage", "rating/read" })
            tree.Add(new[] { identity.UserId.ToString(), allowed }, true);
        if (identity.Role == AccountRole.Administrator)
            foreach (var allowed in new[] { "accounts/ban", "accounts/unban", "game/admin", "results/admin" })
                tree.Add(new[] { identity.UserId.ToString(), allowed }, true);
        if (identity.Role == AccountRole.Moderator)
        {
            tree.Add(new[] { identity.UserId.ToString(), "accounts/ban" }, _options.ModeratorCanBan);
            tree.Add(new[] { identity.UserId.ToString(), "accounts/unban" }, _options.ModeratorCanUnban);
        }
        new CheckAuthorizationCommand(tree, identity.UserId.ToString(), permission).Execute();
    }

    public async Task<object?> ExecuteAsync(AccountOperation operation, AccountRequest request, string sessionToken = "", CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string? recipient = null;
        string? link = null;
        object? response = null;
        AccountException? failure = null;
        await using (var lease = await _store.LockAsync(token))
        {
            var archive = await ReadAsync(token);
            var now = _clock.GetUtcNow();
            var users = archive.Users.ToList();
            var sessions = archive.Sessions.Where(item => item.ExpiresAt > now).ToList();
            var resets = archive.Resets.Where(item => item.ExpiresAt > now).ToList();
            var failures = archive.Failures.Where(item => item.Count < 5 || item.Until > now).ToList();
            AccountIdentity? actor = null;
            if (operation is not (AccountOperation.Register or AccountOperation.Login or AccountOperation.RequestReset or AccountOperation.ResetPassword))
            {
                actor = Identity(archive, sessionToken);
                CheckPermission(actor, operation == AccountOperation.Ban ? "accounts/ban" : operation == AccountOperation.Unban ? "accounts/unban" : "account/self");
            }
            switch (operation)
            {
                case AccountOperation.Register:
                    {
                        var email = NormalizeEmail(request.Email);
                        if (users.Any(item => item.Email == email)) throw new AccountException(409, "Registration cannot be completed.");
                        var hash = await _secrets.HashPasswordAsync(request.Password);
                        var user = new UserAccount(Guid.NewGuid(), email, hash, AccountRole.User, now);
                        users.Add(user);
                        response = OpenSession(user, sessions, now);
                        break;
                    }
                case AccountOperation.Login:
                    {
                        var email = NormalizeEmail(request.Email);
                        var key = _secrets.TokenHash(email);
                        var attempt = failures.SingleOrDefault(item => item.EmailHash == key);
                        if (attempt?.Count >= 5) throw new AccountException(401, "Invalid credentials.");
                        var user = users.SingleOrDefault(item => item.Email == email);
                        var valid = await _secrets.VerifyPasswordAsync(request.Password, user?.PasswordHash ??
                            "pbkdf2-sha256$600000$00000000000000000000000000000000$0000000000000000000000000000000000000000000000000000000000000000");
                        failures.RemoveAll(item => item.EmailHash == key);
                        if (!valid || user == null || user.Deleted || user.Ban != null)
                        {
                            failures.Add(new LoginFailure(key, (attempt?.Count ?? 0) + 1, now.AddMinutes(15)));
                            failure = new AccountException(401, "Invalid credentials.");
                        }
                        else response = OpenSession(user, sessions, now);
                        break;
                    }
                case AccountOperation.RequestReset:
                    {
                        var email = NormalizeEmail(request.Email);
                        var user = users.SingleOrDefault(item => item.Email == email);
                        if (user != null && !user.Deleted && !resets.Any(item => item.UserId == user.Id && item.CreatedAt.AddSeconds(_options.ResetCooldownSeconds) > now))
                        {
                            var secret = _secrets.NewToken();
                            resets.RemoveAll(item => item.UserId == user.Id);
                            resets.Add(new PasswordReset(user.Id, _secrets.TokenHash(secret), now, now.AddMinutes(_options.ResetMinutes)));
                            recipient = email;
                            link = _options.ResetUrl + "#token=" + secret;
                        }
                        break;
                    }
                case AccountOperation.ResetPassword:
                    {
                        if (request.Token == null || request.Token.Length != 64) throw new AccountException(400, "Invalid reset token.");
                        var reset = resets.SingleOrDefault(item => item.TokenHash == _secrets.TokenHash(request.Token));
                        if (reset == null) throw new AccountException(400, "Invalid reset token.");
                        var index = users.FindIndex(item => item.Id == reset.UserId && !item.Deleted);
                        if (index < 0) throw new AccountException(400, "Invalid reset token.");
                        users[index] = users[index] with { PasswordHash = await _secrets.HashPasswordAsync(request.Password) };
                        Revoke(sessions, reset.UserId);
                        resets.RemoveAll(item => item.UserId == reset.UserId);
                        failures.RemoveAll(item => item.EmailHash == _secrets.TokenHash(users[index].Email));
                        break;
                    }
                case AccountOperation.Sessions:
                    response = sessions.Where(item => item.UserId == actor!.UserId).Select(View).ToArray();
                    break;
                case AccountOperation.Logout:
                case AccountOperation.RevokeSession:
                    {
                        var id = operation == AccountOperation.Logout ? actor!.SessionId : request.Id;
                        var index = sessions.FindIndex(item => item.Id == id && item.UserId == actor!.UserId);
                        if (index < 0) throw new AccountException(404, "Session does not exist.");
                        sessions[index] = sessions[index] with { Revoked = true };
                        break;
                    }
                case AccountOperation.RevokeAll:
                    Revoke(sessions, actor!.UserId);
                    break;
                case AccountOperation.Ban:
                case AccountOperation.Unban:
                    {
                        var index = users.FindIndex(item => item.Id == request.Id && !item.Deleted);
                        if (index < 0) throw new AccountException(404, "Account does not exist.");
                        if (users[index].Role >= actor!.Role) throw new UnauthorizedAccessException();
                        if (operation == AccountOperation.Ban)
                        {
                            if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 1000)
                                throw new AccountException(400, "A ban reason is required (up to 1000 characters).");
                            users[index] = users[index] with { Ban = new AccountBan(request.Reason, now, actor.UserId) };
                            Revoke(sessions, request.Id);
                        }
                        else users[index] = users[index] with { Ban = null };
                        break;
                    }
                case AccountOperation.Delete:
                    {
                        if (request.Id != Guid.Empty && request.Id != actor!.UserId) throw new UnauthorizedAccessException();
                        if (!_canDelete(actor!.UserId)) throw new AccountException(409, "Leave matchmaking and finish the active match before deleting the account.");
                        var index = users.FindIndex(item => item.Id == actor!.UserId);
                        if (!await _secrets.VerifyPasswordAsync(request.Password, users[index].PasswordHash))
                            throw new AccountException(401, "Invalid credentials.");
                        users[index] = users[index] with { Deleted = true };
                        Revoke(sessions, actor!.UserId);
                        resets.RemoveAll(item => item.UserId == actor.UserId);
                        break;
                    }
                default: throw new AccountException(400, "Unknown account operation.");
            }
            await _store.WriteDocumentAsync(new AccountArchive(1, users.ToArray(), sessions.ToArray(), resets.ToArray(), failures.ToArray()), token);
        }
        if (failure != null) throw failure;
        if (recipient != null)
        {
            try { await _mail.SendResetAsync(recipient, link!, token); MailDeliveryFailed = false; }
            catch (Exception error) when (error is not OperationCanceledException) { MailDeliveryFailed = true; }
        }
        return response;
    }

    internal async Task SetRoleAsync(Guid userId, AccountRole role, CancellationToken token = default)
    {
        if (!Enum.IsDefined(role)) throw new ArgumentOutOfRangeException(nameof(role));
        await using var lease = await _store.LockAsync(token);
        var archive = await ReadAsync(token);
        var index = Array.FindIndex(archive.Users, item => item.Id == userId && !item.Deleted);
        if (index < 0) throw new KeyNotFoundException("Account does not exist.");
        archive.Users[index] = archive.Users[index] with { Role = role };
        await _store.WriteDocumentAsync(archive, token);
    }

    private AccountLogin OpenSession(UserAccount user, List<UserSession> sessions, DateTimeOffset now)
    {
        var secret = _secrets.NewToken();
        var session = new UserSession(Guid.NewGuid(), user.Id, _secrets.TokenHash(secret), now, now.AddMinutes(_options.SessionMinutes));
        sessions.Add(session);
        return new AccountLogin(new AccountView(user.Id, user.Email, user.Role), View(session), secret);
    }

    private static SessionView View(UserSession session) => new(session.Id, session.CreatedAt, session.ExpiresAt, session.Revoked);

    private static void Revoke(List<UserSession> sessions, Guid userId)
    {
        for (var i = 0; i < sessions.Count; i++)
            if (sessions[i].UserId == userId) sessions[i] = sessions[i] with { Revoked = true };
    }

    private static string NormalizeEmail(string email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254 || !MailAddress.TryCreate(email.Trim(), out var parsed) ||
            !string.Equals(parsed.Address, email.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new AccountException(400, "Invalid email.");
        return parsed.Address.ToUpperInvariant();
    }

    private async Task<AccountArchive> ReadAsync(CancellationToken token)
    {
        var archive = await _store.ReadDocumentAsync<AccountArchive>(token) ?? new AccountArchive(1, [], [], [], []);
        if (archive.Version != 1 || archive.Users == null || archive.Sessions == null || archive.Resets == null || archive.Failures == null)
            throw new InvalidDataException("Invalid account archive.");
        if (archive.Users.Any(item => item == null || item.Id == Guid.Empty || !Enum.IsDefined(item.Role)) ||
            archive.Users.Select(item => item.Id).Distinct().Count() != archive.Users.Length ||
            archive.Users.Select(item => item.Email).Distinct(StringComparer.OrdinalIgnoreCase).Count() != archive.Users.Length)
            throw new InvalidDataException("Invalid accounts.");
        return archive;
    }
}
