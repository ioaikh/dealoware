using System.Net;
using System.Text.Json;
using Dealoware.Api.Doorway;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Knowledge;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Negotiations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.KnowledgeTestSupport;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T47-06, T47-22 and T47-12 on stored rows (E9.2, E9.5, KNO-2, KNO-3, task document 2.3 to 2.5):
/// who reads and writes which file. The owner with each of their credentials, and never their
/// assistant key; nobody else a private file; the other side of a negotiation its public files only
/// while it is Open or Paused; nothing of an inactive participant, a cancelled bot or a removed
/// listing; the operator a listing's public file alone; a moved listing's files stay the former
/// owner's, and so do the suggestions for it, which read ended until it comes back. The rulebook is
/// asked on every route, the suggestions' too. Runs on SQLite and, by name, in CI's PostgreSQL job.
/// </summary>
public sealed class KnowledgeAccessTests : IClassFixture<KnowledgeHost>
{
    private readonly KnowledgeHost _host;

    public KnowledgeAccessTests(KnowledgeHost host)
    {
        _host = host;
    }

    /// <summary>A way to call the engine: a client signed in with a key or a token, or the pass.</summary>
    private sealed record Caller(string Name, Func<HttpMethod, string, object?, Task<HttpResponseMessage>> SendAsync);

    private static Caller By(string name, HttpClient client)
        => new(name, (method, path, body) => StrategyTestSupport.SendAsync(client, method, path, body is null ? null : JsonSerializer.Serialize(body)));

    /// <summary>The three subjects' paths of one owner.</summary>
    private static string[] FilesOf(Guid bot, Guid listing) => [OwnFiles, BotFiles(bot), ListingFiles(listing)];

    /// <summary>Every route of a participant's knowledge calls, with a well-formed body where one is taken.</summary>
    private static List<(HttpMethod Method, string Path, object? Body)> OwnerRoutes(Guid bot, Guid listing)
        => FilesOf(bot, listing)
            .SelectMany(files => Audiences.SelectMany(audience => new (HttpMethod, string, object?)[]
            {
                (HttpMethod.Get, $"{files}/{audience}", null),
                (HttpMethod.Put, $"{files}/{audience}", new { body = "Not theirs to write.", version = 0 }),
                (HttpMethod.Get, $"{files}/{audience}/history", null)
            }))
            .ToList();

    /// <summary>Writes both files of the three subjects, each with a text that names its owner, subject and audience.</summary>
    private static async Task WriteAllAsync(HttpClient owner, string who, Guid bot, Guid listing)
    {
        foreach (var (files, subject) in FilesOf(bot, listing).Zip(["participant", "bot", "listing"]))
        {
            foreach (var audience in Audiences)
                await WriteOkAsync(owner, $"{files}/{audience}", $"{who} {subject} {audience}");
        }
    }

    // ---- T47-06: who calls --------------------------------------------------------------------

    [Fact]
    public async Task T47_06_TheOwner_ReadsAndRewritesEachFile_WithEveryCredentialOfTheirs_AndNeverWithTheAssistantKey()
    {
        var owner = await DoorwayTestSupport.PartyAsync(_host, "owner");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await ListingTestHarness.StartIdAsync((await DoorwayTestSupport.PartyAsync(_host, "buyer")).Client, listing);
        using var bearer = SpeedTestSupport.Bearer(_host, await SpeedTestSupport.TokenAsync(_host, owner.Person.ApiKey));
        var pass = await PlatformTestSupport.IssuePassAsync(_host, owner.Sub, PlatformTestSupport.NewSession());
        await AssertOwnsAsync(owner.BotId, listing, negotiation,
        [
            By("full bot key", owner.Client),
            By("its token", bearer),
            new Caller("the pass", (method, path, body) => PlatformTestSupport.WithPassAsync(_host, pass, method, path, body))
        ]);

        using var assistantBearer = SpeedTestSupport.Bearer(_host, await SpeedTestSupport.TokenAsync(_host, owner.AssistantKey));
        await AssertGatedAsync(owner.BotId, listing, negotiation, [By("assistant key", owner.Assistant), By("its token", assistantBearer)]);
    }

    // The calls with a participant key: an engine with no Platform identity.
    [Fact]
    public async Task T47_06_AParticipantKeyAndItsToken_AreTheOwner_AndAnAssistantKeyIsNot()
    {
        await using var host = PlatformTestHost.WithoutIdentity();
        var owner = await SpeedTestSupport.RegisterAsync(host);
        var assistantKey = await PlatformTestSupport.StoredBotKeyAsync(host, owner.Sub, "assistant");
        var bot = await host.ReadAsync(db => db.Bots.Where(b => b.ParticipantId == owner.Id).Select(b => b.Id).SingleAsync());
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await ListingTestHarness.StartIdAsync((await SpeedTestSupport.RegisterAsync(host)).Client, listing);
        using var bearer = SpeedTestSupport.Bearer(host, await SpeedTestSupport.TokenAsync(host, owner.ApiKey));
        await AssertOwnsAsync(bot, listing, negotiation, [By("participant key", owner.Client), By("its token", bearer)]);

        using var assistant = PlatformTestSupport.KeyClient(host, assistantKey);
        await AssertGatedAsync(bot, listing, negotiation, [By("assistant key", assistant)]);
    }

