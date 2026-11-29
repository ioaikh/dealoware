using System.Text;
using Dealoware.Domain.Artifacts;

namespace Dealoware.SearchProof;

/// <summary>
/// N19's word (spec §13.5): held by <see cref="Share"/> of all listings, but under its filter,
/// <see cref="Category"/>, <see cref="State"/> and <see cref="City"/>, by exactly
/// <see cref="Shown"/> listings a search shows.
/// </summary>
public sealed record FewUnderFilterWord(string Word, double Share, string Category, string State, string City, int Shown);

/// <summary>One property of a planned listing.</summary>
public sealed record PlannedProperty(Guid Id, string Name, string Type, string Value);

/// <summary>One entity of a planned listing.</summary>
public sealed class PlannedEntity
{
    public required Guid Id { get; init; }
    public required string Name { get; set; }
    public required string Description { get; set; }
    public required List<PlannedProperty> Properties { get; init; }
}

/// <summary>One value of a planned listing.</summary>
public sealed record PlannedValue(Guid Id, decimal Amount, string Currency);

/// <summary>One time period of a planned listing.</summary>
public sealed record PlannedPeriod(Guid Id, DateTimeOffset Start, DateTimeOffset End);

/// <summary>A listing of the data set, as the data maker writes it.</summary>
public sealed class PlannedListing
{
    public required long Index { get; init; }
    public required Guid Id { get; init; }
    public required string Owner { get; init; }
    public required bool IsCaller { get; init; }

    /// <summary>The listing's status; <see cref="ListingStatus.Removed"/> is stored as Active with a removal time.</summary>
    public required ListingStatus Status { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? UpdatedAt { get; init; }
    public DateTimeOffset? DeletedAt { get; init; }

    /// <summary>0 for a listing never changed; 1 for one moved once from Active. The mark equals it.</summary>
    public required uint Version { get; init; }

    public required string Intent { get; init; }
    public required string Category { get; init; }
    public string? State { get; init; }
    public string? City { get; init; }
    public string? Zip { get; init; }
    public required List<PlannedEntity> Entities { get; init; }
    public required List<PlannedValue> Values { get; init; }
    public required List<PlannedPeriod> Periods { get; init; }

    /// <summary>The words placed on purpose (class, old-only, category-state), for the tests.</summary>
    public required List<string> PlacedWords { get; init; }

    /// <summary>Shown by a search for any caller but its owner: Active and not removed.</summary>
    public bool IsActive => Status == ListingStatus.Active;

    /// <summary>The value in the Status column: a removed listing keeps Active there.</summary>
    public int StoredStatus => Status == ListingStatus.Removed ? (int)ListingStatus.Active : (int)Status;
}

/// <summary>
/// The data set of spec §13.3, listing by listing, from a fixed seed. Every listing is a pure
/// function of the seed, its index and the listing count, so the same seed always gives the
/// same data, and any listing can be made on its own. Index 0 is the oldest listing; the data
/// maker writes them in index order, which is the order of their creation times.
/// </summary>
public sealed class ListingPlanner
{
    // Purposes of the independent draws of one listing.
    private const ulong PStatus = 1, PCategory = 2, PHasLocation = 3, PState = 4, PCity = 5, PZip = 6, PIntent = 7,
        POwner = 8, PId = 9, PText = 10, PUpdated = 11, PFewUnderFilter = 12, POwnerId = 13;

    private readonly ulong _seed;
    private readonly ProofWords _words;
    private readonly double[] _zipf;
    private readonly HashSet<long> _callerIndexes;
    private readonly long _oldCount;
    private readonly Dictionary<long, int> _fewUnderFilterHolders;
    private readonly List<FewUnderFilterWord> _fewUnderFilter;
    public long Listings { get; }
    public string CallerSub { get; }
    public long Owners { get; }

    /// <summary>N19's words, each with its filter and the number of shown listings that hold it there.</summary>
    public IReadOnlyList<FewUnderFilterWord> FewUnderFilter => _fewUnderFilter;

