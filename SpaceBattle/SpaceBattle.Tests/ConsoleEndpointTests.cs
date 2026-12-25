using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SpaceBattle.Lib;
using SpaceBattle.Server;

namespace SpaceBattle.Tests;

public class ConsoleEndpointTests
{
    [Fact]
    public async Task DashboardProtectsWorldsAndReplaysRealCommandsAfterMigration()
    {
        var folder = Directory.CreateTempSubdirectory();
        var options = new ServerOptions
        {
            Accounts = new() { StoragePath = Path.Combine(folder.FullName, "accounts.json") },
            Results = new() { StoragePath = Path.Combine(folder.FullName, "results.json") },
            Endpoint = new() { Url = "http://127.0.0.1:0" },
            Lifecycle = new() { RestoreOnStart = false, SaveOnSoftStop = false },
            Matchmaking = new() { PollIntervalMilliseconds = 60000 }
        };
        var manager = new ServerManager(options);
        try
        {
            await manager.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(manager.Address!) };
            foreach (var path in new[] { "/", "/app.js", "/arena.js", "/style.css", "/orbit.svg" })
                Assert.NotEmpty(await client.GetStringAsync(path));
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/console/status")).StatusCode);
            var me = await AccountTestClient.AuthorizeAsync(client, options.Accounts, role: AccountRole.User);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/console/rules")).StatusCode);
            var config = await client.GetStringAsync("/console/gameplay");
            Assert.Contains("initialShipFuel", config);
            Assert.DoesNotContain("queueCapacity", config);
            Assert.DoesNotContain("StoragePath", config, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("smtp", config, StringComparison.OrdinalIgnoreCase);
            var server = manager.Server;
            var queue = server.Matchmaking;
            var ticket = queue.Join(me.User.Id, 1000, MatchKind.Duel);
            var status = await client.GetFromJsonAsync<JsonElement>("/console/status");
            var search = status.GetProperty("data").GetProperty("search");
            Assert.Equal(1, search.GetProperty("waiting").GetInt32());
            Assert.Equal(900, search.GetProperty("lower").GetInt32());
            queue.Join(Guid.NewGuid(), 1000, MatchKind.Duel);
            queue.Process();
            var found = await ticket.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            var id = found.Match.Id;
            var pathToGame = "/console/games/" + id;
            var move = pathToGame + "/worker/1";
            var state = await client.GetFromJsonAsync<WorldSnapshot>(pathToGame);
            Assert.NotNull(state);
            Assert.Null(state.Progress);
            Assert.Equal(id, state.GameId);
            var access = pathToGame + "/access/";
            Assert.True((await client.GetFromJsonAsync<JsonElement>(access + found.Match.First.ShipId)).GetProperty("allowed").GetBoolean());
            Assert.False((await client.GetFromJsonAsync<JsonElement>(access + found.Match.Second.ShipId)).GetProperty("allowed").GetBoolean());
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(access + Guid.NewGuid())).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(move, null)).StatusCode);
            var shot = new WorldOrder("Shoot", found.Match.First.ShipId);
            var response = await client.PostAsJsonAsync("/commands", new { gameId = id, command = "World", arguments = shot });
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var fired = await client.GetFromJsonAsync<WorldSnapshot>(pathToGame);
            Assert.Contains(fired!.Objects, item => item.Kind == "Rocket");
            var personal = await client.GetStringAsync("/console/status");
            Assert.Contains(id.ToString(), personal);
            foreach (var key in new[] { "worker", "uptime", "storage", "events", "games", "Shoot" })
                Assert.DoesNotContain(key, personal, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("workerId", await client.GetStringAsync($"/matchmaking/{me.User.Id}"));
            Assert.DoesNotContain("workerId", await client.GetStringAsync($"/matchmaking/{me.User.Id}/{ticket.Id}/wait"));
            await AccountTestClient.AuthorizeAsync(client, options.Accounts, role: AccountRole.User);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(pathToGame)).StatusCode);
            Assert.DoesNotContain(id.ToString(), await client.GetStringAsync("/console/status"));
            await AccountTestClient.AuthorizeAsync(client, options.Accounts, role: AccountRole.Moderator);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/console/rules")).StatusCode);
            Assert.DoesNotContain("workers", await client.GetStringAsync("/console/status"));
            await AccountTestClient.AuthorizeAsync(client, options.Accounts);
            var monitoring = await client.GetStringAsync("/console/status");
            Assert.Contains("Shoot", monitoring);
            Assert.Contains("workerId", monitoring);
            var fullConfig = await client.GetStringAsync("/console/rules");
            Assert.Contains("workers", fullConfig);
            Assert.DoesNotContain("StoragePath", fullConfig, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("smtp", fullConfig, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync(move, null)).StatusCode);
            Assert.Equal(1, queue.Status(me.User.Id).Match!.WorkerId);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(pathToGame + "/worker/99", null)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/console/games/{Guid.NewGuid()}/worker/0", null)).StatusCode);
            var result = await server.FinishMatchAsync(id);
            Assert.NotNull(result);
            var stored = (await client.GetFromJsonAsync<JsonElement>("/console/status")).GetProperty("data").GetProperty("storage");
            Assert.Equal(1, stored.GetProperty("savedCount").GetInt32());
            Assert.Equal(0, stored.GetProperty("pendingCount").GetInt32());
            Assert.False(stored.GetProperty("failed").GetBoolean());
            var frames = "/console/frames/" + id + "?offset=";
            var states = await client.GetFromJsonAsync<WorldSnapshot[]>(frames + 0);
            Assert.NotNull(states);
            Assert.Contains(states, frame => !frame.Finished && frame.Objects.Any(o => o.Kind == "Rocket"));
            Assert.True(ReplayVerifier.SameState(result.Final, states.Last()));
            Assert.Single((await client.GetFromJsonAsync<WorldSnapshot[]>(frames + (states.Length - 1)))!);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(frames + states.Length)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/console/frames/{Guid.NewGuid()}?offset=0")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/console/games/{Guid.NewGuid()}")).StatusCode);
            Assert.True((await client.GetFromJsonAsync<WorldSnapshot>(pathToGame))!.Finished);
        }
        finally
        {
            await manager.HardStopAsync();
            folder.Delete(true);
        }
    }
}
