using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Domain.Artifacts;

namespace Dealoware.Application.Artifacts.Mapping;

public static class ArtifactMapper
{
    public static Artifact ToDomain(CreateArtifactRequest request, string ownerParticipantId)
        => Artifact.Create(ownerParticipantId, ToContent(request));

    /// <summary>
    /// The content a create or an edit body gives, as the validator passed it
    /// (T10 spec §5.1, §5.11): the one path from request to listing that the
    /// create and the owner's edit share. Each call makes new content rows.
    /// </summary>
    public static ListingContent ToContent(CreateArtifactRequest request)
    {
        var entities = request.Entities!.Select(e => SubjectEntity.Create(
            e.Name ?? string.Empty,
            e.Description ?? string.Empty,
            e.Properties?.Select(p => EntityProperty.Create(
                p.Name ?? string.Empty,
                p.Type ?? string.Empty,
                p.Value ?? string.Empty)),
            e.Facts
        )).ToList();

        var values = request.Values?.Select(v => ArtifactValue.Create(
            v.Amount,
            v.Currency ?? string.Empty
        )).ToList();

        var timePeriods = request.TimePeriods?.Select(t => TimePeriod.Create(
            t.Start,
            t.End
        )).ToList();

        // T10 (spec §3): the request as the validator passed it, normalized.
        // An empty or all-space text is left out; left out takes the default.
        ListingKinds.TryParse(Given(request.Kind), out var kind);
        var category = ListingCategories.TryNormalize(Given(request.Category), out var key) ? key : null;
        var state = UsStates.TryNormalize(Given(request.Location?.State), out var code) ? code : null;

        return new ListingContent(
            entities,
            request.Intent ?? string.Empty,
            values,
            request.Locations,
            timePeriods,
            kind,
            category,
            state,
            Given(request.Location?.City)?.Trim(),
            Given(request.Location?.Zip));
    }

    /// <summary>T10 (spec §3.4): an empty or all-space text counts as left out.</summary>
    private static string? Given(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    /// <summary>
    /// The listing's answer to its owner, with its open hold when it has one and the owner may read
    /// it (T61, task document 2.6). No other reader gets this answer.
    /// </summary>
    public static ArtifactResponse ToResponse(Artifact artifact, ListingHold? openHold)
    {
        return new ArtifactResponse
        {
            Id = artifact.Id,
            OwnerParticipantId = artifact.OwnerParticipantId,
            Entities = artifact.Entities.Select(e => new SubjectEntityDto
            {
                Id = e.Id,
                Name = e.Name,
                Description = e.Description,
                Properties = e.Properties.Select(p => new PropertyDto
                {
                    Id = p.Id,
                    Name = p.Name,
                    Type = p.Type,
                    Value = p.Value
                }).ToList(),
                Facts = e.Facts.ToList()
            }).ToList(),
            Intent = artifact.Intent,
            Values = artifact.Values.Select(v => new ValueDto
            {
                Id = v.Id,
                Amount = v.Amount,
                Currency = v.Currency
            }).ToList(),
            Locations = artifact.Locations.ToList(),
            TimePeriods = artifact.TimePeriods.Select(t => new TimePeriodDto
            {
                Id = t.Id,
                Start = t.Start,
                End = t.End
            }).ToList(),
            CreatedAt = artifact.CreatedAt,
            Version = artifact.Version,
            ContentVersion = artifact.ContentVersion,
            Status = artifact.Status.ToString(),
            Kind = ListingKinds.NameOf(artifact.Kind),
            Category = artifact.Category,
            Location = artifact.LocationState is null
                ? null
                : new LocationDto
                {
                    State = artifact.LocationState,
                    City = artifact.LocationCity,
                    Zip = artifact.LocationZip
                },
            Hold = openHold is null ? null : ToHold(openHold)
        };
    }

    /// <summary>T61 (task document 2.6), T23 (task document 3.2): the open hold as the listing's owner reads it.</summary>
    private static ListingHoldDto ToHold(ListingHold hold)
    {
        var findings = hold.ReadFindings();
        return new ListingHoldDto
        {
            Source = hold.Source,
            Field = hold.Field,
            Reason = OwnerReason(hold.Source, hold.Reason),
            Since = hold.HeldAt,
            Findings = findings.Entries.Select(e => new ListingFindingDto
            {
                Source = e.Source,
                Field = e.Field,
                Reason = OwnerReason(e.Source, e.Reason),
                Word = e.Word,
                PhotoId = e.PhotoId
            }).ToList(),
            FindingsLeftOut = findings.LeftOut
        };
    }

    /// <summary>The field check's codes are the operator's; a listed word and a photo's reason are the owner's to read.</summary>
    private static string OwnerReason(string source, string reason)
        => source is ListingHold.SourceProhibitedList or ListingHold.SourcePhotoCheck ? reason : ListingHold.OwnerReasonNotSure;

    public static List<ArtifactResponse> ToResponseList(
        IEnumerable<Artifact> artifacts,
        IReadOnlyDictionary<Guid, ListingHold> openHolds)
    {
        ArgumentNullException.ThrowIfNull(openHolds);
        return artifacts.Select(a => ToResponse(a, openHolds.GetValueOrDefault(a.Id))).ToList();
    }

    /// <summary>
    /// Maps an Artifact to a discovery-safe response.
    /// SECURITY: Intentionally omits OwnerParticipantId, entity IDs, value IDs, etc.
    /// to prevent inventory enumeration and ownership correlation.
    /// </summary>
    public static DiscoverableArtifactResponse ToDiscoverableResponse(Artifact artifact)
    {
        return new DiscoverableArtifactResponse
        {
            Id = artifact.Id,
            Entities = artifact.Entities.Select(e => new DiscoverableSubjectEntityDto
            {
                Name = e.Name,
                Description = e.Description,
                Properties = e.Properties.Select(p => new DiscoverablePropertyDto
                {
                    Name = p.Name,
                    Type = p.Type,
                    Value = p.Value
                }).ToList(),
                Facts = e.Facts.ToList()
            }).ToList(),
            Intent = artifact.Intent,
            Values = artifact.Values.Select(v => new DiscoverableValueDto
            {
                Amount = v.Amount,
                Currency = v.Currency
            }).ToList(),
            Locations = artifact.Locations.ToList(),
            TimePeriods = artifact.TimePeriods.Select(t => new DiscoverableTimePeriodDto
            {
                Start = t.Start,
                End = t.End
            }).ToList(),
            CreatedAt = artifact.CreatedAt
        };
    }

    /// <summary>
    /// Maps a list of Artifacts to discovery-safe responses.
    /// </summary>
    public static List<DiscoverableArtifactResponse> ToDiscoverableResponseList(IEnumerable<Artifact> artifacts)
    {
        return artifacts.Select(ToDiscoverableResponse).ToList();
    }
}
