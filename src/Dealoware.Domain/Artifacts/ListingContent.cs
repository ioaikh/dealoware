namespace Dealoware.Domain.Artifacts;

/// <summary>What an owner's edit changes in a listing (T10 spec §5.6, §5.7).</summary>
public enum ListingChange
{
    /// <summary>The same content: the edit writes nothing.</summary>
    None = 0,

    /// <summary>Only fields that are not material: the version moves, no offer is touched.</summary>
    NotMaterial = 1,

    /// <summary>What the listing offers changed: the content version moves and the open offers are cancelled.</summary>
    Material = 2
}

/// <summary>
/// A listing's content: everything the create and the owner's edit write,
/// that is, every field but the owner, the status and the counters. The
/// create and the edit build it the same way from the request
/// (spec §5.11), and <see cref="Compare"/> is the one comparison of an edit
/// (spec §5.4, §5.5).
/// <para>
/// The material fields are what the listing offers: the intent; each
/// entity's name, description, properties and facts, and which entities
/// there are; each value's amount and currency, and which values there are.
/// The others (kind, category, the structured location, the free-text
/// locations, the time periods) are not material.
/// </para>
/// <para>
/// The answer must not depend on the order the database returns rows in,
/// nor on which database stores them:
/// </para>
/// <list type="bullet">
/// <item>entities have no stored order, nor have an entity's properties, the
/// values or the time periods: each is compared as a multiset, both sides
/// sorted by a fixed key (an entity by its name, then its description, then
/// its sorted properties, then its facts; a property by its name, then its
/// type, then its value; a value by its currency, then its amount; a time
/// period by its start, then its end);</item>
/// <item>an entity's facts and the free-text locations are each one stored
/// JSON list, so their order is kept: they are compared in order;</item>
/// <item>text is compared exactly, as stored; currencies upper-cased, as
/// stored;</item>
/// <item>amounts as numbers after rounding to <see cref="AmountDecimals"/>
/// decimal places, half away from zero: PostgreSQL rounds to that when it
/// stores, SQLite keeps every digit sent;</item>
/// <item>times as instants, to the microsecond, which PostgreSQL keeps.</item>
/// </list>
/// When in doubt the rule cancels: an offer must match what the listing says.
/// </summary>
public sealed class ListingContent
{
    /// <summary>The decimal places an amount keeps in its column (precision 18, scale 4).</summary>
    public const int AmountDecimals = 4;

    /// <summary>
    /// The content, with the same checks as <see cref="Artifact.Create(string, ListingContent)"/>:
    /// a known kind, a category key, a state code, and a state whenever a city or a ZIP is given.
    /// </summary>
    public ListingContent(
        IEnumerable<SubjectEntity> entities,
        string intent,
        IEnumerable<ArtifactValue>? values = null,
        IEnumerable<string>? locations = null,
        IEnumerable<TimePeriod>? timePeriods = null,
        ListingKind kind = ListingKind.Single,
        string? category = null,
        string? locationState = null,
        string? locationCity = null,
        string? locationZip = null)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(intent);
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a listing kind.");
        if (category is not null && !ListingCategories.All.Contains(category))
            throw new ArgumentException("Not a listing category key.", nameof(category));
        if (locationState is not null && !UsStates.Codes.Contains(locationState))
            throw new ArgumentException("Not a state code.", nameof(locationState));
        if (locationState is null && (locationCity is not null || locationZip is not null))
            throw new ArgumentException("A city or a ZIP needs a state.", nameof(locationState));

