using Dealoware.Api.Doorway;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.FieldAcl;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22-01 (task document 3.1): the assistant's list holds the five reads and the six moves (the
/// accept from T22f), each declaring only what its answer carries and only to read it; no tool
/// declares an identity class or a share, and <c>share_contact_email</c> is gone.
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
    public void T22_01_TheList_IsTheEleven_TheFiveReads_AndTheSixMoves()
    {
        var list = new ToolAllowlist();
        Assert.Equal(
            ["accept_offer", "close_negotiation", "counter_offer", "create_offer", "decline_offer", "get_listing", "get_negotiation", "get_profile",
             "get_strategy", "list_artifacts", "withdraw_offer"],
            list.GetAllowedToolNames().Order(StringComparer.Ordinal));
        Assert.Equal(
            [DoorwayTools.GetProfile, DoorwayTools.GetNegotiation, DoorwayTools.GetStrategy, DoorwayTools.GetListing, DoorwayTools.ListArtifacts],
            ["get_profile", "get_negotiation", "get_strategy", "get_listing", "list_artifacts"]);
        Assert.Equal(
            [DoorwayTools.CreateOffer, DoorwayTools.CounterOffer, DoorwayTools.AcceptOffer, DoorwayTools.DeclineOffer, DoorwayTools.WithdrawOffer, DoorwayTools.CloseNegotiation],
            DoorwayMoves);
        Assert.All(DoorwayMoves, m => Assert.True(DoorwayTools.IsMove(m)));
        Assert.All(DoorwayReads, r => Assert.False(DoorwayTools.IsMove(r)));
        Assert.Equal(11, list.GetAllowedToolNames().Count());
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
        Assert.Equal(
            ["DoorwayFacts", "OfferNegotiationId", "NegotiationStatus", "EntityCreatedAt", "NegotiationEndsAt", "NegotiationArtifactId",
             "OfferAmount", "OfferCurrency", "OfferTerms", "OfferStatus"],
            Declared(list.GetTool("get_negotiation")!));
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
        foreach (var name in list.GetAllowedToolNames())
            foreach (var declared in list.GetTool(name)!.GetDeclaredFieldClasses())
                Assert.True(policy.Evaluate(principal, declared, FieldAction.Read, context), $"{name}: {declared.Name}");
    }
}
