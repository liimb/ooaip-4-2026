using SpaceBattle.Lib;

namespace SpaceBattle.Tests;

public class WorldBoundaryTests
{
    private static ObjectState Body(string kind = "Ship", int x = 0) => new(Guid.NewGuid(), kind, x, 0);
    private static WorldSnapshot State(params ObjectState[] objects) => new(1, Guid.NewGuid(), 0, false, objects);
    private static GameWorld World(params ObjectState[] objects) => new(State(objects), new(), () => { });

    [Fact]
    public void InvalidObjectsAndDuplicateIdsAreRejected()
    {
        var ship = Body();
        foreach (var item in new ObjectState[] { null!, ship with { Id = Guid.Empty }, Body("Unknown"),
            ship with { Fuel = -1 }, ship with { Rockets = -1 }, ship with { Speed = -1 },
            ship with { Speed = 1001 }, ship with { Lifetime = 0 }, ship with { Rotation = -2 },
            ship with { Rotation = 2 }, ship with { Direction = -1 }, ship with { Direction = 8 } })
            Assert.Throws<ArgumentException>(() => GameWorld.Validate(State(item)));
        Assert.Throws<ArgumentException>(() => GameWorld.Validate(State(ship, ship)));
        var state = State(ship);
        var match = new MatchDefinition(state.GameId, MatchKind.Duel, new(Guid.NewGuid(), 1000, ship.Id), new(Guid.NewGuid(), 1000, Guid.NewGuid()));
        foreach (var item in new[] { ship, ship with { Kind = "Meteor" }, ship with { Owner = Guid.NewGuid() } })
            Assert.Throws<ArgumentException>(() => GameWorld.Validate(state with { Match = match, Objects = [item] }));
        GameWorld.ValidateOrder(new("Finish", PlayerId: match.Second.Id), match);
        Assert.Throws<ArgumentException>(() => GameWorld.ValidateOrder(new("Finish", PlayerId: match.Second.Id), null));
        Assert.Throws<ArgumentException>(() => GameWorld.ValidateOrder(null!, match));
    }

    [Theory]
    [InlineData("MoveFuel", 0)]
    [InlineData("RotateFuel", 0)]
    [InlineData("ShotFuel", 0)]
    [InlineData("MaxFuel", 0)]
    [InlineData("BonusFuel", 0)]
    [InlineData("RefuelDistance", 0)]
    [InlineData("RocketSpeed", 0)]
    [InlineData("RocketSpeed", 1001)]
    [InlineData("RocketLifetime", 0)]
    [InlineData("MaxObjects", 0)]
    [InlineData("MaxObjects", 1)]
    [InlineData("MaxFuel", 99)]
    public void ServerRejectsIncompatibleRules(string key, int value) =>
        Assert.ThrowsAny<ArgumentException>(() => ServerOptions.FromJson(
            System.Text.Json.JsonSerializer.Serialize(new { Gameplay = new Dictionary<string, int> { [key] = value } })));

    [Fact]
    public void InvalidSpawnsAndOrdersLeaveWorldUnchanged()
    {
        var ship = Body();
        var meteor = Body("Meteor");
        var world = World(ship, meteor);
        Assert.Throws<ArgumentException>(() => world.Command(new("Spawn")).Execute());
        Assert.Throws<ArgumentException>(() => world.Command(new("Spawn", Object: Body() with { Fuel = 1001 })).Execute());
        Assert.Throws<InvalidOperationException>(() => world.Command(new("Spawn", Object: ship)).Execute());
        Assert.Throws<InvalidOperationException>(() => world.Command(new("EngineOn", meteor.Id)).Execute());
        Assert.Equal(new[] { ship, meteor }.OrderBy(x => x.Id), world.Snapshot().Objects);
        world.Command(new("Finish")).Execute();
        Assert.Throws<InvalidOperationException>(() => world.Command(new("Tick")).Execute());
        var full = new GameWorld(State(ship), new() { MaxObjects = 1 }, () => { });
        Assert.Throws<InvalidOperationException>(() => full.Command(new("Spawn", Object: meteor)).Execute());
    }

