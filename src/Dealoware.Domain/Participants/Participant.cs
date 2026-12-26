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
    /// When this participant was registered.
    /// </summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Last mutation time (UTC). Null until a later write sets it.
    /// Sort by updated falls back to CreatedAt when this is null.
    /// </summary>
    public DateTimeOffset? UpdatedAt { get; private set; }

    /// <summary>
    /// Whether this participant is active (can authenticate). False on a participant that is not
    /// deleted is "suspended" (E6.7).
    /// </summary>
    public bool IsActive { get; private set; } = true;

    /// <summary>
    /// T24 (E6.7, ADM-2, task document 3.1): why the operator suspended this participant, shown to
    /// them. Set by <see cref="Suspend"/>, cleared by <see cref="Reinstate"/>. Null while suspended:
    /// deactivated before T24, or by the release before it.
    /// FieldClass: ParticipantSuspensionReason - CoreOwner R/W; User reads its own; every other
    /// caller Deny, the Platform and the person's own assistant included.
    /// </summary>
    public string? SuspensionReason { get; private set; }

    /// <summary>
    /// T24 (E6.7): when the operator suspended this participant; null when not suspended, or when
    /// <see cref="SuspensionReason"/> is null too. FieldClass: ParticipantSuspensionReason.
    /// </summary>
    public DateTimeOffset? SuspendedAt { get; private set; }

    /// <summary>T24: the longest <see cref="SuspensionReason"/> (the column's length).</summary>
    public const int SuspensionReasonMax = 500;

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

    /// <summary>
    /// T20 (E4.1, task document 2.7): when the Platform verified <see cref="ContactEmail"/>, the
    /// verified mark. Set only by the Platform, always together with the email it verified; never
    /// removed. Null: the email is not verified.
    /// FieldClass: ContactEmailVerified - User reads its own; Counterparty with the email after an
    /// accept; CoreOwner reads; Platform writes.
    /// </summary>
    public DateTimeOffset? ContactEmailVerifiedAt { get; private set; }

    /// <summary>
    /// T20 (task document 2.3, 3.6): the Platform's own reference for a participant it made, unique;
    /// null for a participant made by open sign-up. The Platform's powers reach only participants
    /// that have one.
    /// </summary>
    public string? PlatformRef { get; private set; }

    /// <summary>T20 (task document 3.2): the longest <see cref="PlatformRef"/>.</summary>
    public const int PlatformRefMax = 64;

    /// <summary>The longest contact email (the column's length).</summary>
    public const int ContactEmailMax = 256;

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
    /// T20 (E6.1 power 1, task document 2.7): a participant the Platform makes, with its verified
    /// contact email and the mark in one step, and the Platform's reference. No key is made for it.
    /// </summary>
    public static Participant CreateForPlatform(string platformRef, string contactEmail, string? displayName, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(platformRef);
        ArgumentException.ThrowIfNullOrWhiteSpace(contactEmail);
        var participant = Create(displayName);
        var at = now.ToUniversalTime();
        participant.CreatedAt = at;
        participant.PlatformRef = platformRef;
        participant.ContactEmail = contactEmail;
        participant.ContactEmailVerifiedAt = at;
        return participant;
    }

    /// <summary>
    /// T24 (E6.7, A4, ADM-2): suspends this participant with the reason they will read, 1 to
    /// <see cref="SuspensionReasonMax"/> characters, already trimmed. They can no longer sign in.
    /// False, with nothing changed, when they are suspended already: a suspension keeps its first
    /// reason and time. The version is the caller's to move (<see cref="MarkEdited"/>).
    /// </summary>
    public bool Suspend(string reason, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (reason.Length > SuspensionReasonMax || StoredText.HasNul(reason) || reason.Trim().Length != reason.Length)
            throw new ArgumentException($"A suspension's reason is trimmed text of at most {SuspensionReasonMax} characters without U+0000.", nameof(reason));
        if (!IsActive)
            return false;
        IsActive = false;
        SuspensionReason = reason;
        SuspendedAt = now.ToUniversalTime();
        return true;
    }

    /// <summary>
    /// T24 (E6.7, A4): lifts the suspension (admin edit path E1) and clears its reason and time.
    /// The reason of the reinstatement is kept in the audit log only. False, with nothing changed,
    /// when this participant is not suspended.
    /// </summary>
    public bool Reinstate()
    {
        if (IsActive)
            return false;
        IsActive = true;
        SuspensionReason = null;
        SuspendedAt = null;
        return true;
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
    /// Updates the contact email (owner-only operation). T20: a changed email loses the
    /// Platform's verified mark, which was given to the old one.
    /// </summary>
    public void UpdateContactEmail(string? contactEmail)
    {
        if (!string.Equals(ContactEmail, contactEmail, StringComparison.Ordinal))
            ContactEmailVerifiedAt = null;
        ContactEmail = contactEmail;
    }

    /// <summary>
    /// Updates the display name.
    /// </summary>
    public void UpdateDisplayName(string? displayName)
    {
        DisplayName = displayName;
    }
}
