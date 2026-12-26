namespace Dealoware.Domain.Artifacts;

/// <summary>
/// T61 (E1.6, task document 2.6, 3.1): why a listing waits for the operator. A listing has at most
/// one open hold (a filtered unique index); a new doubt changes the open one, and only the
/// operator's release or the listing's removal ends it. An open hold stands on a Held listing, or on
/// a Paused one, which becomes Held at its owner's resume (the release before T61, which knows no
/// holds, can leave one on a listing in another status); while it is open no offer on the listing
/// can be accepted. T23 adds its own sources on the same rows.
/// <para>
/// Every write that opens, changes or ends a hold holds the listing's row first and moves the
/// listing's version, so whoever read the listing at a version read its hold with it.
/// </para>
/// </summary>
public sealed class ListingHold
{
    public const string TableName = "ListingHolds";

    /// <summary>The unique index on the listing for open holds.</summary>
    public const string OpenIndexName = "IX_ListingHolds_Open";

    /// <summary>The source of a hold made by the field check; also the reason of its event.</summary>
    public const string SourceFieldCheck = "field-check";

    /// <summary>What the owner is told, whatever the stored code: the check was not sure.</summary>
    public const string OwnerReasonNotSure = "not-sure";

    public const string EndedByOperator = "operator";

    /// <summary>The listing was removed, by its owner or by the operator.</summary>
    public const string EndedByRemoval = "removal";

    public const int MaxSourceLength = 20;
    public const int MaxFieldLength = 20;
    public const int MaxReasonLength = 40;
    public const int MaxEndedByLength = 20;

    public Guid Id { get; private set; }

    public Guid ArtifactId { get; private set; }

    /// <summary>Which check was in doubt last.</summary>
    public string Source { get; private set; } = string.Empty;

    /// <summary>The kind of field in doubt.</summary>
    public string Field { get; private set; } = string.Empty;

    /// <summary>The check's reason code (<see cref="FieldChecks.FieldCheckReasons"/>), for the operator.</summary>
    public string Reason { get; private set; } = string.Empty;

    /// <summary>Since when the listing waits.</summary>
    public DateTimeOffset HeldAt { get; private set; }

    /// <summary>The newest doubt, or the end.</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? EndedAt { get; private set; }

    /// <summary><see cref="EndedByOperator"/> or <see cref="EndedByRemoval"/>; null while open.</summary>
    public string? EndedBy { get; private set; }

    private ListingHold() { }

    public static ListingHold Open(Guid artifactId, ListingDoubt doubt, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(doubt);
        var at = now.ToUniversalTime();
        return new ListingHold
        {
            Id = Guid.NewGuid(),
            ArtifactId = artifactId,
            Source = doubt.Source,
            Field = doubt.Field,
            Reason = doubt.Reason,
            HeldAt = at,
            UpdatedAt = at
        };
    }

    /// <summary>A new doubt on a listing already on hold: the hold names it, and keeps its start.</summary>
    public void Renew(ListingDoubt doubt, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(doubt);
        Source = doubt.Source;
        Field = doubt.Field;
        Reason = doubt.Reason;
        UpdatedAt = now.ToUniversalTime();
    }

    /// <summary>Ends the hold: true once, while it is open.</summary>
    public bool End(string endedBy, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endedBy);
        if (EndedAt is not null)
            return false;
        EndedAt = UpdatedAt = now.ToUniversalTime();
        EndedBy = endedBy;
        return true;
    }
}

/// <summary>T61 (task document 2.6): a check's doubt about a listing: which check, which kind of field, and its reason code.</summary>
public sealed record ListingDoubt(string Source, string Field, string Reason);
