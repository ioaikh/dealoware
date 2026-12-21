namespace Dealoware.Application.Negotiations.Dtos;

/// <summary>
/// T16 (E3.7): one entry of a negotiation's offer history, as a party reads it. The amount,
/// currency and terms are those of the offer at the time of the entry. When the operator has
/// since removed the offer, the entry stays, its terms withheld.
/// </summary>
public class OfferHistoryEntryResponse
{
    public Guid Id { get; set; }

    public Guid OfferId { get; set; }

    /// <summary>placed, countered, superseded, accepted, declined, withdrawn, cancelled, operator-correction or removed.</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>A party's ID, <c>engine</c> or <c>operator</c>.</summary>
    public string Actor { get; set; } = string.Empty;

    public decimal? Amount { get; set; }

    public string? Currency { get; set; }

    public string? Terms { get; set; }

    /// <summary>True when the offer was removed by the operator: its terms are not shown.</summary>
    public bool TermsWithheld { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
