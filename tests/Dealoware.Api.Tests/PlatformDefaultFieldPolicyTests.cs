using Dealoware.Domain.FieldAcl;

namespace Dealoware.Api.Tests;

/// <summary>
/// T63-31 (task document 2.5, 3.6): the two field classes of the platform's default strategies,
/// by principal type. <c>CoreOwner</c> reads, writes and lists both. <c>User</c>, asked with the
/// caller as the resource's owner (a platform default belongs to no participant), reads and lists
/// <c>PlatformDefaultStrategy</c> only, never writes it, and is denied <c>PlatformDefaultGuidance</c>.
/// <c>OwnAgent</c>, <c>Counterparty</c>, <c>Stranger</c>, <c>Platform</c> and
/// <c>Unauthenticated</c> are denied both, and no caller shares either outbound. No strategy class
/// of a participant changes for <c>CoreOwner</c> (the rest of T63-31 is in
/// <c>CoreOwnerFieldPolicyTests</c>).
/// </summary>
public class PlatformDefaultFieldPolicyTests
{
    private const string Caller = "participant:t63-caller";
    private const string Other = "participant:t63-other";

    private static readonly FieldPolicy Policy = new();

    private static readonly FieldAction[] Actions = [FieldAction.Read, FieldAction.Write, FieldAction.List, FieldAction.ShareOutbound];

    private static readonly FieldClass[] Classes = [FieldClass.PlatformDefaultStrategy, FieldClass.PlatformDefaultGuidance];

    /// <summary>A person's read: the caller as the resource's owner, as <c>StrategyDefaultsEndpoints</c> asks.</summary>
    private static FieldResourceContext PersonsRead => FieldResourceContext.ForSelfProfile(Caller);

    /// <summary>The console's read: no participant owns the row.</summary>
    private static FieldResourceContext ConsolesRead => FieldResourceContext.ForSelfProfile(string.Empty);

    /// <summary>Every context a participant caller could be asked in.</summary>
    private static FieldResourceContext[] Contexts =>
    [
        PersonsRead,
        ConsolesRead,
        FieldResourceContext.ForNegotiation(Caller, Other),
        FieldResourceContext.ForNegotiation(Other, Caller),
        FieldResourceContext.ForAcceptedNegotiation(Caller, Other),
        FieldResourceContext.ForAcceptedNegotiation(Other, Caller),
    ];

    [Fact]
    public void T63_31_BothClasses_AreRegistered_AndNamedAsTheDocumentNamesThem()
    {
        Assert.True(Policy.IsRegistered(FieldClass.PlatformDefaultStrategy));
        Assert.True(Policy.IsRegistered(FieldClass.PlatformDefaultGuidance));
        Assert.Equal("PlatformDefaultStrategy", FieldClass.PlatformDefaultStrategy.Name);
        Assert.Equal("PlatformDefaultGuidance", FieldClass.PlatformDefaultGuidance.Name);
        Assert.True(Policy.IsRegistered(FieldClass.Custom("PlatformDefaultStrategy")));
    }

    [Fact]
    public void T63_31_CoreOwner_ReadsWritesAndListsBoth_SharesNeither()
    {
        var console = FieldPrincipal.CoreOwner(TestCoreOwner.Email);
        foreach (var fieldClass in Classes)
            foreach (var context in new[] { ConsolesRead, PersonsRead, FieldResourceContext.ForNegotiation(Caller, Other) })
            {
                Assert.True(Policy.Evaluate(console, fieldClass, FieldAction.Read, context), fieldClass.Name);
                Assert.True(Policy.Evaluate(console, fieldClass, FieldAction.Write, context), fieldClass.Name);
                Assert.True(Policy.Evaluate(console, fieldClass, FieldAction.List, context), fieldClass.Name);
                Assert.False(Policy.Evaluate(console, fieldClass, FieldAction.ShareOutbound, context), fieldClass.Name);
            }
    }

