using System.Text.Json;
using SpaceBattle.Lib;

namespace SpaceBattle.Tests;

public class AccountTests
{
    [Fact]
    public async Task RegistrationNormalizesEmailPersistsSecretsAndSerializesConcurrentDuplicates()
    {
        var f = new Fixture();
        try
        {
            var requests = Enumerable.Range(0, 8).Select(async _ =>
            {
                try { return await f.Register(" User@Example.org "); }
                catch (AccountException error) { Assert.Equal(409, error.Status); return null; }
            });
            var user = Assert.Single((await Task.WhenAll(requests)).OfType<AccountLogin>());
            Assert.Equal("USER@EXAMPLE.ORG", user.User.Email);
            Assert.Equal(AccountRole.User, user.User.Role);
            var archive = await f.Read();
            Assert.Single(archive.Users);
            Assert.DoesNotContain(Fixture.Password, await File.ReadAllTextAsync(f.Options.StoragePath));
            Assert.DoesNotContain(user.Token, await File.ReadAllTextAsync(f.Options.StoragePath));
            Assert.Equal(64, archive.Sessions[0].TokenHash.Length);
            Assert.Equal(user.User.Id, (await f.Open().AuthenticateAsync(user.Token)).UserId);
            var loggedIn = await f.Login("user@example.org");
            Assert.NotEqual(user.Session.Id, loggedIn.Session.Id);
            Assert.NotEqual(user.Token, loggedIn.Token);
            Assert.Equal(user.User.Id, loggedIn.User.Id);
        }
        finally { f.Close(); }
    }

    [Theory]
    [InlineData("", Fixture.Password)]
    [InlineData("not-email", Fixture.Password)]
    [InlineData("Name <me@example.org>", Fixture.Password)]
    [InlineData("ok@example.org", "short")]
    [InlineData("ok@example.org", "            ")]
    public async Task InvalidRegistrationIsRejectedWithoutWriting(string email, string password)
    {
        var f = new Fixture();
        try
        {
            Assert.Equal(400, (await Assert.ThrowsAsync<AccountException>(() => f.Service.ExecuteAsync(AccountOperation.Register, new(email, password)))).Status);
            Assert.Empty((await f.Read()).Users);
        }
        finally { f.Close(); }
    }

    [Fact]
    public async Task SessionsCanOnlyBeRevokedByOwnerAndLogoutIsFinal()
    {
        var f = new Fixture();
        try
        {
            var a = await f.Register(); var b = await f.Register("other@example.org");
            var second = await f.Login();
            var list = Assert.IsType<SessionView[]>(await f.Run(AccountOperation.Sessions, a.Token));
            Assert.Equal(2, list.Length);
            Assert.Equal(404, (await Assert.ThrowsAsync<AccountException>(() => f.Run(AccountOperation.RevokeSession, a.Token, new(Id: b.Session.Id)))).Status);
            await f.Run(AccountOperation.RevokeSession, a.Token, new(Id: second.Session.Id));
            await f.Run(AccountOperation.RevokeSession, a.Token, new(Id: second.Session.Id));
            await Assert.ThrowsAsync<AccountException>(() => f.Service.AuthenticateAsync(second.Token));
            Assert.NotNull(await f.Service.AuthenticateAsync(b.Token));
            await f.Run(AccountOperation.Logout, a.Token);
            await Assert.ThrowsAsync<AccountException>(() => f.Run(AccountOperation.Logout, a.Token));
            a = await f.Login(); second = await f.Login();
            await f.Run(AccountOperation.RevokeAll, a.Token);
            await Assert.ThrowsAsync<AccountException>(() => f.Service.AuthenticateAsync(a.Token));
            await Assert.ThrowsAsync<AccountException>(() => f.Service.AuthenticateAsync(second.Token));
            foreach (var invalid in new[] { "", "bad", new string('A', 64) })
                await Assert.ThrowsAsync<AccountException>(() => f.Service.AuthenticateAsync(invalid));
            f.Clock.Advance(TimeSpan.FromMinutes(f.Options.SessionMinutes));
            await Assert.ThrowsAsync<AccountException>(() => f.Service.AuthenticateAsync(b.Token));
            b = await f.Login("other@example.org");
            Assert.Single(Assert.IsType<SessionView[]>(await f.Run(AccountOperation.Sessions, b.Token)));
        }
        finally { f.Close(); }
    }

