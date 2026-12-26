using Dealoware.Domain.FieldAcl;

namespace Dealoware.Api.Tests;

/// <summary>
/// T49-30 (GA C2, T49 task document 2.7): the three classes of a rating, and the class of the
/// feedback after a deal, over every caller type and action. The Platform writes a rating's three
/// and reads none. A person reads the level and the reasons of its own rating, and neither writes,
/// lists nor shares them; nobody reads the score. A person reads and writes the feedback of its own
/// side, and nobody else does either, the other party and the Platform included. An own assistant,
/// the other party, a stranger, the operator and an unsigned caller are denied all four.
/// </summary>
public class RatingFieldPolicyTests
{
    private const string Caller = "participant:t49-caller";
    private const string Other = "participant:t49-other";

    private static readonly FieldPolicy Policy = new();

    private static readonly FieldAction[] Actions = [FieldAction.Read, FieldAction.Write, FieldAction.List, FieldAction.ShareOutbound];

    private static readonly FieldClass[] Classes = [FieldClass.RatingScore, FieldClass.RatingLevel, FieldClass.RatingReasons];

    /// <summary>The caller as the resource's owner, as <c>GET /profile/standing</c> asks.</summary>
    private static FieldResourceContext Own => FieldResourceContext.ForSelfProfile(Caller);

    /// <summary>Every context in which the resource is not the caller's own.</summary>
    private static FieldResourceContext[] Others =>
    [
        FieldResourceContext.ForSelfProfile(Other),
        FieldResourceContext.ForSelfProfile(string.Empty),
        FieldResourceContext.ForNegotiation(Other, Caller),
        FieldResourceContext.ForAcceptedNegotiation(Other, Caller),
    ];

    [Fact]
    public void T49_30_TheThreeClasses_AreRegistered_UnderTheirNames()
    {
        Assert.Equal(["RatingScore", "RatingLevel", "RatingReasons"], Classes.Select(c => c.Name));
        Assert.All(Classes, c => Assert.True(Policy.IsRegistered(c), c.Name));
        Assert.All(Classes, c => Assert.True(Policy.IsRegistered(FieldClass.Custom(c.Name)), c.Name));
        Assert.False(Policy.IsRegistered(FieldClass.Custom("Rating")));
    }

    [Fact]
    public void T49_30_DealFeedback_IsRegistered_UnderItsName()
    {
        Assert.Equal("DealFeedback", FieldClass.DealFeedback.Name);
        Assert.True(Policy.IsRegistered(FieldClass.DealFeedback));
        Assert.True(Policy.IsRegistered(FieldClass.Custom("DealFeedback")));
    }

    [Fact]
    public void T49_30_DealFeedback_IsReadAndWrittenByItsGiver_AndByNobodyElse()
    {
        FieldResourceContext[] every = [.. Others, Own, FieldResourceContext.ForNegotiation(Caller, Other), FieldResourceContext.ForAcceptedNegotiation(Caller, Other)];
        FieldPrincipal[] denied =
        [
            FieldPrincipal.Platform("k1"),
            FieldPrincipal.Agent(Caller),
            FieldPrincipal.CoreOwner(TestCoreOwner.Email),
            FieldPrincipal.User("participant:t49-stranger"),
            FieldPrincipal.Unauthenticated(),
        ];
        foreach (var action in Actions)
        {
            var expected = action is FieldAction.Read or FieldAction.Write;
            Assert.True(expected == Policy.Evaluate(FieldPrincipal.User(Caller), FieldClass.DealFeedback, action, Own), $"{action}, own");
            // As the other party of an accepted negotiation, as a stranger, and with no owner named.
            Assert.All(Others, c => Assert.False(Policy.Evaluate(FieldPrincipal.User(Caller), FieldClass.DealFeedback, action, c), $"{action}, another's"));
            Assert.All(denied, p => Assert.All(every, c =>
                Assert.False(Policy.Evaluate(p, FieldClass.DealFeedback, action, c), $"{p.Type} {action}")));
        }
    }

    [Fact]
    public void T49_30_APerson_ReadsTheLevelAndReasonsOfItsOwn_AndNothingElse()
    {
        var person = FieldPrincipal.User(Caller);
        foreach (var fieldClass in Classes)
        {
            foreach (var action in Actions)
            {
                var expected = action == FieldAction.Read && fieldClass != FieldClass.RatingScore;
                Assert.True(expected == Policy.Evaluate(person, fieldClass, action, Own), $"{fieldClass.Name} {action}, own");
                // As the other party (before and after an accept), as a stranger, and with no owner named.
                Assert.All(Others, c => Assert.False(Policy.Evaluate(person, fieldClass, action, c), $"{fieldClass.Name} {action}, another's"));
            }
        }
    }

    [Fact]
    public void T49_30_ThePlatform_WritesAllThree_AndReadsNone()
    {
        var platform = FieldPrincipal.Platform("k1");
        foreach (var context in Others.Append(Own))
        {
            foreach (var fieldClass in Classes)
            {
                foreach (var action in Actions)
                    Assert.True((action == FieldAction.Write) == Policy.Evaluate(platform, fieldClass, action, context), $"{fieldClass.Name} {action}");
            }
        }
    }

    [Fact]
    public void T49_30_AnAssistant_TheOperator_AStrangerAndAnUnsignedCaller_AreDeniedAll()
    {
        FieldPrincipal[] denied =
        [
            FieldPrincipal.Agent(Caller),
            FieldPrincipal.CoreOwner(TestCoreOwner.Email),
            FieldPrincipal.User("participant:t49-stranger"),
            FieldPrincipal.Unauthenticated(),
        ];
        foreach (var principal in denied)
        {
            foreach (var context in Others.Append(Own).Append(FieldResourceContext.ForAcceptedNegotiation(Caller, Other)))
            {
                foreach (var fieldClass in Classes)
                    Assert.All(Actions, a => Assert.False(Policy.Evaluate(principal, fieldClass, a, context), $"{principal.Type} {fieldClass.Name} {a}"));
            }
        }
    }
}
