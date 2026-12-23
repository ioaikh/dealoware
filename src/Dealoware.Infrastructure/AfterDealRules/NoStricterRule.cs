using Dealoware.Domain.Negotiations;

namespace Dealoware.Infrastructure.AfterDealRules;

/// <summary>
/// T13's after-deal rule (T13 spec §10): it never treats a repeatable listing as
/// single, so an accept on a repeatable listing reserves nothing. It answers with no database
/// statement. From T21d it is no longer registered: the engine's rule is
/// <see cref="StrategyAfterDealRule"/>. It stays for tests and for an engine that wants none
/// (T21 task document 2.9).
/// </summary>
public sealed class NoStricterRule : IAfterDealRule
{
    public Task<bool> TreatAsSingleAsync(AfterDealQuestion question, CancellationToken cancellationToken)
        => Task.FromResult(false);
}
