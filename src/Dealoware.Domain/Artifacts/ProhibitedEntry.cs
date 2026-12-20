namespace Dealoware.Domain.Artifacts;

/// <summary>T23 (A5, E1.6): one row of the prohibited list. Block refuses the write. Hold sets the listing to Held.</summary>
public sealed class ProhibitedEntry
{
    public const string TableName = "ProhibitedEntries";

    public Guid Id { get; private set; }

    public string Kind { get; private set; } = "term";

    public string Text { get; private set; } = string.Empty;

    public string Outcome { get; private set; } = "hold";

    public DateTimeOffset CreatedAt { get; private set; }

    private ProhibitedEntry() { }

    public static ProhibitedEntry Create(string kind, string text, string outcome, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            Text = text.Trim(),
            Outcome = outcome,
            CreatedAt = now.ToUniversalTime()
        };
}
