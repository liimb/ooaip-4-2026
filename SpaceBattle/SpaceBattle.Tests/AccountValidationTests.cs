using System.Net.Mail;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using SpaceBattle.Lib;
using SpaceBattle.Server;

namespace SpaceBattle.Tests;

public class AccountValidationTests
{
    [Fact]
    public async Task DeletionAndMatchmakingAdmissionHaveAnAtomicOrdering()
    {
        var f = new AccountTests.Fixture();
        try
        {
            var user = await f.Register();
            var active = false;
            var service = new AccountService(f.Options, f.Mail, f.Clock, canDelete: _ => !active);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var join = service.AdmitAsync(user.Token, "matchmaking/self", async identity =>
            {
                Assert.Equal(user.User.Id, identity.UserId);
                entered.SetResult();
                await release.Task;
                active = true;
            });
            await entered.Task;
            var deletion = service.ExecuteAsync(AccountOperation.Delete, new(Password: AccountTests.Fixture.Password), user.Token);
            Assert.False(deletion.IsCompleted);
            release.SetResult();
            await join;
            Assert.Equal(409, (await Assert.ThrowsAsync<AccountException>(() => deletion)).Status);
            active = false;
            await service.ExecuteAsync(AccountOperation.Delete, new(Password: AccountTests.Fixture.Password), user.Token);
            await Assert.ThrowsAsync<AccountException>(() => service.AdmitAsync(user.Token, "matchmaking/self", _ => throw new Exception("must not execute")));
        }
        finally { f.Close(); }
    }

    [Theory]
    [InlineData("SessionMinutes", "0")]
    [InlineData("SessionMinutes", "43201")]
    [InlineData("ResetMinutes", "0")]
    [InlineData("ResetMinutes", "1441")]
    [InlineData("ResetCooldownSeconds", "0")]
    [InlineData("ResetCooldownSeconds", "3601")]
    [InlineData("SmtpPort", "0")]
    [InlineData("SmtpPort", "65536")]
    [InlineData("ResetUrl", "\"bad\"")]
    [InlineData("ResetUrl", "\"http://localhost/reset\"")]
    [InlineData("ResetUrl", "\"https://name@localhost/reset\"")]
    [InlineData("ResetUrl", "\"https://localhost/reset?x=1\"")]
    [InlineData("ResetUrl", "\"https://localhost/reset#x\"")]
    [InlineData("MailFrom", "\"invalid\"")]
    [InlineData("SmtpPasswordEnvironment", "\" \"")]
    [InlineData("StoragePath", "\" \"")]
    public void ConfigurationRejectsInvalidAccountSettings(string key, string json)
    {
        var options = JsonSerializer.Deserialize<AccountOptions>("{\"" + key + "\":" + json + "}")!;
        Assert.ThrowsAny<ArgumentException>(options.Validate);
    }

    [Fact]
    public void ConfigurationKeepsAccountStorageSeparateAndSupportsModeratorPermissions()
    {
        new AccountOptions().Validate();
        Assert.Throws<ArgumentNullException>(() => new ServerOptions { Accounts = null! }.Validate());
        Assert.Throws<ArgumentException>(() => new ServerOptions { Accounts = new() { StoragePath = "snapshots/matches.json" } }.Validate());
        Assert.Throws<ArgumentException>(() => new ServerOptions { Accounts = new() { StoragePath = "snapshots/server.json" } }.Validate());
        var service = new AccountService(new() { ModeratorCanBan = false, ModeratorCanUnban = true }, new AccountTests.Mail());
        var user = new AccountIdentity(Guid.NewGuid(), Guid.NewGuid(), AccountRole.Moderator);
        service.CheckPermission(user, "accounts/unban");
        Assert.Throws<UnauthorizedAccessException>(() => service.CheckPermission(user, "accounts/ban"));
        Assert.Throws<UnauthorizedAccessException>(() => service.CheckPermission(user, "accounts"));
    }

    [Fact]
    public async Task InvalidArchivesAreRejectedRatherThanCreatingAccountsOrGrantingRights()
    {
        var f = new AccountTests.Fixture();
        try
        {
            var user = await f.Register(); var original = await f.Read();
            foreach (var invalid in new[]
            {
                original with { Version = 2 }, original with { Users = null! }, original with { Sessions = null! },
                original with { Resets = null! }, original with { Failures = null! }, original with { Users = [null!] },
                original with { Users = [original.Users[0] with { Id = Guid.Empty }] },
                original with { Users = [original.Users[0] with { Role = (AccountRole)55 }] },
                original with { Users = [original.Users[0], original.Users[0]] },
                original with { Users = [original.Users[0], original.Users[0] with { Id = Guid.NewGuid() }] }
            })
            {
                await f.Write(invalid);
                await Assert.ThrowsAsync<InvalidDataException>(() => f.Service.AuthenticateAsync(user.Token));
            }
            await f.Write(original with { Users = [original.Users[0] with { Deleted = true }] });
            await Assert.ThrowsAsync<AccountException>(() => f.Service.AuthenticateAsync(user.Token));
            await f.Write(original with { Users = [original.Users[0] with { Ban = new("reason", f.Clock.GetUtcNow(), Guid.NewGuid()) }] });
            await Assert.ThrowsAsync<AccountException>(() => f.Service.AuthenticateAsync(user.Token));
            await f.Write(original);
            await f.Run(AccountOperation.RequestReset, request: new("user@example.org"));
            var reset = f.Mail.Token;
            var archive = await f.Read();
            await f.Write(archive with { Users = [archive.Users[0] with { Deleted = true }] });
            await Assert.ThrowsAsync<AccountException>(() => f.Run(AccountOperation.ResetPassword, request: new(Password: AccountTests.Fixture.Password, Token: reset)));
            await Assert.ThrowsAsync<AccountException>(() => f.Run(AccountOperation.ResetPassword, request: new(Token: null!)));
        }
        finally { f.Close(); }
    }

