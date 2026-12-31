namespace Dealoware.Domain.AgentGateway;

using Dealoware.Domain.FieldAcl;

/// <summary>
/// Deny-by-default tool allowlist implementation.
/// Stage C #67: Only explicitly registered tools are allowed.
///
/// T22 (task document 2.2, 2.3, 3.6): the doorway's reads. Each tool declares, for Read, exactly
/// the classes its answer holds (3.2); none declares <c>DisplayName</c>, <c>ContactEmail</c>,
/// <c>ContactEmailVerified</c>, <c>LoginEmail</c>, <c>BotName</c>, <c>BotScope</c>,
/// <c>NegotiationPartyA</c> or <c>NegotiationPartyB</c>, and none declares <c>ShareOutbound</c>,
/// so the gateway's declaration check refuses any answer that holds one.
/// <list type="bullet">
/// <item><c>get_profile</c>: the safety allowance (<c>DoorwayFacts</c>): <c>safetyLimit</c>,
/// <c>safetyUsed</c> and <c>safetyResetsAt</c> (T22e2).</item>
/// <item><c>get_negotiation</c>, <c>get_strategy</c>, <c>get_listing</c>, <c>list_artifacts</c>:
/// the reads.</item>
/// </list>
/// <c>share_contact_email</c> is gone (E5.6): a call naming it is refused as any unknown tool.
/// T22e1 (task document 2.2): the five moves but the accept: <c>create_offer</c>,
/// <c>counter_offer</c>, <c>decline_offer</c> and <c>withdraw_offer</c> answer the offer
/// (<c>DoorwayFacts</c> for its ID, and the offer's own classes); <c>close_negotiation</c> answers
/// the negotiation's ID and status. T22f (2.2, 2.6, 3.2): <c>accept_offer</c>, the eleventh: an
/// accept that takes effect answers the offer and the negotiation's status (<c>Agreed</c>), never
/// a contact; one that waits answers the waiting accept's ID, the offer's ID and its status, all
/// <c>DoorwayFacts</c>.
/// T47 (its task document 2.5): the two knowledge tools, thirteen in all: <c>read_knowledge</c>
/// answers the files the caller may read, each text of its audience's class;
/// <c>suggest_knowledge</c> answers what became of the suggestion, never its text.
/// T67 (E5.11, E5.6): <c>list_negotiations</c> and <c>start_negotiation</c>, fifteen in all, neither
/// with a party's name or address; and <c>get_negotiation</c> may hold the contact email of a deal,
/// a class of its own (<c>DealContactEmail</c>), never <c>ContactEmail</c>.
/// </summary>
public sealed class ToolAllowlist : IToolAllowlist
{
    private readonly Dictionary<string, AgentTool> _tools;

    public ToolAllowlist()
    {
        _tools = new Dictionary<string, AgentTool>(StringComparer.OrdinalIgnoreCase);
        RegisterMvpTools();
        RegisterMoves();
        RegisterKnowledge();
    }

    private void RegisterMvpTools()
    {
        Register(AgentTool.Create(
            "get_profile",
            "Get the caller's safety allowance at the doorway. No name and no email.",
            FieldClassDeclaration.ForRead(FieldClass.DoorwayFacts)
        ));

        Register(AgentTool.Create(
            "get_negotiation",
            "Get a negotiation the caller is a party to: its status, times, listing and offers. No party is named.",
            [.. NegotiationAnswer(), FieldClassDeclaration.ForRead(FieldClass.DealContactEmail)]));

        Register(AgentTool.Create(
            "list_negotiations",
            "List the caller's negotiations, as GET /negotiations: each with its listing and its open offers. No party is named.",
            FieldClassDeclaration.ForRead(FieldClass.DoorwayFacts),
            FieldClassDeclaration.ForRead(FieldClass.OfferNegotiationId),
            FieldClassDeclaration.ForRead(FieldClass.NegotiationStatus),
            FieldClassDeclaration.ForRead(FieldClass.EntityCreatedAt),
            FieldClassDeclaration.ForRead(FieldClass.NegotiationEndsAt),
            FieldClassDeclaration.ForRead(FieldClass.NegotiationArtifactId),
            FieldClassDeclaration.ForRead(FieldClass.ArtifactName),
            FieldClassDeclaration.ForRead(FieldClass.ArtifactDescription),
            FieldClassDeclaration.ForRead(FieldClass.OfferAmount),
            FieldClassDeclaration.ForRead(FieldClass.OfferCurrency)
        ));

        Register(AgentTool.Create(
            "get_strategy",
            "Get the strategy copy that applies to the caller's side of a negotiation.",
            FieldClassDeclaration.ForRead(FieldClass.DoorwayFacts),
            FieldClassDeclaration.ForRead(FieldClass.StrategyAttachment),
            FieldClassDeclaration.ForRead(FieldClass.StrategyBody),
            FieldClassDeclaration.ForRead(FieldClass.StrategyGuardrails)
        ));

        Register(AgentTool.Create(
            "get_listing",
            "Get a listing: the caller's own, or one search shows the caller. Never its owner.",
            FieldClassDeclaration.ForRead(FieldClass.DoorwayFacts),
            FieldClassDeclaration.ForRead(FieldClass.ArtifactName),
            FieldClassDeclaration.ForRead(FieldClass.ArtifactDescription),
            FieldClassDeclaration.ForRead(FieldClass.EntityCreatedAt)
        ));

        Register(AgentTool.Create(
            "list_artifacts",
            "Search listings, as GET /search/artifacts. Never their owners.",
            FieldClassDeclaration.ForRead(FieldClass.DoorwayFacts),
            FieldClassDeclaration.ForRead(FieldClass.ArtifactName),
            FieldClassDeclaration.ForRead(FieldClass.ArtifactDescription),
            FieldClassDeclaration.ForRead(FieldClass.EntityCreatedAt)
        ));
    }

