using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.FieldAcl;

namespace Dealoware.Api.Tests;

/// <summary>
/// T47-05 (E9.2, KNO-2, KNO-3, task document 2.3, 3.6): the two knowledge classes for every caller
/// type, in every context, on every action. The public one: <c>User</c> reads, writes and lists;
/// <c>OwnAgent</c>, <c>Counterparty</c>, <c>Stranger</c> and <c>CoreOwner</c> read. The private one:
/// <c>User</c> reads, writes and lists; <c>OwnAgent</c> reads; nobody else has anything. An
/// assistant writes neither, and nobody shares either outbound. And T47-12's unit half (2.3, 2.5): the
/// doorway's scrubber judges a field that carries its own context in that one, and every other field
/// in the answer's.
/// </summary>
public class KnowledgeFieldPolicyTests
{
    private const string Owner = "participant:t47-owner";
    private const string Other = "participant:t47-other";
    private const string Third = "participant:t47-third";

    private static readonly FieldPolicy Policy = new();

    private static readonly FieldAction[] Actions = [FieldAction.Read, FieldAction.Write, FieldAction.List, FieldAction.ShareOutbound];

    /// <summary>The contexts a file of <see cref="Owner"/> can be judged in: its own reads, a negotiation's, another's listing.</summary>
    private static readonly FieldResourceContext[] FilesOfTheOwner =
    [
        FieldResourceContext.ForSelfProfile(Owner),
        FieldResourceContext.ForNegotiation(Owner, Owner),
        FieldResourceContext.ForNegotiation(Owner, Other),
        FieldResourceContext.ForNegotiation(Owner, null),
        FieldResourceContext.ForAcceptedNegotiation(Owner, Other),
    ];

    private static FieldAction[] Allowed(FieldPrincipal principal, FieldClass fieldClass, FieldResourceContext context)
        => Actions.Where(action => Policy.Evaluate(principal, fieldClass, action, context)).ToArray();

    [Fact]
    public void T47_05_BothClasses_AreRegistered_AndNamedAsTheDocumentNamesThem()
    {
        Assert.True(Policy.IsRegistered(FieldClass.KnowledgePublic));
        Assert.True(Policy.IsRegistered(FieldClass.KnowledgePrivate));
        Assert.Equal("KnowledgePublic", FieldClass.KnowledgePublic.Name);
        Assert.Equal("KnowledgePrivate", FieldClass.KnowledgePrivate.Name);
    }

    [Fact]
    public void T47_05_TheOwner_ReadsWritesAndListsBoth_AndTheirAssistant_ReadsBoth_AndWritesNeither()
    {
        foreach (var context in FilesOfTheOwner)
            foreach (var fieldClass in new[] { FieldClass.KnowledgePublic, FieldClass.KnowledgePrivate })
            {
                Assert.Equal([FieldAction.Read, FieldAction.Write, FieldAction.List], Allowed(FieldPrincipal.User(Owner), fieldClass, context));
                Assert.Equal([FieldAction.Read], Allowed(FieldPrincipal.Agent(Owner), fieldClass, context));
                Assert.False(Policy.Evaluate(FieldPrincipal.Agent(Owner), fieldClass, FieldAction.Write, context), fieldClass.Name);
            }
    }

    [Fact]
    public void T47_05_TheOtherParty_AStranger_AndTheirAssistants_ReadThePublicOneOnly()
    {
        foreach (var context in FilesOfTheOwner)
            foreach (var caller in new[] { FieldPrincipal.User(Other), FieldPrincipal.Agent(Other), FieldPrincipal.User(Third), FieldPrincipal.Agent(Third) })
            {
                Assert.Contains(caller.GetTypeForContext(context), new[] { PrincipalType.Counterparty, PrincipalType.Stranger });
                Assert.Equal([FieldAction.Read], Allowed(caller, FieldClass.KnowledgePublic, context));
                Assert.Empty(Allowed(caller, FieldClass.KnowledgePrivate, context));
            }
    }

