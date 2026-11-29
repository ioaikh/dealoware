namespace Dealoware.Domain.Artifacts;

/// <summary>
/// Where a listing is in its life (T10 spec §4.1, HLS E1.4). The first five
/// are kept in the Status column, with these values. Removed is never
/// stored: it is the soft-delete marker, <see cref="Artifact.DeletedAt"/>,
/// read as a status (<see cref="Artifact.Status"/>).
/// </summary>
public enum ListingStatus
{
    /// <summary>Every new listing, and a resumed one. The only status search shows.</summary>
    Active = 0,

    /// <summary>Paused by the owner: out of search, no new negotiation.</summary>
    Paused = 1,

    /// <summary>Held for the operator by the listing checks (T23).</summary>
    Held = 2,

    /// <summary>A single item with an accepted deal (T13).</summary>
    Reserved = 3,

    /// <summary>Done after the deal (T13).</summary>
    Completed = 4,

    /// <summary>Removed: <see cref="Artifact.DeletedAt"/> is set. Never written to the Status column.</summary>
    Removed = 5
}
