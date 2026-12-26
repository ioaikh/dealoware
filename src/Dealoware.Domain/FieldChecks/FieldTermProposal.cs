using System.Security.Cryptography;
using System.Text;

namespace Dealoware.Domain.FieldChecks;

/// <summary>
/// T61 (E1.8, A6, PRD decision 88, task document 2.7, 3.1): a word the AI model proposed for a term
/// list. It does nothing until the operator approves it. A word is proposed once for a kind: the
/// hash of its matching form is kept with every proposal, so a rejected one, which loses its word,
/// is still not proposed again.
/// </summary>
public sealed class FieldTermProposal
{
    public const string TableName = "FieldTermProposals";

    /// <summary>The unique index on the kind and the word's hash.</summary>
    public const string TermIndexName = "IX_FieldTermProposals_Kind_TermHash";

    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Rejected = "rejected";

    public const int MaxStateLength = 20;
    public const int TermHashLength = 64;

    /// <summary>The most proposals that wait at once; past it a new one is dropped.</summary>
    public const int MaxPending = 200;

    public Guid Id { get; private set; }

    /// <summary>One of <see cref="FieldKinds.All"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>The list the word was proposed for.</summary>
    public string List { get; private set; } = string.Empty;

    /// <summary>The word in its matching form; null once rejected.</summary>
    public string? Term { get; private set; }

    /// <summary>SHA-256 of the word's matching form, lower-case hexadecimal.</summary>
    public string TermHash { get; private set; } = string.Empty;

    /// <summary>The adapter that proposed it (<see cref="FieldCheckAdapters"/>).</summary>
    public string Adapter { get; private set; } = string.Empty;

    public string State { get; private set; } = Pending;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    /// <summary>Concurrency token; the decision moves it.</summary>
    public uint Version { get; private set; }

    private FieldTermProposal() { }

    public static FieldTermProposal Propose(string kind, string list, string text, string adapter, DateTimeOffset now)
    {
        if (!FieldKinds.IsKind(kind))
            throw new ArgumentException("Not a kind of field.", nameof(kind));
        if (!FieldTermLists.IsList(list))
            throw new ArgumentException("Not a term list.", nameof(list));
        if (!FieldCheckTerm.IsTerm(text))
            throw new ArgumentException("A term has 1 to 100 letters, digits and single spaces.", nameof(text));
        if (!FieldCheckAdapters.IsOutside(adapter))
            throw new ArgumentException("Not an outside adapter.", nameof(adapter));

        var term = FieldTextMatcher.MatchingForm(text);
        return new FieldTermProposal
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            List = list,
            Term = term,
            TermHash = HashOf(term),
            Adapter = adapter,
            CreatedAt = now.ToUniversalTime()
        };
    }

    /// <summary>The operator approves: true once, from pending. The caller adds the entry in the same transaction.</summary>
    public bool Approve(DateTimeOffset now) => Decide(Approved, now);

    /// <summary>The operator rejects: true once, from pending. The word goes; its hash stays.</summary>
    public bool Reject(DateTimeOffset now)
    {
        if (!Decide(Rejected, now))
            return false;
        Term = null;
        return true;
    }

    private bool Decide(string state, DateTimeOffset now)
    {
        if (State != Pending)
            return false;
        State = state;
        DecidedAt = now.ToUniversalTime();
        Version++;
        return true;
    }

    /// <summary>The hash of a word, put in its matching form first.</summary>
    public static string HashOf(string text)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FieldTextMatcher.MatchingForm(text))));
}
