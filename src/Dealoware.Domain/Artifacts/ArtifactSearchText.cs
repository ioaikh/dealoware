namespace Dealoware.Domain.Artifacts;

/// <summary>
/// T11 (spec §9.1): a listing's three searchable texts, kept on the listing's
/// own row as a second entity type of the <c>Artifacts</c> table (table
/// splitting). A listing loaded for a read does not select them; only the
/// refill pass reads them (spec §9.5). They are in no answer (spec §9.1,
/// rule 7).
/// <para>
/// The texts are written only through the tracked listing: the create adds
/// them with it, and the owner's edit and the refill update a tracked row,
/// never replace it. The operator's correction attaches a row keyed by the
/// listing's ID (<see cref="ForListing"/>) and sets only the names and the
/// descriptions, so that the properties text is never written there. A row
/// written by a release that does not know the columns holds null, read as
/// empty text (spec §9.1, rule 5).
/// </para>
/// </summary>
public sealed class ArtifactSearchText
{
    /// <summary>The listing's ID: the key of the shared row.</summary>
    public Guid Id { get; private set; }

    /// <summary>Weight A: the name of every entity (spec §9.1).</summary>
    public string? SearchNames { get; private set; }

    /// <summary>Weight B: the description of every entity that has one.</summary>
    public string? SearchDescriptions { get; private set; }

    /// <summary>Weight C: every property's name, one space and its value.</summary>
    public string? SearchProperties { get; private set; }

    private ArtifactSearchText() { }

    /// <summary>
    /// A row for the listing <paramref name="listingId"/> with no text, to be attached
    /// as one that exists. Only the texts then set on it are written.
    /// </summary>
    public static ArtifactSearchText ForListing(Guid listingId) => new() { Id = listingId };

    /// <summary>All three texts (the create, the owner's edit).</summary>
    internal void Set(ListingSearchTexts texts)
    {
        SearchNames = texts.Names;
        SearchDescriptions = texts.Descriptions;
        SearchProperties = texts.Properties;
    }

    /// <summary>
    /// The operator's correction (spec §9.3): the names and the descriptions, each made
    /// again from all of the listing's entities. The properties text is not touched.
    /// </summary>
    public void SetNamesAndDescriptions(IEnumerable<SubjectEntity> entities)
    {
        var (names, descriptions) = ListingSearchText.BuildNamesAndDescriptions(entities);
        SearchNames = names;
        SearchDescriptions = descriptions;
    }
}
