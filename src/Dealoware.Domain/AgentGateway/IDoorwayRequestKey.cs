namespace Dealoware.Domain.AgentGateway;

/// <summary>
/// T22 (task document 2.2, steps 1 and 6; question 11): T16's request key of a doorway move, as the
/// Domain sees it. The API project implements it over its <c>DealKey</c>. A read ignores the key
/// (3.3, the <c>Idempotency-Key</c> row), so the reads carry none.
/// </summary>
public interface IDoorwayRequestKey
{
    /// <summary>
    /// T22e1 (2.2, step 6): what a committed twin under the same key answered, after T16's checks:
    /// the same request, else 409 <c>KeyReused</c>; what the answer names still the caller's to see,
    /// else 404. Null when no twin has committed.
    /// </summary>
    Task<DoorwayStoredAnswer?> ReplayAsync(CancellationToken cancellationToken);
}

/// <summary>
/// T22e1 (task document 2.2, step 6): T16's answer of a repeated key, neutral of HTTP: the stored
/// status and body of the committed twin, or a refusal of the key with its status and text (409
/// <c>KeyReused</c>; 404 with no text).
/// </summary>
public sealed record DoorwayStoredAnswer(int Status, string? Body, string? Error)
{
    /// <summary>True when this is the twin's stored answer, not a refusal of the key.</summary>
    public bool IsStored => Body is not null && Error is null && Status < 400;
}
