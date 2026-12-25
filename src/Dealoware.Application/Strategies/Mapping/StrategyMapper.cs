using Dealoware.Application.Strategies.Dtos;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Strategies;

namespace Dealoware.Application.Strategies.Mapping;

/// <summary>
/// Maps Strategy domain entities to response DTOs with field ACL projection.
/// </summary>
public static class StrategyMapper
{
    /// <summary>
    /// Maps a Strategy to a StrategyResponse with field ACL projection.
    /// StrategyBody is only included if the principal has Read access; T21: the guardrails only
    /// with Read on StrategyGuardrails, and the copies only with Read on StrategyAttachment.
    /// T63b: <c>isDefault</c> (whether <paramref name="markedDefault"/>, the owner's mark, names
    /// it) only with Read on StrategyDefaults.
    /// </summary>
    public static StrategyResponse ToResponse(
        Strategy strategy,
        FieldPrincipal principal,
        IFieldPolicy fieldPolicy,
        IReadOnlyList<StrategyCopyLinkResponse>? copies = null,
        Guid? markedDefault = null)
        => Fill(new StrategyResponse(), strategy, principal, fieldPolicy, copies, markedDefault);

    /// <summary>
    /// T62c (task document 2.5, 3.2): a new original saved from a copy, as its save answers it:
    /// <see cref="ToResponse"/>'s shape (its <c>copies</c> empty), plus <c>savedFrom</c>.
    /// </summary>
    public static StrategyTemplateResponse ToTemplateResponse(
        Strategy strategy,
        FieldPrincipal principal,
        IFieldPolicy fieldPolicy,
        Guid copyId,
        bool endsAfterClamped)
    {
        // A new original: never the one marked.
        var response = Fill(new StrategyTemplateResponse(), strategy, principal, fieldPolicy, null, null);
        response.SavedFrom = new StrategySavedFromResponse { CopyId = copyId, EndsAfterClamped = endsAfterClamped };
        return response;
    }

    private static T Fill<T>(
        T response,
        Strategy strategy,
        FieldPrincipal principal,
        IFieldPolicy fieldPolicy,
        IReadOnlyList<StrategyCopyLinkResponse>? copies,
        Guid? markedDefault)
        where T : StrategyResponse
    {
        var resourceContext = FieldResourceContext.ForSelfProfile(strategy.OwnerParticipantId);

        var canReadStrategyBody = fieldPolicy.Evaluate(
            principal, FieldClass.StrategyBody, FieldAction.Read, resourceContext);
        var canReadGuardrails = fieldPolicy.Evaluate(
            principal, FieldClass.StrategyGuardrails, FieldAction.Read, resourceContext);
        var canReadCopies = fieldPolicy.Evaluate(
            principal, FieldClass.StrategyAttachment, FieldAction.Read, resourceContext);
        var canReadMark = fieldPolicy.Evaluate(
            principal, FieldClass.StrategyDefaults, FieldAction.Read, resourceContext);

        response.Id = strategy.Id;
        response.OwnerParticipantId = strategy.OwnerParticipantId;
        response.Name = strategy.Name;
        response.StrategyBody = canReadStrategyBody ? strategy.StrategyBody : null;
        response.IncludesStrategyBody = canReadStrategyBody;
        response.CreatedAt = strategy.CreatedAt;
        response.UpdatedAt = strategy.UpdatedAt;
        response.Version = strategy.Version;
        response.Guardrails = canReadGuardrails ? ToOriginalDto(strategy) : null;
        response.Copies = canReadCopies ? (copies ?? []).ToList() : null;
        response.IsDefault = canReadMark ? markedDefault == strategy.Id : null;
        return response;
    }

