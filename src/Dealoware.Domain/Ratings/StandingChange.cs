namespace Dealoware.Domain.Ratings;

/// <summary>T49 (RAT-10): one recorded change of a standing. Rows are only added.</summary>
public sealed class StandingChange
{
    public const string TableName = "StandingChanges";

    public Guid Id { get; private set; }

    public Guid StandingId { get; private set; }

    public decimal? Score { get; private set; }

    public string Level { get; private set; } = Standing.New;

    public string? Reasons { get; private set; }

    public DateTimeOffset At { get; private set; }

    private StandingChange() { }

    public static StandingChange Of(Standing standing, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            StandingId = standing.Id,
            Score = standing.Score,
            Level = standing.Level,
            Reasons = standing.Reasons,
            At = now.ToUniversalTime()
        };
}
