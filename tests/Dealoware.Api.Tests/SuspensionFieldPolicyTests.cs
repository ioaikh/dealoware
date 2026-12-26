using Dealoware.Domain.FieldAcl;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24-32 (task document 3.10): the six field classes of reports, suspension and blocking, by
/// principal type. The operator (<c>CoreOwner</c>) reads, writes and lists the two reasons a person
/// reads and a report's status, reads and lists a report's text and who reported, and reads whom a
/// person has blocked. The person (<c>User</c>, the resource's owner) reads the reason they were
/// suspended for and the reason their listing was removed for, writes the text of a report they
/// make, and reads, writes and lists their own blocks. Everyone else is denied all six: the person's
/// own assistant, the other party (after an accept too), a stranger, the Platform and nobody at all;
/// and no caller shares any of them outward.
/// </summary>
public class SuspensionFieldPolicyTests
{
    private const string Caller = "participant:t24-caller";
    private const string Other = "participant:t24-other";

    private static readonly FieldPolicy Policy = new();

    private static readonly FieldAction[] Actions = [FieldAction.Read, FieldAction.Write, FieldAction.List, FieldAction.ShareOutbound];

    /// <summary>Each class with what the operator and the person may do.</summary>
    private static readonly (FieldClass Class, string Name, FieldAction[] Operator, FieldAction[] Person)[] Rules =
    [
        (FieldClass.ParticipantSuspensionReason, "ParticipantSuspensionReason", [FieldAction.Read, FieldAction.Write, FieldAction.List], [FieldAction.Read]),
        (FieldClass.ListingRemovalReason, "ListingRemovalReason", [FieldAction.Read, FieldAction.Write, FieldAction.List], [FieldAction.Read]),
        (FieldClass.ReportReason, "ReportReason", [FieldAction.Read, FieldAction.List], [FieldAction.Write]),
        (FieldClass.ReportReporter, "ReportReporter", [FieldAction.Read, FieldAction.List], []),
        (FieldClass.ReportStatus, "ReportStatus", [FieldAction.Read, FieldAction.Write, FieldAction.List], []),
        (FieldClass.BlockedParticipant, "BlockedParticipant", [FieldAction.Read], [FieldAction.Read, FieldAction.Write, FieldAction.List]),
    ];

    /// <summary>The caller's own row: their suspension, their listing's removal, their report, their block.</summary>
    private static FieldResourceContext Own => FieldResourceContext.ForSelfProfile(Caller);

    private static FieldResourceContext[] Contexts =>
    [
        Own,
        FieldResourceContext.ForSelfProfile(string.Empty),
        FieldResourceContext.ForSelfProfile(Other),
        FieldResourceContext.ForNegotiation(Caller, Other),
        FieldResourceContext.ForNegotiation(Other, Caller),
        FieldResourceContext.ForAcceptedNegotiation(Caller, Other),
        FieldResourceContext.ForAcceptedNegotiation(Other, Caller),
    ];

    [Fact]
    public void T24_32_TheSixClasses_AreRegistered_AndNamedAsTheDocumentNamesThem()
    {
        foreach (var (fieldClass, name, _, _) in Rules)
        {
            Assert.Equal(name, fieldClass.Name);
            Assert.True(Policy.IsRegistered(fieldClass), name);
            Assert.True(Policy.IsRegistered(FieldClass.Custom(name)), name);
        }
    }

    [Fact]
    public void T24_32_TheOperator_AndThePerson_HaveWhatTheDocumentGivesThem_AndNoMore()
    {
        var console = FieldPrincipal.CoreOwner(TestCoreOwner.Email);
        var person = FieldPrincipal.User(Caller);
        Assert.Equal(PrincipalType.User, person.GetTypeForContext(Own));
        foreach (var (fieldClass, name, forOperator, forPerson) in Rules)
        {
            foreach (var action in Actions)
            {
                foreach (var context in Contexts)
                    Assert.True(forOperator.Contains(action) == Policy.Evaluate(console, fieldClass, action, context), $"CoreOwner {name} {action}");
                Assert.True(forPerson.Contains(action) == Policy.Evaluate(person, fieldClass, action, Own), $"User {name} {action}");
            }
        }
    }

    [Fact]
    public void T24_32_ThePlatform_TheOwnAssistant_AndNobody_AreRefusedEachOfTheSix_InEveryContext()
    {
        Assert.Equal(PrincipalType.OwnAgent, FieldPrincipal.Agent(Caller).GetTypeForContext(Own));
        foreach (var principal in new[] { FieldPrincipal.Platform("k1"), FieldPrincipal.Agent(Caller), FieldPrincipal.Agent(Other), FieldPrincipal.Unauthenticated() })
            foreach (var context in Contexts)
                foreach (var (fieldClass, name, _, _) in Rules)
                    foreach (var action in Actions)
                        Assert.False(Policy.Evaluate(principal, fieldClass, action, context), $"{principal.Type} {name} {action}");
    }

    [Fact]
    public void T24_32_TheOtherParty_AndAStranger_AreRefusedEachOfTheSix_AfterAnAcceptToo()
    {
        var other = FieldPrincipal.User(Other);
        foreach (var (context, type) in new[]
                 {
                     (Own, PrincipalType.Stranger),
                     (FieldResourceContext.ForNegotiation(Caller, Other), PrincipalType.Counterparty),
                     (FieldResourceContext.ForAcceptedNegotiation(Caller, Other), PrincipalType.Counterparty),
                 })
        {
            Assert.Equal(type, other.GetTypeForContext(context));
            foreach (var (fieldClass, name, _, _) in Rules)
                foreach (var action in Actions)
                    Assert.False(Policy.Evaluate(other, fieldClass, action, context), $"{type} {name} {action}");
        }
    }
}
