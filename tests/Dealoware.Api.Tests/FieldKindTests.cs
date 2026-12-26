using System.Collections;
using System.Reflection;
using System.Text.Json.Serialization;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.FieldChecks;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Settings;
using Dealoware.Domain.Strategies;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-07 (E1.8, task document 2.3): every text a listing's create or edit can carry has a kind of
/// field, or is one held to a fixed form or list. A new string in <see cref="CreateArtifactRequest"/>
/// fails here until it is placed. With it: each text the check reads is named as the validator names
/// its field; and the row IDs the code fixes for settings, chains and built-in strategies differ
/// (3.1), so that no audit row points at two records.
/// </summary>
public class FieldKindTests
{
    [Fact]
    public void T61_07_EveryStringOfTheRequest_HasAKind_OrIsATypedField()
    {
        var paths = new List<string>();
        Walk(typeof(CreateArtifactRequest), string.Empty, paths);

        Assert.Equal(paths.Order(StringComparer.Ordinal), ListingFieldTexts.KindOfField.Keys.Order(StringComparer.Ordinal));
        Assert.All(ListingFieldTexts.KindOfField.Values, kind => Assert.True(kind is null || FieldKinds.IsKind(kind), kind));
        // Every kind is used by a listing.
        Assert.Equal(
            FieldKinds.All.Order(StringComparer.Ordinal),
            ListingFieldTexts.KindOfField.Values.OfType<string>().Distinct().Order(StringComparer.Ordinal));
    }

    /// <summary>The texts the check reads: exactly those with a kind, each once, with its kind and the validator's name.</summary>
    [Fact]
    public void T61_07_TheTextsOfARequest_AreExactlyThoseWithAKind_NamedAsTheValidatorNamesThem()
    {
        var request = new CreateArtifactRequest
        {
            Intent = "t-intent",
            Kind = "t-kind",
            Category = "t-category",
            Entities =
            [
                new() { Name = "t-name", Description = "t-description", Facts = ["t-fact"], Properties = [new() { Name = "t-pname", Type = "t-ptype", Value = "t-pvalue" }] },
                new() { Name = "t-name2", Description = " ", Facts = [""] }
            ],
            Values = [new() { Amount = 1m, Currency = "t-unit" }],
            Locations = ["t-place"],
            Location = new() { State = "t-state", City = "t-city", Zip = "t-zip" }
        };

        Assert.Equal(
            [
                new CheckedText(FieldKinds.Subject, "Entities[0]: Name", "t-name"),
                new CheckedText(FieldKinds.Description, "Entities[0]: Description", "t-description"),
                new CheckedText(FieldKinds.Property, "Entities[0].Properties[0]: Name", "t-pname"),
                new CheckedText(FieldKinds.Property, "Entities[0].Properties[0]: Type", "t-ptype"),
                new CheckedText(FieldKinds.Property, "Entities[0].Properties[0]: Value", "t-pvalue"),
                new CheckedText(FieldKinds.Description, "Entities[0].Facts[0]", "t-fact"),
                new CheckedText(FieldKinds.Subject, "Entities[1]: Name", "t-name2"),
                new CheckedText(FieldKinds.Intent, "Intent", "t-intent"),
                new CheckedText(FieldKinds.Value, "Values[0]: Currency", "t-unit"),
                new CheckedText(FieldKinds.Location, "Location[0]", "t-place"),
                new CheckedText(FieldKinds.Location, "Location city", "t-city"),
            ],
            ListingFieldTexts.Of(request));
        Assert.Empty(ListingFieldTexts.Of(new CreateArtifactRequest()));
    }

    [Fact]
    public void T61_07_TheKinds_AndTheOrderOfAnOutsideCall_AreTheSameSix()
    {
        Assert.Equal(6, FieldKinds.All.Count);
        Assert.Equal(FieldKinds.All.Order(StringComparer.Ordinal), FieldKinds.CallOrder.Order(StringComparer.Ordinal));
        Assert.Equal(
            [FieldKinds.Intent, FieldKinds.Subject, FieldKinds.Location, FieldKinds.Value, FieldKinds.Property, FieldKinds.Description],
            FieldKinds.CallOrder);
        Assert.False(FieldKinds.IsKind(FieldKinds.Every));
        Assert.True(FieldKinds.IsKindOrEvery(FieldKinds.Every));
        Assert.Equal(FieldKinds.All.Order(StringComparer.Ordinal), FieldCheckChain.RowIds.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void T61_24_EveryRowIdFixedInTheCode_IsADifferentOne()
    {
        var ids = new List<(string Name, Guid Id)>();
        ids.AddRange(FieldCheckSetting.RowIds.Select(r => (r.Key, r.Value)));
        ids.AddRange(FieldCheckChain.RowIds.Select(r => ("chain " + r.Key, r.Value)));
        ids.AddRange(PlatformDefaultBuiltIns.All.Select(b => ("built-in " + b.NegotiationType, b.Id)));
        // Every other row ID of the engine settings: a Guid field, or a map of them, of the settings' types.
        foreach (var type in typeof(EngineSetting).Assembly.GetTypes().Where(t => t.Namespace == typeof(EngineSetting).Namespace && t != typeof(FieldCheckSetting)))
        {
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (field.GetValue(null) is Guid id)
                    ids.Add(($"{type.Name}.{field.Name}", id));
                else if (field.GetValue(null) is IReadOnlyDictionary<string, Guid> map)
                    ids.AddRange(map.Select(r => ($"{type.Name}.{field.Name}[{r.Key}]", r.Value)));
            }
        }

        ids.AddRange(Dealoware.Domain.Speed.SpeedLimit.RowIds.Select(r => (r.Key, r.Value)));

        Assert.True(ids.Count > 20, $"Only {ids.Count} row IDs were found.");
        var twice = ids.GroupBy(i => i.Id).Where(g => g.Select(i => i.Name).Distinct().Count() > 1).ToList();
        Assert.True(twice.Count == 0, string.Join("; ", twice.Select(g => $"{g.Key}: {string.Join(", ", g.Select(i => i.Name))}")));
    }

    private static void Walk(Type type, string path, List<string> paths)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string))
        {
            paths.Add(path);
            return;
        }

        if (type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type))
        {
            Walk(type.IsArray ? type.GetElementType()! : type.GetGenericArguments().Single(), path + "[]", paths);
            return;
        }

        if (type.Assembly != typeof(CreateArtifactRequest).Assembly)
            return;
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.SetMethod is not null))
        {
            var name = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
                       ?? char.ToLowerInvariant(property.Name[0]) + property.Name[1..];
            Walk(property.PropertyType, path.Length == 0 ? name : path + "." + name, paths);
        }
    }
}
