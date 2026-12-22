using Dealoware.Domain.FieldAcl;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-26 (GA C2, task document 2.2, 3.6): the privacy rules with the Platform. The Platform
/// reads nothing and writes only its classes (the contact email with its mark, a bot's name and
/// scope); <c>ContactEmailVerified</c> and the bot classes for every caller type; the registered
/// list holds the new classes; under the rule a participant no longer writes its contact email.
/// </summary>
public class FieldPolicyPlatformTests
{
    private const string Owner = "participant:owner";
    private const string Other = "participant:other";

    private readonly FieldPolicy _policy = new();

    private static readonly FieldAction[] Actions = [FieldAction.Read, FieldAction.Write, FieldAction.List, FieldAction.ShareOutbound];

    private static readonly FieldClass[] Every =
    [
        FieldClass.LoginEmail, FieldClass.ContactEmail, FieldClass.DisplayName, FieldClass.StrategyBody,
        FieldClass.ParticipantActive, FieldClass.ArtifactName, FieldClass.ArtifactDescription,
        FieldClass.ArtifactOwnerParticipantId, FieldClass.NegotiationStatus, FieldClass.NegotiationEndsAt,
        FieldClass.NegotiationPartyA, FieldClass.NegotiationPartyB, FieldClass.NegotiationArtifactId,
        FieldClass.OfferAmount, FieldClass.OfferCurrency, FieldClass.OfferTerms, FieldClass.OfferStatus,
        FieldClass.OfferNegotiationId, FieldClass.SoftDeletedAt, FieldClass.EntityVersion, FieldClass.EntityCreatedAt,
        FieldClass.EngineSettingValue, FieldClass.ParticipantListingLimit,
        FieldClass.ContactEmailVerified, FieldClass.BotName, FieldClass.BotScope,
    ];

    private static readonly FieldClass[] PlatformWrites =
        [FieldClass.ContactEmail, FieldClass.ContactEmailVerified, FieldClass.BotName, FieldClass.BotScope];

    [Fact]
    public void T20_26_TheRegisteredList_HoldsTheNewClasses()
    {
        Assert.True(_policy.IsRegistered(FieldClass.ContactEmailVerified));
        Assert.True(_policy.IsRegistered(FieldClass.BotName));
        Assert.True(_policy.IsRegistered(FieldClass.BotScope));
        Assert.All(Every, c => Assert.True(_policy.IsRegistered(c), c.Name));
    }

    [Fact]
    public void T20_26_ThePlatform_ReadsNothing_AndWritesOnlyItsClasses()
    {
        var platform = FieldPrincipal.Platform("k1");
        Assert.Equal(PrincipalType.Platform, platform.Type);

        foreach (var context in Contexts())
        {
            Assert.Equal(PrincipalType.Platform, platform.GetTypeForContext(context));
            foreach (var fieldClass in Every)
            {
                foreach (var action in Actions)
                {
                    var expected = action == FieldAction.Write && PlatformWrites.Contains(fieldClass);
                    Assert.True(expected == _policy.Evaluate(platform, fieldClass, action, context), $"{fieldClass.Name} {action}");
                }
            }
        }
    }