    public ListingPlanner(ulong seed, long listings, ProofWords words, string callerSub)
    {
        if (listings < 1000)
            throw new ArgumentOutOfRangeException(nameof(listings), "At least 1,000 listings.");
        _seed = seed;
        _words = words;
        Listings = listings;
        CallerSub = callerSub;
        Owners = ProofDataSpec.OwnersFor(listings);

        _zipf = new double[words.Background.Count];
        var sum = 0.0;
        for (var r = 0; r < _zipf.Length; r++)
        {
            sum += 1.0 / (r + 1);
            _zipf[r] = sum;
        }

        _callerIndexes = CallerIndexes(listings).ToHashSet();
        _oldCount = OldCount(listings);

        (_fewUnderFilter, _fewUnderFilterHolders) = ChooseFewUnderFilter();
    }

    /// <summary>The 100 listings of the caller: spread over the two years, the newest listing among them.</summary>
    public static IEnumerable<long> CallerIndexes(long listings)
        => Enumerable.Range(0, ProofDataSpec.CallerListings)
            .Select(k => listings - 1 - k * listings / ProofDataSpec.CallerListings);

    /// <summary>The creation time of listing <paramref name="index"/>: spread evenly over two years, in index order, to the microsecond.</summary>
    public static DateTimeOffset CreatedAt(long index, long listings)
    {
        var step = (decimal)ProofDataSpec.Span.Ticks / listings;
        var ticks = ProofDataSpec.Start.UtcTicks + (long)((index + 0.5m) * step);
        return new DateTimeOffset(ticks - ticks % 10, TimeSpan.Zero);
    }

    /// <summary>How many listings are older than a year (created before <see cref="ProofDataSpec.YearAgo"/>).</summary>
    public static long OldCount(long listings)
    {
        long lo = 0, hi = listings;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (CreatedAt(mid, listings) < ProofDataSpec.YearAgo)
                lo = mid + 1;
            else
                hi = mid;
        }

        return lo;
    }

    // ---- The draws -------------------------------------------------------------------------

    private static ulong Mix(ulong z)
    {
        z += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    private ulong Hash(long index, ulong purpose, ulong sub = 0)
        => Mix(Mix(Mix(_seed ^ (purpose * 0xD1B54A32D192ED03UL)) ^ (ulong)index) ^ (sub * 0x9E3779B97F4A7C15UL));

    private double Uniform(long index, ulong purpose, ulong sub = 0) => (Hash(index, purpose, sub) >> 11) * (1.0 / (1UL << 53));

    private static Guid GuidOf(ulong a, ulong b)
    {
        Span<byte> bytes = stackalloc byte[16];
        BitConverter.TryWriteBytes(bytes, a);
        BitConverter.TryWriteBytes(bytes[8..], b);
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x40); // version 4, as the engine's Guid.NewGuid
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // the RFC variant
        return new Guid(bytes);
    }

    private Guid IdOf(long index, ulong kind, ulong n) => GuidOf(Hash(index, PId, kind * 1000 + n * 2), Hash(index, PId, kind * 1000 + n * 2 + 1));

    private static T Pick<T>(IReadOnlyList<(T Item, double Share)> table, double u)
    {
        var acc = 0.0;
        foreach (var (item, share) in table)
        {
            acc += share;
            if (u < acc)
                return item;
        }

        return table[^1].Item;
    }

