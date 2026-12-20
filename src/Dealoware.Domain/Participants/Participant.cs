using Dealoware.Domain.Settings;

namespace Dealoware.Domain.Participants;

/// <summary>
/// Participant principal with OIDC-shaped claims.
/// Maps to Artifact.OwnerParticipantId via the Sub (subject) claim.
/// 
/// OIDC Claim Mapping:
/// - Sub: Stable subject identifier (unique, immutable) - maps to Artifact.OwnerParticipantId
/// - Iss: Issuer identifier (always "dealoware" for self-issued)
/// - Aud: Audience (always "dealoware-api" for this platform)
/// - Iat: Issued at timestamp
/// - Exp: Expiration timestamp
/// </summary>
public sealed class Participant
{
    /// <summary>
    /// Internal database identifier.
    /// </summary>
    public Guid Id { get; private set; }

    /// <summary>
    /// OIDC 'sub' claim - stable subject identifier.
    /// This is the principal identifier used across the platform.
    /// Maps directly to Artifact.OwnerParticipantId.
    /// Format: "participant:{guid}" for self-registered participants.
    /// </summary>
    public string Sub { get; private set; } = string.Empty;

    /// <summary>
    /// Display name for the participant (minimal bootstrap metadata).
    /// FieldClass: DisplayName - soft/illustrative.
    /// </summary>
    public string? DisplayName { get; private set; }

    /// <summary>
    /// Login credential email (highly sensitive).
    /// FieldClass: LoginEmail - User R/W; OwnAgent Deny all; counterparty/stranger Deny.
    /// </summary>
    public string? LoginEmail { get; private set; }

    /// <summary>
    /// Contact email for business communication.
    /// FieldClass: ContactEmail - User R/W; OwnAgent Read; counterparty Deny; ShareOutbound Deny.
    /// </summary>
    public string? ContactEmail { get; private set; }

    /// <summary>
    /// T20 (E4.1): set only by the Platform. Null or false is not verified.
    /// A change of the contact email clears it.
    /// </summary>
    public bool? ContactEmailVerified { get; private set; }

    /// <summary>
    /// When this participant was registered.
    /// </summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Last mutation time (UTC). Null until a later write sets it.
    /// Sort by updated falls back to CreatedAt when this is null.
    /// </summary>
    public DateTimeOffset? UpdatedAt { get; private set; }

    /// <summary>
    /// Whether this participant is active (can authenticate).
    /// </summary>
    public bool IsActive { get; private set; } = true;

    /// <summary>T24 (E6.7, ADM-2): why the account is suspended. Shown to that participant. Cleared on reinstate.</summary>
    public string? SuspensionReason { get; private set; }

    /// <summary>
    /// Soft-delete marker. When non-null, indicates the entity is soft-deleted.
    /// </summary>
    public DateTimeOffset? DeletedAt { get; private set; }

    /// <summary>
    /// Concurrency token for optimistic concurrency control.
    /// </summary>
    public uint Version { get; private set; }

    /// <summary>
    /// T10 (spec §7.2, §8.4): the most listings this participant may hold,
    /// set by the operator, from 1 to 10,000. Null: the engine setting applies.
    /// FieldClass: ParticipantListingLimit - CoreOwner R/W; every other caller Deny.
    /// </summary>
    public int? ListingLimitOverride { get; private set; }

    private Participant() { }

    /// <summary>
    /// Creates a new Participant with a unique OIDC-shaped sub claim.
    /// </summary>
    public static Participant Create(string? displayName = null)
    {
        var id = Guid.NewGuid();
        return new Participant
        {
            Id = id,
            Sub = $"participant:{id}",
            DisplayName = displayName,
            CreatedAt = DateTimeOffset.UtcNow,
            IsActive = true
        };
    }

    /// <summary>
    /// Deactivates this participant, preventing authentication.
    /// </summary>
    public void Deactivate()
    {
        IsActive = false;
    }

    /// <summary>T24: suspend with the reason the participant is shown.</summary>
    public void Suspend(string reason, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        IsActive = false;
        SuspensionReason = reason.Trim();
        MarkEdited(now);
    }

    /// <summary>
    /// Reactivates a suspended participant (admin edit path E1). Active stays Active.
    /// </summary>
    public void Activate()
    {
        IsActive = true;
        SuspensionReason = null;
    }

    /// <summary>T24: reinstate and clear the reason.</summary>
    public void Reinstate(DateTimeOffset now)
    {
        Activate();
        MarkEdited(now);
    }

    /// <summary>
    /// Records an admin edit: the next <see cref="Version"/> and the time of the
    /// edit (UTC). Every admin write calls this, so a later write prepared
    /// against the earlier state is refused.
    /// </summary>
    public void MarkEdited(DateTimeOffset? now = null)
    {
        Version++;
        UpdatedAt = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
    }

    /// <summary>
    /// Admin soft delete (Spec §11.1): sets <see cref="DeletedAt"/>, the next
    /// <see cref="Version"/> and the time of the change, and nothing else.
    /// Nothing is erased. False, with nothing changed, when the participant is
    /// already soft-deleted: a deleted row is never deleted again.
    /// </summary>
    public bool SoftDelete(DateTimeOffset now)
    {
        if (DeletedAt is not null)
            return false;

        var at = now.ToUniversalTime();
        DeletedAt = at;
        Version++;
        UpdatedAt = at;
        return true;
    }

    /// <summary>
    /// Admin edit (T10 spec §8.4): sets the participant's own listing limit,
    /// or clears it with null so that the engine setting applies. The caller
    /// moves the <see cref="Version"/> (<see cref="MarkEdited"/>).
    /// </summary>
    public void SetListingLimitOverride(int? limit)
    {
        if (limit is { } value && !EngineSetting.IsListingLimit(value))
            throw new ArgumentOutOfRangeException(nameof(limit), value, "A listing limit is a whole number from 1 to 10,000.");
        ListingLimitOverride = limit;
    }

    /// <summary>
    /// Updates the login email (owner-only operation).
    /// </summary>
    public void UpdateLoginEmail(string? loginEmail)
    {
        LoginEmail = loginEmail;
    }

    /// <summary>
    /// Updates the contact email (owner-only operation).
    /// </summary>
    public void UpdateContactEmail(string? contactEmail)
    {
        ContactEmail = contactEmail;
        ContactEmailVerified = false;
    }

    /// <summary>T20 (E4.1): the Platform sets the contact email and its verified mark together.</summary>
    public void MarkContactVerified(string contactEmail, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contactEmail);
        ContactEmail = contactEmail.Trim();
        ContactEmailVerified = true;
        UpdatedAt = now.ToUniversalTime();
        Version++;
    }

    /// <summary>
    /// Updates the display name.
    /// </summary>
    public void UpdateDisplayName(string? displayName)
    {
        DisplayName = displayName;
    }
}
