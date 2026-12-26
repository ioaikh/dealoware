using Dealoware.Application.FieldChecks;
using Dealoware.Domain.FieldChecks;

namespace Dealoware.Infrastructure.FieldChecks;

/// <summary>
/// T61 (E1.8, task document 2.4): one company's service, asked once about a list of texts, with no
/// limit, count or pause of its own: those are <see cref="OutsideFieldCheck"/>'s. The accuracy test
/// (<c>tools/Dealoware.FieldCheckTest</c>) runs the same class, so it measures what the engine does.
/// </summary>
public interface IFieldCheckProvider
{
    /// <summary><see cref="FieldCheckAdapters.Jev"/> or <see cref="FieldCheckAdapters.Model"/>.</summary>
    string Name { get; }

    /// <summary>
    /// Sends the texts once and reads the answer. Throws <see cref="FieldCheckProviderException"/>
    /// when the service fails: an answer that is no success, or one that cannot be read. There is no
    /// second try.
    /// </summary>
    Task<ProviderAnswer> AskAsync(IReadOnlyList<OutsideFieldText> texts, bool askAboutContactDetails, CancellationToken cancellationToken);
}

/// <summary>What a service answered to one call.</summary>
/// <param name="Findings">One for each text, in the call's order.</param>
/// <param name="Model">The model name the service reports, in a safe form (<see cref="ServiceNames"/>).</param>
/// <param name="InputTokens">The tokens sent, as the service counts them.</param>
/// <param name="OutputTokens">The tokens answered, as the service counts them.</param>
/// <param name="Outcome"><see cref="Answered"/>, or why a working service gave no answer (a model's stop reason).</param>
/// <param name="Proposal">At most one word for the operator's queue.</param>
public sealed record ProviderAnswer(
    IReadOnlyList<FieldFinding> Findings,
    string Model,
    long InputTokens,
    long OutputTokens,
    string Outcome = ProviderAnswer.Answered,
    ProposedWord? Proposal = null)
{
    public const string Answered = "answered";
}

/// <summary>
/// A failure of the service. <see cref="Failure"/> is one of the engine's own short codes
/// (<c>http-429</c>, <c>not-readable</c>, <c>other-model:...</c>), safe to log: it never holds what
/// was sent or what was answered.
/// </summary>
public sealed class FieldCheckProviderException(string failure, Exception? inner = null)
    : Exception("The field check service failed: " + failure, inner)
{
    /// <summary>The answer was not in the form the service documents.</summary>
    public const string NotReadable = "not-readable";

    public string Failure { get; } = failure;

    public static FieldCheckProviderException OfStatus(int status) => new($"http-{status}");
}
