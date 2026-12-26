using Dealoware.Application.Strategies.Dtos;
using Dealoware.Application.Strategies.Mapping;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Strategies;

namespace Dealoware.Api.Tests;

/// <summary>
/// T21-18 (task document 2.7, 3.6), the rulebook's part: <c>StrategyGuardrails</c> and
/// <c>StrategyAttachment</c> for every caller type. <c>User</c> reads, writes and lists;
/// <c>OwnAgent</c> reads and lists and never writes; everyone else, <c>Platform</c> and
/// <c>CoreOwner</c> included, is denied; neither is ever shared. Both are registered. The mapper
/// leaves the guardrails, the copies and the body out where reading them is denied.
/// </summary>
public class StrategyFieldPolicyTests
{
    private const string Owner = "participant:owner";
    private const string Other = "participant:other";

    private static readonly FieldClass[] Classes = [FieldClass.StrategyGuardrails, FieldClass.StrategyAttachment];

    private static readonly FieldAction[] Actions = [FieldAction.Read, FieldAction.Write, FieldAction.List, FieldAction.ShareOutbound];

    private readonly FieldPolicy _policy = new();

    [Fact]
    public void T21_18_BothClasses_AreRegistered()
        => Assert.All(Classes, c => Assert.True(_policy.IsRegistered(c), c.Name));

    public static TheoryData<string, string, bool, bool, bool> Callers() => new()
    {
        // caller, context, read, write, list (ShareOutbound is never allowed)
        { "User", "self", true, true, true },
        { "OwnAgent", "self", true, false, true },
        { "Stranger", "self", false, false, false },
        { "Counterparty", "negotiation", false, false, false },
        { "Counterparty", "accepted", false, false, false },
        { "OtherAgent", "self", false, false, false },
        { "Unauthenticated", "self", false, false, false },
        { "Platform", "self", false, false, false },
        { "CoreOwner", "self", false, false, false },
    };

    [Theory]
    [MemberData(nameof(Callers))]
    public void T21_18_EveryCallerType(string caller, string context, bool read, bool write, bool list)
    {
        var principal = caller switch
        {
            "User" => FieldPrincipal.User(Owner),
            "OwnAgent" => FieldPrincipal.Agent(Owner),
            "Stranger" => FieldPrincipal.User(Other),
            "Counterparty" => FieldPrincipal.User(Other),
            "OtherAgent" => FieldPrincipal.Agent(Other),
            "Unauthenticated" => FieldPrincipal.Unauthenticated(),
            "Platform" => FieldPrincipal.Platform("k1"),
            "CoreOwner" => FieldPrincipal.CoreOwner("owner@example.com"),
            _ => throw new ArgumentOutOfRangeException(nameof(caller))
        };
        var resource = context switch
        {
            "self" => FieldResourceContext.ForSelfProfile(Owner),
            "negotiation" => FieldResourceContext.ForNegotiation(Owner, Other),
            "accepted" => FieldResourceContext.ForAcceptedNegotiation(Owner, Other),
            _ => throw new ArgumentOutOfRangeException(nameof(context))
        };

        foreach (var fieldClass in Classes)
        {
            Assert.Equal(read, _policy.Evaluate(principal, fieldClass, FieldAction.Read, resource));
            Assert.Equal(write, _policy.Evaluate(principal, fieldClass, FieldAction.Write, resource));
            Assert.Equal(list, _policy.Evaluate(principal, fieldClass, FieldAction.List, resource));
            Assert.False(_policy.Evaluate(principal, fieldClass, FieldAction.ShareOutbound, resource));
        }
    }

    [Fact]
    public void T21_18_OwnAgent_NeverWrites_EitherClass_InAnyContext()
    {
        foreach (var context in new[]
                 {
                     FieldResourceContext.ForSelfProfile(Owner), FieldResourceContext.ForNegotiation(Owner, Other),
                     FieldResourceContext.ForAcceptedNegotiation(Owner, Other),
                 })
        {
            foreach (var fieldClass in Classes)
                Assert.False(_policy.Evaluate(FieldPrincipal.Agent(Owner), fieldClass, FieldAction.Write, context));
        }
    }

    [Fact]
    public void T21_18_TheBody_KeepsItsRuleAsBuilt()
    {
        var self = FieldResourceContext.ForSelfProfile(Owner);
        // T22 (question 11 (a)): OwnAgent reads and lists the body, and no longer writes it.
        Assert.False(_policy.Evaluate(FieldPrincipal.Agent(Owner), FieldClass.StrategyBody, FieldAction.Write, self));
        Assert.True(_policy.Evaluate(FieldPrincipal.Agent(Owner), FieldClass.StrategyBody, FieldAction.Read, self));
        Assert.True(_policy.Evaluate(FieldPrincipal.Agent(Owner), FieldClass.StrategyBody, FieldAction.List, self));
        Assert.True(_policy.Evaluate(FieldPrincipal.User(Owner), FieldClass.StrategyBody, FieldAction.Write, self));
    }

