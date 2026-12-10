namespace SpaceBattle.Lib;

public record RatingStanding(Guid PlayerId, int InitialRating, int Rating, DateTimeOffset? UpdatedAt = null, int Position = 0);
public record RatingPage(RatingStanding[] Players, int Total, int Offset, int Limit);
