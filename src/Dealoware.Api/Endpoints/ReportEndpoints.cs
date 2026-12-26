using System.Globalization;
using Dealoware.Api.Auth;
using Dealoware.Domain;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Reports;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T24 (E8.1, task document 3.7): <c>POST /reports</c>, a signed-in person's report of a listing or
/// of a participant, which waits in the operator's queue (<c>AdminReportEndpoints</c>).
/// <para>
/// The answer repeats neither the reason nor the target, and there is no route to read a report
/// outside the console. Nothing is sent to the reported person, and no answer to anyone else says
/// that a report exists. The route is not marked for the assistant doorway, so T20's gate refuses an
/// assistant key (403); a pass is the person themselves.
/// </para>
/// </summary>
public static class ReportEndpoints
{
    public const string OneTarget = "Send exactly one of listingId and participantId.";
    public const string ListingIdFault = "listingId must be the ID of a listing.";
    public const string ParticipantIdBlank = "participantId must not be blank.";
    public const string ReasonRequired = "reason is required.";
    public const string OwnListing = "You cannot report your own listing.";
    public const string Yourself = "You cannot report yourself.";

    public static readonly string ReasonTooLong =
        $"reason must be at most {Report.ReasonMax.ToString("N0", CultureInfo.InvariantCulture)} characters.";

    /// <summary>The 409 at the limit of open reports (settled point 11).</summary>
    public static readonly string TooMany = $"You have {Report.MostOpenPerReporter} reports waiting to be looked at.";

    /// <summary>The log category of the one line a report leaves.</summary>
    public const string LogCategory = "Dealoware.Api.Reports";

    public sealed record ReportRequest(string? ListingId, string? ParticipantId, string? Reason);

    public sealed record ReportResponse(Guid Id, string Status, DateTimeOffset CreatedAt);

    public static void MapReportEndpoints(this WebApplication app)
    {
        app.MapPost("/reports", CreateAsync)
            .WithTags("Reports")
            .WithName("CreateReport")
            .Produces<ReportResponse>(StatusCodes.Status201Created)
            .Produces<ReportResponse>(StatusCodes.Status200OK)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);
    }

    /// <summary>
    /// The checks, in this order: sign-in (401); the policy's Write on ReportReason (404); the body
    /// (400), yourself included. Then one transaction: the caller's participant row held while active
    /// (401), so two reports by one person come one after the other; the target, there and not
    /// removed (404); the caller's own listing (400); the same person's open report about the same
    /// target, answered again (200); the limit (409); the report stored (201).
    /// </summary>
    private static async Task<IResult> CreateAsync(
        HttpContext context,
        ReportRequest request,
        IReportRepository reports,
        IParticipantRepository participants,
        IArtifactRepository listings,
        IFieldPolicy fieldPolicy,
        IEngineUnitOfWork unitOfWork,
        TimeProvider clock,
        ILoggerFactory loggers,
        CancellationToken cancellationToken)
    {
        var sub = (await AuthHelper.GetCallerAsync(context, cancellationToken))?.Sub;
        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        if (!fieldPolicy.Evaluate(FieldPrincipal.User(sub), FieldClass.ReportReason, FieldAction.Write, FieldResourceContext.ForSelfProfile(sub)))
            return Results.NotFound();

        var (listingId, participantSub, reason, errors) = Read(request, sub);
        if (errors.Count > 0)
            return Faults(errors);

        IResult? refusal = null;
        Report? open = null;
        Report? made = null;
        await unitOfWork.ExecuteAsync(
            async ct =>
            {
                if (await participants.ClaimForNewListingAsync(sub, ct) != 1)
                {
                    // Suspended or removed since its credential was checked.
                    refusal = Results.Unauthorized();
                    return false;
                }

                string kind, subject;
                string? owner = null;
                if (listingId is { } listing)
                {
                    owner = (await listings.GetOwnerAndIntentAsync(listing, ct))?.OwnerParticipantId;
                    if (owner is null)
                    {
                        refusal = Results.NotFound();
                        return false;
                    }

                    if (string.Equals(owner, sub, StringComparison.Ordinal))
                    {
                        refusal = Faults([OwnListing]);
                        return false;
                    }

                    (kind, subject) = (Report.KindListing, listing.ToString("D"));
                }
                else
                {
                    if (await participants.GetBySubAsync(participantSub!, ct) is not { } participant)
                    {
                        refusal = Results.NotFound();
                        return false;
                    }

                    (kind, subject) = (Report.KindParticipant, participant.Sub);
                }

                open = await reports.FindOpenAsync(sub, kind, subject, ct);
                if (open is not null)
                    return false;

                if (await reports.CountOpenAsync(sub, ct) >= Report.MostOpenPerReporter)
                {
                    refusal = Results.Conflict(new { error = TooMany });
                    return false;
                }

                // Cut to what the database keeps, so a repeat's answer is this one, byte for byte.
                var now = StrategyRules.ToStoredInstant(clock.GetUtcNow());
                made = kind == Report.KindListing
                    ? Report.OfListing(sub, listingId!.Value, owner!, reason, now)
                    : Report.OfParticipant(sub, subject, reason, now);
                await reports.AddAsync(made, ct);
                return true;
            },
            cancellationToken);

        if (refusal is not null)
            return refusal;
        if (open is not null)
            return Results.Ok(ResponseOf(open));

        // Never the reason, the target nor who reported (task document 3.10).
        loggers.CreateLogger(LogCategory).LogInformation("Report {ReportId} of a {Kind} made", made!.Id, made.SubjectKind);
        // No Location: there is no route that reads it.
        return Results.Json(ResponseOf(made), statusCode: StatusCodes.Status201Created);
    }

    /// <summary>The body's faults, all together; and what it names when it has none.</summary>
    private static (Guid? ListingId, string? ParticipantSub, string Reason, List<string> Errors) Read(ReportRequest request, string callerSub)
    {
        var errors = new List<string>();
        Guid? listingId = null;
        if ((request.ListingId is null) == (request.ParticipantId is null))
            errors.Add(OneTarget);
        else if (request.ListingId is { } listing)
        {
            if (Guid.TryParse(listing, out var parsed))
                listingId = parsed;
            else
                errors.Add(ListingIdFault);
        }
        else if (string.IsNullOrWhiteSpace(request.ParticipantId))
            errors.Add(ParticipantIdBlank);
        else if (StoredText.HasNul(request.ParticipantId))
            errors.Add(StoredText.NulFault("participantId"));
        else if (string.Equals(request.ParticipantId, callerSub, StringComparison.Ordinal))
            errors.Add(Yourself);

        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason))
            errors.Add(ReasonRequired);
        else
        {
            if (reason.Length > Report.ReasonMax)
                errors.Add(ReasonTooLong);
            if (StoredText.HasNul(reason))
                errors.Add(StoredText.NulFault("reason"));
        }

        return (listingId, request.ParticipantId, reason ?? string.Empty, errors);
    }

    private static ReportResponse ResponseOf(Report report) => new(report.Id, report.Status, report.CreatedAt);

    private static IResult Faults(List<string> errors)
        => Results.ValidationProblem(new Dictionary<string, string[]> { { "errors", errors.ToArray() } });
}
