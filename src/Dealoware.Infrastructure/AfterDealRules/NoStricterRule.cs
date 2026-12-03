using Dealoware.Domain.Negotiations;

namespace Dealoware.Infrastructure.AfterDealRules;

/// <summary>
/// The engine's own after-deal rule (T13 spec §10): it never treats a repeatable listing as
/// single, so an accept on a repeatable listing reserves nothing. It answers with no database
/// statement. It is registered by default; T21 replaces it with the strategy's own.
/// </summary>
public sealed class NoStricterRule : IAfterDealRule
{
    public Task<bool> TreatAsSingleAsync(AfterDealQuestion question, CancellationToken cancellationToken)
        => Task.FromResult(false);
}
