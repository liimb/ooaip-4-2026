using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using SpaceBattle.Lib;
using SpaceBattle.Server;

namespace SpaceBattle.Tests;

public class AccountEndpointTests
{
    [Fact]
    public async Task AccountCannotBeDeletedWhileSearchingOrPlayingAndCanBeDeletedAfterMatch()
    {
        var f = new Host();
        try
        {
            await f.Start();
            var user = await f.Register(); f.Use(user);
            using var joined = await f.Client.PostAsJsonAsync("/matchmaking", new SearchRequest(user.User.Id));
            Assert.Equal(HttpStatusCode.Accepted, joined.StatusCode);
            await f.Expect("delete", new(Password: AccountTests.Fixture.Password), HttpStatusCode.Conflict);
            new JoinMatchmakingCommand(f.Server.Matchmaking, Guid.NewGuid()).Execute();
            f.Server.Matchmaking.Process();
            var match = f.Server.Matchmaking.Status(user.User.Id).Match!;
            await f.Expect("delete", new(Password: AccountTests.Fixture.Password), HttpStatusCode.Conflict);
            await f.Server.FinishMatchAsync(match.Match.Id);
            await f.Expect("delete", new(Password: AccountTests.Fixture.Password), HttpStatusCode.NoContent);
            Assert.NotNull(await f.Server.Results.GetAsync(match.Match.Id));
            Assert.NotNull(await f.Server.Results.GetRatingAsync(user.User.Id));
        }
        finally { await f.Close(); }
    }

    [Fact]
    public async Task HttpRegistrationSessionManagementResetAndDeletionWorkEndToEnd()
    {
        var f = new Host();
        try
        {
            await f.Start();
            var user = await f.Register();
            Assert.NotNull(user.Token);
            var second = await f.Post<AccountLogin>("login", new("user@example.org", AccountTests.Fixture.Password));
            Assert.Equal(user.User.Id, second.User.Id);
            f.Use(user);
            var sessions = await f.Post<SessionView[]>("sessions", new());
            Assert.Equal(2, sessions.Length);
            await f.Expect("sessions/revoke", new(Id: second.Session.Id), HttpStatusCode.NoContent);
            f.Use(second);
            await f.Expect("sessions", new(), HttpStatusCode.Unauthorized);
            f.Use(user);
            await f.Expect("logout", new(), HttpStatusCode.NoContent);
            await f.Expect("sessions", new(), HttpStatusCode.Unauthorized);
            await f.Expect("password/request", new("unknown@example.org"), HttpStatusCode.NoContent);
            await f.Expect("password/request", new("user@example.org"), HttpStatusCode.NoContent);
            await f.Expect("password/reset", new(Password: "a new long password", Token: f.Accounts.Mail.Token), HttpStatusCode.NoContent);
            user = await f.Post<AccountLogin>("login", new("user@example.org", "a new long password"));
            f.Use(user);
            await f.Expect("sessions/revoke-all", new(), HttpStatusCode.NoContent);
            await f.Expect("sessions", new(), HttpStatusCode.Unauthorized);
            user = await f.Post<AccountLogin>("login", new("user@example.org", "a new long password"));
            f.Use(user);
            await f.Server.Results.EnsureRatingAsync(user.User.Id);
            await f.Expect("delete", new(Password: "a new long password"), HttpStatusCode.NoContent);
            await f.Expect("login", new("user@example.org", "a new long password"), HttpStatusCode.Unauthorized);
            Assert.NotNull(await f.Server.Results.GetRatingAsync(user.User.Id));
            await f.Expect("register", new("user@example.org", AccountTests.Fixture.Password), HttpStatusCode.Conflict);
            await f.Expect("register", new("invalid", "short"), HttpStatusCode.BadRequest);
        }
        finally { await f.Close(); }
    }

    [Fact]
    public async Task AllExistingHttpRoutesRejectAnonymousRequestsAndUnmarkedRoutesFailClosed()
    {
        var f = new Host();
        f.App.MapGet("/unmarked", () => "unsafe");
        try
        {
            await f.Start();
            var id = Guid.NewGuid();
            foreach (var route in new[] { $"/players/{id}/rating", "/ratings", $"/matches/{id}", $"/players/{id}/matches", $"/matches/{id}/commands",
                "/replays", $"/replays/{id}", $"/replays/{id}/metadata", $"/matchmaking/{id}", $"/matchmaking/{id}/{id}/wait" })
            {
                using var response = await f.Client.GetAsync(route);
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            }
            foreach (var route in new[] { "/commands", "/matchmaking", $"/replays/{id}/verify", $"/replays/{id}/play" })
            {
                using var response = await f.Client.PostAsJsonAsync(route, new { });
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            }
            foreach (var route in new[] { $"/replays/{id}", $"/matchmaking/{id}/{id}" })
            {
                using var response = await f.Client.DeleteAsync(route);
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            }
            using var unknown = await f.Client.GetAsync("/unknown");
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
            using var unmarked = await f.Client.GetAsync("/unmarked");
            Assert.Equal(HttpStatusCode.Forbidden, unmarked.StatusCode);
            f.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", "untrusted");
            using var basic = await f.Client.GetAsync("/ratings");
            Assert.Equal(HttpStatusCode.Unauthorized, basic.StatusCode);
        }
        finally { await f.Close(); }
    }

