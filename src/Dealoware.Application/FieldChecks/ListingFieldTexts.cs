using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Domain.FieldChecks;

namespace Dealoware.Application.FieldChecks;

/// <summary>
/// T61 (task document 2.3, 2.5): the texts of a listing's create or edit, each with its kind and with
/// the name the validator gives its field. A create and an edit check every text, not only the
/// changed ones. A blank text is left out.
/// </summary>
public static class ListingFieldTexts
{
    /// <summary>
    /// Every string of <see cref="CreateArtifactRequest"/> by its path in the body, with its kind, or
    /// null for a field held to a fixed form or list by the validator. <c>FieldKindTests</c> fails
    /// when a new field is in the request and not here.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string?> KindOfField = new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        ["intent"] = FieldKinds.Intent,
        ["entities[].name"] = FieldKinds.Subject,
        ["entities[].description"] = FieldKinds.Description,
        ["entities[].facts[]"] = FieldKinds.Description,
        ["entities[].properties[].name"] = FieldKinds.Property,
        ["entities[].properties[].type"] = FieldKinds.Property,
        ["entities[].properties[].value"] = FieldKinds.Property,
        ["values[].currency"] = FieldKinds.Value,
        ["locations[]"] = FieldKinds.Location,
        ["location.city"] = FieldKinds.Location,
        ["location.state"] = null,
        ["location.zip"] = null,
        ["kind"] = null,
        ["category"] = null,
    };

    public static IReadOnlyList<CheckedText> Of(CreateArtifactRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var texts = new List<CheckedText>();

        var entities = request.Entities ?? [];
        for (var i = 0; i < entities.Count; i++)
        {
            var entity = entities[i];
            Add(FieldKinds.Subject, $"Entities[{i}]: Name", entity.Name);
            Add(FieldKinds.Description, $"Entities[{i}]: Description", entity.Description);
            var properties = entity.Properties ?? [];
            for (var j = 0; j < properties.Count; j++)
            {
                var property = $"Entities[{i}].Properties[{j}]: ";
                Add(FieldKinds.Property, property + "Name", properties[j].Name);
                Add(FieldKinds.Property, property + "Type", properties[j].Type);
                Add(FieldKinds.Property, property + "Value", properties[j].Value);
            }

            var facts = entity.Facts ?? [];
            for (var j = 0; j < facts.Count; j++)
                Add(FieldKinds.Description, $"Entities[{i}].Facts[{j}]", facts[j]);
        }

        Add(FieldKinds.Intent, "Intent", request.Intent);

        var values = request.Values ?? [];
        for (var i = 0; i < values.Count; i++)
            Add(FieldKinds.Value, $"Values[{i}]: Currency", values[i].Currency);

        var locations = request.Locations ?? [];
        for (var i = 0; i < locations.Count; i++)
            Add(FieldKinds.Location, $"Location[{i}]", locations[i]);
        Add(FieldKinds.Location, "Location city", request.Location?.City);

        return texts;

        void Add(string kind, string field, string? text)
        {
            if (!string.IsNullOrWhiteSpace(text))
                texts.Add(new CheckedText(kind, field, text));
        }
    }
}
