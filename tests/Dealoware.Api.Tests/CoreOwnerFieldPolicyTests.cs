using Dealoware.Domain.FieldAcl;

namespace Dealoware.Api.Tests;

/// <summary>
/// TD-ADM-002 / TD-ADM-005: CoreOwner FieldPolicy dual wall. No parallel ACL.
/// </summary>
public class CoreOwnerFieldPolicyTests
{
    private readonly FieldPolicy _policy = new();
    private readonly FieldPrincipal _owner = FieldPrincipal.CoreOwner(TestCoreOwner.Email);
    private readonly FieldResourceContext _ctx = FieldResourceContext.ForSelfProfile("participant:someone");

    [Fact]
    public void TdAdm002_CoreOwnerPrincipal_IsNotRemappedByResourceOwnership()
    {
        Assert.Equal(PrincipalType.CoreOwner, _owner.Type);
        Assert.Equal(PrincipalType.CoreOwner, _owner.GetTypeForContext(_ctx));
        Assert.NotEqual(PrincipalType.User, _owner.GetTypeForContext(_ctx));
        Assert.NotEqual(PrincipalType.Stranger, _owner.GetTypeForContext(_ctx));
    }

    [Fact]
    public void TdAdm005_UnregisteredFieldClass_DeniedForCoreOwner()
    {
        var unknown = FieldClass.Custom("PasswordHash");
        Assert.False(_policy.IsRegistered(unknown));
        Assert.False(_policy.Evaluate(_owner, unknown, FieldAction.Read, _ctx));
        Assert.False(_policy.Evaluate(_owner, unknown, FieldAction.Write, _ctx));
    }

    [Fact]
    public void TdAdm005_StrategyBody_DeniedForCoreOwner()
    {
        Assert.False(_policy.Evaluate(_owner, FieldClass.StrategyBody, FieldAction.Read, _ctx));
        Assert.False(_policy.Evaluate(_owner, FieldClass.StrategyBody, FieldAction.Write, _ctx));
    }

    /// <summary>
    /// T63-31 (task document 3.6): the operator keeps the platform's default strategies, both
    /// classes, and gains nothing of a participant's strategy: <c>StrategyBody</c>,
    /// <c>StrategyGuardrails</c>, <c>StrategyAttachment</c> and <c>StrategyDefaults</c> stay denied
    /// on every action, in every context.
    /// </summary>
    [Fact]
    public void T63_31_CoreOwner_KeepsThePlatformDefaults_AndIsStillDeniedEveryStrategyClassOfAParticipant()
    {
        foreach (var fieldClass in new[] { FieldClass.PlatformDefaultStrategy, FieldClass.PlatformDefaultGuidance })
        {
            Assert.True(_policy.Evaluate(_owner, fieldClass, FieldAction.Read, _ctx), fieldClass.Name);
            Assert.True(_policy.Evaluate(_owner, fieldClass, FieldAction.Write, _ctx), fieldClass.Name);
            Assert.True(_policy.Evaluate(_owner, fieldClass, FieldAction.List, _ctx), fieldClass.Name);
            Assert.False(_policy.Evaluate(_owner, fieldClass, FieldAction.ShareOutbound, _ctx), fieldClass.Name);
        }

        var contexts = new[]
        {
            _ctx,
            FieldResourceContext.ForSelfProfile(string.Empty),
            FieldResourceContext.ForNegotiation("participant:a", "participant:b"),
            FieldResourceContext.ForAcceptedNegotiation("participant:a", "participant:b"),
        };
        foreach (var fieldClass in new[] { FieldClass.StrategyBody, FieldClass.StrategyGuardrails, FieldClass.StrategyAttachment, FieldClass.StrategyDefaults })
            foreach (var context in contexts)
                foreach (var action in new[] { FieldAction.Read, FieldAction.Write, FieldAction.List, FieldAction.ShareOutbound })
                    Assert.False(_policy.Evaluate(_owner, fieldClass, action, context), $"{fieldClass.Name} {action}");
    }

    /// <summary>
    /// T47-05 (task document 2.3, 3.6): the operator reads a public knowledge text, as whoever can
    /// see a listing, and nothing else of knowledge: no list, no write, no share, and nothing of a
    /// private one in any context.
    /// </summary>
    [Fact]
    public void T47_05_CoreOwner_ReadsPublicKnowledgeOnly()
    {
        var contexts = new[]
        {
            _ctx,
            FieldResourceContext.ForSelfProfile(string.Empty),
            FieldResourceContext.ForNegotiation("participant:a", "participant:b"),
            FieldResourceContext.ForAcceptedNegotiation("participant:a", "participant:b"),
        };
        foreach (var context in contexts)
            foreach (var action in new[] { FieldAction.Read, FieldAction.Write, FieldAction.List, FieldAction.ShareOutbound })
            {
                Assert.Equal(action == FieldAction.Read, _policy.Evaluate(_owner, FieldClass.KnowledgePublic, action, context));
                Assert.False(_policy.Evaluate(_owner, FieldClass.KnowledgePrivate, action, context), action.ToString());
            }
    }

