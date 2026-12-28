using System.Net;
using Dealoware.Api.Platform;
using Dealoware.Domain.FieldAcl;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-26 (GA C2, task document 2.2, 3.6): the privacy rules with the Platform. The Platform
/// reads nothing and writes only its classes (the contact email with its mark, a bot's name and
/// scope, T49: a rating's score, level and reasons); <c>ContactEmailVerified</c> and the bot classes for every caller type; the registered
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
        // T21: the Platform reads and writes neither.
        FieldClass.StrategyGuardrails, FieldClass.StrategyAttachment,
        // T62: nor the profile defaults.
        FieldClass.StrategyDefaults,
        // T49: a rating, which the Platform writes and never reads back.
        FieldClass.RatingScore, FieldClass.RatingLevel, FieldClass.RatingReasons,
        // T49: the feedback after a deal, which it neither reads nor writes (it is told by the event).
        FieldClass.DealFeedback,
        // T24: nor any of its six.
        FieldClass.ParticipantSuspensionReason, FieldClass.ListingRemovalReason, FieldClass.ReportReason,
        FieldClass.ReportReporter, FieldClass.ReportStatus, FieldClass.BlockedParticipant,
        // T47: nor a knowledge file, public or private.
        FieldClass.KnowledgePublic, FieldClass.KnowledgePrivate,
        // T23: nor a listing's photo or the prohibited list.
        FieldClass.ListingPhoto, FieldClass.ProhibitedEntry,
    ];

    private static readonly FieldClass[] PlatformWrites =
    [
        FieldClass.ContactEmail, FieldClass.ContactEmailVerified, FieldClass.BotName, FieldClass.BotScope,
        FieldClass.RatingScore, FieldClass.RatingLevel, FieldClass.RatingReasons,
    ];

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

    // ---- The Platform's routes ask the same rulebook (review fix: GA C2, one rulebook) ----

    [Theory]
    [InlineData("ContactEmailVerified")]
    [InlineData("BotName")]
    [InlineData("RatingScore")]
    [InlineData("RatingLevel")]
    [InlineData("RatingReasons")]
    public async Task T20_26_ThePlatformsRoutes_AskTheRulebook_ARefusedWriteIs403_AndChangesNothing(string denied)
    {
        await using var host = new PlatformTestHost();
        var email = NewEmail();
        var (sub, id) = await CreateParticipantAsync(host, email: email);
        await using var denying = host.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton<IFieldPolicy>(new DenyingPolicy(denied));
        }));
        using var client = denying.CreateClient();

        var call = denied switch
        {
            "BotName" => Sign(host, HttpMethod.Post, $"/platform/participants/{sub}/bots", new { platformRef = NewRef("bot"), name = "Denied", scope = "full" }),
            "ContactEmailVerified" => Sign(host, HttpMethod.Put, $"/platform/participants/{sub}/contact", new { contactEmail = NewEmail() }),
            _ => Sign(host, HttpMethod.Put, $"/platform/participants/{sub}/rating", new { score = 500, level = "known", reasons = new[] { "Denied" } }),
        };
        using var request = call.ToRequest();
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal($"{{\"error\":\"{PlatformEndpoints.NotThePlatformsField}\"}}", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, await host.ReadAsync(db => db.Bots.CountAsync(b => b.ParticipantId == id)));
        Assert.Equal(0, await host.ReadAsync(db => db.Ratings.CountAsync(r => r.SubjectId == id)));
        Assert.Equal(email, await host.ReadAsync(db => db.Participants.Where(p => p.Id == id).Select(p => p.ContactEmail).SingleAsync()));
        var nonce = call.Header.Split(',').Single(p => p.StartsWith("n=", StringComparison.Ordinal))[2..];
        Assert.Equal(0, await host.ReadAsync(db => db.PlatformUses.CountAsync(u => u.Nonce == nonce)));
    }

    /// <summary>The engine's rulebook, but for one class the Platform may not write.</summary>
    private sealed class DenyingPolicy(string deniedClass) : IFieldPolicy
    {
        private readonly FieldPolicy _rules = new();

        public bool IsRegistered(FieldClass fieldClass) => _rules.IsRegistered(fieldClass);

        public bool Evaluate(FieldPrincipal principal, FieldClass fieldClass, FieldAction action, FieldResourceContext resourceContext)
            => !(principal.Type == PrincipalType.Platform && fieldClass.Name == deniedClass)
               && _rules.Evaluate(principal, fieldClass, action, resourceContext);
    }
}
