using System.Text.RegularExpressions;

namespace Dealoware.Infrastructure.FieldChecks;

/// <summary>T61: a model's name as an outside service writes it, before it reaches a log or a record.</summary>
public static partial class ServiceNames
{
    public const string Unreadable = "unreadable";

    /// <summary>The name when it has only the characters of a model's name, otherwise <see cref="Unreadable"/>.</summary>
    public static string Safe(string? name) => IsModelName(name) ? name! : Unreadable;

    public static bool IsModelName(string? name) => name is not null && ModelName().IsMatch(name);

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._\-]{0,79}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ModelName();
}
