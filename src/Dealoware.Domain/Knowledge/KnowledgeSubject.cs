namespace Dealoware.Domain.Knowledge;

/// <summary>T47 (E9.1, task document 2.2): what a knowledge file is about.</summary>
public static class KnowledgeSubjectKind
{
    /// <summary>A person's own file; the subject's ID is the participant's.</summary>
    public const string Participant = "participant";

    /// <summary>A bot's file, keyed by the bot, so it stays when its key is replaced.</summary>
    public const string Bot = "bot";

    public const string Listing = "listing";

    /// <summary>The longest kind stored.</summary>
    public const int Max = 12;

    public static readonly IReadOnlyList<string> All = [Participant, Bot, Listing];

    public static bool IsKnown(string? kind) => kind is Participant or Bot or Listing;
}

/// <summary>T47 (E9.1, E9.2, task document 2.3): who a knowledge file is for.</summary>
public static class KnowledgeAudience
{
    /// <summary>Field class <c>KnowledgePublic</c>.</summary>
    public const string Public = "public";

    /// <summary>Its owner and the owner's own assistant alone: field class <c>KnowledgePrivate</c>.</summary>
    public const string Private = "private";

    /// <summary>The longest audience stored.</summary>
    public const int Max = 8;

    public static readonly IReadOnlyList<string> All = [Public, Private];

    public static bool IsKnown(string? audience) => audience is Public or Private;
}

/// <summary>T47: the check the entities share before a row is made.</summary>
internal static class KnowledgeTarget
{
    public static void Check(Guid participantId, string subjectKind, Guid subjectId, string audience)
    {
        if (participantId == Guid.Empty)
            throw new ArgumentException("Knowledge names the participant who owns it.", nameof(participantId));
        if (!KnowledgeSubjectKind.IsKnown(subjectKind))
            throw new ArgumentException("The subject is a participant, a bot or a listing.", nameof(subjectKind));
        if (subjectId == Guid.Empty)
            throw new ArgumentException("Knowledge names its subject.", nameof(subjectId));
        if (!KnowledgeAudience.IsKnown(audience))
            throw new ArgumentException("The audience is public or private.", nameof(audience));
        // A person's own file is about that person and no one else.
        if (subjectKind == KnowledgeSubjectKind.Participant && subjectId != participantId)
            throw new ArgumentException("A participant's file is about its owner.", nameof(subjectId));
    }
}
