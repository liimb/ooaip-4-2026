using SpaceBattle.Lib;

namespace SpaceBattle.Tests;

public class AccountGameAccessTests
{
    [Fact]
    public void OnlyOwnedObjectsAndExplicitPlayerOperationsAreAuthorized()
    {
        var user = new AccountIdentity(Guid.NewGuid(), Guid.NewGuid(), AccountRole.User);
        var ship = new ObjectState(Guid.NewGuid(), "Ship", 0, 0, Owner: user.UserId);
        var tanker = new ObjectState(Guid.NewGuid(), "Tanker", 0, 0, Owner: user.UserId);
        var enemy = new ObjectState(Guid.NewGuid(), "Ship", 0, 0, Owner: Guid.NewGuid());
        var meteor = new ObjectState(Guid.NewGuid(), "Meteor", 0, 0, Owner: user.UserId);
        var unowned = new ObjectState(Guid.NewGuid(), "Ship", 0, 0);
        var state = new WorldSnapshot(1, Guid.NewGuid(), 0, false, [ship, tanker, enemy, meteor, unowned]);
        foreach (var op in new[] { "EngineOn", "EngineOff", "Clockwise", "Counterclockwise", "StopRotation", "Shoot" })
            new GameCommandAccess(state, user, new(op, ship.Id)).Execute();
        new GameCommandAccess(state, user, new("TransferFuel", tanker.Id, ship.Id, 1)).Execute();
        foreach (var order in new[] { new WorldOrder("Shoot", enemy.Id), new WorldOrder("Shoot", Guid.NewGuid()),
            new WorldOrder("Shoot", meteor.Id), new WorldOrder("Refuel", ship.Id), new WorldOrder("TransferFuel", tanker.Id, enemy.Id),
            new WorldOrder("TransferFuel", enemy.Id, ship.Id), new WorldOrder("TransferFuel", tanker.Id, Guid.NewGuid()),
            new WorldOrder("Shoot", unowned.Id), new WorldOrder("TransferFuel", tanker.Id, unowned.Id) })
            Assert.Throws<UnauthorizedAccessException>(() => new GameCommandAccess(state, user, order).Execute());
    }

    [Fact]
    public void LeavingOnlyAuthorizesTheAuthenticatedParticipantAndCannotChooseAnOutcome()
    {
        var user = new AccountIdentity(Guid.NewGuid(), Guid.NewGuid(), AccountRole.User);
        var second = new AccountIdentity(Guid.NewGuid(), Guid.NewGuid(), AccountRole.User);
        var match = new MatchDefinition(Guid.NewGuid(), MatchKind.Duel, new(user.UserId, 1000, Guid.NewGuid()), new(second.UserId, 1000, Guid.NewGuid()));
        var state = new WorldSnapshot(1, match.Id, 0, false, [], match);
        var order = new WorldOrder("Finish", Reason: MatchEndReason.PlayerLeft, PlayerId: user.UserId);
        new GameCommandAccess(state, user, order).Execute();
        new GameCommandAccess(state, second, order with { PlayerId = second.UserId }).Execute();
        Assert.Throws<UnauthorizedAccessException>(() => new GameCommandAccess(state, second, order).Execute());
        Assert.Throws<UnauthorizedAccessException>(() => new GameCommandAccess(state, user, order with { PlayerId = null }).Execute());
        Assert.Throws<UnauthorizedAccessException>(() => new GameCommandAccess(state, user, order with { Reason = MatchEndReason.TimeLimit }).Execute());
        Assert.Throws<UnauthorizedAccessException>(() => new GameCommandAccess(state with { Match = null }, user, order).Execute());
        var outsider = user with { UserId = Guid.NewGuid() };
        Assert.Throws<UnauthorizedAccessException>(() => new GameCommandAccess(state, outsider, order with { PlayerId = outsider.UserId }).Execute());
    }
}
