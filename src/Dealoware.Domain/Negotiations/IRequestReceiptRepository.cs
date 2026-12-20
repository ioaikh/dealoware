namespace Dealoware.Domain.Negotiations;

public interface IRequestReceiptRepository
{
    Task<RequestReceipt?> FindAsync(string callerSub, string key, CancellationToken cancellationToken = default);

    void Stage(RequestReceipt receipt);

    Task SaveAsync(CancellationToken cancellationToken = default);
}