    /// <summary>The classes of a negotiation as its read answers it; T67: the caller's own intent is text a user wrote.</summary>
    private static FieldClassDeclaration[] NegotiationAnswer() =>
    [
        FieldClassDeclaration.ForRead(FieldClass.DoorwayFacts),
        FieldClassDeclaration.ForRead(FieldClass.OfferNegotiationId),
        FieldClassDeclaration.ForRead(FieldClass.NegotiationStatus),
        FieldClassDeclaration.ForRead(FieldClass.EntityCreatedAt),
        FieldClassDeclaration.ForRead(FieldClass.NegotiationEndsAt),
        FieldClassDeclaration.ForRead(FieldClass.NegotiationArtifactId),
        FieldClassDeclaration.ForRead(FieldClass.ArtifactDescription),
        FieldClassDeclaration.ForRead(FieldClass.OfferAmount),
        FieldClassDeclaration.ForRead(FieldClass.OfferCurrency),
        FieldClassDeclaration.ForRead(FieldClass.OfferTerms),
        FieldClassDeclaration.ForRead(FieldClass.OfferStatus)
    ];

    /// <summary>T22e1 (task document 2.2, 3.2): the classes of a move's answer of an offer.</summary>
    private static FieldClassDeclaration[] OfferAnswer() =>
    [
        FieldClassDeclaration.ForRead(FieldClass.DoorwayFacts),
        FieldClassDeclaration.ForRead(FieldClass.OfferNegotiationId),
        FieldClassDeclaration.ForRead(FieldClass.OfferAmount),
        FieldClassDeclaration.ForRead(FieldClass.OfferCurrency),
        FieldClassDeclaration.ForRead(FieldClass.OfferTerms),
        FieldClassDeclaration.ForRead(FieldClass.OfferStatus)
    ];

    private void RegisterMoves()
    {
        // T67 (E5.11): no move of a negotiation, but it changes something too.
        Register(AgentTool.Create(
            "start_negotiation",
            "Start a negotiation on a listing with the caller's own intent; the owner's default strategy is copied.",
            [.. NegotiationAnswer(), FieldClassDeclaration.ForRead(FieldClass.StrategyGuardrails)]));

        Register(AgentTool.Create(
            "create_offer",
            "Place an offer in a negotiation the caller is a party to, inside the copy that applies to its side.",
            OfferAnswer()));

        Register(AgentTool.Create(
            "counter_offer",
            "Counter an open offer made to the caller, inside the copy that applies to its side.",
            OfferAnswer()));

        Register(AgentTool.Create(
            "accept_offer",
            "Accept an open offer made to the caller: at once, or waiting for the owner's approval.",
            [.. OfferAnswer(), FieldClassDeclaration.ForRead(FieldClass.NegotiationStatus)]));

        Register(AgentTool.Create(
            "decline_offer",
            "Decline an open offer made to the caller.",
            OfferAnswer()));

        Register(AgentTool.Create(
            "withdraw_offer",
            "Withdraw an open offer the caller's side made.",
            OfferAnswer()));

        Register(AgentTool.Create(
            "close_negotiation",
            "Close a negotiation the caller is a party to.",
            FieldClassDeclaration.ForRead(FieldClass.OfferNegotiationId),
            FieldClassDeclaration.ForRead(FieldClass.NegotiationStatus)));
    }

    private void RegisterKnowledge()
    {
        Register(AgentTool.Create(
            "read_knowledge",
            "Read the knowledge files of the caller's own side, and the public ones of a negotiation or a listing.",
            FieldClassDeclaration.ForRead(FieldClass.DoorwayFacts),
            FieldClassDeclaration.ForRead(FieldClass.KnowledgePublic),
            FieldClassDeclaration.ForRead(FieldClass.KnowledgePrivate)));

        Register(AgentTool.Create(
            "suggest_knowledge",
            "Suggest lines for a knowledge file of the caller's own side: they wait for the owner, or are added at once.",
            FieldClassDeclaration.ForRead(FieldClass.DoorwayFacts)));
    }

    private void Register(AgentTool tool)
    {
        _tools[tool.Name] = tool;
    }

    public AgentTool? GetTool(string toolName)
    {
        if (string.IsNullOrWhiteSpace(toolName))
            return null;

        return _tools.TryGetValue(toolName, out var tool) ? tool : null;
    }

    public bool IsAllowed(string toolName)
    {
        return GetTool(toolName) != null;
    }

    public IEnumerable<string> GetAllowedToolNames()
    {
        return _tools.Keys.AsEnumerable();
    }
}
