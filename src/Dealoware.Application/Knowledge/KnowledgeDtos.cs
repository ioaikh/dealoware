using System.Text.Json.Serialization;
using Dealoware.Domain.Knowledge;

namespace Dealoware.Application.Knowledge;

/// <summary>T47 (task document 3.2): what a file is about: the caller's own participant file (no ID), a bot or a listing.</summary>
public sealed class KnowledgeSubjectResponse
{
    /// <summary><c>participant</c>, <c>bot</c> or <c>listing</c>.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The bot's or the listing's ID; left out for the participant's own file.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? Id { get; set; }

    public static KnowledgeSubjectResponse Of(string kind, Guid id)
        => new() { Kind = kind, Id = kind == KnowledgeSubjectKind.Participant ? null : id };
}

/// <summary>T47 (task document 3.2): the body of <c>PUT /knowledge/{subject}/{audience}</c>.</summary>
public sealed class KnowledgeWriteRequest
{
    /// <summary>The file's whole new text; may be empty, never left out.</summary>
    public string? Body { get; set; }

    /// <summary>The version the caller read: 0 for a file never written.</summary>
    public long? Version { get; set; }
}

/// <summary>T47 (task document 3.2): one of the caller's own files.</summary>
public sealed class KnowledgeFileResponse
{
    public KnowledgeSubjectResponse Subject { get; set; } = new();

    /// <summary><c>public</c> or <c>private</c>.</summary>
    public string Audience { get; set; } = string.Empty;

    /// <summary>The text as its owner wrote it; empty for a file never written.</summary>
    public string Body { get; set; } = string.Empty;

    /// <summary>The version a rewrite names; 0 for a file never written.</summary>
    public uint Version { get; set; }

    /// <summary>The body's length, counted as the limit is.</summary>
    public int Size { get; set; }

    public int Limit { get; set; } = KnowledgeText.MaxLength;

    /// <summary>Null for a file never written.</summary>
    public DateTimeOffset? UpdatedAt { get; set; }

    /// <summary>The file, or the empty one at version 0 when <paramref name="file"/> is null (never written).</summary>
    public static KnowledgeFileResponse Of(string subjectKind, Guid subjectId, string audience, KnowledgeFile? file)
        => new()
        {
            Subject = KnowledgeSubjectResponse.Of(subjectKind, subjectId),
            Audience = audience,
            Body = file?.Body ?? string.Empty,
            Version = file?.Version ?? 0,
            Size = file?.Body.Length ?? 0,
            UpdatedAt = file?.UpdatedAt
        };
}

/// <summary>T47 (task document 3.1): one written file in the caller's list, with no body.</summary>
public sealed class KnowledgeFileEntryResponse
{
    public KnowledgeSubjectResponse Subject { get; set; } = new();

    public string Audience { get; set; } = string.Empty;

    public uint Version { get; set; }

    public int Size { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>True for a cancelled bot's file; left out for every other.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Cancelled { get; set; }
}

/// <summary>T47 (task document 3.1): <c>GET /knowledge/files</c>.</summary>
public sealed class KnowledgeFileListResponse
{
    public IReadOnlyList<KnowledgeFileEntryResponse> Files { get; set; } = [];

    public string? NextCursor { get; set; }
}

/// <summary>T47 (task document 3.2): one change of a file, with the body after it.</summary>
public sealed class KnowledgeRevisionResponse
{
    public uint Version { get; set; }

    public string Body { get; set; } = string.Empty;

    /// <summary><c>owner</c>, <c>suggestion</c> or <c>assistant</c>.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary><c>participant</c>, <c>full</c> or <c>pass</c>; null for an assistant's addition made at once.</summary>
    public string? Via { get; set; }

    /// <summary>The suggesting bot, or the full bot whose key the owner wrote with.</summary>
    public Guid? BotId { get; set; }

    public Guid? SuggestionId { get; set; }

    public DateTimeOffset At { get; set; }

    public static KnowledgeRevisionResponse Of(KnowledgeRevision revision)
    {
        ArgumentNullException.ThrowIfNull(revision);
        return new KnowledgeRevisionResponse
        {
            Version = revision.Version,
            Body = revision.Body,
            Source = revision.Source,
            Via = revision.Via,
            BotId = revision.BotId,
            SuggestionId = revision.SuggestionId,
            At = revision.CreatedAt
        };
    }
}

/// <summary>T47 (task document 3.1): <c>GET /knowledge/{subject}/{audience}/history</c>.</summary>
public sealed class KnowledgeHistoryResponse
{
    public IReadOnlyList<KnowledgeRevisionResponse> Revisions { get; set; } = [];

