using System.Text.Json.Serialization;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Participants;

namespace Dealoware.Api.Auth;

/// <summary>
/// T24 (E6.7, ADM-2, task document 3.2): the request's credential works, and its participant is
/// suspended: the only reason it has no caller. Put in the request's items by
/// <see cref="CallerCheck"/> and by <c>POST /auth/token</c>, read by
/// <see cref="SuspendedAnswerMiddleware"/>. A wrong, revoked or expired credential, and a deleted
/// participant, never make one, so nobody without a working credential learns of a suspension.
/// </summary>
/// <param name="Reason">
/// The operator's words, when the caller may read them: the person, as their own read under the
/// field policy. Null for their assistant (S6), and for a suspension with no reason stored.
/// </param>
public sealed record SuspensionNotice(string? Reason)
{
    public const string ItemKey = "Dealoware.SuspensionNotice";

    /// <summary>The <c>error</c> of a 401 whose only cause is the suspension.</summary>
    public const string Error = "This account is suspended.";

    public static SuspensionNotice Of(Participant participant, bool isAssistant, IFieldPolicy fieldPolicy)
        => new(ReasonFor(isAssistant ? FieldPrincipal.Agent(participant.Sub) : FieldPrincipal.User(participant.Sub), participant, fieldPolicy));

    /// <summary>The suspension's reason when <paramref name="principal"/> may read it, otherwise null.</summary>
    public static string? ReasonFor(FieldPrincipal principal, Participant participant, IFieldPolicy fieldPolicy)
        => fieldPolicy.Evaluate(
            principal, FieldClass.ParticipantSuspensionReason, FieldAction.Read, FieldResourceContext.ForSelfProfile(participant.Sub))
            ? participant.SuspensionReason
            : null;
}

/// <summary>An answer with <c>error</c> and, when there is one, the suspension's <c>reason</c> (T24).</summary>
public sealed record SuspendedAnswer(
    string Error,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason);

/// <summary>
/// T24 (E6.7, task document 3.2): right after the speed limit, which checks the caller. When the
/// answer is a 401 with nothing written, and the request's credential was refused only because its
/// participant is suspended, the body says so, with the reason when the caller may read it. The
/// status stays 401 (T18), and no endpoint changes. A 401 that names another cause (a
/// <c>WWW-Authenticate</c> header: a Platform route on a call that is not signed) stays as it is.
/// </summary>
public sealed class SuspendedAnswerMiddleware
{
    private readonly RequestDelegate _next;

    public SuspendedAnswerMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        await _next(context);

        if (context.Response.StatusCode != StatusCodes.Status401Unauthorized
            || context.Response.HasStarted
            || context.Response.Headers.WWWAuthenticate.Count > 0
            || context.Items.TryGetValue(SuspensionNotice.ItemKey, out var stored) is false
            || stored is not SuspensionNotice notice)
        {
            return;
        }

        await Results.Json(new SuspendedAnswer(SuspensionNotice.Error, notice.Reason), statusCode: StatusCodes.Status401Unauthorized)
            .ExecuteAsync(context);
    }
}
