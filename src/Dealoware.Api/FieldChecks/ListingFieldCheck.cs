using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Domain.FieldChecks;

namespace Dealoware.Api.FieldChecks;

/// <summary>T61: every free-text field of a listing write, contact rules then the term list.</summary>
public static class ListingFieldCheck
{
    public static async Task<FieldCheck.Result> Run(IFieldCheck check, CreateArtifactRequest request, CancellationToken cancellationToken)
    {
        FieldCheck.Result held = FieldCheck.Result.Allowed();
        foreach (var (kind, text) in Texts(request))
        {
            var result = await check.JudgeAsync(kind, text, cancellationToken);
            if (result.Outcome == FieldCheck.Deny)
                return result;
            if (result.Outcome == FieldCheck.Hold)
                held = result;
        }
        return held;
    }

    private static IEnumerable<(string Kind, string? Text)> Texts(CreateArtifactRequest request)
    {
        yield return (FieldCheck.Intent, request.Intent);
        yield return (FieldCheck.Location, request.Location?.City);
        yield return (FieldCheck.Location, request.Location?.State);
        if (request.Locations is not null)
        {
            foreach (var location in request.Locations)
                yield return (FieldCheck.Location, location);
        }
        if (request.Entities is null)
            yield break;
        foreach (var entity in request.Entities)
        {
            yield return (FieldCheck.Subject, entity.Name);
            yield return (FieldCheck.Description, entity.Description);
            if (entity.Facts is not null)
            {
                foreach (var fact in entity.Facts)
                    yield return (FieldCheck.Description, fact);
            }
            if (entity.Properties is null)
                continue;
            foreach (var property in entity.Properties)
            {
                yield return (FieldCheck.Property, property.Name);
                yield return (FieldCheck.Property, property.Value);
            }
        }
    }
}