    [Fact]
    public async Task HttpPermissionsAndOwnershipPreventForgedPlayersAndGameObjects()
    {
        var f = new Host();
        try
        {
            await f.Start();
            var user = await f.Register();
            var other = await f.Register("other@example.org");
            var game = Guid.NewGuid(); var own = Guid.NewGuid(); var enemy = Guid.NewGuid();
            f.Server.CreateWorld(new WorldSnapshot(1, game, 0, false,
                [new(own, "Ship", 0, 0, Owner: user.User.Id), new(enemy, "Ship", 20, 0, Owner: other.User.Id)]));
            f.Use(user);
            using var forged = await f.Client.PostAsJsonAsync("/matchmaking", new SearchRequest(other.User.Id));
            Assert.Equal(HttpStatusCode.Forbidden, forged.StatusCode);
            using var ownSearch = await f.Client.PostAsJsonAsync("/matchmaking", new SearchRequest(user.User.Id));
            Assert.Equal(HttpStatusCode.Accepted, ownSearch.StatusCode);
            using var otherSearch = await f.Client.GetAsync($"/matchmaking/{other.User.Id}");
            Assert.Equal(HttpStatusCode.Forbidden, otherSearch.StatusCode);
            using var validSearch = await f.Client.GetAsync($"/matchmaking/{user.User.Id}");
            Assert.Equal(HttpStatusCode.OK, validSearch.StatusCode);
            foreach (var order in new[] { new WorldOrder("Shoot", enemy), new WorldOrder("Refuel", own, Amount: 1), new WorldOrder("Tick"), new WorldOrder("Spawn", Object: new(Guid.NewGuid(), "Meteor", 0, 0)), new WorldOrder("Finish") })
                Assert.Equal(HttpStatusCode.Forbidden, await f.Send(game, order));
            Assert.Equal(HttpStatusCode.Accepted, await f.Send(game, new("EngineOn", own)));
            Assert.True((await f.Server.SnapshotAsync(game)).Objects.Single(item => item.Id == own).Engine);
            Assert.Equal(HttpStatusCode.NotFound, await f.Send(Guid.NewGuid(), new("Shoot", own)));
            using var alternative = await f.Client.PostAsJsonAsync("/commands", new GameMessage(game, "Other", JsonSerializer.SerializeToElement(new { })));
            Assert.Equal(HttpStatusCode.Forbidden, alternative.StatusCode);
            await f.Expect("ban", new(Id: other.User.Id, Reason: "reason"), HttpStatusCode.Forbidden);
            await f.Expect("unban", new(Id: other.User.Id), HttpStatusCode.Forbidden);
            await f.Accounts.Service.SetRoleAsync(user.User.Id, AccountRole.Moderator);
            await f.Expect("ban", new(Id: other.User.Id, Reason: "reason"), HttpStatusCode.NoContent);
            f.Use(other);
            using var banned = await f.Client.GetAsync("/ratings");
            Assert.Equal(HttpStatusCode.Unauthorized, banned.StatusCode);
            f.Use(user);
            await f.Expect("unban", new(Id: other.User.Id), HttpStatusCode.Forbidden);
            await f.Accounts.Service.SetRoleAsync(user.User.Id, AccountRole.Administrator);
            await f.Expect("unban", new(Id: other.User.Id), HttpStatusCode.NoContent);
            Assert.Equal(HttpStatusCode.Accepted, await f.Send(game, new("Refuel", own, Amount: 1)));
        }
        finally { await f.Close(); }
    }

