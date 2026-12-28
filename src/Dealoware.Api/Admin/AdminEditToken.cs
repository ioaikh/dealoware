using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Settings;

namespace Dealoware.Api.Admin;

/// <summary>
/// The <c>ETag</c> of an admin detail read, and the <c>If-Match</c> an admin
/// write must send back (Spec §5: optimistic concurrency, stale write 409).
/// <para>
/// It names the one row and the state a change was prepared against: the
/// row's type and id, its <c>Version</c>, and with them the parts of the row
/// that a party's own action changes without moving <c>Version</c> (status,
/// the time of the last change, and the values the admin can overwrite). A
/// token of Version alone would still match after a party accepted an offer,
/// and the admin's cancel would then be saved over the acceptance.
/// </para>
/// <para>
/// A negotiation's token also covers its open offers (each one's id, status,
/// version and time): closing or expiring cancels them, so a close prepared
/// before a party placed, countered or accepted an offer must not go through.
/// </para>
/// <para>
/// The form is <c>"{version}-{16 hex digits}"</c>. The digits are a hash, so
/// the header carries no field value. It is a comparison value, not a secret.
/// </para>
/// </summary>
public static partial class AdminEditToken
{
    /// <summary>One open offer of a negotiation, as the negotiation's token covers it.</summary>
    public readonly record struct OpenOffer(Guid Id, OfferStatus Status, uint Version, DateTimeOffset? UpdatedAt);

    public static string For(Participant participant)
        => Build(
            "participant",
            participant.Id,
            participant.Version,
            participant.UpdatedAt,
            participant.DeletedAt,
            [participant.IsActive ? "1" : "0", participant.DisplayName]);

    /// <summary>Needs the artifact's subject entities loaded.</summary>
    public static string For(Artifact artifact)
    {
        var state = new List<string?> { artifact.OwnerParticipantId };
        // By id: the order rows come back in is not fixed.
        foreach (var entity in artifact.Entities.OrderBy(e => e.Id))
        {
            state.Add(entity.Id.ToString("N"));
            state.Add(entity.Name);
            state.Add(entity.Description);
        }

        return Build("artifact", artifact.Id, artifact.Version, artifact.UpdatedAt, artifact.DeletedAt, state);
    }

    /// <param name="openOffers">
    /// The negotiation's offers that are open and not soft-deleted: the ones
    /// closing or expiring it would cancel.
    /// </param>
    public static string For(Negotiation negotiation, IEnumerable<OpenOffer> openOffers)
    {
        var state = new List<string?> { Number((int)negotiation.Status), Instant(negotiation.EndsAt) };
        foreach (var offer in openOffers.OrderBy(o => o.Id))
        {
            state.Add(offer.Id.ToString("N"));
            state.Add(Number((int)offer.Status));
            state.Add(Number(offer.Version));
            state.Add(Instant(offer.UpdatedAt));
        }

        return Build("negotiation", negotiation.Id, negotiation.Version, negotiation.UpdatedAt, negotiation.DeletedAt, state);
    }

    public static string For(Negotiation negotiation, IEnumerable<Offer> openOffers)
        => For(negotiation, openOffers.Select(o => new OpenOffer(o.Id, o.Status, o.Version, o.UpdatedAt)));

    public static string For(Offer offer)
        => Build("offer", offer.Id, offer.Version, offer.UpdatedAt, offer.DeletedAt, [Number((int)offer.Status)]);

    /// <summary>
    /// An engine setting (T10 spec §8.3): its row, version, time of last
    /// change and value. Only the console changes a setting, and each change
    /// moves the version; the value is covered too, so a token can only match
    /// the state it was read in.
    /// </summary>
    public static string For(EngineSetting setting)
        => Build("engine-setting", setting.Id, setting.Version, setting.UpdatedAt, deletedAt: null, [setting.Key, setting.Value]);

    /// <summary>
    /// T63c (task document 2.5): a platform default strategy: its row, version, times, whether in
    /// use, and its type and texts. Only the console changes the row, and each change moves the
    /// version; the rest is covered too, so a token can only match the state it was read in. The
    /// texts enter the hash only, never the header.
    /// </summary>
    public static string For(Dealoware.Domain.Strategies.PlatformDefaultStrategy row)
        => Build(
            "platform-default",
            row.Id,
            row.Version,
            row.UpdatedAt,
            row.DeletedAt,
            [row.NegotiationType, row.InUse ? "1" : "0", row.Name, row.StrategyBody, row.AcceptedTermsJson,
                row.MaxRounds is { } rounds ? Number(rounds) : null, Number(row.EndsAfterMinutes), row.StricterAfterDeal ? "1" : "0"]);

    /// <summary>The listing a report is about, as the report's token covers it.</summary>
    public readonly record struct ReportedListing(Guid Id, uint Version, DateTimeOffset? DeletedAt, string OwnerSub);

    /// <summary>The person a suspension from a report would suspend, as the report's token covers them.</summary>
    public readonly record struct ReportedPerson(Guid Id, uint Version, bool IsActive, DateTimeOffset? DeletedAt);

