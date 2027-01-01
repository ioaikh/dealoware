namespace Dealoware.Domain.FieldAcl;

/// <summary>
/// Default implementation of IFieldPolicy.
/// Implements deny-by-default and Stage A/B policy rows.
/// 
/// Policy Matrix (Stage A + Stage B #41/#42):
/// | FieldClass    | User | OwnAgent      | Counterparty          | Stranger | ShareOutbound              |
/// |---------------|------|---------------|-----------------------|----------|----------------------------|
/// | LoginEmail    | R/W  | Deny all      | Deny                  | Deny     | Deny (never shared)        |
/// | ContactEmail  | R/W  | Deny (T22)    | Deny until grant      | Deny     | Allow with HasAcceptGrant  |
/// | DisplayName   | R/W  | Deny (T22)    | Read (soft)           | Deny     | N/A                        |
/// | StrategyBody  | R/W  | Read/List (owner; T22: no Write) | Deny   | Deny     | Deny                       |
/// | StrategyGuardrails, StrategyAttachment (T21) | R/W | Read (owner) | Deny | Deny | Deny  |
/// | StrategyDefaults (T62) | R/W | Deny        | Deny                  | Deny     | Deny                       |
/// | DoorwayFacts (T22) | Read | Read           | Deny                  | Deny     | Deny                       |
/// | The deal classes (T22) | no rule | Read    | Deny                  | Deny     | Deny                       |
/// | PlatformDefaultStrategy (T63) | Read/List | Deny | Deny             | Deny     | Deny                       |
/// | PlatformDefaultGuidance (T63) | Deny | Deny   | Deny                  | Deny     | Deny                       |
/// | RatingScore (T49) | Deny | Deny         | Deny                  | Deny     | Deny                       |
/// | RatingLevel, RatingReasons (T49) | Read | Deny | Deny           | Deny     | Deny                       |
/// | DealFeedback (T49) | R/W | Deny           | Deny                  | Deny     | Deny                       |
/// | ParticipantSuspensionReason, ListingRemovalReason (T24) | Read (own) | Deny | Deny | Deny | Deny |
/// | ReportReason (T24) | Write | Deny         | Deny                  | Deny     | Deny                       |
/// | ReportReporter, ReportStatus (T24) | Deny | Deny | Deny            | Deny     | Deny                       |
/// | BlockedParticipant (T24) | R/W (own) | Deny | Deny                 | Deny     | Deny                       |
/// | FieldCheckSetup (T61) | Deny | Deny          | Deny                  | Deny     | Deny                       |
/// | ListingHold (T61) | Read | Deny              | Deny                  | Deny     | Deny                       |
/// | KnowledgePublic (T47)  | R/W | Read (owner) | Read                  | Read     | Deny                       |
/// | KnowledgePrivate (T47) | R/W | Read (owner) | Deny                  | Deny     | Deny                       |
/// | ListingPhoto (T23) | Read | Deny             | Deny                  | Deny     | Deny                       |
/// | ProhibitedEntry (T23) | Deny | Deny          | Deny                  | Deny     | Deny                       |
/// | DealContactEmail (T67) | Deny | Read with HasAcceptGrant | Deny       | Deny     | Deny                       |
/// | Unknown       | Deny | Deny          | Deny                  | Deny     | Deny                       |
/// 
/// Stage B (#42): ShareOutbound(ContactEmail) allowed only when:
/// - HasAcceptGrant is true in resourceContext
/// - Principal is the authorized counterparty
/// - LoginEmail never shared via ShareOutbound
/// </summary>
public sealed class FieldPolicy : IFieldPolicy
{
    private static readonly HashSet<string> RegisteredFieldClasses = new(StringComparer.Ordinal)
    {
        FieldClass.LoginEmail.Name,
        FieldClass.ContactEmail.Name,
        FieldClass.DisplayName.Name,
        FieldClass.StrategyBody.Name,
        FieldClass.ParticipantActive.Name,
        FieldClass.ArtifactName.Name,
        FieldClass.ArtifactDescription.Name,
        FieldClass.ArtifactOwnerParticipantId.Name,
        FieldClass.NegotiationStatus.Name,
        FieldClass.NegotiationEndsAt.Name,
        FieldClass.NegotiationPartyA.Name,
        FieldClass.NegotiationPartyB.Name,
        FieldClass.NegotiationArtifactId.Name,
        FieldClass.OfferAmount.Name,
        FieldClass.OfferCurrency.Name,
        FieldClass.OfferTerms.Name,
        FieldClass.OfferStatus.Name,
        FieldClass.OfferNegotiationId.Name,
        FieldClass.SoftDeletedAt.Name,
        FieldClass.EntityVersion.Name,
        FieldClass.EntityCreatedAt.Name,
        FieldClass.EngineSettingValue.Name,
        FieldClass.ParticipantListingLimit.Name,
        FieldClass.ContactEmailVerified.Name,
        FieldClass.BotName.Name,
        FieldClass.BotScope.Name,
        FieldClass.StrategyGuardrails.Name,
        FieldClass.StrategyAttachment.Name,
        FieldClass.StrategyDefaults.Name,
        FieldClass.DoorwayFacts.Name,
        FieldClass.PlatformDefaultStrategy.Name,
        FieldClass.PlatformDefaultGuidance.Name,
        FieldClass.RatingScore.Name,
        FieldClass.RatingLevel.Name,
        FieldClass.RatingReasons.Name,
        FieldClass.DealFeedback.Name,
        FieldClass.ParticipantSuspensionReason.Name,
        FieldClass.ListingRemovalReason.Name,
        FieldClass.ReportReason.Name,
        FieldClass.ReportReporter.Name,
        FieldClass.ReportStatus.Name,
        FieldClass.BlockedParticipant.Name,
        FieldClass.FieldCheckSetup.Name,
        FieldClass.ListingHold.Name,
        FieldClass.KnowledgePublic.Name,
        FieldClass.KnowledgePrivate.Name,
        FieldClass.ListingPhoto.Name,
        FieldClass.ProhibitedEntry.Name,
        FieldClass.DealContactEmail.Name
    };

