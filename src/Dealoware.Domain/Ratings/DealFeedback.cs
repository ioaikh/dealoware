using Dealoware.Domain.Strategies;

namespace Dealoware.Domain.Ratings;

/// <summary>
/// T49 (E10.2, task document 2.2, 2.5): what one side of an agreed negotiation said of the deal:
/// whether it went through, and a thumb about the other party. Keyed by the negotiation and the
/// side, so each side gives it once; never changed and never removed (read and add only for the
/// API's login). No foreign key and no participant column, as <see cref="NegotiationSideGoal"/>:
/// the giver is the negotiation's party on that side. The other side never learns of it.
/// FieldClass: DealFeedback.
/// </summary>
public sealed class DealFeedback
{
    public const string TableName = "DealFeedbacks";

    /// <summary>The table's primary key, which refuses a side's second row.</summary>
    public const string KeyName = "PK_DealFeedbacks";

    /// <summary>The key's columns, as SQLite names them in a unique violation.</summary>
    public const string KeySqliteColumns = TableName + "." + nameof(NegotiationId) + ", " + TableName + "." + nameof(Side);

    /// <summary>Party A's side (the buyer, who started the negotiation).</summary>
    public const string SideA = NegotiationSideGoal.SideA;

    /// <summary>Party B's side (the seller, the listing's owner).</summary>
    public const string SideB = NegotiationSideGoal.SideB;

    public const int SideMax = NegotiationSideGoal.SideMax;

    public const string ThumbUp = "up";
    public const string ThumbDown = "down";

    public static readonly IReadOnlyList<string> Thumbs = [ThumbUp, ThumbDown];

    public const int ThumbMax = 8;

    /// <summary>The database's check of the side.</summary>
    public const string SideCheck = "CK_DealFeedbacks_Side";

    /// <summary>The check's text, valid on both databases.</summary>
    public const string SideCheckSql = "\"Side\" IN ('a', 'b')";

    /// <summary>The database's check of the thumb.</summary>
    public const string ThumbCheck = "CK_DealFeedbacks_Thumb";

    /// <summary>The check's text, valid on both databases (<see cref="Thumbs"/>).</summary>
    public const string ThumbCheckSql = "\"Thumb\" IN ('up', 'down')";

    public Guid NegotiationId { get; private set; }

    /// <summary><see cref="SideA"/> or <see cref="SideB"/>: the giver's own.</summary>
    public string Side { get; private set; } = string.Empty;

    /// <summary>Whether the deal went through.</summary>
    public bool WentThrough { get; private set; }

    /// <summary>One of <see cref="Thumbs"/>, about the other party.</summary>
    public string Thumb { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    private DealFeedback() { }

    public static bool IsThumb(string? thumb) => thumb is ThumbUp or ThumbDown;

    /// <summary>
    /// The side <paramref name="sub"/> has in the negotiation of these two parties, or null when it
    /// is neither of them (or none): then there is no row of its own to read or to write.
    /// </summary>
    public static string? SideOf(string? sub, string partyA, string partyB)
    {
        if (string.IsNullOrEmpty(sub))
            return null;
        if (string.Equals(sub, partyA, StringComparison.Ordinal))
            return SideA;
        return string.Equals(sub, partyB, StringComparison.Ordinal) ? SideB : null;
    }

    /// <summary>True when this row holds exactly these answers: the same feedback given again.</summary>
    public bool Is(bool wentThrough, string thumb)
        => WentThrough == wentThrough && string.Equals(Thumb, thumb, StringComparison.Ordinal);

    public static DealFeedback Create(Guid negotiationId, string side, bool wentThrough, string thumb, DateTimeOffset now)
    {
        if (side is not (SideA or SideB))
            throw new ArgumentException("A side is a or b.", nameof(side));
        if (!IsThumb(thumb))
            throw new ArgumentException("A thumb is up or down.", nameof(thumb));
        return new DealFeedback
        {
            NegotiationId = negotiationId,
            Side = side,
            WentThrough = wentThrough,
            Thumb = thumb,
            CreatedAt = now.ToUniversalTime()
        };
    }
}