    [Fact]
    public async Task FailedWritesCanBeRetriedWithoutPublishingSessionsOrConsumingResetTokens()
    {
        var f = new AccountTests.Fixture();
        try
        {
            var store = new FailingStore(f.Options.StoragePath);
            var service = new AccountService(f.Options, f.Mail, f.Clock, store);
            store.Fail = true;
            await Assert.ThrowsAsync<IOException>(() => service.ExecuteAsync(AccountOperation.Register, new("user@example.org", AccountTests.Fixture.Password)));
            Assert.Empty((await f.Read()).Users);
            var user = await f.Register();
            await f.Run(AccountOperation.RequestReset, request: new("user@example.org"));
            var reset = f.Mail.Token;
            store.Fail = true;
            await Assert.ThrowsAsync<IOException>(() => service.ExecuteAsync(AccountOperation.ResetPassword, new(Password: "a changed password", Token: reset)));
            Assert.NotNull(await f.Service.AuthenticateAsync(user.Token));
            var attempts = Enumerable.Range(0, 3).Select(async _ =>
            {
                try { await service.ExecuteAsync(AccountOperation.ResetPassword, new(Password: "a changed password", Token: reset)); return true; }
                catch (AccountException) { return false; }
            });
            Assert.Equal(1, (await Task.WhenAll(attempts)).Count(success => success));
            Assert.Empty((await f.Read()).Resets);
            await Assert.ThrowsAsync<AccountException>(() => f.Service.AuthenticateAsync(user.Token));
            await f.Login(password: "a changed password");
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExecuteAsync(AccountOperation.Login, new("user@example.org", "a changed password"), token: cancel.Token));
        }
        finally { f.Close(); }
    }

    [Fact]
    public async Task ResetDeliveryCancellationDoesNotExposeSecretAndRespectsCancellation()
    {
        var f = new AccountTests.Fixture();
        try
        {
            await f.Register();
            var mail = new Moq.Mock<IAccountMail>();
            mail.Setup(item => item.SendResetAsync(Moq.It.IsAny<string>(), Moq.It.IsAny<string>(), Moq.It.IsAny<CancellationToken>()))
                .Returns(Task.FromException(new OperationCanceledException()));
            var service = new AccountService(f.Options, mail.Object, f.Clock);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExecuteAsync(AccountOperation.RequestReset, new("user@example.org")));
            Assert.False(service.MailDeliveryFailed);
        }
        finally { f.Close(); }
    }

    [Fact]
    public async Task SmtpAdapterBuildsTlsMessageAndSurfacesMissingConfigurationAndTransportFailures()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SmtpAccountMail(new()).SendResetAsync("user@example.org", "https://example.org/#token=secret", default));
        foreach (var user in new[] { "", "smtp-user" })
        {
            var options = new AccountOptions { SmtpHost = "mail.example.org", SmtpUser = user };
            var called = false;
            var sender = new SmtpAccountMail(options, (client, message, token) =>
            {
                Assert.True(client.EnableSsl);
                Assert.Equal(587, client.Port);
                Assert.Equal(options.SmtpHost, client.Host);
                Assert.Equal("user@example.org", message.To[0].Address);
                Assert.Contains("#token=secret", message.Body);
                Assert.Equal(user.Length != 0, client.Credentials != null);
                called = true;
                return Task.CompletedTask;
            });
            await sender.SendResetAsync("user@example.org", "https://example.org/#token=secret", default);
            Assert.True(called);
        }
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new SmtpAccountMail(new() { SmtpHost = "127.0.0.1", SmtpPort = 1 })
            .SendResetAsync("user@example.org", "https://example.org/#token=secret", cancelled.Token));
    }

    [Fact]
    public async Task MiddlewareReturnsSafeStatusForRequestFailuresAndCancellation()
    {
        var f = new AccountTests.Fixture();
        try
        {
            var service = new HttpAuthorization(f.Service, null, null);
            foreach (var (error, cancelled, status) in new (Exception, bool, int)[]
            {
                (new BadHttpRequestException("secret", 413), false, 413),
                (new OperationCanceledException(), true, 499),
                (new OperationCanceledException(), false, 503)
            })
            {
                var context = new DefaultHttpContext();
                context.Response.Body = new MemoryStream();
                using var stop = new CancellationTokenSource();
                if (cancelled) stop.Cancel();
                context.RequestAborted = stop.Token;
                await service.InvokeAsync(context, _ => throw error);
                Assert.Equal(status, context.Response.StatusCode);
            }
            var user = await f.Register();
            var body = new DefaultHttpContext();
            body.Response.Body = new MemoryStream();
            body.Request.Headers.Authorization = "Bearer " + user.Token;
            body.SetEndpoint(new Microsoft.AspNetCore.Http.Endpoint(_ => Task.CompletedTask,
                new EndpointMetadataCollection(new HttpPermission("matchmaking/self", "join")), "test"));
            await service.InvokeAsync(body, _ => throw new Exception("must not execute"));
            Assert.Equal(415, body.Response.StatusCode);
        }
        finally { f.Close(); }
    }

    private class FailingStore(string path) : SnapshotStore(path)
    {
        public bool Fail { get; set; }
        internal override Task WriteDocumentAsync<T>(T document, CancellationToken token)
        {
            if (Fail) { Fail = false; throw new IOException("Simulated write failure"); }
            return base.WriteDocumentAsync(document, token);
        }
    }
}