        Entities = entities.ToList();
        Intent = intent;
        Values = values?.ToList() ?? [];
        Locations = locations?.ToList() ?? [];
        TimePeriods = timePeriods?.ToList() ?? [];
        Kind = kind;
        Category = category ?? ListingCategories.Default;
        LocationState = locationState;
        LocationCity = locationCity;
        LocationZip = locationZip;
    }

    public IReadOnlyList<SubjectEntity> Entities { get; }

    public string Intent { get; }

    public IReadOnlyList<ArtifactValue> Values { get; }

    public IReadOnlyList<string> Locations { get; }

    public IReadOnlyList<TimePeriod> TimePeriods { get; }

    public ListingKind Kind { get; }

    public string Category { get; }

    public string? LocationState { get; }

    public string? LocationCity { get; }

    public string? LocationZip { get; }

    /// <summary>A listing's content as it stands.</summary>
    public static ListingContent Of(Artifact artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        return new ListingContent(
            artifact.Entities,
            artifact.Intent,
            artifact.Values,
            artifact.Locations,
            artifact.TimePeriods,
            artifact.Kind,
            artifact.Category,
            artifact.LocationState,
            artifact.LocationCity,
            artifact.LocationZip);
    }

    /// <summary>What replacing <paramref name="before"/> with <paramref name="after"/> changes.</summary>
    public static ListingChange Compare(ListingContent before, ListingContent after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        if (!SameMaterial(before, after))
            return ListingChange.Material;

        return SameOther(before, after) ? ListingChange.None : ListingChange.NotMaterial;
    }

    /// <summary>An amount as it is compared: rounded to <see cref="AmountDecimals"/> places, half away from zero.</summary>
    public static decimal Rounded(decimal amount) => decimal.Round(amount, AmountDecimals, MidpointRounding.AwayFromZero);

    private static bool SameMaterial(ListingContent a, ListingContent b)
        => string.Equals(a.Intent, b.Intent, StringComparison.Ordinal)
           && SameMultiset(a.Entities.Select(EntityKey.Of), b.Entities.Select(EntityKey.Of), EntityKey.Compare)
           && SameMultiset(a.Values.Select(ValueKey.Of), b.Values.Select(ValueKey.Of), ValueKey.Compare);

    private static bool SameOther(ListingContent a, ListingContent b)
        => a.Locations.SequenceEqual(b.Locations, StringComparer.Ordinal)
           && SameMultiset(a.TimePeriods.Select(PeriodKey.Of), b.TimePeriods.Select(PeriodKey.Of), PeriodKey.Compare)
           && a.Kind == b.Kind
           && string.Equals(a.Category, b.Category, StringComparison.Ordinal)
           && string.Equals(a.LocationState, b.LocationState, StringComparison.Ordinal)
           && string.Equals(a.LocationCity, b.LocationCity, StringComparison.Ordinal)
           && string.Equals(a.LocationZip, b.LocationZip, StringComparison.Ordinal);

    /// <summary>
    /// Both sides sorted by the same total order, then compared item by item.
    /// The order looks at every field, so two items compare as 0 only when
    /// they are the same, and two identical items count as two.
    /// </summary>
    private static bool SameMultiset<T>(IEnumerable<T> left, IEnumerable<T> right, Comparison<T> compare)
    {
        var a = left.ToList();
        var b = right.ToList();
        if (a.Count != b.Count)
            return false;

        a.Sort(compare);
        b.Sort(compare);
        for (var i = 0; i < a.Count; i++)
        {
            if (compare(a[i], b[i]) != 0)
                return false;
        }

        return true;
    }

    /// <summary>Two lists in their order, item by item, then the shorter first.</summary>
    private static int CompareInOrder<T>(IReadOnlyList<T> a, IReadOnlyList<T> b, Comparison<T> compare)
    {
        for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
        {
            var c = compare(a[i], b[i]);
            if (c != 0)
                return c;
        }

        return a.Count.CompareTo(b.Count);
    }

    private sealed record PropertyKey(string Name, string Type, string Value)
    {
        public static PropertyKey Of(EntityProperty p) => new(p.Name, p.Type, p.Value);

        public static int Compare(PropertyKey x, PropertyKey y)
        {
            var c = string.CompareOrdinal(x.Name, y.Name);
            if (c == 0)
                c = string.CompareOrdinal(x.Type, y.Type);
            return c != 0 ? c : string.CompareOrdinal(x.Value, y.Value);
        }
    }

    private sealed record EntityKey(string Name, string Description, IReadOnlyList<PropertyKey> Properties, IReadOnlyList<string> Facts)
    {
        public static EntityKey Of(SubjectEntity e)
        {
            var properties = e.Properties.Select(PropertyKey.Of).ToList();
            properties.Sort(PropertyKey.Compare);
            return new EntityKey(e.Name, e.Description, properties, e.Facts.ToList());
        }

        public static int Compare(EntityKey x, EntityKey y)
        {
            var c = string.CompareOrdinal(x.Name, y.Name);
            if (c == 0)
                c = string.CompareOrdinal(x.Description, y.Description);
            if (c == 0)
                c = CompareInOrder(x.Properties, y.Properties, PropertyKey.Compare);
            return c != 0 ? c : CompareInOrder(x.Facts, y.Facts, string.CompareOrdinal);
        }
    }

    private sealed record ValueKey(string Currency, decimal Amount)
    {
        public static ValueKey Of(ArtifactValue v) => new(v.Currency.ToUpperInvariant(), Rounded(v.Amount));

        public static int Compare(ValueKey x, ValueKey y)
        {
            var c = string.CompareOrdinal(x.Currency, y.Currency);
            return c != 0 ? c : decimal.Compare(x.Amount, y.Amount);
        }
    }

    private sealed record PeriodKey(long StartMicroseconds, long EndMicroseconds)
    {
        public static PeriodKey Of(TimePeriod t) => new(t.Start.UtcTicks / 10, t.End.UtcTicks / 10);

        public static int Compare(PeriodKey x, PeriodKey y)
        {
            var c = x.StartMicroseconds.CompareTo(y.StartMicroseconds);
            return c != 0 ? c : x.EndMicroseconds.CompareTo(y.EndMicroseconds);
        }
    }
}