    [Fact]
    public async Task ReplayDeletionRequiresParticipantOrAdministratorAndDoesNotDeleteResult()
    {
        var f = new Host();
        try
        {
            await f.Start();
            var user = await f.Register(); var other = await f.Register("other@example.org");
            var replay = PlayerRatingTests.Replay("first", user.User.Id, Guid.NewGuid());
            await new SnapshotStore(f.Options.Results.StoragePath).WriteDocumentAsync(new MatchArchive(1, [new(replay.Result, replay.Commands, replay)]), default);
            f.Use(other);
            using var forbidden = await f.Client.DeleteAsync($"/replays/{replay.Result.MatchId}");
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            f.Use(user);
            using var removed = await f.Client.DeleteAsync($"/replays/{replay.Result.MatchId}");
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
            Assert.NotNull(await f.Server.Results.GetAsync(replay.Result.MatchId));
            using var missing = await f.Client.DeleteAsync($"/replays/{Guid.NewGuid()}");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
        finally { await f.Close(); }
    }

    [Fact]
    public async Task InvalidBodiesAndInternalErrorsDoNotExposeDetailsAndAnonymousEndpointsAreRateLimited()
    {
        var f = new Host();
        f.App.MapGet("/fail", (Func<string>)(() => throw new IOException("secret data"))).WithMetadata(new HttpPermission("rating/read"));
        try
        {
            await f.Start();
            var user = await f.Register(); f.Use(user);
            foreach (var payload in new[] { "{broken", "null" })
            {
                using var body = new StringContent(payload, Encoding.UTF8, "application/json");
                using var response = await f.Client.PostAsync("/matchmaking", body);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }
            using var text = new StringContent("not json");
            using var unsupported = await f.Client.PostAsync("/commands", text);
            Assert.Equal(HttpStatusCode.Forbidden, unsupported.StatusCode);
            using var malformedOrder = await f.Client.PostAsJsonAsync("/commands", new { gameId = Guid.NewGuid(), command = "World", arguments = (object?)null });
            Assert.Equal(HttpStatusCode.BadRequest, malformedOrder.StatusCode);
            using var internalError = await f.Client.GetAsync("/fail");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, internalError.StatusCode);
            Assert.DoesNotContain("secret", await internalError.Content.ReadAsStringAsync());
            for (var i = 0; i < 29; i++) await f.Expect("password/request", new("absent@example.org"), HttpStatusCode.NoContent);
            await f.Expect("password/request", new("absent@example.org"), HttpStatusCode.TooManyRequests);
        }
        finally { await f.Close(); }
    }

    public class Host
    {
        public AccountTests.Fixture Accounts { get; } = new();
        public ServerOptions Options { get; }
        public GameServer Server { get; }
        public WebApplication App { get; }
        public HttpClient Client { get; } = new();
        public Host()
        {
            Options = new ServerOptions
            {
                Accounts = Accounts.Options,
                Endpoint = new() { Url = "http://127.0.0.1:0" },
                Results = new() { StoragePath = Path.Combine(Accounts.Root, "matches.json") },
                Lifecycle = new() { SnapshotPath = Path.Combine(Accounts.Root, "world.json"), RestoreOnStart = false, SaveOnSoftStop = false },
                Matchmaking = new() { PollIntervalMilliseconds = 60000 }
            };
            Server = new GameServer(Options);
            var accounts = new AccountService(Accounts.Options, Accounts.Mail, Accounts.Clock,
                canDelete: id => Server.Matchmaking.Status(id).State == SearchState.NotSearching);
            App = ServerApplication.Create(Options, Server.CreateGameplayEndpoint(), Server.Results, accounts, Server);
            WebRegistrator.Register(App, Server.Matchmaking);
        }
        public async Task Start() { Server.Start(); await App.StartAsync(); Client.BaseAddress = new Uri(App.Urls.Single()); }
        public void Use(AccountLogin login) => Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
        public Task<AccountLogin> Register(string email = "user@example.org") => Post<AccountLogin>("register", new(email, AccountTests.Fixture.Password));
        public async Task<T> Post<T>(string route, AccountRequest request)
        {
            using var response = await Client.PostAsJsonAsync("/account/" + route, request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<T>())!;
        }
        public async Task Expect(string route, AccountRequest request, HttpStatusCode status)
        {
            using var response = await Client.PostAsJsonAsync("/account/" + route, request);
            Assert.Equal(status, response.StatusCode);
        }
        public async Task<HttpStatusCode> Send(Guid game, WorldOrder order)
        {
            using var response = await Client.PostAsJsonAsync("/commands", new GameMessage(game, "World", JsonSerializer.SerializeToElement(order)));
            return response.StatusCode;
        }
        public async Task Close()
        {
            await App.StopAsync(); await App.DisposeAsync(); await Server.Matchmaking.StopAsync(); Server.Stop(); Client.Dispose(); Accounts.Close();
        }
    }
}