    [Fact]
    public void T20_26_ContactEmailVerified_ForEveryCallerType()
    {
        var self = FieldResourceContext.ForSelfProfile(Owner);
        var before = FieldResourceContext.ForNegotiation(Owner, Other);
        var after = FieldResourceContext.ForAcceptedNegotiation(Owner, Other);
        var c = FieldClass.ContactEmailVerified;

        // User: reads its own; never writes.
        Assert.True(_policy.Evaluate(FieldPrincipal.User(Owner), c, FieldAction.Read, self));
        Assert.False(_policy.Evaluate(FieldPrincipal.User(Owner), c, FieldAction.Write, self));
        // OwnAgent: nothing.
        Assert.False(_policy.Evaluate(FieldPrincipal.Agent(Owner), c, FieldAction.Read, self));
        Assert.False(_policy.Evaluate(FieldPrincipal.Agent(Owner), c, FieldAction.Write, self));
        // Counterparty: with the email, after an accept only.
        Assert.False(_policy.Evaluate(FieldPrincipal.User(Other), c, FieldAction.Read, before));
        Assert.True(_policy.Evaluate(FieldPrincipal.User(Other), c, FieldAction.Read, after));
        Assert.False(_policy.Evaluate(FieldPrincipal.User(Other), c, FieldAction.Write, after));
        Assert.False(_policy.Evaluate(FieldPrincipal.User(Other), c, FieldAction.ShareOutbound, before));
        Assert.True(_policy.Evaluate(FieldPrincipal.User(Other), c, FieldAction.ShareOutbound, after));
        Assert.Equal(
            _policy.Evaluate(FieldPrincipal.User(Other), FieldClass.ContactEmail, FieldAction.ShareOutbound, after),
            _policy.Evaluate(FieldPrincipal.User(Other), c, FieldAction.ShareOutbound, after));
        // Stranger and the unauthenticated: nothing.
        foreach (var action in Actions)
        {
            Assert.False(_policy.Evaluate(FieldPrincipal.User("participant:stranger"), c, action, after));
            Assert.False(_policy.Evaluate(FieldPrincipal.Unauthenticated(), c, action, after));
        }

        // The operator reads; never writes.
        var owner = FieldPrincipal.CoreOwner(TestCoreOwner.Email);
        Assert.True(_policy.Evaluate(owner, c, FieldAction.Read, self));
        Assert.True(_policy.Evaluate(owner, c, FieldAction.List, self));
        Assert.False(_policy.Evaluate(owner, c, FieldAction.Write, self));
        Assert.False(_policy.Evaluate(owner, c, FieldAction.ShareOutbound, self));
    }

    [Theory]
    [MemberData(nameof(BotClasses))]
    public void T20_26_TheBotClasses_PlatformWrites_OperatorReads_EveryOtherCallerDenied(string name)
    {
        var fieldClass = name == "BotName" ? FieldClass.BotName : FieldClass.BotScope;
        foreach (var context in Contexts())
        {
            foreach (var action in Actions)
            {
                Assert.False(_policy.Evaluate(FieldPrincipal.User(Owner), fieldClass, action, context));
                Assert.False(_policy.Evaluate(FieldPrincipal.Agent(Owner), fieldClass, action, context));
                Assert.False(_policy.Evaluate(FieldPrincipal.User(Other), fieldClass, action, context));
                Assert.False(_policy.Evaluate(FieldPrincipal.User("participant:stranger"), fieldClass, action, context));
                Assert.False(_policy.Evaluate(FieldPrincipal.Unauthenticated(), fieldClass, action, context));
                Assert.Equal(action == FieldAction.Write, _policy.Evaluate(FieldPrincipal.Platform("k1"), fieldClass, action, context));
                Assert.Equal(action is FieldAction.Read or FieldAction.List,
                    _policy.Evaluate(FieldPrincipal.CoreOwner(TestCoreOwner.Email), fieldClass, action, context));
            }
        }
    }

    public static TheoryData<string> BotClasses => new() { "BotName", "BotScope" };

    [Fact]
    public void T20_26_UnderTheRule_AParticipant_NoLongerWritesItsContactEmail_ButStillReadsIt()
    {
        var user = FieldPrincipal.User(Owner);
        var today = FieldResourceContext.ForSelfProfile(Owner, contactEmailSetByPlatformOnly: false);
        var rule = FieldResourceContext.ForSelfProfile(Owner, contactEmailSetByPlatformOnly: true);

        Assert.True(_policy.Evaluate(user, FieldClass.ContactEmail, FieldAction.Write, today));
        Assert.False(_policy.Evaluate(user, FieldClass.ContactEmail, FieldAction.Write, rule));
        Assert.True(_policy.Evaluate(user, FieldClass.ContactEmail, FieldAction.Read, rule));
        Assert.True(_policy.Evaluate(user, FieldClass.DisplayName, FieldAction.Write, rule));
        Assert.True(_policy.Evaluate(FieldPrincipal.Platform("k1"), FieldClass.ContactEmail, FieldAction.Write, rule));
    }

    private static IEnumerable<FieldResourceContext> Contexts()
    {
        yield return FieldResourceContext.ForSelfProfile(Owner);
        yield return FieldResourceContext.ForSelfProfile(Owner, contactEmailSetByPlatformOnly: true);
        yield return FieldResourceContext.ForNegotiation(Owner, Other);
        yield return FieldResourceContext.ForAcceptedNegotiation(Owner, Other);
    }
}