    private static async Task AssertOwnsAsync(Guid bot, Guid listing, Guid negotiation, IReadOnlyList<Caller> callers)
    {
        for (var turn = 0; turn < callers.Count; turn++)
        {
            var caller = callers[turn];
            foreach (var file in FilesOf(bot, listing).SelectMany(files => Audiences.Select(audience => $"{files}/{audience}")))
            {
                var text = $"Written by {caller.Name}.";
                using (var written = await caller.SendAsync(HttpMethod.Put, file, new { body = text, version = turn }))
                    Assert.Equal(turn + 1, (await JsonOfAsync(written, HttpStatusCode.OK)).GetProperty("version").GetInt32());
                using (var read = await caller.SendAsync(HttpMethod.Get, file, null))
                    Assert.Equal(text, (await JsonOfAsync(read, HttpStatusCode.OK)).GetProperty("body").GetString());
                using (var history = await caller.SendAsync(HttpMethod.Get, file + "/history", null))
                    Assert.Equal(turn + 1, (await JsonOfAsync(history, HttpStatusCode.OK)).GetProperty("revisions").GetArrayLength());
            }

            using (var list = await caller.SendAsync(HttpMethod.Get, "/knowledge/files", null))
                Assert.Equal(6, (await JsonOfAsync(list, HttpStatusCode.OK)).GetProperty("files").GetArrayLength());
            using (var beside = await caller.SendAsync(HttpMethod.Get, BesideListing(listing), null))
                Assert.Equal((uint)turn + 1, (await JsonOfAsync(beside, HttpStatusCode.OK)).GetProperty("version").GetUInt32());
            using (var party = await caller.SendAsync(HttpMethod.Get, InNegotiation(negotiation), null))
                await JsonOfAsync(party, HttpStatusCode.OK);
        }
    }

    private static async Task AssertGatedAsync(Guid bot, Guid listing, Guid negotiation, IReadOnlyList<Caller> callers)
    {
        var routes = OwnerRoutes(bot, listing);
        routes.Add((HttpMethod.Get, "/knowledge/files", null));
        routes.Add((HttpMethod.Get, BesideListing(listing), null));
        routes.Add((HttpMethod.Get, InNegotiation(negotiation), null));
        foreach (var caller in callers)
        {
            foreach (var (method, path, body) in routes)
            {
                using var refused = await caller.SendAsync(method, path, body);
                await AssertErrorAsync(refused, HttpStatusCode.Forbidden, "An assistant key works only at the assistant doorway.");
            }
        }
    }

    [Fact]
    public async Task T47_06_NobodyElse_ReadsOrWritesAnOwnersFiles_AndNoSignInIs401()
    {
        var owner = await DoorwayTestSupport.PartyAsync(_host, "owner");
        var stranger = await DoorwayTestSupport.PartyAsync(_host, "stranger");
        var buyer = await DoorwayTestSupport.PartyAsync(_host, "buyer");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await ListingTestHarness.StartIdAsync(buyer.Client, listing);
        await WriteAllAsync(owner.Client, "Owner", owner.BotId, listing);
        var before = (await StoredFilesAsync(_host, await ParticipantIdAsync(_host, owner.Sub))).Select(f => (f.Id, f.Body, f.Version)).Order().ToList();

        using var nobody = _host.ClientFrom();
        var routes = OwnerRoutes(owner.BotId, listing);
        foreach (var (method, path, body) in routes.Concat(
                     [(HttpMethod.Get, "/knowledge/files", null), (HttpMethod.Get, BesideListing(listing), null), (HttpMethod.Get, InNegotiation(negotiation), null)]))
        {
            using var unsigned = await By("nobody", nobody).SendAsync(method, path, body);
            Assert.True(unsigned.StatusCode == HttpStatusCode.Unauthorized, $"{method} {path}: {(int)unsigned.StatusCode}");
            // The Platform with no pass is nobody's owner and no party.
            using var alone = await PlatformTestSupport.SignedAsync(_host, method, path, body);
            Assert.True(alone.StatusCode == HttpStatusCode.Unauthorized, $"the Platform alone, {method} {path}: {(int)alone.StatusCode}");
        }

        // Their bot's and their listing's files, public ones too, for anybody else, the other party included: as unknown ones.
        foreach (var other in new[] { stranger, buyer })
        {
            foreach (var (method, path, body) in routes.Where(r => !r.Path.StartsWith(OwnFiles, StringComparison.Ordinal))
                         .Concat(OwnerRoutes(Guid.NewGuid(), Guid.NewGuid()).Where(r => !r.Path.StartsWith(OwnFiles, StringComparison.Ordinal))))
                await Assert404Async(other.Client, method, path, body is null ? null : JsonSerializer.Serialize(body));
            // A participant's own path is the caller's own.
            foreach (var audience in Audiences)
                AssertNeverWritten(await ReadJsonAsync(other.Client, $"{OwnFiles}/{audience}"));
        }

        await Assert404Async(stranger.Client, HttpMethod.Get, InNegotiation(negotiation));
        await Assert404Async(stranger.Client, HttpMethod.Get, InNegotiation(Guid.NewGuid()));
        Assert.Equal(before, (await StoredFilesAsync(_host, await ParticipantIdAsync(_host, owner.Sub))).Select(f => (f.Id, f.Body, f.Version)).Order().ToList());
    }

