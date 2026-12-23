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
    /// </summary>
    public static StrategyResponse ToResponse(
        Strategy strategy,
        FieldPrincipal principal,
        IFieldPolicy fieldPolicy,
        IReadOnlyList<StrategyCopyLinkResponse>? copies = null)
    {
        var resourceContext = FieldResourceContext.ForSelfProfile(strategy.OwnerParticipantId);

        var canReadStrategyBody = fieldPolicy.Evaluate(
            principal, FieldClass.StrategyBody, FieldAction.Read, resourceContext);
        var canReadGuardrails = fieldPolicy.Evaluate(
            principal, FieldClass.StrategyGuardrails, FieldAction.Read, resourceContext);
        var canReadCopies = fieldPolicy.Evaluate(
            principal, FieldClass.StrategyAttachment, FieldAction.Read, resourceContext);

        return new StrategyResponse
        {
            Id = strategy.Id,
            OwnerParticipantId = strategy.OwnerParticipantId,
            Name = strategy.Name,
            StrategyBody = canReadStrategyBody ? strategy.StrategyBody : null,
            IncludesStrategyBody = canReadStrategyBody,
            CreatedAt = strategy.CreatedAt,
            UpdatedAt = strategy.UpdatedAt,
            Version = strategy.Version,
            Guardrails = canReadGuardrails ? ToDto(strategy.Guardrails) : null,
            Copies = canReadCopies ? (copies ?? []).ToList() : null
        };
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
                ListingCopyId = copy.SourceCopyId
            },
            Guardrails = canReadGuardrails ? ToDto(copy.Guardrails) : null
        };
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

    /// <summary>T21: the guardrails as an answer carries them, all eight members set.</summary>
    public static StrategyGuardrailsDto ToDto(StrategyGuardrails guardrails)
    {
        ArgumentNullException.ThrowIfNull(guardrails);
        return new StrategyGuardrailsDto
        {
            LowestValue = guardrails.LowestValue is { } lowest ? StrategyRules.TwoPlaces(lowest) : null,
            HighestValue = guardrails.HighestValue is { } highest ? StrategyRules.TwoPlaces(highest) : null,
            Currency = guardrails.Currency,
            MaxRounds = guardrails.MaxRounds,
            LatestEndAt = guardrails.LatestEndAt,
            AcceptNeedsOwner = guardrails.AcceptNeedsOwner,
            AcceptedTerms = guardrails.AcceptedTerms.Entries.Select(t => (string?)t).ToList(),
            StricterAfterDeal = guardrails.StricterAfterDeal
        };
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
                dto.StricterAfterDeal);
}