    /// <summary>
    /// T21b (task document 3.2, 3.6): a copy as the target routes answer it, or null where the
    /// caller may not read a copy as such (StrategyAttachment, which also covers its name). Its
    /// body only with Read on StrategyBody, its guardrails only with Read on StrategyGuardrails.
    /// </summary>
    public static StrategyCopyResponse? ToCopyResponse(
        StrategyCopyView? view,
        FieldPrincipal principal,
        IFieldPolicy fieldPolicy)
    {
        if (view is null)
            return null;

        var copy = view.Copy;
        var resourceContext = FieldResourceContext.ForSelfProfile(copy.OwnerParticipantId);
        if (!fieldPolicy.Evaluate(principal, FieldClass.StrategyAttachment, FieldAction.Read, resourceContext))
            return null;

        var canReadStrategyBody = fieldPolicy.Evaluate(
            principal, FieldClass.StrategyBody, FieldAction.Read, resourceContext);
        var canReadGuardrails = fieldPolicy.Evaluate(
            principal, FieldClass.StrategyGuardrails, FieldAction.Read, resourceContext);

        return new StrategyCopyResponse
        {
            CopyId = copy.Id,
            Name = copy.Name,
            StrategyBody = canReadStrategyBody ? copy.StrategyBody : null,
            IncludesStrategyBody = canReadStrategyBody,
            Version = copy.Version,
            AttachedAt = copy.AttachedAt,
            UpdatedAt = copy.UpdatedAt,
            CopiedFrom = new StrategyCopiedFromResponse
            {
                StrategyId = copy.SourceStrategyId,
                Version = copy.SourceVersion,
                State = StateName(view.State),
                ListingCopyId = copy.SourceCopyId,
                Default = ToDefaultResponse(copy)
            },
            Guardrails = canReadGuardrails ? ToCopyDto(copy) : null
        };
    }

    /// <summary>
    /// T62 (task document 3.2): a copy's guardrails, with a listing copy's duration when it has one.
    /// T63d (task document 2.8, 3.2): and <c>notSet</c>, the parameters not set that count
    /// (<see cref="NotSetInForce"/>).
    /// </summary>
    public static StrategyCopyGuardrailsDto ToCopyDto(AttachedStrategy copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        var dto = Fill(new StrategyCopyGuardrailsDto(), copy.Guardrails);
        dto.EndsAfterMinutes = copy.EndsAfterMinutes;
        dto.NotSet = StrategyParameters.NotSetNamesOf(NotSetInForce(copy));
        return dto;
    }

    /// <summary>
    /// T63d (task document 2.11, 3.2): <c>copiedFrom.default</c>: <c>own</c>, or <c>platform</c>
    /// with the type it was chosen for; null for a copy that is not a default copy.
    /// </summary>
    public static StrategyCopyDefaultResponse? ToDefaultResponse(AttachedStrategy copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        return copy.DefaultKind switch
        {
            StrategyDefaultKind.Own => new StrategyCopyDefaultResponse { Kind = OwnDefault },
            StrategyDefaultKind.Platform => new StrategyCopyDefaultResponse { Kind = PlatformDefault, Type = copy.DefaultType },
            _ => null
        };
    }

    /// <summary>T63d (task document 2.11, 3.2): the word of a copy of the side's own default.</summary>
    public const string OwnDefault = "own";

    /// <summary>T63d (task document 2.11, 3.2): the word of a copy of a platform default.</summary>
    public const string PlatformDefault = "platform";

    /// <summary>T63d (task document 2.11, 3.2): <c>own</c> or <c>platform</c>; null for a copy that is not a default copy.</summary>
    public static string? DefaultKindName(StrategyDefaultKind kind) => kind switch
    {
        StrategyDefaultKind.Own => OwnDefault,
        StrategyDefaultKind.Platform => PlatformDefault,
        _ => null
    };

    /// <summary>
    /// T63d (task document 2.8): the bits of the copy's <see cref="AttachedStrategy.NotSet"/> that
    /// count, each only while its value column is null (the end time's: the date and a listing
    /// copy's duration): a value present is set, whatever the bit. What the copy's answers and
    /// <c>get_strategy</c> name as not set.
    /// </summary>
    public static int NotSetInForce(AttachedStrategy copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        return copy.NotSet
               & ((copy.LatestEndAt is null && copy.EndsAfterMinutes is null ? StrategyParameters.EndTimeBit : 0)
                  | (copy.LowestValue is null ? StrategyParameters.LowestValueBit : 0)
                  | (copy.HighestValue is null ? StrategyParameters.HighestValueBit : 0));
    }

