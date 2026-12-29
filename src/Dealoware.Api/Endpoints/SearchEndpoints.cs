using Dealoware.Api.Speed;
using System.Text.Json.Serialization;
using Dealoware.Api.Auth;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Artifacts.Mapping;
using Dealoware.Application.Search;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Auth;
using Microsoft.Extensions.Primitives;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// Discovery search, <c>GET /search/artifacts</c> (T11 spec §3).
///
/// SECURITY ARCHITECTURE:
/// This is a DISCOVERY surface, SEPARATE from the owner's own list (GET /artifacts).
///
/// 1. Sign-in REQUIRED, and checked before any parameter: no sign-in, or one that is not
///    valid → 401 with no body. Only <c>limit</c> is read before it, by the web framework.
/// 2. Who is shown (spec §4): only Active listings that are not removed, never the caller's
///    own, and never their owner.
/// 3. A result holds only the nine fields of <see cref="DiscoverableArtifactResponse"/>:
///    no owner, no login or contact email, no strategy, no secret, no searchable text.
/// 4. Query-plane filter: the words and every other value reach the database only as
///    parameters, and the match is made there, not by reading every listing.
/// 5. Refusals name a parameter, never a listing or a person. A search that reaches its
///    time limit is refused with 422 and writes one Warning line with no typed value in it.
///
/// The route reads the caller and the parameters; the one search function
/// (<see cref="ListingSearch"/>) does the rest.
/// </summary>
public static class SearchEndpoints
{
    public static void MapSearchEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/search");

        group.MapGet("/artifacts", SearchArtifacts)
            .WithName("SearchArtifacts")
            // T18 (task document §2.3): also counted as a search, per participant.
            .CountsAsSearch()
            .Produces(StatusCodes.Status429TooManyRequests)
            .Produces<SearchArtifactsResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status422UnprocessableEntity);

        // T28 (E2.1): not counted as a search: it reads one row by its ID.
        group.MapGet("/artifacts/{id:guid}", ReadArtifact)
            .WithName("ReadArtifactOfAnother")
            .Produces<ListingOfAnotherResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);
    }

    /// <summary>
    /// T28 (E2.1): one listing of somebody else. The caller may read one that a search would show
    /// them, and one they have a negotiation on, in any state of it, while the listing is neither
    /// removed nor on hold. Every other ID, the caller's own listing among them (its owner's read is
    /// <c>GET /artifacts/{id}</c>), gets the same 404 with no body. Its photos are given only while a
    /// search would show it (T23's rule). No answer says why a listing is not on offer.
    /// </summary>
    private static async Task<IResult> ReadArtifact(
        HttpContext context,
        Guid id,
        IArtifactRepository artifacts,
        INegotiationRepository negotiations,
        Photos.ListingPhotoAnswers photos,
        CancellationToken cancellationToken)
    {
        if ((await AuthHelper.GetCallerAsync(context, cancellationToken))?.Sub is not { Length: > 0 } sub)
            return Results.Unauthorized();

        if (await artifacts.GetForReaderAsync(id, sub, cancellationToken) is not { } read)
            return Results.NotFound();

        var (shown, count) = read.InSearch ? await photos.OfListingOrNullAsync(id, cancellationToken) : ([], 0);
        return Results.Ok(new ListingOfAnotherResponse(ArtifactMapper.ToDiscoverableResponse(read.Listing))
        {
            Cover = shown?.FirstOrDefault()?.Small.Url,
            PhotoCount = count,
            Photos = shown,
            CanNegotiate = read.InSearch,
            NegotiationId = await negotiations.FindLiveNegotiationAsync(id, sub, DateTimeOffset.UtcNow, cancellationToken)
        });
    }

    /// <summary>
    /// Search by words over the listings of others.
    ///
    /// Authentication: REQUIRED (401 if missing or not valid).
    /// Searched fields: each entity's name and description, each property's name and value,
    /// and the intent. Facts, a property's type and the free-text locations are not searched.
    /// Parameters: <c>q</c> (required), <c>limit</c>, <c>sort</c>, <c>cursor</c>, and the filters.
    /// Omitted from results: the owner, login and contact emails, strategies, secrets.
    /// </summary>
    private static async Task<IResult> SearchArtifacts(
        HttpContext context,
        int? limit,
        ListingSearch search,
        Photos.ListingPhotoAnswers photos,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
        {
            return Results.Unauthorized();
        }

        // Every parameter but limit is read from the query string, so that one given more
        // than once is its values joined with commas, as the framework reads q today (spec
        // §3.3, rule 2). Names are matched without regard to case. The filters are read here
        // and passed on.
        var query = context.Request.Query;
        var request = new ListingSearchRequest(
            Q: Read(query, "q"),
            Limit: limit,
            Sort: Read(query, "sort"),
            Cursor: Read(query, "cursor"),
            Intent: Read(query, "intent"),
            Category: Read(query, "category"),
            State: Read(query, "state"),
            City: Read(query, "city"),
            Zip: Read(query, "zip"),
            ValueUnit: Read(query, "valueUnit"),
            ValueMin: Read(query, "valueMin"),
            ValueMax: Read(query, "valueMax"),
            TimeFrom: Read(query, "timeFrom"),
            TimeTo: Read(query, "timeTo"));

        ListingSearchResult result;
        try
        {
            result = await search.SearchAsync(sub, request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller dropped the call: no answer, and no line (spec §10.2, rule 4).
            return Results.Empty;
        }

        switch (result.Outcome)
        {
            case ListingSearchOutcome.Refused:
                return Results.BadRequest(new { error = result.Error });

            case ListingSearchOutcome.TimeLimitReached:
                // The search function has written its one Warning line (spec §10.3).
                return Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        return Results.Ok(new SearchArtifactsResponse
        {
            Query = request.Q!,
            // T23 (E1.5): the page's covers and photo counts, by one more query.
            Results = await photos.WithCoversAsync(ArtifactMapper.ToDiscoverableResponseList(result.Listings), cancellationToken),
            TotalCount = result.Listings.Count,
            NextCursor = result.NextCursor
        });
    }

    private static string? Read(IQueryCollection query, string name)
        => query.TryGetValue(name, out StringValues values) ? values.ToString() : null;
}

/// <summary>
/// Response wrapper for artifact search results.
/// </summary>
public sealed record SearchArtifactsResponse
{
    /// <summary>
    /// The <c>q</c> parameter exactly as sent.
    /// </summary>
    public string Query { get; init; } = string.Empty;

    /// <summary>
    /// The listings of this page, in the order asked for (no private fields).
    /// </summary>
    public List<DiscoverableArtifactResponse> Results { get; init; } = new();

    /// <summary>
    /// The number of results on this page; not the number of listings that match.
    /// </summary>
    public int TotalCount { get; init; }

    /// <summary>
    /// T11 (spec §3.4): the cursor of the next page; null on the last. Always present.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? NextCursor { get; init; }
}