    /// <summary>The attributes N19's choice needs, without the listing's text.</summary>
    private (ListingStatus Status, string Category, bool HasLocation, int StateIndex, int City, bool IsCaller) Attributes(long index)
    {
        var isCaller = _callerIndexes.Contains(index);
        var status = isCaller ? ListingStatus.Active : Pick(ProofDataSpec.Statuses, Uniform(index, PStatus));
        var category = Pick(ProofDataSpec.Categories, Uniform(index, PCategory));
        var hasLocation = Uniform(index, PHasLocation) < ProofDataSpec.LocationShare;
        var stateIndex = ProofGeography.StateIndex(Uniform(index, PState));
        // The caller's listings hold every 10% word, so none lies under the state and category of N18.
        if (isCaller && hasLocation && category == ProofDataSpec.VoidCategory && ProofDataSpec.StateWeights[stateIndex].State == ProofDataSpec.VoidState)
            category = "goods";
        var city = ProofGeography.CityOf(stateIndex, Uniform(index, PCity));
        return (status, category, hasLocation, stateIndex, city, isCaller);
    }

    /// <summary>
    /// N19's filters and holders (<see cref="ProofDataSpec.FewUnderFilter"/>). For each word: its
    /// city is the one of its state where the most listings of the category are shown (the
    /// lowest-numbered on a tie); under that filter it is held by the shown listings with the
    /// lowest draws, at most <see cref="ProofDataSpec.FewUnderFilterShown"/>, and by up to
    /// <see cref="ProofDataSpec.FewUnderFilterHidden"/> that a search does not show. Two passes
    /// over the attributes only.
    /// </summary>
    private (List<FewUnderFilterWord> Words, Dictionary<long, int> Holders) ChooseFewUnderFilter()
    {
        var specs = ProofDataSpec.FewUnderFilter;
        var shownByCity = specs.Select(_ => new Dictionary<int, int>()).ToArray();
        for (long i = 0; i < Listings; i++)
        {
            var a = Attributes(i);
            if (!a.HasLocation || a.Category != ProofDataSpec.FewUnderFilterCategory || a.Status != ListingStatus.Active || a.IsCaller)
                continue;
            for (var j = 0; j < specs.Count; j++)
            {
                if (ProofGeography.State(a.StateIndex) == specs[j].State)
                    shownByCity[j][a.City] = shownByCity[j].GetValueOrDefault(a.City) + 1;
            }
        }

        var cities = shownByCity.Select(c => c.Count == 0 ? -1 : c.OrderByDescending(p => p.Value).ThenBy(p => p.Key).First().Key).ToArray();
        var shown = specs.Select(_ => new PriorityQueue<long, double>()).ToArray();
        var hidden = specs.Select(_ => new PriorityQueue<long, double>()).ToArray();
        for (long i = 0; i < Listings; i++)
        {
            var a = Attributes(i);
            if (!a.HasLocation || a.Category != ProofDataSpec.FewUnderFilterCategory)
                continue;
            for (var j = 0; j < specs.Count; j++)
            {
                if (a.City != cities[j] || ProofGeography.State(a.StateIndex) != specs[j].State)
                    continue;
                var isShown = a.Status == ListingStatus.Active && !a.IsCaller;
                var queue = isShown ? shown[j] : hidden[j];
                // A queue of the lowest draws: the priority is the negated draw, so the largest leaves first.
                queue.Enqueue(i, -Uniform(i, PFewUnderFilter, (ulong)j));
                if (queue.Count > (isShown ? ProofDataSpec.FewUnderFilterShown : ProofDataSpec.FewUnderFilterHidden))
                    queue.Dequeue();
            }
        }

        var words = new List<FewUnderFilterWord>();
        var holders = new Dictionary<long, int>();
        for (var j = 0; j < specs.Count; j++)
        {
            words.Add(new FewUnderFilterWord(
                _words[ProofWords.FewUnderFilter][j], specs[j].Share, ProofDataSpec.FewUnderFilterCategory, specs[j].State,
                cities[j] < 0 ? "" : ProofGeography.CityName(cities[j]), shown[j].Count));
            foreach (var queue in new[] { shown[j], hidden[j] })
            {
                while (queue.TryDequeue(out var i, out _))
                    holders[i] = j;
            }
        }

        return (words, holders);
    }

    /// <summary>A small stream of draws for one listing's text and placements.</summary>
    private struct Stream
    {
        private ulong _state;