    /// <summary>
    /// T22 (task document 3.6, question 11 (a)): the deal classes the doorway's reads declare.
    /// OwnAgent reads them (no Write, no List, no share); before T22 only CoreOwner had a rule for
    /// them, and no other caller type's rule changes.
    /// </summary>
    private static readonly HashSet<FieldClass> DealClassesOwnAgentReads = new()
    {
        FieldClass.NegotiationStatus,
        FieldClass.NegotiationEndsAt,
        FieldClass.NegotiationArtifactId,
        FieldClass.OfferAmount,
        FieldClass.OfferCurrency,
        FieldClass.OfferTerms,
        FieldClass.OfferStatus,
        FieldClass.OfferNegotiationId,
        FieldClass.ArtifactName,
        FieldClass.ArtifactDescription,
        FieldClass.EntityCreatedAt
    };

    public bool IsRegistered(FieldClass fieldClass)
    {
        return RegisteredFieldClasses.Contains(fieldClass.Name);
    }

    public bool Evaluate(FieldPrincipal principal, FieldClass fieldClass, FieldAction action, FieldResourceContext resourceContext)
    {
        if (principal.Type == PrincipalType.Unauthenticated)
            return false;

        if (!IsRegistered(fieldClass))
            return false;

        // CoreOwner is not remapped by resource ownership (not a Participant).
        if (principal.Type == PrincipalType.CoreOwner)
            return EvaluateCoreOwner(fieldClass, action);

        // T20: the Platform is not remapped by resource ownership either.
        if (principal.Type == PrincipalType.Platform)
            return EvaluatePlatform(fieldClass, action);

        var effectiveType = principal.GetTypeForContext(resourceContext);
        
        if (effectiveType == PrincipalType.Unauthenticated)
            return false;

        if (action == FieldAction.ShareOutbound)
            return EvaluateShareOutbound(effectiveType, fieldClass, resourceContext);

        return EvaluateRegisteredField(effectiveType, fieldClass, action, resourceContext);
    }

