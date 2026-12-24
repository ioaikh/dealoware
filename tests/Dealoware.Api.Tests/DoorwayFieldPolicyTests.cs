using Dealoware.Domain.FieldAcl;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22-34 (task document 3.6, question 11 (a)): the rulebook's changes for the assistant.
/// <c>OwnAgent</c> reads and lists <c>StrategyBody</c> and never writes it; it is denied
/// <c>ContactEmail</c> and <c>DisplayName</c>; it reads <c>DoorwayFacts</c> and the deal classes
/// its reads declare, and writes, lists and shares none of them. <c>User</c> is unchanged but for
/// reading <c>DoorwayFacts</c>, and no other caller type's rule changes.
/// </summary>
public class DoorwayFieldPolicyTests
{
    private const string Owner = "owner-sub";
    private const string Other = "other-sub";

    private static readonly FieldPolicy Policy = new();

    private static readonly FieldAction[] Actions = [FieldAction.Read, FieldAction.Write, FieldAction.List, FieldAction.ShareOutbound];

    private static readonly FieldClass[] DealClasses =
    [
        FieldClass.NegotiationStatus, FieldClass.NegotiationEndsAt, FieldClass.NegotiationArtifactId, FieldClass.OfferAmount,
        FieldClass.OfferCurrency, FieldClass.OfferTerms, FieldClass.OfferStatus, FieldClass.OfferNegotiationId,
        FieldClass.ArtifactName, FieldClass.ArtifactDescription, FieldClass.EntityCreatedAt
    ];

    private static FieldResourceContext Context => FieldResourceContext.ForNegotiation(Owner, Other);

    private static bool Allows(FieldPrincipal principal, FieldClass fieldClass, FieldAction action)
        => Policy.Evaluate(principal, fieldClass, action, Context);

    [Fact]
    public void T22_34_DoorwayFacts_IsRegistered_ReadByTheOwnerAndItsAgent_NothingElseToAnyone()
    {
        Assert.True(Policy.IsRegistered(FieldClass.DoorwayFacts));
        foreach (var action in Actions)
        {
            Assert.Equal(action == FieldAction.Read, Allows(FieldPrincipal.Agent(Owner), FieldClass.DoorwayFacts, action));
            Assert.Equal(action == FieldAction.Read, Allows(FieldPrincipal.User(Owner), FieldClass.DoorwayFacts, action));
            Assert.False(Allows(FieldPrincipal.Agent(Other), FieldClass.DoorwayFacts, action));
            Assert.False(Allows(FieldPrincipal.User(Other), FieldClass.DoorwayFacts, action));
            Assert.False(Allows(FieldPrincipal.User("stranger-sub"), FieldClass.DoorwayFacts, action));
            Assert.False(Allows(FieldPrincipal.Unauthenticated(), FieldClass.DoorwayFacts, action));
            Assert.False(Allows(FieldPrincipal.Platform("k1"), FieldClass.DoorwayFacts, action));
        }
    }

    [Fact]
    public void T22_34_TheDealClasses_ReadByOwnAgentOnly_NeverWrittenListedOrShared()
    {
        foreach (var dealClass in DealClasses)
        {
            Assert.True(Policy.IsRegistered(dealClass), dealClass.Name);
            foreach (var action in Actions)
            {
                Assert.Equal(action == FieldAction.Read, Allows(FieldPrincipal.Agent(Owner), dealClass, action));
                // The other side's agent and a stranger's: nothing.
                Assert.False(Allows(FieldPrincipal.Agent(Other), dealClass, action), $"{dealClass.Name} {action}");
                Assert.False(Allows(FieldPrincipal.Agent("stranger-sub"), dealClass, action), $"{dealClass.Name} {action}");
            }
        }
    }

    [Fact]
    public void T22_34_OwnAgent_IsDeniedContactEmailAndDisplayName_OnEveryAction_LoginEmailStillDenied()
    {
        foreach (var identity in new[] { FieldClass.ContactEmail, FieldClass.DisplayName, FieldClass.LoginEmail })
            foreach (var action in Actions)
            {
                Assert.False(Allows(FieldPrincipal.Agent(Owner), identity, action), $"{identity.Name} {action}");
                Assert.False(Policy.Evaluate(FieldPrincipal.Agent(Owner), identity, action, FieldResourceContext.ForAcceptedNegotiation(Owner, Other)));
                Assert.False(Policy.Evaluate(FieldPrincipal.Agent(Owner), identity, action, FieldResourceContext.ForSelfProfile(Owner)));
            }
    }

    [Fact]
    public void T22_34_StrategyBody_ReadAndListedByOwnAgent_NeverWritten()
    {
        Assert.True(Allows(FieldPrincipal.Agent(Owner), FieldClass.StrategyBody, FieldAction.Read));
        Assert.True(Allows(FieldPrincipal.Agent(Owner), FieldClass.StrategyBody, FieldAction.List));
        Assert.False(Allows(FieldPrincipal.Agent(Owner), FieldClass.StrategyBody, FieldAction.Write));
        Assert.False(Allows(FieldPrincipal.Agent(Owner), FieldClass.StrategyBody, FieldAction.ShareOutbound));
        Assert.False(Allows(FieldPrincipal.Agent(Other), FieldClass.StrategyBody, FieldAction.Read));
    }

    [Fact]
    public void T22_34_NoOtherCallerTypesRule_Changed()
    {
        // User: its own identity read and written as before; no deal class rule of its own.
        foreach (var identity in new[] { FieldClass.ContactEmail, FieldClass.DisplayName, FieldClass.StrategyBody })
            foreach (var action in new[] { FieldAction.Read, FieldAction.Write, FieldAction.List })
                Assert.True(Allows(FieldPrincipal.User(Owner), identity, action), $"{identity.Name} {action}");
        foreach (var dealClass in DealClasses)
            foreach (var action in Actions)
                Assert.False(Allows(FieldPrincipal.User(Owner), dealClass, action), $"{dealClass.Name} {action}");

        // Counterparty: reads the display name, not the contact email before a grant.
        Assert.True(Allows(FieldPrincipal.User(Other), FieldClass.DisplayName, FieldAction.Read));
        Assert.False(Allows(FieldPrincipal.User(Other), FieldClass.ContactEmail, FieldAction.Read));

        // CoreOwner: its deal-class rules as before (an offer's status written, its amount only read).
        var console = FieldPrincipal.CoreOwner("owner@example.com");
        Assert.True(Allows(console, FieldClass.OfferStatus, FieldAction.Write));
        Assert.True(Allows(console, FieldClass.OfferAmount, FieldAction.Read));
        Assert.False(Allows(console, FieldClass.OfferAmount, FieldAction.Write));
        Assert.False(Allows(console, FieldClass.StrategyBody, FieldAction.Read));
        Assert.True(Allows(console, FieldClass.DisplayName, FieldAction.Write));

        // The Platform: writes the contact email, reads nothing.
        Assert.True(Allows(FieldPrincipal.Platform("k1"), FieldClass.ContactEmail, FieldAction.Write));
        Assert.False(Allows(FieldPrincipal.Platform("k1"), FieldClass.OfferAmount, FieldAction.Read));
    }
}
