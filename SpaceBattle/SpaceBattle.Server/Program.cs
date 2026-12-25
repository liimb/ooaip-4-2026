using SpaceBattle.Lib;
using SpaceBattle.Server;

var config = File.ReadAllText(args.Length == 0 ? Path.Combine(AppContext.BaseDirectory, "server.json") : args[0]);
if (args.Length >= 2 && args[1] == "--lan")
{
    if (args.Length != 3 || !System.Net.IPAddress.TryParse(args[2], out var address) ||
        address.GetAddressBytes() is not ([10, _, _, _] or [192, 168, _, _] or [172, >= 16 and <= 31, _, _]))
        throw new ArgumentException("Укажите IPv4 локальной сети после --lan, например --lan 192.168.1.15");
    var json = System.Text.Json.Nodes.JsonNode.Parse(config)!;
    var uri = new UriBuilder(ServerOptions.FromJson(config).Endpoint.Url) { Host = address.ToString() };
    json["Endpoint"] ??= new System.Text.Json.Nodes.JsonObject();
    json["Endpoint"]!["Url"] = uri.Uri.GetLeftPart(UriPartial.Authority);
    config = json.ToJsonString();
}
var options = ServerOptions.FromJson(config);
if (args.Length == 4 && args[1] == "--set-role")
{
    var accounts = new AccountService(options.Accounts, new SmtpAccountMail(options.Accounts));
    await accounts.SetRoleAsync(Guid.Parse(args[2]), Enum.Parse<AccountRole>(args[3]));
    return;
}
var gameId = Guid.Parse("11111111-1111-1111-1111-111111111111");
var shipId = Guid.Parse("22222222-2222-2222-2222-222222222222");
var initial = new WorldSnapshot(1, gameId, 0, false, new[] { new ObjectState(shipId, "Ship", 0, 0) });
var manager = new ServerManager(options, new[] { initial });
var shutdown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
Console.CancelKeyPress += (_, e) => { e.Cancel = true; shutdown.TrySetResult(); };
try
{
    await manager.StartAsync();
    Console.WriteLine($"SpaceBattle UI: {manager.Address}");
    Console.WriteLine($"Game: {gameId}; ship: {shipId}");
    await shutdown.Task;
}
finally
{
    await manager.SoftStopAsync();
}
