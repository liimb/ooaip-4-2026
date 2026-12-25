using System.Security.Cryptography;

namespace SpaceBattle.Lib;

public record LobbySettings(string Name, int Fuel, int Rockets, int RocketSpeed, int Distance, int DurationTicks,
    int Meteors = 0, int Bonuses = 0, int MoveFuel = 1, int RotateFuel = 1, int ShotFuel = 2,
    int RocketLifetime = 100, int BonusFuel = 20)
{
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 48 || Name.Any(char.IsControl) ||
            Fuel < 1 || Rockets is < 0 or > 100 || RocketSpeed is < 1 or > 1000 ||
            Distance is < 2 or > 1000 || DurationTicks is < 1 or > 10000 ||
            Meteors is < 0 or > 20 || Bonuses is < 0 or > 20 ||
            MoveFuel is < 1 or > 1000 || RotateFuel is < 1 or > 1000 || ShotFuel is < 1 or > 1000 ||
            RocketLifetime is < 1 or > 10000 || BonusFuel is < 1 or > 1000)
            throw new ArgumentException("Проверьте название и параметры лобби.");
    }

    internal GameplayOptions Apply(GameplayOptions defaults) => new()
    {
        MaxFuel = defaults.MaxFuel,
        MaxObjects = defaults.MaxObjects,
        RefuelDistance = defaults.RefuelDistance,
        MoveFuel = MoveFuel,
        RotateFuel = RotateFuel,
        ShotFuel = ShotFuel,
        RocketSpeed = RocketSpeed,
        RocketLifetime = RocketLifetime,
        BonusFuel = BonusFuel
    };

    internal void AddObjects(List<ObjectState> objects)
    {
        for (var i = 0; i < Meteors + Bonuses; i++)
        {
            var column = i / 2 % 5;
            var x = Distance / 2 + (column - 2) * Math.Max(3, Distance / 6);
            var y = (i % 2 == 0 ? 1 : -1) * (4 + 4 * (i / 10));
            objects.Add(new(Guid.NewGuid(), i < Meteors ? "Meteor" : "Bonus", x, y, Fuel: 0, Rockets: 0));
        }
    }
}

public record Lobby(Guid Host, string Code, LobbySettings Settings, DateTimeOffset ExpiresAt);

public partial class Matchmaker
{
    private readonly Dictionary<Guid, Lobby> _lobbies = new();

    private bool Busy(Guid id) => _lobbies.ContainsKey(id) || _players.ContainsKey(id) || _searches.ContainsKey(id);

    private void CheckAvailable(Guid id)
    {
        ReleaseFinishedPlayers();
        if (id == Guid.Empty) throw new ArgumentException("Игрок не указан.");
        if (_stopped || !_options.DuelEnabled) throw new InvalidOperationException("Дуэли недоступны.");
        if (Busy(id)) throw new InvalidOperationException("Вы уже участвуете в лобби, поиске или матче.");
    }

    internal Lobby CreateLobby(Guid host, LobbySettings settings)
    {
        settings.Validate();
        var limits = _server.Options.Gameplay;
        if (settings.Fuel > limits.MaxFuel || settings.Meteors + settings.Bonuses + 2 > limits.MaxObjects)
            throw new ArgumentException("Превышено ограничение сервера по топливу или числу объектов.");
        lock (_gate)
        {
            CheckAvailable(host);
            if (_searches.Count + _lobbies.Count >= _options.QueueCapacity)
                throw new InvalidOperationException("Очередь заполнена.");
            string code;
            do { code = RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZ23456789", 8); }
            while (_lobbies.Values.Any(lobby => lobby.Code == code));
            var lobby = new Lobby(host, code, settings with { Name = settings.Name.Trim() }, _clock.GetUtcNow().AddMinutes(15));
            _lobbies.Add(host, lobby);
            return lobby;
        }
    }

    internal bool CloseLobby(Guid host, string code)
    {
        lock (_gate)
        {
            return _lobbies.TryGetValue(host, out var lobby) && lobby.Code == code && _lobbies.Remove(host);
        }
    }

    internal MatchFound JoinLobby(Guid guest, string code)
    {
        var normalized = code?.Trim().ToUpperInvariant();
        lock (_gate)
        {
            CheckAvailable(guest);
            var lobby = _lobbies.Values.SingleOrDefault(item => item.Code == normalized)
                ?? throw new KeyNotFoundException("Код неверный или лобби уже закрыто.");
            MatchPlayer Player(Guid id) => new(id, _server.Results.Rating(id, _server.Options.Results.InitialRating), Guid.NewGuid());
            var definition = new MatchDefinition(Guid.NewGuid(), MatchKind.Private, Player(lobby.Host), Player(guest))
            {
                Settings = lobby.Settings
            };
            var session = _server.CreateMatch(definition);
            _matches.Add(definition.Id, session);
            _players.Add(lobby.Host, session);
            _players.Add(guest, session);
            _lobbies.Remove(lobby.Host);
            return session.Notification;
        }
    }
}
