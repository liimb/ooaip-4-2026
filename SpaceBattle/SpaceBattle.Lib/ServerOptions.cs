using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpaceBattle.Lib;

public class ServerOptions
{
    public WorkerOptions Workers { get; init; } = new();
    public GameOptions Games { get; init; } = new();
    public EndpointOptions Endpoint { get; init; } = new();
    public int MaxGames { get; init; } = 1024;
    public GameplayOptions Gameplay { get; init; } = new();
    public LifecycleOptions Lifecycle { get; init; } = new();
    public MatchmakingOptions Matchmaking { get; init; } = new();
    public MatchResultsOptions Results { get; init; } = new();
    public AccountOptions Accounts { get; init; } = new();

    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Workers);
        ArgumentNullException.ThrowIfNull(Games);
        ArgumentNullException.ThrowIfNull(Endpoint);
        Workers.Validate();
        Games.Validate();
        Endpoint.Validate();
        ArgumentNullException.ThrowIfNull(Gameplay);
        ArgumentNullException.ThrowIfNull(Lifecycle);
        Gameplay.Validate();
        Lifecycle.Validate();
        ArgumentNullException.ThrowIfNull(Matchmaking);
        Matchmaking.Validate();
        ArgumentNullException.ThrowIfNull(Results);
        Results.Validate();
        ArgumentNullException.ThrowIfNull(Accounts);
        Accounts.Validate();
        if (new[] { Results.StoragePath, Lifecycle.SnapshotPath }.Any(path =>
            string.Equals(Path.GetFullPath(path), Path.GetFullPath(Accounts.StoragePath), StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Accounts require a separate storage path.");
        if (Results.InitialRating < Matchmaking.MinRating || Results.InitialRating > Matchmaking.MaxRating)
            throw new ArgumentException("Initial rating must be within matchmaking limits.");
        if (string.Equals(Path.GetFullPath(Results.StoragePath), Path.GetFullPath(Lifecycle.SnapshotPath), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Match archive and server snapshots require different paths.");
        if (Matchmaking.InitialShipFuel > Gameplay.MaxFuel || Gameplay.MaxObjects < 2)
            throw new ArgumentException("Gameplay limits do not allow initializing a match.");
        if (MaxGames <= 0) throw new ArgumentOutOfRangeException(nameof(MaxGames));
    }

    public static ServerOptions FromJson(string json)
    {
        var options = JsonSerializer.Deserialize<ServerOptions>(json, new JsonSerializerOptions
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        }) ?? throw new ArgumentException("Server configuration must be an object.", nameof(json));
        options.Validate();
        return options;
    }
}

public class LifecycleOptions
{
    public int TimeoutMilliseconds { get; init; } = 10000;
    public string SnapshotPath { get; init; } = "snapshots/server.json";
    public bool SaveOnSoftStop { get; init; } = true;
    public bool RestoreOnStart { get; init; } = true;
    public void Validate()
    {
        if (TimeoutMilliseconds <= 0 || TimeoutMilliseconds > 300000) throw new ArgumentOutOfRangeException(nameof(TimeoutMilliseconds));
        ArgumentException.ThrowIfNullOrWhiteSpace(SnapshotPath);
    }
}

public class EndpointOptions
{
    public string Url { get; init; } = "http://127.0.0.1:5080";
    public int MaxRequestBytes { get; init; } = 16384;

    public void Validate()
    {
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri) || uri.Scheme != "http" ||
            uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0)
            throw new ArgumentException("Endpoint URL must be an absolute HTTP origin.", nameof(Url));
        if (MaxRequestBytes <= 0) throw new ArgumentOutOfRangeException(nameof(MaxRequestBytes));
    }
}
