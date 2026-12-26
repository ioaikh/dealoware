using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dealoware.Domain.FieldChecks;

/// <summary>T61 (E1.8, PRD decisions 86 and 88, task document 2.4): the adapters a chain is built of.</summary>
public static class FieldCheckAdapters
{
    public const int MaxLength = 20;

    /// <summary>The term lists.</summary>
    public const string Terms = "terms";

    /// <summary>TypeSafe AI's decision engine, another company's service.</summary>
    public const string Jev = "jev";

    /// <summary>Anthropic's AI model, another company's service.</summary>
    public const string Model = "model";

    public const string AlwaysAllow = "always-allow";
    public const string AlwaysDeny = "always-deny";

    public static readonly IReadOnlyList<string> All = [Terms, Jev, Model, AlwaysAllow, AlwaysDeny];

    /// <summary>The two outside adapters, in the order a write asks them.</summary>
    public static readonly IReadOnlyList<string> Outside = [Jev, Model];

    public static bool IsOutside(string? adapter) => adapter is Jev or Model;

    /// <summary>An adapter that always gives one answer: only a chain's last step.</summary>
    public static bool IsAlways(string? adapter) => adapter is AlwaysAllow or AlwaysDeny;
}

/// <summary>T61 (task document 2.4): what follows an answer: the chain stops, or goes on to its next step.</summary>
public static class FieldCheckMoves
{
    public const string Stop = "stop";
    public const string Next = "next";

    public static bool IsMove(string? move) => move is Stop or Next;
}

/// <summary>T61 (task document 2.4): what a text that no step was sure of gets.</summary>
public static class FieldCheckEndRules
{
    public const string Allow = "allow";
    public const string Hold = "hold";
    public const string Refuse = "refuse";

    public const int MaxLength = 10;

    public static readonly IReadOnlyList<string> All = [Allow, Hold, Refuse];

    public static bool IsEndRule(string? rule) => rule is Allow or Hold or Refuse;
}

/// <summary>T61 (task document 2.4): one step: its adapter, and stop or next for each answer.</summary>
public sealed record FieldCheckStep(
    [property: JsonPropertyName("adapter")] string Adapter,
    [property: JsonPropertyName("onAllow")] string OnAllow,
    [property: JsonPropertyName("onDeny")] string OnDeny,
    [property: JsonPropertyName("onUnsure")] string OnUnsure)
{
    public bool StopsOn(FieldAnswer answer) => (answer switch
    {
        FieldAnswer.Allow => OnAllow,
        FieldAnswer.Deny => OnDeny,
        _ => OnUnsure
    }) == FieldCheckMoves.Stop;
}

/// <summary>
/// T61 (E1.8, A6, task document 2.3, 2.4, 3.1): the chain of one kind of field: its steps in order,
/// and the end rule. The operator edits it in the console. A kind with no stored row uses the
/// starting setup (<see cref="Starting"/>), as an engine setting with no row uses its default. The
/// row's ID is fixed in the code for each kind, so every audit row of a chain points at one record.
/// </summary>
public sealed class FieldCheckChain
{
    public const string TableName = "FieldCheckChains";

    public const int MaxSteps = 5;
    public const int MaxStepsLength = 1_000;

    /// <summary>Each kind's row ID, the same in every database.</summary>
    public static readonly IReadOnlyDictionary<string, Guid> RowIds = new Dictionary<string, Guid>(StringComparer.Ordinal)
    {
        [FieldKinds.Intent] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d610100"),
        [FieldKinds.Subject] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d610200"),
        [FieldKinds.Description] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d610300"),
        [FieldKinds.Property] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d610400"),
        [FieldKinds.Location] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d610500"),
        [FieldKinds.Value] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d610600"),
    };

    /// <summary>
    /// The starting setup's one step: the term list. A refused word stops, an accepted text stops,
    /// and anything else runs out of steps and takes the end rule.
    /// </summary>
    public static readonly IReadOnlyList<FieldCheckStep> StartingSteps =
        [new(FieldCheckAdapters.Terms, FieldCheckMoves.Stop, FieldCheckMoves.Stop, FieldCheckMoves.Next)];

