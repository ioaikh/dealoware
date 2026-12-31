using Dealoware.Api.Endpoints;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Domain.Negotiations;

namespace Dealoware.Api.Negotiations;

/// <summary>
/// T15 (E3.10), T67: one page of a party's negotiations, the newest start first, as
/// <c>GET /negotiations</c> and the doorway's <c>list_negotiations</c> both read it. A read only: the
/// end-time task expires negotiations past their end time (E3.9), not this list.
/// </summary>
public sealed class PartyNegotiationPages(INegotiationRepository negotiations)
{
    public const string BadStatus = "status is not a negotiation status.";

    /// <summary>The status a list is asked for; null text asks for every status.</summary>
    public static bool TryStatus(string? text, out NegotiationStatus? status)
    {
        status = null;
        if (text is null)
            return true;

        // A comma list (or a repeated status=, which arrives joined by a comma) would parse
        // as the bitwise OR of two values and name a third status: refused.
        if (text.Contains(',') || !Enum.TryParse<NegotiationStatus>(text, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
            return false;
        status = parsed;
        return true;
    }

    internal async Task<PartyListResponse<Negotiation>> PageAsync(
        string sub, NegotiationStatus? status, int limit, PartyListPlace? after, CancellationToken cancellationToken)
    {
        var rows = await negotiations.PageForPartyAsync(sub, status, limit + 1, after, cancellationToken);
        return PartyList.Page(rows, limit, n => new PartyListPlace(n.CreatedAt, n.Id), n => n);
    }
}
