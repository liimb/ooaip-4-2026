namespace SpaceBattle.Lib;

public class GameCommandAccess(WorldSnapshot state, AccountIdentity user, WorldOrder order)
{
    public void Execute()
    {
        var tree = new PrefixTree<string, bool>();
        var own = state.Objects.SingleOrDefault(item => item.Id == order.ObjectId);
        var allowed = own != null && own.Owner == user.UserId && own.Kind is "Ship" or "Tanker" &&
            new[] { "EngineOn", "EngineOff", "Clockwise", "Counterclockwise", "StopRotation", "Shoot", "TransferFuel" }.Contains(order.Operation, StringComparer.Ordinal);
        if (order.Operation == "TransferFuel")
            allowed = allowed && state.Objects.Any(item => item.Id == order.TargetId && item.Owner == user.UserId);
        if (order.Operation == "Finish")
            allowed = order.Reason == MatchEndReason.PlayerLeft && order.PlayerId == user.UserId &&
                state.Match != null && (state.Match.First.Id == user.UserId || state.Match.Second.Id == user.UserId);
        tree.Add(new[] { user.UserId.ToString(), state.GameId.ToString(), order.ObjectId.ToString(), order.Operation }, allowed);
        new CheckAuthorizationCommand(tree, user.UserId.ToString(), state.GameId.ToString(), order.ObjectId.ToString(), order.Operation).Execute();
    }
}
