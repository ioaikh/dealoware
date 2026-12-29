namespace Dealoware.Domain.Participants;

/// <summary>
/// T28 (E4.1): a contact email with the time the Platform verified it. The two always go together.
/// Its text never shows the address, so that no log line can.
/// </summary>
public sealed record VerifiedContact(string Email, DateTimeOffset VerifiedAt)
{
    public override string ToString() => $"{nameof(VerifiedContact)} {{ (email withheld) }}";
}
