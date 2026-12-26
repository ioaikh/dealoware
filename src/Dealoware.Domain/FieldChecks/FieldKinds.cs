namespace Dealoware.Domain.FieldChecks;

/// <summary>
/// T61 (E1.8, task document 2.3): the kinds of free-text field that pass a chain. Every text of a
/// listing belongs to one of them, and a start's <c>callerIntent</c> to <see cref="Intent"/>.
/// Fields of a fixed form (amounts, times, codes) belong to none.
/// </summary>
public static class FieldKinds
{
    /// <summary>A listing's intent; <c>callerIntent</c> at a start.</summary>
    public const string Intent = "intent";

    /// <summary>Each entity's name.</summary>
    public const string Subject = "subject";

    /// <summary>Each entity's description and facts.</summary>
    public const string Description = "description";

    /// <summary>Each property's name, type and value.</summary>
    public const string Property = "property";

    /// <summary>Each free-text location; the structured city.</summary>
    public const string Location = "location";

    /// <summary>The currency or unit text of each value.</summary>
    public const string Value = "value";

    /// <summary>Not a kind: a term-list entry for every kind.</summary>
    public const string Every = "all";

    public const int MaxLength = 20;

    /// <summary>The six kinds, in the order the console shows them.</summary>
    public static readonly IReadOnlyList<string> All = [Intent, Subject, Description, Property, Location, Value];

    /// <summary>
    /// The order in which a call to an outside adapter is filled (task document 2.4, "Limits"): the
    /// short fields first, so that a long description never pushes out the others.
    /// </summary>
    public static readonly IReadOnlyList<string> CallOrder = [Intent, Subject, Location, Value, Property, Description];

    public static bool IsKind(string? kind) => kind is not null && All.Contains(kind, StringComparer.Ordinal);

    /// <summary>A kind, or <see cref="Every"/>: what a term-list entry may belong to.</summary>
    public static bool IsKindOrEvery(string? kind) => kind == Every || IsKind(kind);
}
