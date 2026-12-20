namespace Dealoware.Domain.FieldChecks;

/// <summary>T61: the field check the engine runs on every write of a listing, a negotiation and an offer.</summary>
public interface IFieldCheck
{
    Task<FieldCheck.Result> JudgeAsync(string fieldKind, string? text, CancellationToken cancellationToken = default);
}