    /// <summary>
    /// T20 (E6.1, task document 2.2, 3.6): the Platform reads no field, of anyone. It writes only
    /// what its powers set: the contact email with its verified mark, a bot's name and scope, and
    /// (T49, power 4) a rating's score, level and reasons. Every other write, every read, every list
    /// and every share is denied.
    /// </summary>
    private static bool EvaluatePlatform(FieldClass fieldClass, FieldAction action)
    {
        if (action != FieldAction.Write)
            return false;

        return fieldClass == FieldClass.ContactEmail
               || fieldClass == FieldClass.ContactEmailVerified
               || fieldClass == FieldClass.BotName
               || fieldClass == FieldClass.BotScope
               || fieldClass == FieldClass.RatingScore
               || fieldClass == FieldClass.RatingLevel
               || fieldClass == FieldClass.RatingReasons;
    }

    /// <summary>
    /// CoreOwner dual-wall rules (SA §3.7). Unregistered classes already denied above.
    /// StrategyBody and auth secrets: deny. LoginEmail write is not a generic edit.
    /// </summary>
    private static bool EvaluateCoreOwner(FieldClass fieldClass, FieldAction action)
    {
        if (action == FieldAction.ShareOutbound)
            return false;

        if (fieldClass == FieldClass.StrategyBody)
            return false;

        if (fieldClass == FieldClass.LoginEmail || fieldClass == FieldClass.ContactEmail)
            return action is FieldAction.Read or FieldAction.List;

        if (fieldClass == FieldClass.DisplayName || fieldClass == FieldClass.ParticipantActive)
            return action is FieldAction.Read or FieldAction.Write or FieldAction.List;

        if (fieldClass == FieldClass.ArtifactName
            || fieldClass == FieldClass.ArtifactDescription
            || fieldClass == FieldClass.ArtifactOwnerParticipantId)
            return action is FieldAction.Read or FieldAction.Write or FieldAction.List;

        if (fieldClass == FieldClass.NegotiationStatus || fieldClass == FieldClass.NegotiationEndsAt)
            return action is FieldAction.Read or FieldAction.Write or FieldAction.List;

        if (fieldClass == FieldClass.NegotiationPartyA
            || fieldClass == FieldClass.NegotiationPartyB
            || fieldClass == FieldClass.NegotiationArtifactId)
            return action is FieldAction.Read or FieldAction.List;

        // What a party sent stays as sent: the owner reads an offer's amount,
        // currency and terms and never writes them. The owner's one offer
        // change is the status (Open to Cancelled, enforced by the edit API).
        if (fieldClass == FieldClass.OfferAmount
            || fieldClass == FieldClass.OfferCurrency
            || fieldClass == FieldClass.OfferTerms)
            return action is FieldAction.Read or FieldAction.List;

        if (fieldClass == FieldClass.OfferStatus)
            return action is FieldAction.Read or FieldAction.Write or FieldAction.List;

        if (fieldClass == FieldClass.OfferNegotiationId)
            return action is FieldAction.Read or FieldAction.List;

        if (fieldClass == FieldClass.SoftDeletedAt
            || fieldClass == FieldClass.EntityVersion
            || fieldClass == FieldClass.EntityCreatedAt)
            return action is FieldAction.Read or FieldAction.List;

        // T10 (spec §8.5): the listing-limit setting and a participant's own limit are the
        // operator's alone. No other caller has a rule for them, so every other caller is denied.
        if (fieldClass == FieldClass.EngineSettingValue || fieldClass == FieldClass.ParticipantListingLimit)
            return action is FieldAction.Read or FieldAction.Write or FieldAction.List;

        // T20 (task document 3.6): the operator reads the mark and a bot's name and scope; only
        // the Platform writes them.
        if (fieldClass == FieldClass.ContactEmailVerified
            || fieldClass == FieldClass.BotName
            || fieldClass == FieldClass.BotScope)
            return action is FieldAction.Read or FieldAction.List;

        // T63 (task document 2.5, 3.6): the platform's default strategies are the operator's to
        // keep, in the console: their type, name, use and guardrails, and their guidance. No
        // strategy class of a participant changes: StrategyBody is denied above, and
        // StrategyGuardrails, StrategyAttachment and StrategyDefaults have no rule here.
        if (fieldClass == FieldClass.PlatformDefaultStrategy || fieldClass == FieldClass.PlatformDefaultGuidance)
            return action is FieldAction.Read or FieldAction.Write or FieldAction.List;

        // T24 (task document 3.10): the operator writes the two reasons a person reads (a
        // suspension's, a removal's) and moves a report's status; reads a report's text and who
        // reported, and never writes them; and reads whom a person has blocked.
        if (fieldClass == FieldClass.ParticipantSuspensionReason
            || fieldClass == FieldClass.ListingRemovalReason
            || fieldClass == FieldClass.ReportStatus)
            return action is FieldAction.Read or FieldAction.Write or FieldAction.List;

        if (fieldClass == FieldClass.ReportReason || fieldClass == FieldClass.ReportReporter)
            return action is FieldAction.Read or FieldAction.List;

        if (fieldClass == FieldClass.BlockedParticipant)
            return action == FieldAction.Read;

        // T61 (task document 2.8): the operator keeps the chains, the lists and the queue, and
        // reads and ends a listing's hold.
        if (fieldClass == FieldClass.FieldCheckSetup || fieldClass == FieldClass.ListingHold)
            return action is FieldAction.Read or FieldAction.Write or FieldAction.List;

        // T47 (task document 2.3, 3.6; HLS E9.2): the operator, who sees every listing, may read a
        // public knowledge text; the code that picks the files keeps that to a listing's.
        // KnowledgePrivate has no rule here: no one but its owner's side reads it.
        if (fieldClass == FieldClass.KnowledgePublic)
            return action == FieldAction.Read;

        // T23 (task document 4): the operator reads a listing's photos and removes one, and keeps the
        // prohibited list.
        if (fieldClass == FieldClass.ListingPhoto)
            return action is FieldAction.Read or FieldAction.Write;

        if (fieldClass == FieldClass.ProhibitedEntry)
            return action is FieldAction.Read or FieldAction.Write or FieldAction.List;

        return false;
    }
    
