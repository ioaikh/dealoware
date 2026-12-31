using Dealoware.Api.Doorway;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.FieldAcl;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22-01 (task document 3.1): the assistant's list holds the five reads and the six moves (the
/// accept from T22f), each declaring only what its answer carries and only to read it; no tool
/// declares an identity class or a share, and <c>share_contact_email</c> is gone. T47-27: the two
/// knowledge tools, thirteen in all; from T67 the start and the list, fifteen.
/// </summary>
public class DoorwayToolListTests
{
    private static readonly FieldClass[] IdentityClasses =
    [
        FieldClass.DisplayName, FieldClass.ContactEmail, FieldClass.ContactEmailVerified, FieldClass.LoginEmail,
        FieldClass.BotName, FieldClass.BotScope, FieldClass.NegotiationPartyA, FieldClass.NegotiationPartyB,
        FieldClass.ArtifactOwnerParticipantId
    ];

    private static readonly string[] DoorwayReads = ["get_profile", "get_negotiation", "get_strategy", "get_listing", "list_artifacts"];

    private static readonly string[] DoorwayMoves = ["create_offer", "counter_offer", "accept_offer", "decline_offer", "withdraw_offer", "close_negotiation"];

    private static string[] Declared(AgentTool tool)
        => tool.FieldDeclarations.Select(d => d.FieldClass.Name).ToArray();

    [Fact]
    public void T22_01_TheList_IsTheFifteen_TheFiveReads_TheSixMoves_TheTwoKnowledgeTools_AndTheStartAndTheList()
    {
        var list = new ToolAllowlist();
        Assert.Equal(
            ["accept_offer", "close_negotiation", "counter_offer", "create_offer", "decline_offer", "get_listing", "get_negotiation", "get_profile",
             "get_strategy", "list_artifacts", "list_negotiations", "read_knowledge", "start_negotiation", "suggest_knowledge", "withdraw_offer"],
            list.GetAllowedToolNames().Order(StringComparer.Ordinal));
        Assert.Equal(
            [DoorwayTools.GetProfile, DoorwayTools.GetNegotiation, DoorwayTools.GetStrategy, DoorwayTools.GetListing, DoorwayTools.ListArtifacts],
            ["get_profile", "get_negotiation", "get_strategy", "get_listing", "list_artifacts"]);
        Assert.Equal(
            [DoorwayTools.CreateOffer, DoorwayTools.CounterOffer, DoorwayTools.AcceptOffer, DoorwayTools.DeclineOffer, DoorwayTools.WithdrawOffer, DoorwayTools.CloseNegotiation],
            DoorwayMoves);
        Assert.All(DoorwayMoves, m => Assert.True(DoorwayTools.IsMove(m)));
        Assert.All(DoorwayReads, r => Assert.False(DoorwayTools.IsMove(r)));
        Assert.Equal((DoorwayTools.ReadKnowledge, DoorwayTools.SuggestKnowledge), ("read_knowledge", "suggest_knowledge"));
        Assert.Equal((DoorwayTools.ListNegotiations, DoorwayTools.StartNegotiation), ("list_negotiations", "start_negotiation"));
        Assert.Equal(15, list.GetAllowedToolNames().Count());

        // T47 (its 2.1): a request key is taken by what changes something: the moves, and the
        // suggestion, which is no move; T67: and the start, which is none either.
        Assert.Equal(
            [.. DoorwayMoves.Append("start_negotiation").Append("suggest_knowledge").Order(StringComparer.Ordinal)],
            list.GetAllowedToolNames().Where(DoorwayTools.TakesRequestKey).Order(StringComparer.Ordinal).ToArray());
        Assert.False(DoorwayTools.IsMove("read_knowledge"));
        Assert.False(DoorwayTools.IsMove("suggest_knowledge"));
        Assert.False(DoorwayTools.IsMove("list_negotiations"));
        Assert.False(DoorwayTools.IsMove("start_negotiation"));
        foreach (var gone in new[] { "share_contact_email", "raw_db_query" })
        {
            Assert.False(list.IsAllowed(gone));
            Assert.Null(list.GetTool(gone));
        }
    }