    // ---- T47-06: the other side of a negotiation -----------------------------------------------

    [Fact]
    public async Task T47_06_TheOtherSidesPublicFiles_OnlyWhileTheNegotiationIsOpenOrPaused_AndNoPrivateOneEver()
    {
        var deal = await DoorwayMoveSupport.DealAsync(_host);
        var buyersListing = await ListingTestHarness.CreateIdAsync(deal.Buyer.Client);
        await WriteAllAsync(deal.Owner.Client, "Owner", deal.Owner.BotId, deal.Listing);
        await WriteAllAsync(deal.Buyer.Client, "Buyer", deal.Buyer.BotId, buyersListing);
        var offer = await DoorwayMoveSupport.PlaceOkAsync(deal.Owner, deal.Negotiation, 500m);
        await DoorwayMoveSupport.CounterOkAsync(deal.Buyer, offer, 450m);
        var stranger = await DoorwayTestSupport.PartyAsync(_host, "stranger");

        foreach (var status in Enum.GetValues<NegotiationStatus>())
        {
            await NegotiationDealHelper.SetNegotiationStatusAsync(
                _host, deal.Negotiation, status, status == NegotiationStatus.Paused ? DateTimeOffset.UtcNow : null);
            var going = status is NegotiationStatus.Open or NegotiationStatus.Paused;

            Assert.Equal(
                going
                    ? """{"listing":{"body":"Owner listing public"},"otherParty":{"body":"Owner participant public"},"otherBots":[{"body":"Owner bot public"}]}"""
                    : """{"listing":{"body":"Owner listing public"},"otherParty":null,"otherBots":[]}""",
                await TextAsync(deal.Buyer.Client, InNegotiation(deal.Negotiation)));
            Assert.Equal(
                going
                    ? """{"listing":{"body":"Owner listing public","version":1},"otherParty":{"body":"Buyer participant public"},"otherBots":[{"body":"Buyer bot public"}]}"""
                    : """{"listing":{"body":"Owner listing public","version":1},"otherParty":null,"otherBots":[]}""",
                await TextAsync(deal.Owner.Client, InNegotiation(deal.Negotiation)));
            await Assert404Async(stranger.Client, HttpMethod.Get, InNegotiation(deal.Negotiation));
        }
    }

    // As every read of a negotiation: the end time is applied first (T16).
    [Fact]
    public async Task T47_06_ANegotiationStillStoredAsOpen_PastItsEndTime_GivesNothingOfTheOtherSide()
    {
        var deal = await DoorwayMoveSupport.DealAsync(_host);
        await WriteAllAsync(deal.Owner.Client, "Owner", deal.Owner.BotId, deal.Listing);
        await DoorwayMoveSupport.PlaceOkAsync(deal.Owner, deal.Negotiation, 500m);
        Assert.Contains("Owner bot public", await TextAsync(deal.Buyer.Client, InNegotiation(deal.Negotiation)), StringComparison.Ordinal);

        await ListingTestHarness.SetEndsAtAsync(_host, deal.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-1));
        Assert.Equal(NegotiationStatus.Open, (await ListingTestHarness.NegotiationAsync(_host, deal.Negotiation)).Status);

