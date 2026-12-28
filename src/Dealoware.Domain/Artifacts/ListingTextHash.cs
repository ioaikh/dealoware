using System.Security.Cryptography;
using System.Text;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Prohibited;

namespace Dealoware.Domain.Artifacts;

/// <summary>
/// T23 (E1.6, task document 3.2, 3.7): one hash of a listing's checked texts, in the form in which the
/// prohibited list compares them (<see cref="ProhibitedForm"/>), each with its kind of field, in order.
/// So a listed word that moves to another field gives another hash, and a price, a time or the
/// listing's kind does not count.
/// <para>
/// The order is the listing's own, as <see cref="ListingContent"/> compares it: facts and free-text
/// locations as they are stored; entities, an entity's properties and the values, whose order the
/// database does not keep, sorted by their texts.
/// </para>
/// </summary>
public static class ListingTextHash
{
    public static string Of(ListingContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var text = new StringBuilder();
        foreach (var entity in Sorted(content.Entities.Select(OfEntity)))
            text.Append(entity);
        Add(text, FieldKinds.Intent, content.Intent);
        foreach (var value in Sorted(content.Values.Select(v => One(FieldKinds.Value, v.Currency))))
            text.Append(value);
        text.Append("locations").Append(content.Locations.Count).Append(';');
        foreach (var location in content.Locations)
            Add(text, FieldKinds.Location, location);
        Add(text, "city", content.LocationCity);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static string OfEntity(SubjectEntity entity)
    {
        var text = new StringBuilder();
        Add(text, FieldKinds.Subject, entity.Name);
        Add(text, FieldKinds.Description, entity.Description);
        foreach (var property in Sorted(entity.Properties.Select(p =>
                     One("property-name", p.Name) + One("property-type", p.Type) + One("property-value", p.Value))))
            text.Append(property);
        text.Append("facts").Append(entity.Facts.Count).Append(';');
        foreach (var fact in entity.Facts)
            Add(text, "fact", fact);
        return text.ToString();
    }

    private static IEnumerable<string> Sorted(IEnumerable<string> texts) => texts.Order(StringComparer.Ordinal);

    private static string One(string field, string? value)
    {
        var text = new StringBuilder();
        Add(text, field, value);
        return text.ToString();
    }

    /// <summary>The field, the length and the words, so that no two listings read the same.</summary>
    private static void Add(StringBuilder text, string field, string? value)
    {
        var words = ProhibitedForm.WordsOf(value ?? string.Empty);
        text.Append(field).Append(words.Length).Append(':').Append(words).Append(';');
    }
}