    [Fact]
    public void T22_01_EachRead_DeclaresWhatItsAnswerCarries_OnlyToReadIt()
    {
        var list = new ToolAllowlist();
        Assert.Equal(["DoorwayFacts"], Declared(list.GetTool("get_profile")!));
        // T67: the caller's own intent (text a user wrote), and the contact email of a deal, a class
        // of its own that no other tool declares.
        string[] negotiation =
        [
            "DoorwayFacts", "OfferNegotiationId", "NegotiationStatus", "EntityCreatedAt", "NegotiationEndsAt", "NegotiationArtifactId",
            "ArtifactDescription", "OfferAmount", "OfferCurrency", "OfferTerms", "OfferStatus"
        ];
        Assert.Equal([.. negotiation, "DealContactEmail"], Declared(list.GetTool("get_negotiation")!));
        Assert.Equal([.. negotiation, "StrategyGuardrails"], Declared(list.GetTool("start_negotiation")!));
        Assert.Equal(
            ["DoorwayFacts", "OfferNegotiationId", "NegotiationStatus", "EntityCreatedAt", "NegotiationEndsAt", "NegotiationArtifactId",
             "ArtifactName", "ArtifactDescription", "OfferAmount", "OfferCurrency"],
            Declared(list.GetTool("list_negotiations")!));
        Assert.Equal(["get_negotiation"], list.GetAllowedToolNames().Where(n => list.GetTool(n)!.GetDeclaredFieldClasses().Contains(FieldClass.DealContactEmail)));
        Assert.Equal(["DoorwayFacts", "StrategyAttachment", "StrategyBody", "StrategyGuardrails"], Declared(list.GetTool("get_strategy")!));
        Assert.Equal(["DoorwayFacts", "ArtifactName", "ArtifactDescription", "EntityCreatedAt"], Declared(list.GetTool("get_listing")!));
        Assert.Equal(["DoorwayFacts", "ArtifactName", "ArtifactDescription", "EntityCreatedAt"], Declared(list.GetTool("list_artifacts")!));
        // T22e1: a move of an offer answers the offer; the close, the negotiation's ID and status.
        foreach (var move in new[] { "create_offer", "counter_offer", "decline_offer", "withdraw_offer" })
            Assert.Equal(["DoorwayFacts", "OfferNegotiationId", "OfferAmount", "OfferCurrency", "OfferTerms", "OfferStatus"], Declared(list.GetTool(move)!));
        Assert.Equal(["OfferNegotiationId", "NegotiationStatus"], Declared(list.GetTool("close_negotiation")!));
        // T22f (3.2): the accept answers the offer and, when it took effect, the negotiation's
        // status; when it waits, the waiting accept's ID, the offer's ID and its status (DoorwayFacts).
        Assert.Equal(
            ["DoorwayFacts", "OfferNegotiationId", "OfferAmount", "OfferCurrency", "OfferTerms", "OfferStatus", "NegotiationStatus"],
            Declared(list.GetTool("accept_offer")!));
        // T47 (its 2.5): the files' texts, each of its audience's class; what became of a suggestion.
        Assert.Equal(["DoorwayFacts", "KnowledgePublic", "KnowledgePrivate"], Declared(list.GetTool("read_knowledge")!));
        Assert.Equal(["DoorwayFacts"], Declared(list.GetTool("suggest_knowledge")!));

        foreach (var name in list.GetAllowedToolNames())
        {
            var tool = list.GetTool(name)!;
            Assert.All(tool.FieldDeclarations, d => Assert.Equal([FieldAction.Read], d.AllowedActions.ToArray()));
            foreach (var identity in IdentityClasses)
                Assert.DoesNotContain(identity, tool.GetDeclaredFieldClasses());
            Assert.Empty(tool.GetDeclaredFieldClassesForAction(FieldAction.ShareOutbound));
        }
    }

    [Fact]
    public void T22_01_EveryDeclaredClass_IsOneTheAssistantMayRead()
    {
        var policy = new FieldPolicy();
        var list = new ToolAllowlist();
        var principal = FieldPrincipal.Agent("owner-sub");
        var context = FieldResourceContext.ForNegotiation("owner-sub", "other-sub");
        var accepted = FieldResourceContext.ForAcceptedNegotiation("owner-sub", "other-sub");
        foreach (var name in list.GetAllowedToolNames())
            foreach (var declared in list.GetTool(name)!.GetDeclaredFieldClasses())
            {
                // T67: the contact email of a deal, only where there is one.
                var deal = declared == FieldClass.DealContactEmail;
                Assert.True(policy.Evaluate(principal, declared, FieldAction.Read, deal ? accepted : context), $"{name}: {declared.Name}");
                if (deal)
                    Assert.False(policy.Evaluate(principal, declared, FieldAction.Read, context));
            }
    }
}