    [Fact]
    public async Task FiveConcurrentFailuresLockForFifteenMinutesAndSuccessResetsCount()
    {
        var f = new Fixture();
        try
        {
            await f.Register();
            for (var i = 0; i < 4; i++) await Assert.ThrowsAsync<AccountException>(() => f.Login(password: "incorrect password"));
            Assert.Equal(4, Assert.Single((await f.Read()).Failures).Count);
            await f.Login();
            Assert.Empty((await f.Read()).Failures);
            await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Assert.ThrowsAsync<AccountException>(() => f.Login(password: "incorrect password"))));
            Assert.Equal(5, Assert.Single((await f.Read()).Failures).Count);
            await Assert.ThrowsAsync<AccountException>(() => f.Open().ExecuteAsync(AccountOperation.Login, new("user@example.org", Fixture.Password)));
            f.Clock.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromTicks(1));
            await Assert.ThrowsAsync<AccountException>(() => f.Login());
            f.Clock.Advance(TimeSpan.FromTicks(1));
            Assert.NotNull(await f.Login());
            await Assert.ThrowsAsync<AccountException>(() => f.Login("unknown@example.org"));
            Assert.Equal(1, Assert.Single((await f.Read()).Failures).Count);
        }
        finally { f.Close(); }
    }

    [Fact]
    public async Task PasswordResetIsOneUseExpiresAndRevokesEveryDevice()
    {
        var f = new Fixture();
        try
        {
            var a = await f.Register(); var second = await f.Login();
            Assert.Null(await f.Run(AccountOperation.RequestReset, request: new("unknown@example.org")));
            Assert.Empty(f.Mail.Links);
            await f.Run(AccountOperation.RequestReset, request: new("user@example.org"));
            var reset = f.Mail.Token;
            Assert.DoesNotContain(reset, await File.ReadAllTextAsync(f.Options.StoragePath));
            await f.Run(AccountOperation.RequestReset, request: new("user@example.org"));
            Assert.Single(f.Mail.Links);
            foreach (var invalid in new[] { "", new string('B', 64) })
                await Assert.ThrowsAsync<AccountException>(() => f.Run(AccountOperation.ResetPassword, request: new(Password: Fixture.Password, Token: invalid)));
            await f.Run(AccountOperation.ResetPassword, request: new(Password: "a changed password", Token: reset));
            await Assert.ThrowsAsync<AccountException>(() => f.Run(AccountOperation.ResetPassword, request: new(Password: Fixture.Password, Token: reset)));
            await Assert.ThrowsAsync<AccountException>(() => f.Service.AuthenticateAsync(a.Token));
            await Assert.ThrowsAsync<AccountException>(() => f.Service.AuthenticateAsync(second.Token));
            await Assert.ThrowsAsync<AccountException>(() => f.Login());
            await f.Login(password: "a changed password");
            await f.Run(AccountOperation.RequestReset, request: new("user@example.org"));
            reset = f.Mail.Token;
            f.Clock.Advance(TimeSpan.FromMinutes(f.Options.ResetMinutes));
            await Assert.ThrowsAsync<AccountException>(() => f.Run(AccountOperation.ResetPassword, request: new(Password: Fixture.Password, Token: reset)));
            await f.Run(AccountOperation.RequestReset, request: new("user@example.org"));
            Assert.NotEqual(reset, f.Mail.Token);
            f.Mail.Fail = true;
            f.Clock.Advance(TimeSpan.FromSeconds(f.Options.ResetCooldownSeconds));
            await f.Run(AccountOperation.RequestReset, request: new("user@example.org"));
            Assert.True(f.Service.MailDeliveryFailed);
        }
        finally { f.Close(); }
    }

    [Fact]
    public async Task ResetTokensAreIsolatedBetweenAccounts()
    {
        var f = new Fixture();
        try
        {
            var first = await f.Register(); var second = await f.Register("second@example.org");
            await f.Run(AccountOperation.RequestReset, request: new("user@example.org"));
            var firstToken = f.Mail.Token;
            await f.Run(AccountOperation.RequestReset, request: new("second@example.org"));
            var secondToken = f.Mail.Token;
            await f.Run(AccountOperation.ResetPassword, request: new(Password: "second new password", Token: secondToken));
            Assert.NotNull(await f.Service.AuthenticateAsync(first.Token));
            await Assert.ThrowsAsync<AccountException>(() => f.Service.AuthenticateAsync(second.Token));
            Assert.Single((await f.Read()).Resets);
            await f.Run(AccountOperation.ResetPassword, request: new(Password: "first new password", Token: firstToken));
            Assert.Empty((await f.Read()).Resets);
        }
        finally { f.Close(); }
    }

    [Fact]
    public async Task BansRequireServerPermissionsAndDeletionPreservesIdentityButRevokesSecrets()
    {
        var f = new Fixture();
        try
        {
            var user = await f.Register(); var moderator = await f.Register("mod@example.org"); var admin = await f.Register("admin@example.org");
            await f.Service.SetRoleAsync(moderator.User.Id, AccountRole.Moderator);
            await f.Service.SetRoleAsync(admin.User.Id, AccountRole.Administrator);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Run(AccountOperation.Ban, user.Token, new(Id: moderator.User.Id, Reason: "abuse")));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Run(AccountOperation.Unban, user.Token, new(Id: moderator.User.Id)));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Run(AccountOperation.Unban, moderator.Token, new(Id: user.User.Id)));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Run(AccountOperation.Ban, moderator.Token, new(Id: admin.User.Id, Reason: "abuse")));
            await Assert.ThrowsAsync<AccountException>(() => f.Run(AccountOperation.Ban, admin.Token, new(Id: Guid.NewGuid(), Reason: "abuse")));
            await Assert.ThrowsAsync<AccountException>(() => f.Run(AccountOperation.Ban, admin.Token, new(Id: user.User.Id)));
            await f.Run(AccountOperation.Ban, moderator.Token, new(Id: user.User.Id, Reason: "abuse"));
            Assert.Equal(moderator.User.Id, (await f.Read()).Users[0].Ban!.Issuer);
            await Assert.ThrowsAsync<AccountException>(() => f.Service.AuthenticateAsync(user.Token));
            await Assert.ThrowsAsync<AccountException>(() => f.Login());
            await f.Run(AccountOperation.Unban, admin.Token, new(Id: user.User.Id));
            user = await f.Login();
            await f.Run(AccountOperation.RequestReset, request: new("user@example.org"));
            var reset = f.Mail.Token;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Run(AccountOperation.Delete, user.Token, new(Password: Fixture.Password, Id: moderator.User.Id)));
            await Assert.ThrowsAsync<AccountException>(() => f.Run(AccountOperation.Delete, user.Token, new(Password: "wrong password")));
            await f.Run(AccountOperation.Delete, user.Token, new(Password: Fixture.Password, Id: user.User.Id));
            Assert.True((await f.Read()).Users.Single(item => item.Id == user.User.Id).Deleted);
            Assert.Empty((await f.Read()).Resets);
            await Assert.ThrowsAsync<AccountException>(() => f.Login());
            await Assert.ThrowsAsync<AccountException>(() => f.Service.AuthenticateAsync(user.Token));
            await Assert.ThrowsAsync<AccountException>(() => f.Run(AccountOperation.ResetPassword, request: new(Password: Fixture.Password, Token: reset)));
            await f.Run(AccountOperation.RequestReset, request: new("user@example.org"));
            await Assert.ThrowsAsync<AccountException>(() => f.Register());
            await Assert.ThrowsAsync<AccountException>(() => f.Run((AccountOperation)999, admin.Token));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => f.Service.SetRoleAsync(admin.User.Id, (AccountRole)999));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => f.Service.SetRoleAsync(Guid.NewGuid(), AccountRole.User));
        }
        finally { f.Close(); }
    }

    [Fact]
    public async Task CommandAndPasswordAlgorithmsRejectInvalidInputs()
    {
        var f = new Fixture();
        try
        {
            var command = new AccountCommand(f.Service, AccountOperation.Register, new("user@example.org", Fixture.Password));
            Assert.Throws<InvalidOperationException>(() => { _ = command.Result; });
            command.Execute();
            Assert.IsType<AccountLogin>(await command.Result);
            await Assert.ThrowsAsync<ArgumentNullException>(() => f.Service.ExecuteAsync(AccountOperation.Register, null!));
            var secrets = new AccountSecrets();
            var encoded = await secrets.HashPasswordAsync(Fixture.Password);
            Assert.True(await secrets.VerifyPasswordAsync(Fixture.Password, encoded));
            Assert.False(await secrets.VerifyPasswordAsync("wrong", encoded));
            Assert.False(await secrets.VerifyPasswordAsync(null!, encoded));
            Assert.False(await secrets.VerifyPasswordAsync(new string('x', 257), encoded));
            Assert.Throws<AccountException>(() => secrets.ValidatePassword(new string('x', 257)));
            foreach (var bad in new[] { "bad", "x$600000$a$b", "pbkdf2-sha256$1$a$b", "pbkdf2-sha256$600000$a$b", "pbkdf2-sha256$600000$" + new string('0', 32) + "$x" })
                await Assert.ThrowsAsync<InvalidDataException>(() => secrets.VerifyPasswordAsync("x", bad));
            await Assert.ThrowsAsync<AccountException>(() => f.Register(new string('x', 255) + "@mail.org"));
        }
        finally { f.Close(); }
    }

    public class Fixture
    {
        public const string Password = "correct test password";
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "SpaceBattle-auth-" + Guid.NewGuid());
        public AccountOptions Options { get; }
        public Clock Clock { get; } = new();
        public Mail Mail { get; } = new();
        public AccountService Service { get; }
        public Fixture()
        {
            Options = new AccountOptions { StoragePath = Path.Combine(Root, "accounts.json") };
            Service = Open();
        }
        public AccountService Open() => new(Options, Mail, Clock);
        public Task<object?> Run(AccountOperation operation, string token = "", AccountRequest? request = null) => Service.ExecuteAsync(operation, request ?? new(), token);
        public async Task<AccountLogin> Register(string email = "user@example.org") => Assert.IsType<AccountLogin>(await Run(AccountOperation.Register, request: new(email, Password)));
        public async Task<AccountLogin> Login(string email = "user@example.org", string password = Password) => Assert.IsType<AccountLogin>(await Run(AccountOperation.Login, request: new(email, password)));
        public async Task<AccountArchive> Read() => await new SnapshotStore(Options.StoragePath).ReadDocumentAsync<AccountArchive>(default) ?? new(1, [], [], [], []);
        public Task Write(AccountArchive archive) => new SnapshotStore(Options.StoragePath).WriteDocumentAsync(archive, default);
        public void Close() { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }

    public class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan amount) => _now += amount;
    }

    public class Mail : IAccountMail
    {
        public List<string> Links { get; } = new();
        public bool Fail { get; set; }
        public string Token => Links[^1].Split("#token=")[1];
        public Task SendResetAsync(string email, string link, CancellationToken token)
        {
            if (Fail) throw new IOException("Mail server unavailable");
            Links.Add(link);
            return Task.CompletedTask;
        }
    }
}
