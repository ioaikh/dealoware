namespace Dealoware.Domain.FieldChecks;

/// <summary>T61 (task document 2.4, 3.1): the two lists an entry or a proposed word belongs to.</summary>
public static class FieldTermLists
{
    public const string Accept = "accept";
    public const string Refuse = "refuse";

    public const int MaxLength = 10;

    public static bool IsList(string? list) => list is Accept or Refuse;
}
