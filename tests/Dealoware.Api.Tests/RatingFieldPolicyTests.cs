using Dealoware.Domain.FieldAcl;

namespace Dealoware.Api.Tests;

/// <summary>
/// T49-30 (GA C2, T49 task document 2.7): the three classes of a rating over every caller type and
/// action. The Platform writes all three and reads none. A person reads the level and the reasons
/// of its own rating, and neither writes, lists nor shares them; nobody reads the score. An own
/// assistant, the other party, a stranger, the operator and an unsigned caller are denied all three.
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