        public Stream(ulong seed) => _state = seed;

        public ulong Next()
        {
            _state += 0x9E3779B97F4A7C15UL;
            return Mix(_state);
        }

        public double NextDouble() => (Next() >> 11) * (1.0 / (1UL << 53));

        public int Next(int maxExclusive) => (int)(NextDouble() * maxExclusive);

        public int Between(int least, int most) => least + Next(most - least + 1);
    }

    private string Word(ref Stream stream)
    {
        var target = stream.NextDouble() * _zipf[^1];
        var r = Array.BinarySearch(_zipf, target);
        if (r < 0)
            r = ~r;
        return _words.Background[Math.Min(r, _zipf.Length - 1)];
    }

    private string Words(ref Stream stream, int count, bool capitalize)
    {
        var text = new StringBuilder();
        for (var k = 0; k < count; k++)
        {
            if (k > 0)
                text.Append(' ');
            var word = Word(ref stream);
            text.Append(k == 0 && capitalize ? char.ToUpperInvariant(word[0]) + word[1..] : word);
        }

        return text.ToString();
    }

    /// <summary>Listing <paramref name="index"/> of the data set.</summary>
    public PlannedListing Plan(long index)
    {
        if (index < 0 || index >= Listings)
            throw new ArgumentOutOfRangeException(nameof(index));

        var a = Attributes(index);
        var createdAt = CreatedAt(index, Listings);
        var stream = new Stream(Hash(index, PText));

        // The owner: the caller, or one of the made-up owners.
        string owner;
        if (a.IsCaller)
        {
            owner = CallerSub;
        }
        else
        {
            var k = (long)(Hash(index, POwner) % (ulong)Owners);
            owner = "participant:" + GuidOf(Hash(k, POwnerId, 1), Hash(k, POwnerId, 2)).ToString("D");
        }

        // A listing moved once from Active: version 1, its change time after its creation.
        DateTimeOffset? updatedAt = null, deletedAt = null;
        uint version = 0;
        if (a.Status != ListingStatus.Active)
        {
            var room = Math.Min(TimeSpan.FromDays(30).Ticks, (ProofDataSpec.End - createdAt).Ticks);
            var ticks = createdAt.UtcTicks + (long)(Uniform(index, PUpdated) * room);
            updatedAt = new DateTimeOffset(ticks - ticks % 10, TimeSpan.Zero);
            version = 1;
            if (a.Status == ListingStatus.Removed)
                deletedAt = updatedAt;
        }

        string? state = null, city = null, zip = null;
        if (a.HasLocation)
        {
            state = ProofDataSpec.StateWeights[a.StateIndex].State;
            var cityNumber = ProofGeography.CityOf(a.StateIndex, Uniform(index, PCity));
            city = ProofGeography.CityName(cityNumber);
            zip = ProofGeography.ZipOf(cityNumber, Uniform(index, PZip));
        }

        var intent = Pick(ProofDataSpec.Intents, Uniform(index, PIntent));

        // Entities, their properties, and the ordinary text.
        var entityCount = stream.NextDouble() < ProofDataSpec.TwoEntitiesShare ? 2 : 1;
        var entities = new List<PlannedEntity>(entityCount);
        for (var e = 0; e < entityCount; e++)
        {
            var properties = new List<PlannedProperty>();
            var propertyCount = stream.Between(0, ProofDataSpec.MostProperties);
            for (var p = 0; p < propertyCount; p++)
            {
                properties.Add(new PlannedProperty(
                    IdOf(index, 3, (ulong)(e * 10 + p)),
                    Word(ref stream),
                    "text",
                    Words(ref stream, stream.Between(1, 3), capitalize: false)));
            }

            entities.Add(new PlannedEntity
            {
                Id = IdOf(index, 2, (ulong)e),
                Name = Words(ref stream, stream.Between(2, 5), capitalize: true),
                Description = Words(ref stream, stream.Between(8, 30), capitalize: true) + ".",
                Properties = properties
            });
        }

        // The words placed on purpose, by thirds in names, descriptions and property values.
        var placed = new List<string>();
        var inVoid = state == ProofDataSpec.VoidState && a.Category == ProofDataSpec.VoidCategory;
        foreach (var (group, share, _) in ProofDataSpec.Classes)
        {
            foreach (var word in _words[group])
            {
                var draw = stream.NextDouble();
                var place = group == ProofWords.Share10
                    ? a.IsCaller || (!inVoid && draw < share)
                    : draw < share;
                if (place)
                    placed.Add(word);
            }
        }

        if (createdAt < ProofDataSpec.YearAgo)
        {
            var old = _words[ProofWords.OldOnly];
            for (var j = 0; j < old.Count; j++)
            {
                var rate = ProofDataSpec.OldOnlyShares[j] * Listings / _oldCount;
                if (stream.NextDouble() < rate)
                    placed.Add(old[j]);
            }
        }

        // N19's words: common everywhere but under their filter, where only the chosen listings hold them.
        for (var j = 0; j < _fewUnderFilter.Count; j++)
        {
            var draw = stream.NextDouble();
            var f = _fewUnderFilter[j];
            var underFilter = a.Category == f.Category && state == f.State && city == f.City;
            if (underFilter ? _fewUnderFilterHolders.TryGetValue(index, out var holder) && holder == j : draw < f.Share)
                placed.Add(f.Word);
        }

        foreach (var word in placed)
        {
            var entity = entities[stream.Next(entities.Count)];
            switch (stream.Next(3))
            {
                case 0:
                    entity.Name += " " + word;
                    break;
                case 2 when entity.Properties.Count > 0:
                    var k = stream.Next(entity.Properties.Count);
                    var property = entity.Properties[k];
                    entity.Properties[k] = property with { Value = property.Value + " " + word };
                    break;
                default:
                    entity.Description = entity.Description[..^1] + " " + word + ".";
                    break;
            }
        }

        // Values and the time period.
        var values = new List<PlannedValue>();
        var v = stream.NextDouble();
        if (v >= ProofDataSpec.NoValueShare)
        {
            values.Add(new PlannedValue(IdOf(index, 4, 0), Amount(ref stream), ProofDataSpec.Unit));
            if (v >= 1 - ProofDataSpec.TwoValuesShare)
                values.Add(new PlannedValue(IdOf(index, 4, 1), Amount(ref stream), ProofDataSpec.SecondUnit));
        }

        var periods = new List<PlannedPeriod>();
        if (stream.NextDouble() < ProofDataSpec.TimePeriodShare)
        {
            var start = createdAt + TimeSpan.FromDays(stream.NextDouble() * 60);
            var end = start + TimeSpan.FromDays(1 + stream.NextDouble() * 29);
            periods.Add(new PlannedPeriod(IdOf(index, 5, 0), Micro(start), Micro(end)));
        }

        return new PlannedListing
        {
            Index = index,
            Id = IdOf(index, 1, 0),
            Owner = owner,
            IsCaller = a.IsCaller,
            Status = a.Status,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            DeletedAt = deletedAt,
            Version = version,
            Intent = intent,
            Category = a.Category,
            State = state,
            City = city,
            Zip = zip,
            Entities = entities,
            Values = values,
            Periods = periods,
            PlacedWords = placed
        };
    }

    /// <summary>An amount from 1 to 1,000,000, small ones more common: even on a log scale, to the cent.</summary>
    private static decimal Amount(ref Stream stream)
    {
        var amount = Math.Pow(10, Math.Log10(ProofDataSpec.MostAmount) * stream.NextDouble());
        return Math.Max((decimal)ProofDataSpec.LeastAmount, Math.Round((decimal)amount, 2));
    }

    private static DateTimeOffset Micro(DateTimeOffset t) => new(t.UtcTicks - t.UtcTicks % 10, TimeSpan.Zero);
}
