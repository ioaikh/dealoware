namespace Dealoware.Domain.AgentGateway;

using Dealoware.Domain.FieldAcl;

/// <summary>
/// Deny-by-default tool allowlist implementation.
/// Stage C #67: Only explicitly registered tools are allowed.
/// 
/// MVP Platform Tools (example set — not exhaustive; no LoginEmail tool):
/// - get_profile: Read DisplayName, ContactEmail (no LoginEmail)
/// - get_negotiation: Read DisplayName (identity sealed pre-Accept)
/// - share_contact_email: ShareOutbound ContactEmail (requires AcceptGrant)
/// - get_strategy: Read StrategyBody (owner/OwnAgent only)
/// 
/// CRITICAL: No tool declares LoginEmail — LoginEmail is User-only, never agent context.
/// </summary>
public sealed class ToolAllowlist : IToolAllowlist
{
    private readonly Dictionary<string, AgentTool> _tools;

    public ToolAllowlist()
    {
        _tools = new Dictionary<string, AgentTool>(StringComparer.OrdinalIgnoreCase);
        RegisterMvpTools();
    }

    private void RegisterMvpTools()
    {
        Register(ReadTool("get_profile", "The caller's own opaque id. No name and no email."));
        Register(ReadTool("get_negotiation", "Read one negotiation. No name and no email."));
        Register(ReadTool("get_listing", "Read one listing. No owner name and no email."));
        Register(ReadTool("search", "Search Active listings. No owner and no email."));
        Register(AgentTool.Create(
            "get_strategy",
            "Read the owner's strategy and its guardrails.",
            FieldClassDeclaration.ForRead(FieldClass.StrategyBody),
            FieldClassDeclaration.ForRead(FieldClass.OfferAmount)));
        Register(ReadTool("list_artifacts", "Search Active listings. No owner and no email."));
        Register(ReadTool("create_offer", "Place an offer. Checked against the guardrails first."));
        Register(ReadTool("counter_offer", "Counter an offer. Checked against the guardrails first."));
        Register(ReadTool("decline_offer", "Decline an offer."));
        Register(ReadTool("accept_offer", "Accept an offer, or record it as waiting for the owner."));
        Register(ReadTool("close_negotiation", "Close a negotiation."));
        Register(AgentTool.Create(
            "read_knowledge",
            "Read the caller's public and private files, and the other side's public file.",
            FieldClassDeclaration.ForRead(FieldClass.KnowledgePublic),
            FieldClassDeclaration.ForRead(FieldClass.KnowledgePrivate)));
        Register(AgentTool.Create(
            "suggest_knowledge",
            "Suggest an addition. Public additions wait for the owner. The text is filtered first.",
            FieldClassDeclaration.ForRead(FieldClass.KnowledgePublic),
            FieldClassDeclaration.ForRead(FieldClass.OfferNegotiationId),
            FieldClassDeclaration.ForRead(FieldClass.NegotiationStatus)));
    }

    private static AgentTool ReadTool(string name, string description) => AgentTool.Create(
        name,
        description,
        FieldClassDeclaration.ForRead(FieldClass.ArtifactName),
        FieldClassDeclaration.ForRead(FieldClass.ArtifactDescription),
        FieldClassDeclaration.ForRead(FieldClass.NegotiationStatus),
        FieldClassDeclaration.ForRead(FieldClass.NegotiationEndsAt),
        FieldClassDeclaration.ForRead(FieldClass.NegotiationPartyA),
        FieldClassDeclaration.ForRead(FieldClass.NegotiationPartyB),
        FieldClassDeclaration.ForRead(FieldClass.NegotiationArtifactId),
        FieldClassDeclaration.ForRead(FieldClass.OfferAmount),
        FieldClassDeclaration.ForRead(FieldClass.OfferCurrency),
        FieldClassDeclaration.ForRead(FieldClass.OfferTerms),
        FieldClassDeclaration.ForRead(FieldClass.OfferStatus),
        FieldClassDeclaration.ForRead(FieldClass.OfferNegotiationId));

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
