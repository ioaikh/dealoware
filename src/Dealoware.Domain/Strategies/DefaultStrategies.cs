using Dealoware.Domain.Negotiations;

namespace Dealoware.Domain.Strategies;

/// <summary>
/// T63b (E5.9, task document 2.3, 2.5): a platform default strategy as a default copy is made
/// from it: its ID and version (kept on the copy as its source), the type it is for, its name, its
/// guidance, its fixed guardrails and its end time as a duration. Read from the row in use for a
/// type (<see cref="FromInUse"/>), or taken from the code's built-in when no row can be read
/// (<see cref="From(PlatformDefaultBuiltIn)"/>, 2.3 item 4). It has no price, no currency and no
/// accept flag: a copy made from it holds its prices not set and its accepts always wait (2.8, 2.9).
/// </summary>
public sealed record PlatformDefaultSource(
    Guid Id,
    uint Version,
    string NegotiationType,
    string? Name,
    string? StrategyBody,
    int? MaxRounds,
    string? AcceptedTermsJson,
    bool StricterAfterDeal,
    int EndsAfterMinutes)
{
    /// <summary>
    /// The row as a source, only while it may be copied: in use and not deleted. Null for no row,
    /// a row not in use (the operator's draft) or a deleted one, so the finder falls to the next
    /// source (2.3).
    /// </summary>
    public static PlatformDefaultSource? FromInUse(PlatformDefaultStrategy? row)
        => row is { InUse: true, DeletedAt: null }
            ? new PlatformDefaultSource(
                row.Id,
                row.Version,
                row.NegotiationType,
                row.Name,
                row.StrategyBody,
                row.MaxRounds,
                row.AcceptedTermsJson,
                row.StricterAfterDeal,
                row.EndsAfterMinutes)
            : null;

    /// <summary>
    /// A built-in from the code (2.3 item 4, 2.5): its fixed ID and <see cref="PlatformDefaultBuiltIns.Version"/>,
    /// so the copy's <c>copiedFrom.state</c> reads <c>same</c> once the seeded row exists unedited.
    /// </summary>
    public static PlatformDefaultSource From(PlatformDefaultBuiltIn builtIn)
    {
        ArgumentNullException.ThrowIfNull(builtIn);
        return new PlatformDefaultSource(
            builtIn.Id,
            PlatformDefaultBuiltIns.Version,
            builtIn.NegotiationType,
            builtIn.Name,
            builtIn.StrategyBody,
            PlatformDefaultBuiltIns.MaxRounds,
            PlatformDefaultBuiltIns.AcceptedTermsJson,
            PlatformDefaultBuiltIns.StricterAfterDeal,
            PlatformDefaultBuiltIns.EndsAfterMinutes);
    }
}

/// <summary>
/// T63b (task document 2.3): the default a side with no copy gets, as the finder chose it: the
/// side's own default (<see cref="Original"/>, <see cref="StrategyDefaultKind.Own"/>) or a
/// platform default (<see cref="Platform"/>, <see cref="StrategyDefaultKind.Platform"/>).
/// </summary>
public sealed record DefaultStrategySource
{
    private DefaultStrategySource(StrategyDefaultKind kind, Strategy? original, PlatformDefaultSource? platform)
    {
        Kind = kind;
        Original = original;
        Platform = platform;
    }

    public StrategyDefaultKind Kind { get; }

    /// <summary>The original the side's participant marked; set only for <see cref="StrategyDefaultKind.Own"/>.</summary>
    public Strategy? Original { get; }

    /// <summary>The platform default copied; set only for <see cref="StrategyDefaultKind.Platform"/>.</summary>
    public PlatformDefaultSource? Platform { get; }

    public static DefaultStrategySource Own(Strategy original)
    {
        ArgumentNullException.ThrowIfNull(original);
        return new DefaultStrategySource(StrategyDefaultKind.Own, original, null);
    }

