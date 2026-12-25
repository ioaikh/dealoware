namespace Dealoware.Domain.Negotiations;

/// <summary>
/// T63 (E5.9, PRD decision 128, task document 2.4): the types of negotiation, as stored. A
/// common trade (its listing's intent in <see cref="IntentComplement"/>'s table) is a
/// <see cref="Sale"/>, a <see cref="Rental"/>, a <see cref="Service"/> or an
/// <see cref="Exchange"/>; every other trade is <see cref="Other"/>. Each type has one platform
/// default strategy in use (<see cref="Strategies.PlatformDefaultStrategy"/>) and one built-in
/// (<see cref="Strategies.PlatformDefaultBuiltIns"/>). T63a gives the five stored codes, which the
/// table <c>PlatformDefaultStrategies</c> checks and the built-ins name; the map from each word of
/// the table to its type comes with T63b.
/// </summary>
public static class NegotiationTypes
{
    public const string Sale = "sale";

    public const string Rental = "rental";

    public const string Service = "service";

    public const string Exchange = "exchange";

    /// <summary>Every trade whose listing's intent is not in the table: the general one.</summary>
    public const string Other = "other";

    /// <summary>The longest code stored (task document 2.4: at most 16 characters).</summary>
    public const int CodeMax = 16;

    /// <summary>The five codes, in the order of task document 2.4 and Appendix A.</summary>
    public static readonly IReadOnlyList<string> All = [Sale, Rental, Service, Exchange, Other];
}