    [Fact]
    public void T63_31_User_AsTheResourcesOwner_ReadsAndListsTheDefault_NeverWritesIt_AndNeverReadsTheGuidance()
    {
        var person = FieldPrincipal.User(Caller);
        Assert.Equal(PrincipalType.User, person.GetTypeForContext(PersonsRead));

        Assert.True(Policy.Evaluate(person, FieldClass.PlatformDefaultStrategy, FieldAction.Read, PersonsRead));
        Assert.True(Policy.Evaluate(person, FieldClass.PlatformDefaultStrategy, FieldAction.List, PersonsRead));
        Assert.False(Policy.Evaluate(person, FieldClass.PlatformDefaultStrategy, FieldAction.Write, PersonsRead));
        Assert.False(Policy.Evaluate(person, FieldClass.PlatformDefaultStrategy, FieldAction.ShareOutbound, PersonsRead));

        foreach (var action in Actions)
            Assert.False(Policy.Evaluate(person, FieldClass.PlatformDefaultGuidance, action, PersonsRead), action.ToString());
    }

    [Fact]
    public void T63_31_User_NotTheResourcesOwner_IsStrangerOrCounterparty_AndDeniedBoth()
    {
        var person = FieldPrincipal.User(Caller);
        // The console's context, a negotiation where the caller is the other side, and one where it is no party.
        var notOwner = new[]
        {
            (ConsolesRead, PrincipalType.Stranger),
            (FieldResourceContext.ForSelfProfile(Other), PrincipalType.Stranger),
            (FieldResourceContext.ForNegotiation(Other, Caller), PrincipalType.Counterparty),
            (FieldResourceContext.ForAcceptedNegotiation(Other, Caller), PrincipalType.Counterparty),
        };
        foreach (var (context, type) in notOwner)
        {
            Assert.Equal(type, person.GetTypeForContext(context));
            foreach (var fieldClass in Classes)
                foreach (var action in Actions)
                    Assert.False(Policy.Evaluate(person, fieldClass, action, context), $"{type} {fieldClass.Name} {action}");
        }
    }

    [Fact]
    public void T63_31_OwnAgent_PlatformAndUnauthenticated_AreDeniedBoth_InEveryContext()
    {
        var callers = new[]
        {
            FieldPrincipal.Agent(Caller),
            FieldPrincipal.Agent(Other),
            FieldPrincipal.Platform("k1"),
            FieldPrincipal.Unauthenticated(),
        };
        foreach (var principal in callers)
            foreach (var context in Contexts)
                foreach (var fieldClass in Classes)
                    foreach (var action in Actions)
                        Assert.False(Policy.Evaluate(principal, fieldClass, action, context), $"{principal.Type} {fieldClass.Name} {action}");

        // The caller's own assistant, asked as the person is asked: OwnAgent, and denied.
        Assert.Equal(PrincipalType.OwnAgent, FieldPrincipal.Agent(Caller).GetTypeForContext(PersonsRead));
    }

    [Fact]
    public void T63_31_NoCallerSharesEitherOutbound()
    {
        var callers = new[]
        {
            FieldPrincipal.CoreOwner(TestCoreOwner.Email),
            FieldPrincipal.User(Caller),
            FieldPrincipal.User(Other),
            FieldPrincipal.Agent(Caller),
            FieldPrincipal.Platform("k1"),
            FieldPrincipal.Unauthenticated(),
        };
        foreach (var principal in callers)
            foreach (var context in Contexts)
                foreach (var fieldClass in Classes)
                    Assert.False(Policy.Evaluate(principal, fieldClass, FieldAction.ShareOutbound, context), $"{principal.Type} {fieldClass.Name}");
    }

    [Fact]
    public void T63_31_ThePersonsStrategyClasses_AreUnchanged_NeitherNewClassOpensThem()
    {
        // A person still holds every right on its own strategy classes; its assistant reads the
        // guardrails and the copy and never writes them; the profile defaults are the person's alone.
        var person = FieldPrincipal.User(Caller);
        var agent = FieldPrincipal.Agent(Caller);
        foreach (var fieldClass in new[] { FieldClass.StrategyBody, FieldClass.StrategyGuardrails, FieldClass.StrategyAttachment, FieldClass.StrategyDefaults })
            foreach (var action in new[] { FieldAction.Read, FieldAction.Write, FieldAction.List })
                Assert.True(Policy.Evaluate(person, fieldClass, action, PersonsRead), $"{fieldClass.Name} {action}");
        Assert.True(Policy.Evaluate(agent, FieldClass.StrategyGuardrails, FieldAction.Read, PersonsRead));
        Assert.False(Policy.Evaluate(agent, FieldClass.StrategyGuardrails, FieldAction.Write, PersonsRead));
        foreach (var action in Actions)
            Assert.False(Policy.Evaluate(agent, FieldClass.StrategyDefaults, action, PersonsRead), action.ToString());
    }
}