    /// <summary>
    /// T62 (task document 3.2): an original's guardrails as its answers carry them: the end time's
    /// default as a duration and the "no limit" defaults in place of the date.
    /// </summary>
    public static StrategyOriginalGuardrailsDto ToOriginalDto(Strategy strategy)
    {
        ArgumentNullException.ThrowIfNull(strategy);
        return new StrategyOriginalGuardrailsDto
        {
            LowestValue = strategy.LowestValue is { } lowest ? StrategyRules.TwoPlaces(lowest) : null,
            HighestValue = strategy.HighestValue is { } highest ? StrategyRules.TwoPlaces(highest) : null,
            Currency = strategy.Currency,
            MaxRounds = strategy.MaxRounds,
            EndsAfterMinutes = strategy.EndsAfterMinutes,
            NoLimit = StrategyParameters.NamesOf(strategy.NoLimitDefaults),
            AcceptNeedsOwner = strategy.AcceptNeedsOwner,
            AcceptedTerms = AcceptedTerms.FromStored(strategy.AcceptedTermsJson).Entries.ToList(),
            StricterAfterDeal = strategy.StricterAfterDeal
        };
    }

    /// <summary>
    /// T62 (task document 2.15, 3.2): the caller's profile defaults (FieldClass StrategyDefaults),
    /// or the empty set when none is saved.
    /// </summary>
    public static StrategyDefaultsResponse ToDefaultsResponse(ParticipantStrategyDefaults? defaults)
        => defaults is null
            ? new StrategyDefaultsResponse()
            : new StrategyDefaultsResponse
            {
                EndsAfterMinutes = defaults.EndsAfterMinutes,
                LowestValue = defaults.LowestValue is { } lowest ? StrategyRules.TwoPlaces(lowest) : null,
                HighestValue = defaults.HighestValue is { } highest ? StrategyRules.TwoPlaces(highest) : null,
                Currency = defaults.Currency,
                NoLimit = StrategyParameters.NamesOf(defaults.NoLimit),
                Version = defaults.Version,
                UpdatedAt = defaults.UpdatedAt
            };

    /// <summary>T62: an assignment's parameters as the checks take them; null when the member was left out.</summary>
    public static StrategyParametersInput? ToInput(StrategyParametersDto? dto)
        => dto is null
            ? null
            : new StrategyParametersInput(dto.EndsAfterMinutes, dto.LatestEndAt, dto.LowestValue, dto.HighestValue, dto.Currency, dto.NoLimit);

    /// <summary>T62: the profile defaults sent, as an original's four defaults are checked.</summary>
    public static StrategyGuardrailsInput ToInput(StrategyDefaultsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new StrategyGuardrailsInput(
            LowestValue: request.LowestValue,
            HighestValue: request.HighestValue,
            Currency: request.Currency,
            LatestEndAt: request.LatestEndAt,
            EndsAfterMinutes: request.EndsAfterMinutes,
            NoLimit: request.NoLimit);
    }

    /// <summary>
    /// T21c (task document 2.5, 3.2): the copy that applies to the caller's side, or null when
    /// none does or the caller may not read a copy as such (StrategyAttachment), as for
    /// <c>attached</c>.
    /// </summary>
    public static StrategyAppliesResponse? ToAppliesResponse(
        AppliedStrategy? applied,
        FieldPrincipal principal,
        IFieldPolicy fieldPolicy)
    {
        if (applied is null)
            return null;

        var resourceContext = FieldResourceContext.ForSelfProfile(applied.Copy.OwnerParticipantId);
        if (!fieldPolicy.Evaluate(principal, FieldClass.StrategyAttachment, FieldAction.Read, resourceContext))
            return null;

        return new StrategyAppliesResponse
        {
            CopyId = applied.Copy.Id,
            From = applied.From == StrategyTargetKind.Negotiation ? "negotiation" : "listing"
        };
    }