    /// <summary>
    /// Evaluates ShareOutbound action for Stage B contact-on-accept.
    /// ContactEmail: allowed only to counterparty when HasAcceptGrant.
    /// LoginEmail: never shared via ShareOutbound.
    /// </summary>
    private static bool EvaluateShareOutbound(PrincipalType principalType, FieldClass fieldClass, FieldResourceContext resourceContext)
    {
        if (fieldClass == FieldClass.LoginEmail)
            return false;
        
        if (fieldClass == FieldClass.ContactEmail)
        {
            return resourceContext.HasAcceptGrant && principalType == PrincipalType.Counterparty;
        }

        // T20 (task document 3.6): the mark goes with the email, to the same caller.
        if (fieldClass == FieldClass.ContactEmailVerified)
        {
            return resourceContext.HasAcceptGrant && principalType == PrincipalType.Counterparty;
        }
        
        return false;
    }

    private static bool EvaluateRegisteredField(PrincipalType principalType, FieldClass fieldClass, FieldAction action, FieldResourceContext resourceContext)
    {
        if (fieldClass == FieldClass.LoginEmail)
            return EvaluateLoginEmail(principalType, action);
        
        if (fieldClass == FieldClass.ContactEmail)
        {
            // T20 (question 3 (a)): under the verified-email rule only the Platform changes it.
            if (action == FieldAction.Write && resourceContext.ContactEmailSetByPlatformOnly)
                return false;
            return EvaluateContactEmail(principalType, action);
        }

        if (fieldClass == FieldClass.ContactEmailVerified)
            return EvaluateContactEmailVerified(principalType, action, resourceContext);
        
        if (fieldClass == FieldClass.DisplayName)
            return EvaluateDisplayName(principalType, action);
        
        if (fieldClass == FieldClass.StrategyBody)
            return EvaluateStrategyBody(principalType, action);

        if (fieldClass == FieldClass.StrategyGuardrails || fieldClass == FieldClass.StrategyAttachment)
            return EvaluateStrategyLimits(principalType, action);

        // T62 (task document 2.15): the profile defaults are their owner's alone; an assistant
        // neither reads nor writes them.
        if (fieldClass == FieldClass.StrategyDefaults)
            return principalType == PrincipalType.User && action is FieldAction.Read or FieldAction.Write or FieldAction.List;

        // T67 (E5.6): the contact email of a deal, for the assistant of the side it was given to.
        if (fieldClass == FieldClass.DealContactEmail)
            return principalType == PrincipalType.OwnAgent && action == FieldAction.Read && resourceContext.HasAcceptGrant;

        // T22 (task document 3.6, question 11 (a)): OwnAgent and User read DoorwayFacts; nothing
        // else of it is allowed to anyone.
        if (fieldClass == FieldClass.DoorwayFacts)
            return (principalType is PrincipalType.User or PrincipalType.OwnAgent) && action == FieldAction.Read;

        // T63 (task document 2.5, 3.6): a person reads and lists the platform default in use for
        // each type, but not its guidance, asked with the caller as the resource's owner (a
        // platform default belongs to no participant). No assistant reads either, and no
        // participant caller writes either; PlatformDefaultGuidance has no rule here at all.
        if (fieldClass == FieldClass.PlatformDefaultStrategy)
            return principalType == PrincipalType.User && action is FieldAction.Read or FieldAction.List;

        // T49 (E10.3, task document 2.7): a person reads the level and the reasons of its own
        // rating, asked with the caller as the resource's owner, and nobody else's. RatingScore has
        // no rule here at all: nobody reads it. No assistant reads any of the three.
        if (fieldClass == FieldClass.RatingLevel || fieldClass == FieldClass.RatingReasons)
            return principalType == PrincipalType.User && action == FieldAction.Read;

        // T49 (E10.2, task document 2.5, 2.7): a person gives and reads the feedback of its own side
        // of a deal, asked with the caller as the resource's owner, and nobody else's: the other
        // party is not even told that it was given. No assistant gives or reads any.
        if (fieldClass == FieldClass.DealFeedback)
            return principalType == PrincipalType.User && action is FieldAction.Read or FieldAction.Write;

        // T24 (task document 3.10): a person reads the reason they were suspended for and the reason
        // their listing was removed for; writes the text of a report they make and never reads one;
        // and keeps their own blocks. ReportReporter and ReportStatus have no rule here at all. No
        // assistant and no other party has any of them.
        if (fieldClass == FieldClass.ParticipantSuspensionReason || fieldClass == FieldClass.ListingRemovalReason)
            return principalType == PrincipalType.User && action == FieldAction.Read;

        if (fieldClass == FieldClass.ReportReason)
            return principalType == PrincipalType.User && action == FieldAction.Write;

        if (fieldClass == FieldClass.BlockedParticipant)
            return principalType == PrincipalType.User && action is FieldAction.Read or FieldAction.Write or FieldAction.List;

        // T61 (task document 2.8): a listing's owner reads its hold and nobody else does.
        // FieldCheckSetup has no rule here at all.
        if (fieldClass == FieldClass.ListingHold)
            return principalType == PrincipalType.User && action == FieldAction.Read;
        if (fieldClass == FieldClass.KnowledgePublic || fieldClass == FieldClass.KnowledgePrivate)
            return EvaluateKnowledge(principalType, fieldClass, action);

        // T23 (task document 4): a listing's owner reads its photos and nobody else does under this
        // class. ProhibitedEntry has no rule here at all.
        if (fieldClass == FieldClass.ListingPhoto)
            return principalType == PrincipalType.User && action == FieldAction.Read;

        // T22: OwnAgent reads the deal classes its tools declare, and only reads them.
        if (DealClassesOwnAgentReads.Contains(fieldClass))
            return principalType == PrincipalType.OwnAgent && action == FieldAction.Read;
        
        return false;
    }

