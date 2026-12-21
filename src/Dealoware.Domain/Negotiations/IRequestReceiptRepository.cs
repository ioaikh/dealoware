namespace Dealoware.Domain.Negotiations;

/// <summary>T16 (E3.4): the receipts of deal actions sent with an <c>Idempotency-Key</c>.</summary>
public interface IRequestReceiptRepository
{
    /// <summary>The committed receipt of this caller and key, or null. Not tracked.</summary>
    Task<RequestReceipt?> FindAsync(string callerSub, string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes the claim at once, inside the caller's transaction, as its first statement: nothing
    /// else may be waiting to be saved. A second claim of the same caller and key waits on the
    /// unique index until the first transaction ends, then breaks it if that one committed.
    /// The claim stays tracked, so its answer is saved by the transaction's last save.
    /// </summary>
    Task ClaimAsync(RequestReceipt claim, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the caller may still see what the receipt's answer is about: its negotiation not
    /// soft-deleted and the caller one of its two parties, and its offer, if any, not soft-deleted.
    /// </summary>
    Task<bool> StillVisibleAsync(RequestReceipt receipt, string callerSub, CancellationToken cancellationToken = default);
}