    /// <summary>
    /// T22-34 (question 11 (a)): the body is read-only for OwnAgent, as its guardrails and
    /// attachment already are; User keeps Read, Write and List; every other caller is denied.
    /// </summary>
    [Fact]
    public void T22_34_TheBody_IsReadOnlyForOwnAgent_AsItsLimitsAre()
    {
        var self = FieldResourceContext.ForSelfProfile(Owner);
        foreach (var fieldClass in new[] { FieldClass.StrategyBody, FieldClass.StrategyGuardrails, FieldClass.StrategyAttachment })
        {
            Assert.True(_policy.Evaluate(FieldPrincipal.Agent(Owner), fieldClass, FieldAction.Read, self), fieldClass.Name);
            Assert.True(_policy.Evaluate(FieldPrincipal.Agent(Owner), fieldClass, FieldAction.List, self), fieldClass.Name);
            Assert.False(_policy.Evaluate(FieldPrincipal.Agent(Owner), fieldClass, FieldAction.Write, self), fieldClass.Name);
            Assert.False(_policy.Evaluate(FieldPrincipal.Agent(Owner), fieldClass, FieldAction.ShareOutbound, self), fieldClass.Name);
            foreach (var action in new[] { FieldAction.Read, FieldAction.Write, FieldAction.List })
                Assert.True(_policy.Evaluate(FieldPrincipal.User(Owner), fieldClass, action, self), $"{fieldClass.Name} {action}");
            Assert.False(_policy.Evaluate(FieldPrincipal.Agent("someone-else"), fieldClass, FieldAction.Read, self), fieldClass.Name);
            Assert.False(_policy.Evaluate(FieldPrincipal.Platform("k1"), fieldClass, FieldAction.Read, self), fieldClass.Name);
            Assert.False(_policy.Evaluate(FieldPrincipal.CoreOwner("owner@example.com"), fieldClass, FieldAction.Read, self), fieldClass.Name);
        }
    }

    [Fact]
    public void T21_18_TheMapper_GivesEverythingToItsOwner()
    {
        var strategy = Made();
        var copies = new List<StrategyCopyLinkResponse> { new() { CopyId = Guid.NewGuid(), ListingId = Guid.NewGuid(), AttachedAt = DateTimeOffset.UtcNow } };

        var answer = StrategyMapper.ToResponse(strategy, FieldPrincipal.User(Owner), _policy, copies);

        Assert.Equal("Secret body", answer.StrategyBody);
        Assert.True(answer.IncludesStrategyBody);
        Assert.Equal(7, answer.Guardrails!.MaxRounds);
        Assert.Equal(["Pick-up only"], answer.Guardrails.AcceptedTerms);
        Assert.Equal(copies[0].CopyId, Assert.Single(answer.Copies!).CopyId);
        Assert.Equal(0u, answer.Version);

        // The owner's own assistant reads them too (OwnAgent reads, never writes).
        var agent = StrategyMapper.ToResponse(strategy, FieldPrincipal.Agent(Owner), _policy, copies);
        Assert.NotNull(agent.Guardrails);
        Assert.NotNull(agent.Copies);
    }

    [Theory]
    [InlineData("Stranger")]
    [InlineData("Platform")]
    [InlineData("CoreOwner")]
    public void T21_18_TheMapper_LeavesOutWhatTheCallerMayNotRead(string caller)
    {
        var principal = caller switch
        {
            "Stranger" => FieldPrincipal.User(Other),
            "Platform" => FieldPrincipal.Platform("k1"),
            _ => FieldPrincipal.CoreOwner("owner@example.com"),
        };

        var answer = StrategyMapper.ToResponse(Made(), principal, _policy, [new StrategyCopyLinkResponse { CopyId = Guid.NewGuid() }]);

        Assert.Null(answer.StrategyBody);
        Assert.False(answer.IncludesStrategyBody);
        Assert.Null(answer.Guardrails);
        Assert.Null(answer.Copies);
    }

    [Fact]
    public void T21_18_TheMapper_AsksEachClassOnItsOwn()
    {
        var guardrailsDenied = StrategyMapper.ToResponse(Made(), FieldPrincipal.User(Owner),
            new DenyingPolicy(_policy, FieldAction.Read, FieldClass.StrategyGuardrails), []);
        Assert.Null(guardrailsDenied.Guardrails);
        Assert.NotNull(guardrailsDenied.Copies);
        Assert.Equal("Secret body", guardrailsDenied.StrategyBody);

        var copiesDenied = StrategyMapper.ToResponse(Made(), FieldPrincipal.User(Owner),
            new DenyingPolicy(_policy, FieldAction.Read, FieldClass.StrategyAttachment), []);
        Assert.NotNull(copiesDenied.Guardrails);
        Assert.Null(copiesDenied.Copies);
    }

    private static Strategy Made()
    {
        var guardrails = StrategyRules.Validate(
            new StrategyGuardrailsInput(MaxRounds: 7, AcceptedTerms: ["Pick-up only"]),
            DateTimeOffset.UtcNow,
            stored: null,
            checkContact: true).Guardrails;
        return Strategy.Create(Owner, "Secret name", "Secret body", guardrails).Strategy!;
    }
}