    /// <summary>
    /// The starting setup's end rule: allow. An ordinary description is on no list, so with the
    /// term list alone hold or refuse would stop every listing.
    /// </summary>
    public const string StartingEndRule = FieldCheckEndRules.Allow;

    public Guid Id { get; private set; }

    /// <summary>One of <see cref="FieldKinds.All"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>The steps in order, as JSON. Read them with <see cref="ReadSteps"/>.</summary>
    public string Steps { get; private set; } = string.Empty;

    /// <summary>One of <see cref="FieldCheckEndRules.All"/>.</summary>
    public string EndRule { get; private set; } = StartingEndRule;

    /// <summary>Concurrency token, as on the engine settings: 0 while never stored; every edit moves it.</summary>
    public uint Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    private FieldCheckChain() { }

    /// <summary>A kind's starting setup, as a row not stored yet: version 0.</summary>
    public static FieldCheckChain Starting(string kind)
    {
        if (!RowIds.TryGetValue(kind, out var id))
            throw new ArgumentException("Not a kind of field.", nameof(kind));
        return new FieldCheckChain { Id = id, Kind = kind, Steps = Write(StartingSteps), EndRule = StartingEndRule };
    }

    /// <summary>The operator's edit: other steps, another end rule. The caller checks <see cref="Faults"/> first.</summary>
    public void Edit(IReadOnlyList<FieldCheckStep> steps, string endRule, DateTimeOffset now)
    {
        var faults = Faults(steps, endRule);
        if (faults.Count > 0)
            throw new ArgumentException(faults[0], nameof(steps));

        var at = now.ToUniversalTime();
        if (Version == 0)
            CreatedAt = at;
        Steps = Write(steps);
        EndRule = endRule;
        Version++;
        UpdatedAt = at;
    }

    /// <summary>
    /// The steps, or null when the row does not hold a chain the rules allow (only a hand edit of
    /// the database can store one); the runner then uses the starting setup and says so.
    /// </summary>
    public IReadOnlyList<FieldCheckStep>? ReadSteps()
    {
        try
        {
            var steps = JsonSerializer.Deserialize<List<FieldCheckStep>>(Steps);
            return steps is not null && Faults(steps, EndRule).Count == 0 ? steps : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The rules of a chain (task document 2.4), one sentence for each broken: 1 to 5 steps, each
    /// adapter at most once, each answer stop or next, <c>jev</c> before <c>model</c>, an always
    /// adapter only last, and one of the three end rules.
    /// </summary>
    public static IReadOnlyList<string> Faults(IReadOnlyList<FieldCheckStep>? steps, string? endRule)
    {
        var faults = new List<string>();
        if (steps is null || steps.Count is < 1 or > MaxSteps)
            faults.Add("A chain has 1 to 5 steps.");
        if (!FieldCheckEndRules.IsEndRule(endRule))
            faults.Add("The end rule is allow, hold or refuse.");
        if (steps is null)
            return faults;

        if (steps.Any(s => s is null || !FieldCheckAdapters.All.Contains(s.Adapter, StringComparer.Ordinal)))
            faults.Add("A step's adapter is terms, jev, model, always-allow or always-deny.");
        if (steps.Any(s => s is null || !FieldCheckMoves.IsMove(s.OnAllow) || !FieldCheckMoves.IsMove(s.OnDeny) || !FieldCheckMoves.IsMove(s.OnUnsure)))
            faults.Add("Each answer of a step is followed by stop or next.");

        var adapters = steps.Select(s => s?.Adapter).ToList();
        if (adapters.Distinct(StringComparer.Ordinal).Count() != adapters.Count)
            faults.Add("Each adapter stands in a chain once.");
        if (adapters.IndexOf(FieldCheckAdapters.Model) is >= 0 and var model && adapters.IndexOf(FieldCheckAdapters.Jev) > model)
            faults.Add("jev comes before model.");
        if (adapters.SkipLast(1).Any(FieldCheckAdapters.IsAlways))
            faults.Add("always-allow or always-deny is only the last step.");
        return faults;
    }

    private static string Write(IReadOnlyList<FieldCheckStep> steps) => JsonSerializer.Serialize(steps);
}
