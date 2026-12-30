using System.Text;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Events;

namespace Dealoware.Api.Events;

/// <summary>
/// T17 (E7.2, E7.3, task document 2.3): the body of one event message, for one recipient. Built
/// once and signed once at expansion, then sent unchanged on every try. It holds IDs, the
/// recipient's own sub, who moved as seen by that recipient, and (question 5) the amount and
/// currency of every offer message (none when the offer has no amount) and the end time of the
/// warning: never the other party's sub, name, email or callback address, and never text a user
/// wrote.
/// <para>
/// T64 (E7.1): the mover's own copy of a move made at the assistant doorway also names, as
/// <c>botId</c>, the mover's assistant bot that made it. A bot's ID is the same in every
/// negotiation, so no copy to the other party holds it, nor any sign of an assistant (E7.3).
/// T30: the same holds for <c>fullBotId</c>, the recipient's own full bot through which they did
/// what the message tells; and <c>approval-needed</c> names, as <c>botId</c>, the assistant that asked.
/// </para>
/// <para>
/// The one exception is the deal message. It carries the signed deal as its exact text, with
/// its signature and key ID, because HLS E4.4 requires a fixed copy of what was agreed: the
/// parties, their contact emails, the listing's description and facts and the terms, all text
/// users wrote. It is written only after an accept, and goes only to the two parties' proved
/// callback addresses and to the Platform (task document 2.3, 2.8).
/// </para>
/// <para>
/// T49 (E10.2, T49 task document 2.6): the <c>deal-feedback</c> message carries its giver's own two
/// answers, a yes or no and a thumb. It goes to the giver and to the Platform for the giver, never
/// to the other party.
/// </para>
/// </summary>
public static class EventMessages
{
    public const string Kind = "dealoware.event";

    public const string ByYou = "you";
    public const string ByOtherParty = "other-party";
    public const string ByEngine = "engine";
    public const string ByOperator = "operator";

    /// <summary>The signed deal a <c>deal</c> message carries.</summary>
    public sealed record SignedDealText(string Body, string Signature, string KeyId);

    /// <summary>T49: the giver's own answers a <c>deal-feedback</c> message carries.</summary>
    public sealed record FeedbackAnswers(bool WentThrough, string Thumb);

    /// <summary>
    /// <c>by</c> for <paramref name="recipient"/>: the recipient's own sub is <c>you</c>; the
    /// other party of this negotiation is <c>other-party</c>; the operator stays <c>operator</c>;
    /// anything else, a sub that is not a party to this negotiation included, is <c>engine</c>.
    /// </summary>
    public static string By(EngineEvent engineEvent, string recipient, string? otherParty)
    {
        ArgumentNullException.ThrowIfNull(engineEvent);
        if (engineEvent.ActorKind == EngineEvent.ActorOperator)
            return ByOperator;
        if (engineEvent.ActorKind != EngineEvent.ActorParticipant || engineEvent.ActorSub is not { } sub)
            return ByEngine;
        if (string.Equals(sub, recipient, StringComparison.Ordinal))
            return ByYou;
        if (otherParty is not null && string.Equals(sub, otherParty, StringComparison.Ordinal))
            return ByOtherParty;
        return ByEngine;
    }

    /// <summary>The message body for <paramref name="recipient"/>.</summary>
    /// <param name="otherParty">The recipient's other party in the event's negotiation; null for a listing event.</param>
    /// <param name="deal">The signed deal, on a <c>deal</c> event.</param>
    /// <param name="feedback">T49: the giver's answers, on a <c>deal-feedback</c> event; null on any other, or when its row is missing (the message then goes without them).</param>
    public static string Build(
        Guid messageId, EngineEvent engineEvent, string recipient, string? otherParty, SignedDealText? deal, FeedbackAnswers? feedback = null)
    {
        ArgumentNullException.ThrowIfNull(engineEvent);
        ArgumentException.ThrowIfNullOrWhiteSpace(recipient);
        var by = By(engineEvent, recipient, otherParty);
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("kind", Kind);
            json.WriteString("id", messageId);
            json.WriteString("eventId", engineEvent.Id);
            json.WriteString("type", engineEvent.Type);
            json.WriteNumber("formatVersion", engineEvent.FormatVersion);
            json.WriteString("time", SignedDeal.Time(engineEvent.CreatedAt));
            json.WriteString("recipient", recipient);
            json.WriteString("by", by);
            // T64 (2.3): the mark, on the mover's own copy alone; every other copy is as before.
            if (by == ByYou && engineEvent.DoorwayBotId is { } bot)
                json.WriteString("botId", bot);
            // T30 (E7.1): the recipient's full bot, on the same terms.
            if (by == ByYou && engineEvent.FullBotId is { } fullBot)
                json.WriteString("fullBotId", fullBot);
            if (engineEvent.NegotiationId is { } negotiation)
                json.WriteString("negotiationId", negotiation);
            if (engineEvent.OfferId is { } offer)
                json.WriteString("offerId", offer);
            if (engineEvent.ReplacesOfferId is { } replaces)
                json.WriteString("replacesOfferId", replaces);
            if (engineEvent.ArtifactId is { } listing)
                json.WriteString("listingId", listing);
            if (engineEvent.Reason is { } reason)
                json.WriteString("reason", reason);
            if (engineEvent.EndsAt is { } endsAt)
                json.WriteString("endsAt", SignedDeal.Time(endsAt));
            if (engineEvent.Amount is { } amount && engineEvent.Currency is { } currency)
            {
                json.WriteNumber("amount", amount);
                json.WriteString("currency", currency);
            }

            if (engineEvent.Type == EngineEvent.Deal && deal is not null)
            {
                json.WriteString("deal", deal.Body);
                json.WriteString("dealSignature", deal.Signature);
                json.WriteString("dealKeyId", deal.KeyId);
            }

            if (engineEvent.Type == EngineEvent.DealFeedback && feedback is not null)
            {
                json.WriteBoolean("wentThrough", feedback.WentThrough);
                json.WriteString("thumb", feedback.Thumb);
            }

            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