        Assert.Equal(
            """{"listing":{"body":"Owner listing public"},"otherParty":null,"otherBots":[]}""",
            await TextAsync(deal.Buyer.Client, InNegotiation(deal.Negotiation)));
        Assert.Equal(NegotiationStatus.Expired, (await ListingTestHarness.NegotiationAsync(_host, deal.Negotiation)).Status);
    }

    [Fact]
    public async Task T47_06_NothingOfAnInactiveOrDeletedParticipant_ACancelledBot_OrARemovedListing()
    {
        var deal = await DoorwayMoveSupport.DealAsync(_host);
        await WriteAllAsync(deal.Owner.Client, "Owner", deal.Owner.BotId, deal.Listing);
        await WriteAllAsync(deal.Buyer.Client, "Buyer", deal.Buyer.BotId, await ListingTestHarness.CreateIdAsync(deal.Buyer.Client));
        var offer = await DoorwayMoveSupport.PlaceOkAsync(deal.Owner, deal.Negotiation, 500m);
        await DoorwayMoveSupport.CounterOkAsync(deal.Buyer, offer, 450m);
        var path = InNegotiation(deal.Negotiation);

        // The other party, inactive and then deleted; read by the listing's owner, who reads its
        // file whatever search shows.
        var whole = await TextAsync(deal.Owner.Client, path);
        Assert.Equal(
            """{"listing":{"body":"Owner listing public","version":1},"otherParty":{"body":"Buyer participant public"},"otherBots":[{"body":"Buyer bot public"}]}""",
            whole);
        const string nothingOfThem = """{"listing":{"body":"Owner listing public","version":1},"otherParty":null,"otherBots":[]}""";
        await SetStateAsync(_host, deal.Buyer.Sub, active: false);
        Assert.Equal(nothingOfThem, await TextAsync(deal.Owner.Client, path));
        await SetStateAsync(_host, deal.Buyer.Sub, active: true, DateTimeOffset.UtcNow);
        Assert.Equal(nothingOfThem, await TextAsync(deal.Owner.Client, path));
        await SetStateAsync(_host, deal.Buyer.Sub, active: true);
        Assert.Equal(whole, await TextAsync(deal.Owner.Client, path));

        // The listing's owner, the same; and the listing's own file, since search shows no listing of
        // a suspended or a removed owner (T24).
        foreach (var deletedAt in new DateTimeOffset?[] { null, DateTimeOffset.UtcNow })
        {
            await SetStateAsync(_host, deal.Owner.Sub, active: deletedAt is not null, deletedAt);
            Assert.Equal("""{"listing":null,"otherParty":null,"otherBots":[]}""", await TextAsync(deal.Buyer.Client, path));
            await Assert404Async(deal.Buyer.Client, HttpMethod.Get, BesideListing(deal.Listing));
        }

        await SetStateAsync(_host, deal.Owner.Sub, active: true);
        Assert.Equal("""{"body":"Owner listing public"}""", await TextAsync(deal.Buyer.Client, BesideListing(deal.Listing)));

        await CancelBotAsync(_host, deal.Owner.BotId);
        Assert.Equal(
            """{"listing":{"body":"Owner listing public"},"otherParty":{"body":"Owner participant public"},"otherBots":[]}""",
            await TextAsync(deal.Buyer.Client, path));

        await ListingTestHarness.SetRemovedAsync(_host, deal.Listing);
        Assert.Equal(
            """{"listing":null,"otherParty":{"body":"Owner participant public"},"otherBots":[]}""",
            await TextAsync(deal.Buyer.Client, path));
        Assert.StartsWith("""{"listing":null,""", await TextAsync(deal.Owner.Client, path), StringComparison.Ordinal);
        await Assert404Async(deal.Buyer.Client, HttpMethod.Get, BesideListing(deal.Listing));
    }

    [Fact]
    public async Task T47_06_ARemovedListingsFiles_Are404ToItsOwnerToo_AndAreKept()
    {
        var owner = await DoorwayTestSupport.PartyAsync(_host, "owner");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        await WriteAllAsync(owner.Client, "Owner", owner.BotId, listing);
        await ListingTestHarness.RemoveOkAsync(owner.Client, listing);

        foreach (var (method, path, body) in OwnerRoutes(owner.BotId, listing).Where(r => r.Path.StartsWith(ListingFiles(listing), StringComparison.Ordinal)))
            await Assert404Async(owner.Client, method, path, body is null ? null : JsonSerializer.Serialize(body));
        await Assert404Async(owner.Client, HttpMethod.Get, BesideListing(listing));
        Assert.Equal(4, (await ReadJsonAsync(owner.Client, "/knowledge/files")).GetProperty("files").GetArrayLength());
        Assert.Equal(6, (await StoredFilesAsync(_host, await ParticipantIdAsync(_host, owner.Sub))).Count);
    }

    // ---- T47-06: the operator, and T47-12: the rulebook, asked again --------------------------

    [Fact]
    public async Task T47_06_TheOperator_MayReadAListingsPublicFile_AndNoOther()
    {
        var owner = await DoorwayTestSupport.PartyAsync(_host, "owner");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        await WriteAllAsync(owner.Client, "Owner", owner.BotId, listing);
        using var scope = _host.Services.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<KnowledgeAccess>();
        var reader = new KnowledgeReader(owner.Sub, await ParticipantIdAsync(_host, owner.Sub));
        foreach (var (kind, id) in new[]
                 {
                     (KnowledgeSubjectKind.Participant, reader.ParticipantId), (KnowledgeSubjectKind.Bot, owner.BotId), (KnowledgeSubjectKind.Listing, listing)
                 })
        {
            foreach (var audience in Audiences)
            {
                var file = await access.OwnFileAsync(reader, (await access.OwnSubjectAsync(reader, kind, id))!, audience);
                Assert.NotNull(file);
                Assert.Equal(
                    kind == KnowledgeSubjectKind.Listing && audience == Public,
                    access.OperatorMay(FieldPrincipal.CoreOwner(TestCoreOwner.Email), file));
                Assert.False(access.OperatorMay(FieldPrincipal.User(owner.Sub), file));
            }
        }
    }

    // The second wall: a row of somebody else's, taken for the caller's own by a mistake of the code.
    [Fact]
    public async Task T47_12_AnotherParticipantsPrivateRow_HandedToTheAnswerAsTheCallersOwn_Is404()
    {
        var owner = await DoorwayTestSupport.PartyAsync(_host, "owner");
        var caller = await DoorwayTestSupport.PartyAsync(_host, "caller");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        await WriteAllAsync(owner.Client, "Owner", owner.BotId, listing);
        using var scope = _host.Services.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<KnowledgeAccess>();
        var theirs = new KnowledgeReader(owner.Sub, await ParticipantIdAsync(_host, owner.Sub));
        var ours = new KnowledgeReader(caller.Sub, await ParticipantIdAsync(_host, caller.Sub));
        foreach (var subject in new[]
                 {
                     new OwnKnowledgeSubject(KnowledgeSubjectKind.Participant, theirs.ParticipantId),
                     new OwnKnowledgeSubject(KnowledgeSubjectKind.Bot, owner.BotId),
                     new OwnKnowledgeSubject(KnowledgeSubjectKind.Listing, listing)
                 })
        {
            Assert.Null(await access.OwnSubjectAsync(ours, subject.Kind, subject.Id));
            var row = await access.OwnFileAsync(theirs, subject, Private);
            Assert.NotNull(row);
            Assert.Equal(StatusCodes.Status200OK, StatusOf(KnowledgeEndpoints.AnswerOwn(access, theirs, subject, Private, row)));
            Assert.Equal(StatusCodes.Status404NotFound, StatusOf(KnowledgeEndpoints.AnswerOwn(access, ours, subject, Private, row)));
        }
    }

    // The same mistake at the doorway: the scrubber strips the text, though the answer calls the file "you".
    [Fact]
    public async Task T47_12_AnotherParticipantsPrivateRow_HandedToTheDoorwaysAnswerAsTheCallersOwn_IsStripped()
    {
        var owner = await DoorwayTestSupport.PartyAsync(_host, "owner");
        var caller = await DoorwayTestSupport.PartyAsync(_host, "caller");
        await WriteAllAsync(owner.Client, "Owner", owner.BotId, await ListingTestHarness.CreateIdAsync(owner.Client));
        using var scope = _host.Services.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<KnowledgeAccess>();
        var rows = await access.ForAssistantAsync(new KnowledgeReader(owner.Sub, await ParticipantIdAsync(_host, owner.Sub)), owner.BotId, negotiation: null);
        Assert.Equal(4, rows.Count);
        Assert.All(rows, row => Assert.True(row is { Own: true, Read: not null }));

        ScrubbedToolResponse AnswerTo(string sub) => scope.ServiceProvider.GetRequiredService<IAgentContextScrubber>().Scrub(
            ToolResponse.Ok("read_knowledge", DoorwayToolExecutor.KnowledgeFields(rows)),
            FieldPrincipal.Agent(sub), FieldResourceContext.ForSelfProfile(sub), FieldAction.Read);

        var theirs = AnswerTo(owner.Sub);
        Assert.Equal(0, theirs.StrippedFieldCount);
        Assert.Equal(4, theirs.AllowedFields.Count(f => f.Name.EndsWith(".text", StringComparison.Ordinal)));
        var ours = AnswerTo(caller.Sub);
        Assert.Equal(2, ours.StrippedFieldCount);
        Assert.Equal(
            ["Owner participant public", "Owner bot public"],
            ours.AllowedFields.Where(f => f.Name.EndsWith(".text", StringComparison.Ordinal)).Select(f => f.Value));
    }

    private static int? StatusOf(IResult result) => Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode;

    private WebApplicationFactory<Program> Denying(FieldAction action, params FieldClass[] classes)
        => _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton<IFieldPolicy>(new DenyingPolicy(new FieldPolicy(), action, classes));
        }));

    [Fact]
    public async Task T47_12_EveryRoute_AsksTheRulebook_AndARefusalIsItsBare404()
    {
        var deal = await DoorwayMoveSupport.DealAsync(_host);
        await WriteAllAsync(deal.Owner.Client, "Owner", deal.Owner.BotId, deal.Listing);

        await using (var noRead = Denying(FieldAction.Read, FieldClass.KnowledgePublic))
        {
            using var owner = ListingTestHarness.ClientOf(noRead, deal.Owner.Person);
            using var buyer = ListingTestHarness.ClientOf(noRead, deal.Buyer.Person);
            foreach (var files in FilesOf(deal.Owner.BotId, deal.Listing))
            {
                await Assert404Async(owner, HttpMethod.Get, $"{files}/public");
                await Assert404Async(owner, HttpMethod.Get, $"{files}/public/history");
                // A rewrite answers the file, so it is not made either.
                await Assert404Async(owner, HttpMethod.Put, $"{files}/public", Rewrite("Refused.", 1));
                await TextAsync(owner, $"{files}/private");
                await TextAsync(owner, $"{files}/private/history");
            }

            foreach (var client in new[] { owner, buyer })
            {
                await Assert404Async(client, HttpMethod.Get, BesideListing(deal.Listing));
                await Assert404Async(client, HttpMethod.Get, InNegotiation(deal.Negotiation));
            }

            // Never written, and still not theirs to read.
            await Assert404Async(buyer, HttpMethod.Get, $"{OwnFiles}/public");
            await Assert404Async(buyer, HttpMethod.Get, $"{OwnFiles}/public/history");
        }

        await using (var noWrite = Denying(FieldAction.Write, FieldClass.KnowledgePrivate))
        {
            using var owner = ListingTestHarness.ClientOf(noWrite, deal.Owner.Person);
            foreach (var files in FilesOf(deal.Owner.BotId, deal.Listing))
            {
                await Assert404Async(owner, HttpMethod.Put, $"{files}/private", Rewrite("Refused.", 1));
                await WriteOkAsync(owner, $"{files}/public", "Allowed.", version: 1);
            }
        }

        await using (var noList = Denying(FieldAction.List, FieldClass.KnowledgePrivate))
        {
            using var owner = ListingTestHarness.ClientOf(noList, deal.Owner.Person);
            var listed = (await ReadJsonAsync(owner, "/knowledge/files")).GetProperty("files").EnumerateArray().Select(f => f.GetProperty("audience").GetString());
            Assert.Equal([Public, Public, Public], listed);
        }

        Assert.DoesNotContain(await StoredFilesAsync(_host, await ParticipantIdAsync(_host, deal.Owner.Sub)), f => f.Body == "Refused.");
    }

    [Fact]
    public async Task T47_12_EveryRouteOfTheSuggestions_AsksTheRulebook_AndDecidesNothingItRefuses()
    {
        var owner = await DoorwayTestSupport.PartyAsync(_host, "owner");
        var id = await ParticipantIdAsync(_host, owner.Sub);
        var (open, hidden) = (Suggested(id, id, owner.BotId, Public), Suggested(id, id, owner.BotId, Private));
        await StoreAsync(_host, open, hidden);

        foreach (var (action, routes) in new (FieldAction, string[])[]
                 {
                     (FieldAction.Read, ["", "/approve", "/reject"]),
                     (FieldAction.Write, ["/approve"])
                 })
        {
            await using var denying = Denying(action, FieldClass.KnowledgePrivate);
            using var client = ListingTestHarness.ClientOf(denying, owner.Person);
            foreach (var route in routes)
                await Assert404Async(client, route.Length == 0 ? HttpMethod.Get : HttpMethod.Post, SuggestionOf(hidden.Id) + route);
            Assert.Contains("\"public\"", await TextAsync(client, SuggestionOf(open.Id)), StringComparison.Ordinal);
        }

        foreach (var action in new[] { FieldAction.List, FieldAction.Read })
        {
            await using var denying = Denying(action, FieldClass.KnowledgePrivate);
            using var client = ListingTestHarness.ClientOf(denying, owner.Person);
            var listed = (await ReadJsonAsync(client, Suggestions)).GetProperty("suggestions").EnumerateArray().Select(s => s.GetProperty("id").GetGuid());
            Assert.Equal([open.Id], listed);
        }

        Assert.Equal(KnowledgeSuggestion.Waiting, (await StoredSuggestionAsync(_host, hidden.Id)).Status);
        Assert.Empty(await StoredFilesAsync(_host, id));
    }

    /// <summary>A line suggested for the owner's own file, or, when <paramref name="subject"/> is another ID, for their listing.</summary>
    private static KnowledgeSuggestion Suggested(Guid owner, Guid subject, Guid bot, string audience, string lines = "The frame is 54 cm.")
        => KnowledgeSuggestion.Waits(
            owner, subject == owner ? KnowledgeSubjectKind.Participant : KnowledgeSubjectKind.Listing, subject, audience, lines, bot, null, DateTimeOffset.UtcNow);

    // ---- T47-22: the operator's move of a listing (question 17) -------------------------------

    [Fact]
    public async Task T47_22_AMovedListing_ItsNewOwnerStartsWithEmptyFiles_TheFormerOwnersAreUnreachable_AndThereAgainWhenItComesBack()
    {
        var former = await DoorwayTestSupport.PartyAsync(_host, "former");
        var next = await DoorwayTestSupport.PartyAsync(_host, "next");
        var stranger = await DoorwayTestSupport.PartyAsync(_host, "stranger");
        var listing = await ListingTestHarness.CreateIdAsync(former.Client);
        var files = ListingFiles(listing);
        var marker = "Former" + TestIds.Letters(10);
        foreach (var audience in Audiences)
        {
            await WriteOkAsync(former.Client, $"{files}/{audience}", $"{marker} {audience}, first");
            await WriteOkAsync(former.Client, $"{files}/{audience}", $"{marker} {audience}", version: 1);
        }

        string[] paths = [.. Audiences.SelectMany(audience => new[] { $"{files}/{audience}", $"{files}/{audience}/history" })];
        var before = new List<string>();
        foreach (var path in paths)
            before.Add(await TextAsync(former.Client, path));

        var session = await ListingTestHarness.AdminSessionAsync(_host);
        await MoveListingAsync(_host, listing, next.Sub, session);

        // The new owner: two empty files and no history. Everyone: an empty public file.
        foreach (var audience in Audiences)
        {
            AssertNeverWritten(await ReadJsonAsync(next.Client, $"{files}/{audience}"));
            Assert.Equal("""{"revisions":[],"nextCursor":null}""", await TextAsync(next.Client, $"{files}/{audience}/history"));
        }

        Assert.Equal("""{"body":"","version":0}""", await TextAsync(next.Client, BesideListing(listing)));
        Assert.Equal("""{"body":""}""", await TextAsync(stranger.Client, BesideListing(listing)));
        Assert.Equal("""{"body":""}""", await TextAsync(former.Client, BesideListing(listing)));
        // The former owner: 404, and their list has them no more; a write cannot reach the listing's either.
        foreach (var path in paths)
            await Assert404Async(former.Client, HttpMethod.Get, path);
        await Assert404Async(former.Client, HttpMethod.Put, $"{files}/private", Rewrite("Too late.", 2));
        Assert.Equal("""{"files":[],"nextCursor":null}""", await TextAsync(former.Client, "/knowledge/files"));

        // The new owner's own files are theirs, beside the former owner's rows.
        await WriteOkAsync(next.Client, $"{files}/public", "Written by the next owner.");
        Assert.Equal("""{"body":"Written by the next owner."}""", await TextAsync(stranger.Client, BesideListing(listing)));

        // Moved back: the former owner's files, versions and history are as they were.
        await MoveListingAsync(_host, listing, former.Sub, session);
        for (var i = 0; i < paths.Length; i++)
            Assert.Equal(before[i], await TextAsync(former.Client, paths[i]));
        foreach (var path in paths)
            await Assert404Async(next.Client, HttpMethod.Get, path);

        // The console's records of the two moves hold no knowledge.
        var audits = await _host.ReadAsync(db => db.AdminAuditLog.AsNoTracking().Where(a => a.EntityId == listing).ToListAsync());
        Assert.Equal(2, audits.Count(a => a.AfterSnapshot is not null));
        Assert.All(audits, a =>
        {
            Assert.DoesNotContain(marker, a.BeforeSnapshot + a.AfterSnapshot, StringComparison.Ordinal);
            Assert.DoesNotContain("knowledge", a.BeforeSnapshot + a.AfterSnapshot, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task T47_22_AMovedListingsSuggestions_ReadEndedForTheFormerOwner_AreNobodyElses_AndWaitAgainWhenItComesBack()
    {
        var former = await DoorwayTestSupport.PartyAsync(_host, "former");
        var next = await DoorwayTestSupport.PartyAsync(_host, "next");
        var listing = await ListingTestHarness.CreateIdAsync(former.Client);
        var id = await ParticipantIdAsync(_host, former.Sub);
        var suggestions = Audiences.Select(audience => Suggested(id, listing, former.BotId, audience)).ToArray();
        await StoreAsync(_host, suggestions);
        var session = await ListingTestHarness.AdminSessionAsync(_host);

        await MoveListingAsync(_host, listing, next.Sub, session);

        foreach (var suggestion in suggestions)
        {
            Assert.Equal("ended", (await ReadJsonAsync(former.Client, SuggestionOf(suggestion.Id))).GetProperty("status").GetString());
            using (var refused = await StrategyTestSupport.SendAsync(former.Client, HttpMethod.Post, SuggestionOf(suggestion.Id) + "/approve"))
                await AssertErrorAsync(refused, HttpStatusCode.Conflict, KnowledgeSuggestionEndpoints.NoLongerWaiting);
            await Assert404Async(next.Client, HttpMethod.Get, SuggestionOf(suggestion.Id));
            await Assert404Async(next.Client, HttpMethod.Post, SuggestionOf(suggestion.Id) + "/approve");
            await Assert404Async(next.Client, HttpMethod.Post, SuggestionOf(suggestion.Id) + "/reject");
        }

        Assert.Empty((await ReadJsonAsync(former.Client, Suggestions)).GetProperty("suggestions").EnumerateArray());
        Assert.Empty((await ReadJsonAsync(next.Client, Suggestions + "?status=all")).GetProperty("suggestions").EnumerateArray());

        await MoveListingAsync(_host, listing, former.Sub, session);
        foreach (var suggestion in suggestions)
        {
            using var approved = await StrategyTestSupport.SendAsync(former.Client, HttpMethod.Post, SuggestionOf(suggestion.Id) + "/approve");
            Assert.Equal(suggestion.Lines, (await JsonOfAsync(approved, HttpStatusCode.OK)).GetProperty("file").GetProperty("body").GetString());
        }
    }

    // The approval has read the suggestion as waiting when the move commits: it finds it ended, and
    // nobody's file is written.
    [Fact]
    public async Task T47_22_AnApprovalTheMoveOvertakes_WritesNothing_AndNeverReachesTheNewOwner()
    {
        var former = await DoorwayTestSupport.PartyAsync(_host, "former");
        var next = await DoorwayTestSupport.PartyAsync(_host, "next");
        var listing = await ListingTestHarness.CreateIdAsync(former.Client);
        var id = await ParticipantIdAsync(_host, former.Sub);
        var session = await ListingTestHarness.AdminSessionAsync(_host);
        foreach (var audience in Audiences)
        {
            var suggestion = await StoreAsync(_host, Suggested(id, listing, former.BotId, audience));
            await using var host = NegotiationDealHelper.WithEngineWriteHooks(
                _host, NegotiationDealHelper.PostEndingWith("/approve"),
                beforeWrite: () => MoveListingAsync(_host, listing, next.Sub, session));
            using var client = ListingTestHarness.ClientOf(host, former.Person);

            using (var overtaken = await StrategyTestSupport.SendAsync(client, HttpMethod.Post, SuggestionOf(suggestion.Id) + "/approve"))
                await AssertErrorAsync(overtaken, HttpStatusCode.Conflict, KnowledgeSuggestionEndpoints.NoLongerWaiting);

            AssertNeverWritten(await ReadJsonAsync(next.Client, $"{ListingFiles(listing)}/{audience}"));
            Assert.Empty(await StoredFilesAsync(_host, id));
            Assert.Equal(KnowledgeSuggestion.Waiting, (await StoredSuggestionAsync(_host, suggestion.Id)).Status);
            await MoveListingAsync(_host, listing, former.Sub, session);
        }
    }

    // The rewrite has found the listing its caller's when the move commits: the text lands on the
    // former owner's own row, where the new owner never reads it.
    [Fact]
    public async Task T47_22_ARewriteTheMoveOvertakes_NeverReachesTheNewOwner()
    {
        var former = await DoorwayTestSupport.PartyAsync(_host, "former");
        var next = await DoorwayTestSupport.PartyAsync(_host, "next");
        var listing = await ListingTestHarness.CreateIdAsync(former.Client);
        var session = await ListingTestHarness.AdminSessionAsync(_host);
        foreach (var audience in Audiences)
        {
            var file = $"{ListingFiles(listing)}/{audience}";
            await using var host = NegotiationDealHelper.WithEngineWriteHooks(
                _host, context => HttpMethods.IsPut(context.Request.Method),
                beforeWrite: () => MoveListingAsync(_host, listing, next.Sub, session));
            using var client = ListingTestHarness.ClientOf(host, former.Person);

            await WriteOkAsync(client, file, $"For the former owner, {audience}.");

            AssertNeverWritten(await ReadJsonAsync(next.Client, file));
            Assert.Equal("""{"revisions":[],"nextCursor":null}""", await TextAsync(next.Client, file + "/history"));
            await Assert404Async(former.Client, HttpMethod.Get, file);
            await MoveListingAsync(_host, listing, former.Sub, session);
            Assert.Equal($"For the former owner, {audience}.", (await ReadJsonAsync(former.Client, file)).GetProperty("body").GetString());
        }
    }
}