    /// <summary>
    /// T24 (task document 3.8, "What the ETag covers"): a report and everything its actions act on:
    /// its ID, version and status; for a listing's report, the listing's version, removal and owner;
    /// and the version, state and removal of the person who would be suspended (the reported
    /// participant, or the listing's owner). Null: there is no such row.
    /// </summary>
    public static string For(Dealoware.Domain.Reports.Report report, ReportedListing? listing, ReportedPerson? person)
        => Build(
            "report",
            report.Id,
            report.Version,
            report.DecidedAt,
            deletedAt: null,
            [
                report.Status,
                listing?.Id.ToString("N"), listing is { } l ? Number(l.Version) : null, Instant(listing?.DeletedAt), listing?.OwnerSub,
                person?.Id.ToString("N"), person is { } p ? Number(p.Version) : null, Instant(person?.DeletedAt),
                person is { } q ? (q.IsActive ? "1" : "0") : null
            ]);

    /// <summary>
    /// T61 (task document 3.3): the chain of one kind of field: its row, version, time of last
    /// change, steps and end rule. A chain never stored has the token of its starting setup at
    /// version 0, so the first change of two at once is the one that is stored.
    /// </summary>
    public static string For(Dealoware.Domain.FieldChecks.FieldCheckChain chain)
        => Build("field-check-chain", chain.Id, chain.Version, chain.UpdatedAt, deletedAt: null, [chain.Kind, chain.Steps, chain.EndRule]);

    /// <summary>T61 (task document 2.7, 3.3): a proposed word: its row, version, state and what is proposed.</summary>
    public static string For(Dealoware.Domain.FieldChecks.FieldTermProposal proposal)
        => Build(
            "field-term-proposal",
            proposal.Id,
            proposal.Version,
            proposal.CreatedAt,
            deletedAt: null,
            [proposal.Kind, proposal.List, proposal.TermHash, proposal.State]);

    /// <summary>T23e (A5, task document 3.11): a row of the prohibited list: a category or a word, with its version, times and values.</summary>
    public static string For(Dealoware.Domain.Prohibited.ProhibitedEntry entry)
        => Build(
            "prohibited-entry",
            entry.Id,
            entry.Version,
            entry.UpdatedAt,
            entry.DeletedAt,
            [entry.Kind, entry.Text, entry.CategoryId?.ToString("N"), entry.Outcome]);

    /// <summary>The token as an <c>ETag</c> header value: a strong validator, in quotes.</summary>
    public static string ToHeader(string token) => $"\"{token}\"";

    public enum Presented
    {
        /// <summary>No <c>If-Match</c> at all: 428.</summary>
        Missing,

        /// <summary>An <c>If-Match</c> that is not one token of ours (<c>*</c>, a list, another shape): 400.</summary>
        Malformed,

        Ok
    }

    /// <summary>
    /// Reads the one token of an <c>If-Match</c>. <c>*</c> and lists are
    /// refused: a write must name the one state it was prepared against. A
    /// <c>W/</c> prefix is dropped, because a proxy that compresses a reply
    /// may add it to the <c>ETag</c> the page then sends back; the value is
    /// compared whole either way.
    /// </summary>
    public static Presented Read(HttpRequest request, out string token)
    {
        token = string.Empty;
        var values = request.Headers.IfMatch;
        if (values.Count == 0 || values.All(string.IsNullOrWhiteSpace))
            return Presented.Missing;
        if (values.Count != 1)
            return Presented.Malformed;

        var text = values[0]!.Trim();
        if (text.StartsWith("W/", StringComparison.Ordinal))
            text = text[2..];
        if (text.Length < 2 || text[0] != '"' || text[^1] != '"')
            return Presented.Malformed;

        text = text[1..^1];
        if (!Shape().IsMatch(text))
            return Presented.Malformed;

        token = text;
        return Presented.Ok;
    }

    public static bool Matches(string presented, string current)
        => string.Equals(presented, current, StringComparison.Ordinal);

    /// <param name="type">Which kind of row: with the id, it ties the token to one row.</param>
    private static string Build(
        string type,
        Guid id,
        uint version,
        DateTimeOffset? updatedAt,
        DateTimeOffset? deletedAt,
        IEnumerable<string?> state)
    {
        var text = new StringBuilder();
        Append(text, type);
        Append(text, id.ToString("N"));
        Append(text, Number(version));
        Append(text, Instant(updatedAt));
        Append(text, Instant(deletedAt));
        foreach (var part in state)
            Append(text, part);

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()));
        return $"{Number(version)}-{Convert.ToHexStringLower(hash.AsSpan(0, 8))}";
    }

    /// <summary>Each part with its length, so two parts never read as one; null is not the empty text.</summary>
    private static void Append(StringBuilder text, string? part)
    {
        if (part is null)
        {
            text.Append("-;");
            return;
        }

        text.Append(part.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(part).Append(';');
    }

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// To the microsecond: what PostgreSQL keeps of a time. A finer value would
    /// give one token before the row is stored and another after it is read back.
    /// </summary>
    private static string? Instant(DateTimeOffset? at)
        => at is null ? null : Number(at.Value.UtcTicks / 10);

    [GeneratedRegex("^[0-9]{1,10}-[0-9a-f]{16}$", RegexOptions.CultureInvariant)]
    private static partial Regex Shape();
}
