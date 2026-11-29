namespace Dealoware.Domain.Artifacts;

/// <summary>
/// T11 (spec §5.4, §5.5): how the last of the words a search sends is matched on PostgreSQL.
/// Every other word is matched whole. The search function chooses it from the word typed last
/// and from which words the database ignores; the SQLite path matches every word as a run of
/// characters and does not read it (spec §5.7).
/// </summary>
public enum ListingSearchLastWord
{
    /// <summary>A whole word, like the others (<c>phraseto_tsquery('english', word)</c>).</summary>
    Whole,

    /// <summary>
    /// The start of a word, by the English rules (<c>to_tsquery('english', word || ':*')</c>):
    /// the word typed last, kept, of 3 characters or more (spec §5.5, rule 2).
    /// </summary>
    Start,

    /// <summary>
    /// The start of a word, taken as typed (<c>to_tsquery('simple', word || ':*')</c>): every
    /// typed word is ignored, and the last has 3 characters or more. It is the only word sent,
    /// and every match has rank 0 (spec §5.5, rule 5; §6.2).
    /// </summary>
    StartAsTyped
}
