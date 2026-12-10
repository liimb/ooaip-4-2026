using SpaceBattle.Lib;

namespace SpaceBattle.Server;

public record SearchRequest(Guid PlayerId, int Rating = 1000, MatchKind Kind = MatchKind.Duel);