    /// <summary>
    /// T47 (E9.2, KNO-2, KNO-3, task document 2.3, 3.6): the owner reads, writes and lists both
    /// classes. OwnAgent reads both and writes neither: an assistant only suggests, and the private
    /// addition made at once is the engine's own append. Counterparty and Stranger read the public
    /// class alone.
    /// </summary>
    private static bool EvaluateKnowledge(PrincipalType principalType, FieldClass fieldClass, FieldAction action)
    {
        return principalType switch
        {
            PrincipalType.User => action is FieldAction.Read or FieldAction.Write or FieldAction.List,
            PrincipalType.OwnAgent => action == FieldAction.Read,
            PrincipalType.Counterparty or PrincipalType.Stranger => fieldClass == FieldClass.KnowledgePublic && action == FieldAction.Read,
            _ => false
        };
    }

    /// <summary>
    /// LoginEmail: User R/W; OwnAgent Deny all; counterparty/stranger Deny.
    /// </summary>
    private static bool EvaluateLoginEmail(PrincipalType principalType, FieldAction action)
    {
        return principalType switch
        {
            PrincipalType.User => action is FieldAction.Read or FieldAction.Write or FieldAction.List,
            PrincipalType.OwnAgent => false,
            PrincipalType.Counterparty => false,
            PrincipalType.Stranger => false,
            PrincipalType.Unauthenticated => false,
            _ => false
        };
    }

