namespace Dealoware.Domain.FieldAcl;

/// <summary>
/// Represents a classification of field data for ACL purposes.
/// This is an extensible registry - new field classes can be added
/// without rewriting the dual-wall architecture.
/// 
/// CEO examples (starters, not exhaustive):
/// - LoginEmail: User's login credential email (highly sensitive)
/// - ContactEmail: Contact email for business communication
/// - DisplayName: Soft/illustrative field (non-blocking if deferred)
/// </summary>
public sealed class FieldClass
{
    public string Name { get; }
    
    private FieldClass(string name)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
    }
    
    /// <summary>
    /// Login credential email - User R/W; OwnAgent Deny all; counterparty/stranger Deny.
    /// </summary>
    public static readonly FieldClass LoginEmail = new("LoginEmail");
    
    /// <summary>
    /// Contact email for business - User R/W; OwnAgent Read; counterparty Deny; ShareOutbound Deny.
    /// </summary>
    public static readonly FieldClass ContactEmail = new("ContactEmail");
    
    /// <summary>
    /// Display name - soft/illustrative, non-blocking if deferred.
    /// </summary>
    public static readonly FieldClass DisplayName = new("DisplayName");
    
    /// <summary>
    /// Strategy body - negotiation strategy content (MVP Stage B).
    /// User R/W; OwnAgent R/W (for owner); Counterparty Deny; Stranger/Unauth Deny.
    /// Never exposed to counterparty via Negotiation DTOs. CoreOwner Deny (no dump).
    /// </summary>
    public static readonly FieldClass StrategyBody = new("StrategyBody");

    /// <summary>Participant operational active/suspended flag. CoreOwner R/W.</summary>
    public static readonly FieldClass ParticipantActive = new("ParticipantActive");

    /// <summary>Artifact name / title / subject / intent. CoreOwner R/W.</summary>
    public static readonly FieldClass ArtifactName = new("ArtifactName");

    /// <summary>Artifact description. CoreOwner R/W.</summary>
    public static readonly FieldClass ArtifactDescription = new("ArtifactDescription");

    /// <summary>Artifact owner Participant id. CoreOwner R/W when resource rules allow.</summary>
    public static readonly FieldClass ArtifactOwnerParticipantId = new("ArtifactOwnerParticipantId");

    /// <summary>Negotiation status. CoreOwner R/W.</summary>
    public static readonly FieldClass NegotiationStatus = new("NegotiationStatus");

    /// <summary>Negotiation end / expiry. CoreOwner R/W.</summary>
    public static readonly FieldClass NegotiationEndsAt = new("NegotiationEndsAt");

    /// <summary>Negotiation party A. CoreOwner Read (no silent party rewrite).</summary>
    public static readonly FieldClass NegotiationPartyA = new("NegotiationPartyA");

    /// <summary>Negotiation party B. CoreOwner Read (no silent party rewrite).</summary>
    public static readonly FieldClass NegotiationPartyB = new("NegotiationPartyB");

    /// <summary>Negotiation artifact id. CoreOwner Read.</summary>
    public static readonly FieldClass NegotiationArtifactId = new("NegotiationArtifactId");

    /// <summary>Offer amount, as the party sent it. CoreOwner Read (never rewritten).</summary>
    public static readonly FieldClass OfferAmount = new("OfferAmount");

    /// <summary>Offer currency, as the party sent it. CoreOwner Read (never rewritten).</summary>
    public static readonly FieldClass OfferCurrency = new("OfferCurrency");

    /// <summary>Offer terms, as the party sent them. CoreOwner Read (never rewritten).</summary>
    public static readonly FieldClass OfferTerms = new("OfferTerms");

    /// <summary>Offer status. CoreOwner R/W.</summary>
    public static readonly FieldClass OfferStatus = new("OfferStatus");

    /// <summary>Offer parent negotiation id. CoreOwner Read.</summary>
    public static readonly FieldClass OfferNegotiationId = new("OfferNegotiationId");

    /// <summary>Soft-delete marker (DeletedAt) on the four admin entities. CoreOwner Read.</summary>
    public static readonly FieldClass SoftDeletedAt = new("SoftDeletedAt");

    /// <summary>Optimistic concurrency token. CoreOwner Read.</summary>
    public static readonly FieldClass EntityVersion = new("EntityVersion");

    /// <summary>Created-at timestamp. CoreOwner Read.</summary>
    public static readonly FieldClass EntityCreatedAt = new("EntityCreatedAt");

    /// <summary>An engine setting's value (T10 spec §8.5). CoreOwner R/W; every other caller Deny.</summary>
    public static readonly FieldClass EngineSettingValue = new("EngineSettingValue");

    /// <summary>A participant's own listing limit (T10 spec §8.5). CoreOwner R/W; every other caller Deny.</summary>
    public static readonly FieldClass ParticipantListingLimit = new("ParticipantListingLimit");

    /// <summary>
    /// T20 (E4.1, task document 3.6): the verified mark on a participant's contact email. User
    /// reads its own; Counterparty reads it with the email after an accept; CoreOwner reads;
    /// Platform writes; every other caller denied.
    /// </summary>
    public static readonly FieldClass ContactEmailVerified = new("ContactEmailVerified");

    /// <summary>T20 (task document 3.6): a bot's name. Platform writes; CoreOwner reads; every other caller denied.</summary>
    public static readonly FieldClass BotName = new("BotName");

    /// <summary>T20 (task document 3.6): a bot's scope. Platform writes; CoreOwner reads; every other caller denied.</summary>
    public static readonly FieldClass BotScope = new("BotScope");

    /// <summary>
    /// T21 (E5.1, task document 2.7, 3.6): the guardrails of an original or a copy. User R/W/List;
    /// OwnAgent Read/List, never Write (an assistant cannot change its own limits); every other
    /// caller, Platform and CoreOwner included, denied.
    /// </summary>
    public static readonly FieldClass StrategyGuardrails = new("StrategyGuardrails");

    /// <summary>
    /// T21 (E5.2, task document 2.7, 3.6): a copy as such (its target, its times, where it was
    /// copied from), and the list of an original's copies. The same rule as
    /// <see cref="StrategyGuardrails"/>.
    /// </summary>
    public static readonly FieldClass StrategyAttachment = new("StrategyAttachment");

    /// <summary>
    /// T62 (task document 2.15, 3.6): a person's profile defaults of the strategy parameters.
    /// User R/W; OwnAgent and every other caller type, Platform and CoreOwner included, denied.
    /// </summary>
    public static readonly FieldClass StrategyDefaults = new("StrategyDefaults");

    /// <summary>
    /// T22 (task document 3.6, question 11 (a)): what the engine says of a negotiation or a listing
    /// at the assistant doorway that holds no one's identity and no text a user wrote: the
    /// doorway's IDs, <c>you</c> and <c>other-party</c>, a side's name, amounts and times as search
    /// shows them, the waiting state, the stop, the allowance. OwnAgent and User read it; every
    /// other caller type is denied.
    /// </summary>
    public static readonly FieldClass DoorwayFacts = new("DoorwayFacts");

    /// <summary>
    /// T63 (E5.9, A8, task document 2.5, 3.6): a platform default strategy as such: its type, its
    /// name, whether it is in use, and its guardrails. CoreOwner R/W/List; User Read/List (the one
    /// in use for each type, asked with the caller as the resource's owner, as a platform default
    /// belongs to no participant); every other caller type denied.
    /// </summary>
    public static readonly FieldClass PlatformDefaultStrategy = new("PlatformDefaultStrategy");

    /// <summary>
    /// T63 (E5.9, A8, task document 2.5, 3.6): a platform default strategy's guidance (its
    /// <c>strategyBody</c>). CoreOwner R/W/List; every other caller type denied: a person reads
    /// the guidance only in the copy made from it.
    /// </summary>
    public static readonly FieldClass PlatformDefaultGuidance = new("PlatformDefaultGuidance");

    /// <summary>
    /// T49 (RAT-6, RAT-9, task document 2.7): the score of a rating. Platform writes; every other
    /// caller type, the person it is about and CoreOwner included, denied. Nobody reads it.
    /// </summary>
    public static readonly FieldClass RatingScore = new("RatingScore");

    /// <summary>
    /// T49 (E10.1, E10.3, task document 2.7): the level of a rating. Platform writes; User reads its
    /// own; every other caller type, CoreOwner included, denied.
    /// </summary>
    public static readonly FieldClass RatingLevel = new("RatingLevel");

    /// <summary>
    /// T49 (E10.1, E10.3, task document 2.7): the reasons of a rating, shown to the person it is
    /// about. The same rule as <see cref="RatingLevel"/>.
    /// </summary>
    public static readonly FieldClass RatingReasons = new("RatingReasons");

    /// <summary>
    /// T49 (E10.2, task document 2.5, 2.7): what a side of an agreed negotiation said of the deal:
    /// whether it went through, its thumb about the other party, and whether it answered at all.
    /// User reads and writes its own; every other caller type, the other party, the Platform and
    /// CoreOwner included, denied.
    /// </summary>
    public static readonly FieldClass DealFeedback = new("DealFeedback");

    /// <summary>
    /// T24 (E6.7, ADM-2, task document 3.10): why a participant is suspended, and since when.
    /// CoreOwner R/W/List; User reads its own; every other caller type denied: the person's own
    /// assistant, the other party and the Platform. The pass refusal that carries it to the website
    /// is decided as the person's own read.
    /// </summary>
    public static readonly FieldClass ParticipantSuspensionReason = new("ParticipantSuspensionReason");

    /// <summary>
    /// T24 (ADM-2, task document 3.8, 3.10): why the operator removed a listing. CoreOwner R/W/List;
    /// User (the listing's owner) reads its own; every other caller type denied.
    /// </summary>
    public static readonly FieldClass ListingRemovalReason = new("ListingRemovalReason");

    /// <summary>
    /// T24 (E8.1, task document 3.7, 3.10): a report's text. The reporter writes it (User, asked with
    /// the reporter as the resource's owner); CoreOwner reads and lists it; every other caller type
    /// denied, and the reporter's own read too: there is no route to read reports outside the console.
    /// </summary>
    public static readonly FieldClass ReportReason = new("ReportReason");

    /// <summary>
    /// T24 (E8.1, PRD G4, task document 3.10): who reported. CoreOwner Read/List; every other caller
    /// type denied: the reported person is never told.
    /// </summary>
    public static readonly FieldClass ReportReporter = new("ReportReporter");

    /// <summary>
    /// T24 (A3, task document 3.8, 3.10): what became of a report. CoreOwner R/W/List (the queue and
    /// its audit rows); every other caller type denied.
    /// </summary>
    public static readonly FieldClass ReportStatus = new("ReportStatus");

    /// <summary>
    /// T24 (E6.8, ADM-5, task document 3.9, 3.10): whom a person has blocked. User R/W/List its own;
    /// CoreOwner reads; every other caller type denied, the blocked person included.
    /// </summary>
    public static readonly FieldClass BlockedParticipant = new("BlockedParticipant");
    
    /// <summary>
    /// T61 (E1.8, A6, task document 2.8): the setup of the field checks: the chains, the term lists'
    /// entries and the proposed words. CoreOwner R/W/List; every other caller type denied, so
    /// nobody learns from the engine which words are on a list.
    /// </summary>
    public static readonly FieldClass FieldCheckSetup = new("FieldCheckSetup");

    /// <summary>
    /// T61 (E1.6, task document 2.6, 2.8): a listing's open hold: its source, kind of field, reason
    /// and time. User reads its own listing's; CoreOwner R/W/List (the release); every other caller
    /// type denied, the owner's own assistant included.
    /// </summary>
    public static readonly FieldClass ListingHold = new("ListingHold");

    /// <summary>
    /// T47 (E9.2, task document 2.3, 3.6): the text of a public knowledge file. User R/W/List;
    /// OwnAgent, Counterparty and Stranger Read; CoreOwner Read, as whoever can see a listing; every
    /// other caller type denied. Which subject's file a caller may read is not the class's to say
    /// (a participant's and a bot's go only to the other party of a negotiation, E9.5): the code
    /// that picks the files decides that.
    /// </summary>
    public static readonly FieldClass KnowledgePublic = new("KnowledgePublic");

    /// <summary>
    /// T47 (E9.2, KNO-3, task document 2.3, 3.6): the text of a private knowledge file. User
    /// R/W/List; OwnAgent Read and never Write (an assistant cannot rewrite its owner's notes);
    /// every other caller type, CoreOwner and Platform included, denied.
    /// </summary>
    public static readonly FieldClass KnowledgePrivate = new("KnowledgePrivate");

    /// <summary>
    /// T23 (E1.5, task document 4): a listing's photo as its owner's side has it, with its addresses.
    /// User (the listing's owner) reads its own listing's; CoreOwner reads, and removes one (Write);
    /// every other caller type denied. What a signed-in person sees of someone else's listing,
    /// the photos that are shown, is part of the listing's shown fields and not of this class.
    /// </summary>
    public static readonly FieldClass ListingPhoto = new("ListingPhoto");

    /// <summary>
    /// T23 (A5, task document 4): a row of the prohibited list. CoreOwner R/W/List; every other
    /// caller type denied. The word a listing was held or refused for reaches its owner with the
    /// hold (<see cref="ListingHold"/>) or the refusal, not through this class.
    /// </summary>
    public static readonly FieldClass ProhibitedEntry = new("ProhibitedEntry");

    /// <summary>
    /// T67 (E5.6): the contact email the other party gave in a negotiation, once there is a deal: that
    /// one value, for the assistant of the side it was given to. OwnAgent Read, only with the accept
    /// grant; every other caller type denied: a person and a <c>full</c> bot read it as
    /// <see cref="ContactEmail"/>, which an assistant is still refused.
    /// </summary>
    public static readonly FieldClass DealContactEmail = new("DealContactEmail");

    /// <summary>
    /// Creates a custom FieldClass for extension.
    /// Unknown/unregistered classes default to deny.
    /// </summary>
    public static FieldClass Custom(string name) => new(name);
    
    public override bool Equals(object? obj) => obj is FieldClass fc && fc.Name == Name;
    public override int GetHashCode() => Name.GetHashCode();
    public override string ToString() => Name;
    
    public static bool operator ==(FieldClass? left, FieldClass? right) =>
        ReferenceEquals(left, right) || (left is not null && left.Equals(right));
    
    public static bool operator !=(FieldClass? left, FieldClass? right) => !(left == right);
}