    [Fact]
    public void T47_05_TheOperator_ReadsThePublicOneOnly_ThePlatformAndTheUnauthenticated_Nothing()
    {
        foreach (var context in FilesOfTheOwner)
        {
            Assert.Equal([FieldAction.Read], Allowed(FieldPrincipal.CoreOwner(TestCoreOwner.Email), FieldClass.KnowledgePublic, context));
            Assert.Empty(Allowed(FieldPrincipal.CoreOwner(TestCoreOwner.Email), FieldClass.KnowledgePrivate, context));
            foreach (var caller in new[] { FieldPrincipal.Platform("k1"), FieldPrincipal.Unauthenticated() })
            {
                Assert.Empty(Allowed(caller, FieldClass.KnowledgePublic, context));
                Assert.Empty(Allowed(caller, FieldClass.KnowledgePrivate, context));
            }
        }
    }

    [Fact]
    public void T47_05_ARowOfSomeoneElse_JudgedByItsOwnOwner_KeepsItsPrivateTextFromTheCaller()
    {
        // The context is built from the row's owner (task document 2.3): a private row picked by
        // mistake as the caller's own is refused, on a route (User) and at the doorway (Agent).
        foreach (var context in new[] { FieldResourceContext.ForNegotiation(Other, Owner), FieldResourceContext.ForNegotiation(Other, null) })
            foreach (var caller in new[] { FieldPrincipal.User(Owner), FieldPrincipal.Agent(Owner) })
                Assert.False(Policy.Evaluate(caller, FieldClass.KnowledgePrivate, FieldAction.Read, context));

        // The context that trusts the code which picked the row would have let it through.
        Assert.True(Policy.Evaluate(FieldPrincipal.Agent(Owner), FieldClass.KnowledgePrivate, FieldAction.Read, FieldResourceContext.ForSelfProfile(Owner)));
    }

    // ---- T47-12: the scrubber -----------------------------------------------------------------

    /// <summary>What the scrubber leaves of these fields for the owner's assistant, as the doorway asks it.</summary>
    private static ScrubbedToolResponse Scrubbed(params AgentContextField[] fields)
        => new AgentContextScrubber(Policy).Scrub(
            ToolResponse.Ok("read_knowledge", fields), FieldPrincipal.Agent(Owner), FieldResourceContext.ForSelfProfile(Owner), FieldAction.Read);

    [Fact]
    public void T47_12_APrivateText_WithTheOtherSidesContext_IsStripped_AsTheCounterpartyAndAsAStranger()
    {
        var counterparty = FieldResourceContext.ForNegotiation(Other, Owner);
        var stranger = FieldResourceContext.ForNegotiation(Other, null);
        Assert.Equal(PrincipalType.Counterparty, FieldPrincipal.Agent(Owner).GetTypeForContext(counterparty));
        Assert.Equal(PrincipalType.Stranger, FieldPrincipal.Agent(Owner).GetTypeForContext(stranger));
        foreach (var context in new[] { counterparty, stranger })
        {
            var scrubbed = Scrubbed(
                AgentContextField.Create("files.0.whose", FieldClass.DoorwayFacts, "you"),
                AgentContextField.Create("files.0.text", FieldClass.KnowledgePrivate, "Theirs.", context),
                AgentContextField.Create("files.1.text", FieldClass.KnowledgePublic, "Theirs, for all.", context),
                AgentContextField.Create("files.2.text", FieldClass.KnowledgePrivate, "Ours.", FieldResourceContext.ForNegotiation(Owner, Owner)));
            Assert.Equal(["files.0.whose", "files.1.text", "files.2.text"], scrubbed.AllowedFields.Select(f => f.Name));
            Assert.Equal(1, scrubbed.StrippedFieldCount);
        }
    }

    [Fact]
    public void T47_12_AFieldWithNoContextOfItsOwn_IsJudgedAsBefore_InTheWholeAnswers()
    {
        var plain = AgentContextField.Create("text", FieldClass.KnowledgePrivate, "Ours.");
        Assert.Null(plain.ResourceContext);
        Assert.Equal(0, Scrubbed(plain).StrippedFieldCount);

        var asTheirs = new AgentContextScrubber(Policy).Scrub(
            ToolResponse.Ok("read_knowledge", plain, AgentContextField.Create("own", FieldClass.KnowledgePrivate, "Ours.", FieldResourceContext.ForSelfProfile(Owner))),
            FieldPrincipal.Agent(Owner), FieldResourceContext.ForNegotiation(Other, Owner), FieldAction.Read);
        Assert.Equal(["own"], asTheirs.AllowedFields.Select(f => f.Name));
        Assert.Equal(1, asTheirs.StrippedFieldCount);
    }
}