    /// <summary>
    /// ContactEmail: User R/W; OwnAgent Deny (T22, question 11 (a): no assistant reads a contact
    /// email); counterparty Deny; ShareOutbound Deny.
    /// </summary>
    private static bool EvaluateContactEmail(PrincipalType principalType, FieldAction action)
    {
        return principalType switch
        {
            PrincipalType.User => action is FieldAction.Read or FieldAction.Write or FieldAction.List,
            PrincipalType.OwnAgent => false,
            PrincipalType.Counterparty => false,
            PrincipalType.Stranger => false,
            PrincipalType.Unauthenticated => false,
            _ => false
        };
    }

    /// <summary>
    /// T20 (task document 3.6): ContactEmailVerified: User reads its own; Counterparty reads it,
    /// with the email, only after an accept; no participant caller writes it.
    /// </summary>
    private static bool EvaluateContactEmailVerified(PrincipalType principalType, FieldAction action, FieldResourceContext resourceContext)
    {
        return principalType switch
        {
            PrincipalType.User => action is FieldAction.Read or FieldAction.List,
            PrincipalType.Counterparty => action == FieldAction.Read && resourceContext.HasAcceptGrant,
            _ => false
        };
    }

    /// <summary>
    /// DisplayName: Soft/illustrative - User R/W; OwnAgent Deny (T22, question 11 (a): no
    /// assistant reads a name); counterparty Read; stranger Deny.
    /// Non-blocking if deferred.
    /// </summary>
    private static bool EvaluateDisplayName(PrincipalType principalType, FieldAction action)
    {
        return principalType switch
        {
            PrincipalType.User => action is FieldAction.Read or FieldAction.Write or FieldAction.List,
            PrincipalType.OwnAgent => false,
            PrincipalType.Counterparty => action == FieldAction.Read,
            PrincipalType.Stranger => false,
            PrincipalType.Unauthenticated => false,
            _ => false
        };
    }

    /// <summary>
    /// T21 (task document 2.7, 3.6): StrategyGuardrails and StrategyAttachment: User R/W/List;
    /// OwnAgent Read/List and never Write, so the rulebook refuses an assistant any change to its
    /// own limits wherever the code that writes them is called; Counterparty, Stranger and
    /// Unauthenticated denied (Platform and CoreOwner are denied above, having no rule for them).
    /// </summary>
    private static bool EvaluateStrategyLimits(PrincipalType principalType, FieldAction action)
    {
        return principalType switch
        {
            PrincipalType.User => action is FieldAction.Read or FieldAction.Write or FieldAction.List,
            PrincipalType.OwnAgent => action is FieldAction.Read or FieldAction.List,
            _ => false
        };
    }

    /// <summary>
    /// StrategyBody: User R/W; OwnAgent Read and List for the owner, never Write (T22, question
    /// 11 (a): an assistant cannot change its own guidance, as it cannot change its guardrails);
    /// Counterparty Deny; Stranger/Unauth Deny.
    /// MVP Stage B - never exposed to counterparty via Negotiation DTOs.
    /// </summary>
    private static bool EvaluateStrategyBody(PrincipalType principalType, FieldAction action)
    {
        return principalType switch
        {
            PrincipalType.User => action is FieldAction.Read or FieldAction.Write or FieldAction.List,
            PrincipalType.OwnAgent => action is FieldAction.Read or FieldAction.List,
            PrincipalType.Counterparty => false,
            PrincipalType.Stranger => false,
            PrincipalType.Unauthenticated => false,
            _ => false
        };
    }
}