    public string? NextCursor { get; set; }
}

/// <summary>T47 (task document 3.2): one of the caller's suggestions: what their assistant proposed for one of their files.</summary>
public sealed class KnowledgeSuggestionResponse
{
    public Guid Id { get; set; }

    public KnowledgeSubjectResponse Subject { get; set; } = new();

    /// <summary><c>public</c> or <c>private</c>.</summary>
    public string Audience { get; set; } = string.Empty;

    /// <summary>The lines the filter kept, in order.</summary>
    public IReadOnlyList<string> Lines { get; set; } = [];

    /// <summary><c>waiting</c>, <c>approved</c>, <c>rejected</c>, <c>added</c> or <c>ended</c>.</summary>
    public string Status { get; set; } = KnowledgeSuggestion.Waiting;

    /// <summary>The caller's own assistant bot that proposed them.</summary>
    public Guid BotId { get; set; }

    /// <summary>Whether that bot is cancelled now.</summary>
    public bool FromCancelledBot { get; set; }

    /// <summary>The negotiation the assistant named, if any.</summary>
    public Guid? NegotiationId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The time of the approval or the rejection; null for one that waits, ended or was added at once.</summary>
    public DateTimeOffset? DecidedAt { get; set; }

    /// <summary><c>participant</c>, <c>full</c> or <c>pass</c> once decided.</summary>
    public string? DecidedVia { get; set; }

    /// <summary>The full bot, when decided with a full bot key.</summary>
    public Guid? DecidedByBotId { get; set; }

    /// <summary>The suggestion with the status read now, which may be <c>ended</c>.</summary>
    public static KnowledgeSuggestionResponse Of(KnowledgeSuggestion suggestion, string status, bool fromCancelledBot)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        return new KnowledgeSuggestionResponse
        {
            Id = suggestion.Id,
            Subject = KnowledgeSubjectResponse.Of(suggestion.SubjectKind, suggestion.SubjectId),
            Audience = suggestion.Audience,
            Lines = suggestion.Lines.Split('\n'),
            Status = status,
            BotId = suggestion.BotId,
            FromCancelledBot = fromCancelledBot,
            NegotiationId = suggestion.NegotiationId,
            CreatedAt = suggestion.CreatedAt,
            DecidedAt = suggestion.DecidedAt,
            DecidedVia = suggestion.DecidedVia,
            DecidedByBotId = suggestion.DecidedByBotId
        };
    }
}

/// <summary>T47 (task document 3.1): <c>GET /knowledge/suggestions</c>.</summary>
public sealed class KnowledgeSuggestionListResponse
{
    /// <summary>The operator's setting: whether what an assistant adds to a private file waits for its owner (2.9).</summary>
    public bool PrivateAdditionsWait { get; set; }

    public IReadOnlyList<KnowledgeSuggestionResponse> Suggestions { get; set; } = [];

    public string? NextCursor { get; set; }
}

/// <summary>T47 (task document 3.1): the answer of an approval.</summary>
public sealed class KnowledgeApprovalResponse
{
    public KnowledgeSuggestionResponse Suggestion { get; set; } = new();

    /// <summary>
    /// The file as the approval wrote it; for a repeated approval the file as it is now, null when
    /// the caller no longer reaches it.
    /// </summary>
    public KnowledgeFileResponse? File { get; set; }
}

/// <summary>T47 (task document 3.1): the answer of a rejection.</summary>
public sealed class KnowledgeRejectionResponse
{
    public KnowledgeSuggestionResponse Suggestion { get; set; } = new();
}

/// <summary>
/// T47 (E9.5, task document 3.2): a public file as somebody other than its owner reads it: the text
/// alone, never whose it is. <see cref="Version"/> only on the caller's own listing.
/// </summary>
public sealed class PublicKnowledgeResponse
{
    public string Body { get; set; } = string.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public uint? Version { get; set; }
}

/// <summary>T47 (E9.5, task document 3.2): <c>GET /negotiations/{id}/knowledge</c>.</summary>
public sealed class NegotiationKnowledgeResponse
{
    /// <summary>The listing's public file; null when search does not show the caller the listing and it is not theirs.</summary>
    public PublicKnowledgeResponse? Listing { get; set; }

    /// <summary>The other participant's public file; null whenever there is no text to read, whatever the reason.</summary>
    public PublicKnowledgeResponse? OtherParty { get; set; }

    /// <summary>The public files of the other side's bots that moved at the doorway in this negotiation; empty whenever there is no text to read.</summary>
    public IReadOnlyList<PublicKnowledgeResponse> OtherBots { get; set; } = [];
}
