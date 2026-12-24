using System.Net;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using SpaceBattle.Lib;
using SpaceBattle.Server;

namespace SpaceBattle.Tests;

public class ServerBoundaryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DefaultAccountServiceChecksMembershipBeforeDeleting(bool attachServer)
    {
        var root = Directory.CreateTempSubdirectory("battle-delete-");
        var options = new ServerOptions
        {
            Accounts = new() { StoragePath = Path.Combine(root.FullName, "accounts.json") },
            Results = new() { StoragePath = Path.Combine(root.FullName, "results.json") },
            Endpoint = new() { Url = "http://127.0.0.1:0" }
        };
        var server = new GameServer(options);
        var app = ServerApplication.Create(options, server.CreateGameplayEndpoint(), server.Results, server: attachServer ? server : null);
        try
        {
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            var login = await AccountTestClient.AuthorizeAsync(client, options.Accounts, role: AccountRole.User);
            var request = new AccountRequest(Password: AccountTests.Fixture.Password);
            if (attachServer)
            {
                var join = new JoinMatchmakingCommand(server.Matchmaking, login.User.Id);
                join.Execute();
                using var blocked = await client.PostAsJsonAsync("/account/delete", request);
                Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
                new CancelMatchmakingCommand(server.Matchmaking, login.User.Id, join.Result.Id).Execute();
            }
            using var deleted = await client.PostAsJsonAsync("/account/delete", request);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            using var expired = await client.GetAsync("/ratings");
            Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
            server.Stop();
            root.Delete(true);
        }
    }

    [Fact]
    public async Task StoreRejectsNullDuplicateAndFailedWritesWithoutLosingLastSnapshot()
    {
        var root = Directory.CreateTempSubdirectory("battle-store-");
        try
        {
            var path = Path.Combine(root.FullName, "state.json");
            var store = new SnapshotStore(path);
            Assert.Empty(await store.LoadAsync());
            await File.WriteAllTextAsync(path, "null");
            await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadDocumentAsync<ServerSnapshot>(default));
            var state = PlayerRatingTests.Replay("first").Result.Initial;
            await store.SaveAsync([state, state]);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync());
            await store.SaveAsync([state]);
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync([], cancel.Token));
            Assert.Empty(root.GetFiles("*.tmp"));
            Assert.Equal(state.GameId, Assert.Single(await store.LoadAsync()).GameId);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void BadConfigurationAndMissingEndpointDependenciesFailEarly()
    {
        Assert.Throws<ArgumentException>(() => ServerOptions.FromJson("null"));
        foreach (var time in new[] { 0, 300001 })
            Assert.Throws<ArgumentOutOfRangeException>(() => new LifecycleOptions { TimeoutMilliseconds = time }.Validate());
        Assert.Throws<ArgumentNullException>(() => new CancelMatchmakingEndpoint(null!));
        Assert.Throws<ArgumentNullException>(() => new JoinMatchmakingEndpoint(null!));
        Assert.Throws<ArgumentNullException>(() => new GetMatchmakingStatusEndpoint(null!));
        Assert.Throws<ArgumentNullException>(() => new WaitForMatchEndpoint(null!));
        Assert.Throws<ArgumentException>(() => new SpaceBattle.Lib.Endpoint(new(), new Dictionary<string, Func<JsonElement, App.ICommand>> { ["bad"] = null! }));
    }

    [Fact]
    public async Task FailedStartupReleasesResourcesBeforeAndAfterHostCreation()
    {
        var f = new PlayerRatingTests.Fixture();
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var options = new ServerOptions
            {
                Results = f.Options,
                Lifecycle = new() { RestoreOnStart = false, SaveOnSoftStop = false },
                Endpoint = new() { Url = "http://" + listener.LocalEndpoint }
            };
            var manager = new ServerManager(options);
            Assert.Null(manager.Address);
            Assert.Throws<InvalidOperationException>(() => manager.Server);
            await Assert.ThrowsAnyAsync<IOException>(() => manager.StartAsync());
            Assert.Equal(ServerState.Faulted, manager.State);
            listener.Stop();
            try { await manager.StartAsync(); Assert.Equal(ServerState.Running, manager.State); }
            finally { await manager.HardStopAsync(); }
            var invalid = new ServerManager(options, [new(1, Guid.Empty, 0, false, [])]);
            await Assert.ThrowsAsync<ArgumentException>(() => invalid.StartAsync());
            Assert.Equal(ServerState.Faulted, invalid.State);
        }
        finally { f.Close(); }
    }

    [Fact]
    public async Task InvalidWorldLimitsServiceErrorsAndCancelledWaitAreReported()
    {
        var errors = new List<GameDiagnostic>();
        var server = new GameServer(new()
        {
            Workers = new() { WorkerCount = 1 },
            Gameplay = new() { MaxObjects = 2 },
            Matchmaking = new() { PollIntervalMilliseconds = 60000 }
        }, errors.Add);
        try
        {
            var ship = new ObjectState(Guid.NewGuid(), "Ship", 0, 0);
            var state = new WorldSnapshot(1, Guid.NewGuid(), 0, false, [ship]);
            Assert.Throws<ArgumentException>(() => server.CreateWorld(state with { Objects = [ship with { Fuel = 1001 }] }));
            Assert.Throws<ArgumentException>(() => server.CreateWorld(state with { Objects = [ship, ship with { Id = Guid.NewGuid() }, ship with { Id = Guid.NewGuid() }] }));
            server.CreateWorld(state);
            foreach (var id in new[] { -1, 1 })
                Assert.Throws<ArgumentOutOfRangeException>(() => { _ = server.MigrateAsync(state.GameId, id); });
            var join = new JoinMatchmakingCommand(server.Matchmaking, Guid.NewGuid());
            join.Execute();
            var ticket = join.Result;
            var response = await new WaitForMatchEndpoint(server.Matchmaking).HandleAsync(ticket.PlayerId, ticket.Id, new CancellationToken(true));
            Assert.Equal(204, ((IStatusCodeHttpResult)response).StatusCode);
            server.Start();
            await Assert.ThrowsAsync<ArgumentException>(() => server.FinishMatchAsync(state.GameId));
            using var json = JsonDocument.Parse("{}");
            var endpoint = server.CreateGameplayEndpoint();
            Assert.Equal(DispatchResult.Accepted, endpoint.Accept(new(state.GameId, "World", json.RootElement)));
            await server.SnapshotAsync(state.GameId);
        }
        finally { await server.Matchmaking.StopAsync(); server.Stop(); }
        Assert.Contains(errors, error => error.Error is ArgumentException);
    }

    [Fact]
    public async Task RoleAssignmentThroughServerEntryPointPersistsAfterRestart()
    {
        var f = new AccountTests.Fixture();
        try
        {
            var user = await f.Register();
            var path = Path.Combine(f.Root, "options.json");
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { Accounts = f.Options }));
            var main = typeof(ServerManager).Assembly.EntryPoint!;
            main.Invoke(null, [new[] { path, "--set-role", user.User.Id.ToString(), "Moderator" }]);
            Assert.Equal(AccountRole.Moderator, (await f.Open().AuthenticateAsync(user.Token)).Role);
        }
        finally { f.Close(); }
    }
}