    [Fact]
    public void TdAdm005_LoginEmail_ReadOnly_NoGenericWrite()
    {
        Assert.True(_policy.Evaluate(_owner, FieldClass.LoginEmail, FieldAction.Read, _ctx));
        Assert.False(_policy.Evaluate(_owner, FieldClass.LoginEmail, FieldAction.Write, _ctx));
    }

    [Theory]
    [InlineData("DisplayName", true, true)]
    [InlineData("ParticipantActive", true, true)]
    [InlineData("ArtifactName", true, true)]
    [InlineData("ArtifactDescription", true, true)]
    [InlineData("ArtifactOwnerParticipantId", true, true)]
    [InlineData("NegotiationStatus", true, true)]
    [InlineData("NegotiationEndsAt", true, true)]
    [InlineData("NegotiationPartyA", true, false)]
    [InlineData("NegotiationPartyB", true, false)]
    [InlineData("NegotiationArtifactId", true, false)]
    [InlineData("OfferAmount", true, false)]
    [InlineData("OfferCurrency", true, false)]
    [InlineData("OfferTerms", true, false)]
    [InlineData("OfferStatus", true, true)]
    [InlineData("OfferNegotiationId", true, false)]
    [InlineData("SoftDeletedAt", true, false)]
    [InlineData("EntityVersion", true, false)]
    [InlineData("EntityCreatedAt", true, false)]
    public void TdAdm005_CoreOwner_RegisteredEntityFields(string name, bool canRead, bool canWrite)
    {
        var field = FieldClass.Custom(name);
        Assert.True(_policy.IsRegistered(field), $"{name} should be registered");
        Assert.Equal(canRead, _policy.Evaluate(_owner, field, FieldAction.Read, _ctx));
        Assert.Equal(canWrite, _policy.Evaluate(_owner, field, FieldAction.Write, _ctx));
        Assert.False(_policy.Evaluate(_owner, field, FieldAction.ShareOutbound, _ctx));
    }

    /// <summary>
    /// The owner's decision "Cancel only": the console can cancel an open offer
    /// and close or expire a negotiation; an offer's amount, currency and terms
    /// stay exactly as the party sent them. Read and list are unchanged.
    /// </summary>
    [Theory]
    [InlineData("OfferAmount")]
    [InlineData("OfferCurrency")]
    [InlineData("OfferTerms")]
    public void TdAdm005_CoreOwner_NeverWritesWhatAPartySentInAnOffer(string name)
    {
        var field = FieldClass.Custom(name);
        Assert.False(_policy.Evaluate(_owner, field, FieldAction.Write, _ctx));
        Assert.False(_policy.Evaluate(_owner, field, FieldAction.Write, FieldResourceContext.ForNegotiation("participant:a", "participant:b")));
        Assert.True(_policy.Evaluate(_owner, field, FieldAction.Read, _ctx));
        Assert.True(_policy.Evaluate(_owner, field, FieldAction.List, _ctx));
        Assert.True(_policy.Evaluate(_owner, FieldClass.OfferStatus, FieldAction.Write, _ctx));
    }

    [Fact]
    public void TdAdm005_ParticipantUser_DeniedOnAdminEntityFieldClasses()
    {
        var user = FieldPrincipal.User("participant:owner");
        var ownerCtx = FieldResourceContext.ForSelfProfile("participant:owner");
        Assert.False(_policy.Evaluate(user, FieldClass.ArtifactName, FieldAction.Read, ownerCtx));
        Assert.False(_policy.Evaluate(user, FieldClass.NegotiationStatus, FieldAction.Write, ownerCtx));
        Assert.False(_policy.Evaluate(user, FieldClass.OfferAmount, FieldAction.Read, ownerCtx));
        Assert.False(_policy.Evaluate(user, FieldClass.ParticipantActive, FieldAction.Write, ownerCtx));
    }

    [Fact]
    public void TdAdm007_NoParallelAcl_UserEmailIsNotCoreOwner()
    {
        var lookalike = FieldPrincipal.User(TestCoreOwner.Email);
        var ctx = FieldResourceContext.ForSelfProfile(TestCoreOwner.Email);
        Assert.Equal(PrincipalType.User, lookalike.GetTypeForContext(ctx));
        Assert.False(_policy.Evaluate(lookalike, FieldClass.ArtifactName, FieldAction.Read, ctx));
    }
}