    public static DefaultStrategySource OfPlatform(PlatformDefaultSource platform)
    {
        ArgumentNullException.ThrowIfNull(platform);
        return new DefaultStrategySource(StrategyDefaultKind.Platform, null, platform);
    }
}

/// <summary>
/// T63b (E5.8, E5.9, task document 2.3): which default a side of a negotiation gets when it has no
/// copy, from what the caller read (each in one statement, with no lock): the side's own default,
/// else the platform default in use for the negotiation's type, else the one in use for
/// <see cref="NegotiationTypes.Other"/>, else the built-in of the type from the code. It is never
/// refused and never waits: a missing or unusable read falls to the next source, and the last
/// needs no read at all, so no side is ever left without a strategy. Pure: it reads nothing.
/// </summary>
public static class DefaultStrategyFinder
{
    /// <param name="ownerParticipantId">The side's participant (its sub).</param>
    /// <param name="negotiationType">The negotiation's type (<see cref="NegotiationTypes.Of(Negotiation)"/>); a code not of the five counts as <see cref="NegotiationTypes.Other"/>.</param>
    /// <param name="ownDefault">The original the participant marked, as read with the mark; null when none.</param>
    /// <param name="inUseForType">The platform default in use for the type; null when none was read.</param>
    /// <param name="inUseForOther">The platform default in use for <see cref="NegotiationTypes.Other"/>; null when none was read.</param>
    public static DefaultStrategySource Choose(
        string ownerParticipantId,
        string? negotiationType,
        Strategy? ownDefault,
        PlatformDefaultSource? inUseForType,
        PlatformDefaultSource? inUseForOther)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerParticipantId);

        // 1. The side's own default, while it is still the participant's and not deleted.
        if (ownDefault is { IsActive: true }
            && string.Equals(ownDefault.OwnerParticipantId, ownerParticipantId, StringComparison.Ordinal))
            return DefaultStrategySource.Own(ownDefault);

        var type = NegotiationTypes.IsCode(negotiationType) ? negotiationType! : NegotiationTypes.Other;

        // 2. The platform default in use for the type.
        if (inUseForType is not null && string.Equals(inUseForType.NegotiationType, type, StringComparison.Ordinal))
            return DefaultStrategySource.OfPlatform(inUseForType);

        // 3. The general one, should the type's row be missing (the fail-safe).
        if (inUseForOther is not null && string.Equals(inUseForOther.NegotiationType, NegotiationTypes.Other, StringComparison.Ordinal))
            return DefaultStrategySource.OfPlatform(inUseForOther);

        // 4. The built-in of the type from the code: no read can leave a side without one.
        return DefaultStrategySource.OfPlatform(PlatformDefaultSource.From(PlatformDefaultBuiltIns.For(type)));
    }
}