    /// <summary>T21b (task document 3.2): <c>same</c>, <c>changed</c> or <c>deleted</c>.</summary>
    public static string StateName(CopiedFromState state) => state switch
    {
        CopiedFromState.Same => "same",
        CopiedFromState.Changed => "changed",
        CopiedFromState.Deleted => "deleted",
        _ => throw new ArgumentOutOfRangeException(nameof(state))
    };

    /// <summary>T21b (task document 3.2): one live copy as its original's <c>copies</c> lists it.</summary>
    public static StrategyCopyLinkResponse ToCopyLink(AttachedStrategy copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        return new StrategyCopyLinkResponse
        {
            CopyId = copy.Id,
            ListingId = copy.TargetKind == StrategyTargetKind.Listing ? copy.TargetId : null,
            NegotiationId = copy.TargetKind == StrategyTargetKind.Negotiation ? copy.TargetId : null,
            AttachedAt = copy.AttachedAt,
            UpdatedAt = copy.UpdatedAt,
            ListingCopyId = copy.SourceCopyId
        };
    }

    /// <summary>
    /// T63d (E5.9, task document 2.5, 3.2): a platform default as a person reads it: its ID, type,
    /// name and fixed guardrails, never its guidance. The caller has been allowed Read on
    /// FieldClass PlatformDefaultStrategy.
    /// </summary>
    public static PlatformDefaultStrategyResponse ToPersonResponse(PlatformDefaultStrategy row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new PlatformDefaultStrategyResponse
        {
            Id = row.Id,
            Type = row.NegotiationType,
            Name = row.Name,
            Guardrails = new PlatformDefaultGuardrailsDto
            {
                MaxRounds = row.MaxRounds,
                EndsAfterMinutes = row.EndsAfterMinutes,
                AcceptNeedsOwner = PlatformDefaultBuiltIns.AcceptNeedsOwner,
                AcceptedTerms = AcceptedTerms.FromStored(row.AcceptedTermsJson).Entries.ToList(),
                StricterAfterDeal = row.StricterAfterDeal
            }
        };
    }

    /// <summary>T21: the guardrails as an answer carries them, all eight members set.</summary>
    public static StrategyGuardrailsDto ToDto(StrategyGuardrails guardrails)
        => Fill(new StrategyGuardrailsDto(), guardrails);

    private static T Fill<T>(T dto, StrategyGuardrails guardrails)
        where T : StrategyGuardrailsDto
    {
        ArgumentNullException.ThrowIfNull(guardrails);
        dto.LowestValue = guardrails.LowestValue is { } lowest ? StrategyRules.TwoPlaces(lowest) : null;
        dto.HighestValue = guardrails.HighestValue is { } highest ? StrategyRules.TwoPlaces(highest) : null;
        dto.Currency = guardrails.Currency;
        dto.MaxRounds = guardrails.MaxRounds;
        dto.LatestEndAt = guardrails.LatestEndAt;
        dto.AcceptNeedsOwner = guardrails.AcceptNeedsOwner;
        dto.AcceptedTerms = guardrails.AcceptedTerms.Entries.Select(t => (string?)t).ToList();
        dto.StricterAfterDeal = guardrails.StricterAfterDeal;
        return dto;
    }

    /// <summary>T21: a request's guardrails as the validator takes them; null when the member was left out.</summary>
    public static StrategyGuardrailsInput? ToInput(StrategyGuardrailsDto? dto)
        => dto is null
            ? null
            : new StrategyGuardrailsInput(
                dto.LowestValue,
                dto.HighestValue,
                dto.Currency,
                dto.MaxRounds,
                dto.LatestEndAt,
                dto.AcceptNeedsOwner,
                dto.AcceptedTerms,
                dto.StricterAfterDeal,
                dto.EndsAfterMinutes,
                dto.NoLimit);
}