    [Fact]
    public void FuelTransfersRequireValidSourceTargetDistanceAndCapacity()
    {
        var source = Body("Tanker");
        var ship = Body();
        var other = Body("Tanker");
        var meteor = Body("Meteor");
        var distant = Body("Ship", 6);
        var world = World(source, ship, other, meteor, distant);
        foreach (var order in new WorldOrder[] { new("TransferFuel", ship.Id, source.Id, 1),
            new("TransferFuel", source.Id, source.Id, 1), new("TransferFuel", source.Id, meteor.Id, 1),
            new("TransferFuel", source.Id, distant.Id, 1), new("TransferFuel", source.Id, ship.Id, 0),
            new("TransferFuel", source.Id, ship.Id, 901), new("TransferFuel", source.Id, ship.Id, 101) })
            Assert.Throws<InvalidOperationException>(() => world.Command(order).Execute());
        world.Command(new("TransferFuel", source.Id, other.Id, 10)).Execute();
        var fuel = world.Snapshot().Objects.ToDictionary(item => item.Id, item => item.Fuel);
        Assert.Equal(90, fuel[source.Id]);
        Assert.Equal(110, fuel[other.Id]);
    }

    [Fact]
    public void ShootingRejectsForeignMissingOrExhaustedShips()
    {
        var ship = Body();
        var world = World(ship);
        var shooter = (IShootable)world.MovingObject(ship.Id);
        void Reject(GameWorld target, IShootable actor) =>
            Assert.Throws<InvalidOperationException>(() => target.Shooting(actor).Execute());
        Reject(world, new Moq.Mock<IShootable>().Object);
        Reject(World(), shooter);
        Reject(World(ship), shooter);
        var empty = World(ship with { Rockets = 0 });
        Reject(empty, (IShootable)empty.MovingObject(ship.Id));
        var full = new GameWorld(State(ship), new() { MaxObjects = 1 }, () => { });
        Reject(full, (IShootable)full.MovingObject(ship.Id));
        world.Command(new("Finish")).Execute();
        Reject(world, shooter);
    }

    [Theory]
    [InlineData("Ship", true)]
    [InlineData("Ship", false)]
    [InlineData("Tanker", true)]
    [InlineData("Tanker", false)]
    [InlineData("Meteor", true)]
    [InlineData("Meteor", false)]
    public void BonusCollisionIsIndependentOfObjectOrder(string kind, bool bonusFirst)
    {
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() }.Order().ToArray();
        var bonus = Body("Bonus") with { Id = ids[bonusFirst ? 0 : 1] };
        var target = Body(kind) with { Id = ids[bonusFirst ? 1 : 0] };
        var world = World(bonus, target);
        world.Command(new("Tick")).Execute();
        var state = world.Snapshot();
        Assert.Equal(kind == "Meteor", state.Finished);
        Assert.Equal(kind == "Meteor" ? 2 : 1, state.Objects.Length);
        Assert.Equal(kind == "Meteor" ? 100 : 120, state.Objects.Single(o => o.Id == target.Id).Fuel);
    }

    [Fact]
    public void LastUnitOfFuelStopsCounterclockwiseRotationInLargeWorld()
    {
        var ship = Body() with { Fuel = 1 };
        var world = World([ship, .. Enumerable.Range(1, 256).Select(x => Body("Meteor", x * 10))]);
        world.Command(new("Counterclockwise", ship.Id)).Execute();
        Assert.Equal(-1, world.Snapshot().Objects.Single(o => o.Id == ship.Id).Rotation);
        world.Command(new("Tick")).Execute();
        var result = world.Snapshot().Objects.Single(o => o.Id == ship.Id);
        Assert.Equal(0, result.Fuel);
        Assert.Equal(0, result.Rotation);
        Assert.False(result.Engine);
    }
}