/// <summary>
/// T63b (PRD decisions 116, 117, 120; answers Q5 and "Ask for prices first"; task document 2.8):
/// the parameters of a default copy, found without asking anyone: the end time as a date, the
/// lowest and highest value, the currency, and <see cref="NotSet"/>, the bits of the parameters no
/// default gave (1 the end time, 2 the lowest value, 4 the highest value, as T62's "no limit"),
/// whose values are null. Nothing is ever chosen for the person: what is missing stays not set.
/// </summary>
public sealed record DefaultCopyParameters(
    DateTimeOffset? LatestEndAt,
    decimal? LowestValue,
    decimal? HighestValue,
    string? Currency,
    int NotSet)
{
    /// <summary>
    /// The names of the parameters not set, as <c>guardrails.notSet</c> answers them: in the bits'
    /// order (endTime, lowestValue, highestValue), as <see cref="StrategyParameters.NotSetNamesOf"/>.
    /// </summary>
    public IReadOnlyList<string> NotSetNames => StrategyParameters.NotSetNamesOf(NotSet);

    /// <summary>The parameters of a copy of <paramref name="source"/>: <see cref="ForOwn"/> or <see cref="ForPlatform"/>.</summary>
    public static DefaultCopyParameters Of(DefaultStrategySource source, ParameterDefaults profile, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Kind == StrategyDefaultKind.Own
            ? ForOwn(source.Original!.Defaults, profile, at)
            : ForPlatform(source.Platform!, at);
    }

    /// <summary>
    /// An own default copy (answer Q5, "Profile, else ask"): each parameter the original's default
    /// (a value or "no limit"), else the person's profile default (a value or "no limit"), else not
    /// set. The end time: a duration becomes <paramref name="at"/> plus it. The currency only when
    /// a price is found with a value, from the source that gave that price. Both prices and the
    /// currency are left not set when the set found fails T21's checks (the lowest above the
    /// highest, a price with no currency) or when the prices come from sources whose currencies
    /// differ, a "no limit" price's source included (one price from the original, the other from
    /// the profile): a profile price is never read in the original's currency (point S).
    /// </summary>
    public static DefaultCopyParameters ForOwn(ParameterDefaults original, ParameterDefaults profile, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(profile);

        var notSet = 0;
        DateTimeOffset? endsAt = null;
        var endFrom = original.HasEndTime ? original : profile.HasEndTime ? profile : null;
        if (endFrom is null)
            notSet |= StrategyParameters.EndTimeBit;
        else if (endFrom.EndsAfterMinutes is { } minutes)
            endsAt = StrategyRules.EndOf(at, minutes);

        var (lowest, lowestFrom) = Price(original.LowestValue, original, profile.LowestValue, profile, StrategyParameters.LowestValueBit);
        var (highest, highestFrom) = Price(original.HighestValue, original, profile.HighestValue, profile, StrategyParameters.HighestValueBit);
        if (lowestFrom is null)
            notSet |= StrategyParameters.LowestValueBit;
        if (highestFrom is null)
            notSet |= StrategyParameters.HighestValueBit;

        // The currency of each source that gave a price with a value: one, the same, and present.
        var currencies = new List<string?>();
        if (lowest is not null)
            currencies.Add(lowestFrom!.Currency);
        if (highest is not null)
            currencies.Add(highestFrom!.Currency);
        var currency = currencies.Count > 0 ? currencies[0] : null;
        var fault = currencies.Count > 0
                    && (currency is null || currencies.Any(c => !string.Equals(c, currency, StringComparison.Ordinal)));
        if (lowest is { } low && highest is { } high && low > high)
            fault = true;

        // Prices from two sources whose currencies differ (one from the original, the other from
        // the profile), a "no limit" price included: its source's currency is compared too (2.8).
        // Two prices from one source share its currency, so only two sources can differ.
        if (lowestFrom?.Currency is not null && highestFrom?.Currency is not null
            && !string.Equals(lowestFrom.Currency, highestFrom.Currency, StringComparison.Ordinal))
            fault = true;

        if (fault)
            return new DefaultCopyParameters(endsAt, null, null, null, notSet | StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit);

        return new DefaultCopyParameters(endsAt, lowest, highest, currency, notSet);
    }

    /// <summary>
    /// A platform default copy (answer "Ask for prices first", point I): the end time from the
    /// platform default's duration, counted from <paramref name="at"/>; the prices and the currency
    /// always not set, the person's profile defaults never taken.
    /// </summary>
    public static DefaultCopyParameters ForPlatform(PlatformDefaultSource source, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new DefaultCopyParameters(
            StrategyRules.EndOf(at, source.EndsAfterMinutes),
            null,
            null,
            null,
            StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit);
    }

    /// <summary>A price from the first source that has it (a value or its "no limit" bit); null source when none.</summary>
    private static (decimal? Value, ParameterDefaults? From) Price(
        decimal? originalValue,
        ParameterDefaults original,
        decimal? profileValue,
        ParameterDefaults profile,
        int bit)
    {
        if (originalValue is not null || (original.NoLimit & bit) != 0)
            return (originalValue, original);
        if (profileValue is not null || (profile.NoLimit & bit) != 0)
            return (profileValue, profile);
        return (null, null);
    }
}
