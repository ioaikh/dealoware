using System.Text.Encodings.Web;
using System.Text.Json;
using Dealoware.Api.Speed;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Artifacts.Validation;
using Dealoware.Application.FieldChecks;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Settings;
using Dealoware.FieldCheckTest;
using Microsoft.Extensions.Logging;
using static Dealoware.Api.Tests.FieldCheckTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-09 and T61-10 (E1.8, PRD decisions 86 and 88, task document 2.2 to 2.5): the runner, on its
/// own: each answer of a step with stop and next, the end rules, the steps run out, the starting
/// setup; each text on its own and the worst result of the write; the reason codes; one call for each outside adapter in a write, in the kinds' order, within its size,
/// never with a text that has a plain contact detail, a word of the intents table, or anything at
/// all while the adapter is locked or the write would be refused anyway. T23-80 and T23-81: a contact
/// detail neither refuses nor holds, and gets no text past the end rule at a locked service. T61-20 and T61-22: which
/// proposed words are kept, the texts of one call, and the time both adapters have together.
/// </summary>
public class FieldCheckRunnerTests
{
    private const string Allow = FieldCheckEndRules.Allow;
    private const string Hold = FieldCheckEndRules.Hold;
    private const string Refuse = FieldCheckEndRules.Refuse;
    private const string Terms = FieldCheckAdapters.Terms;
    private const string Jev = FieldCheckAdapters.Jev;
    private const string Model = FieldCheckAdapters.Model;

    // ---- The chain ---------------------------------------------------------------------------------

    [Fact]
    public async Task T61_09_TheStartingSetup_AllowsWhatIsOnNoList_AndRefusesARefusedWord()
    {
        var bench = new Bench();
        Assert.Same(FieldCheckResult.Allowed, await bench.CheckAsync());
        Assert.Equal(0, bench.Reads);

        var fine = await bench.CheckAsync(Text(FieldKinds.Description, "A steel frame"));
        Assert.False(fine.IsRefused);
        Assert.Null(fine.Doubt);
        // Three short reads: the settings, the chains and the entries.
        Assert.Equal(3, bench.Reads);

        bench.Entries.Add((FieldKinds.Every, FieldTermLists.Refuse, "text me"));
        var refused = await bench.CheckAsync(Text(FieldKinds.Description, "Text me"), Text(FieldKinds.Subject, "Bike"));
        var refusal = Assert.Single(refused.Refusals);
        Assert.Equal(("description 0", FieldCheckReasons.RefusedWord, "description 0 cannot contain \"text me\"."), (refusal.Field, refusal.Reason, refusal.Message));
    }

    /// <summary>
    /// The term list's three answers, each with stop and with next, before a step that always says
    /// the other thing: a stop gives the first answer; a next gives the last allow or deny.
    /// </summary>
    [Theory]
    [InlineData("yes", "stop", FieldCheckAdapters.AlwaysDeny, true)]
    [InlineData("yes", "next", FieldCheckAdapters.AlwaysDeny, false)]
    [InlineData("no", "stop", FieldCheckAdapters.AlwaysAllow, false)]
    [InlineData("no", "next", FieldCheckAdapters.AlwaysAllow, true)]
    [InlineData("other", "next", FieldCheckAdapters.AlwaysAllow, true)]
    [InlineData("other", "next", FieldCheckAdapters.AlwaysDeny, false)]
    public async Task T61_09_AStep_StopsOrGoesOn_AfterEachAnswer(string text, string move, string last, bool allowed)
    {
        var bench = new Bench();
        bench.Entries.Add((FieldKinds.Subject, FieldTermLists.Accept, "yes"));
        bench.Entries.Add((FieldKinds.Subject, FieldTermLists.Refuse, "no"));
        bench.Chain(FieldKinds.Subject, Hold, Step(Terms, move, move, move), Step(last));

        var result = await bench.CheckAsync(Text(FieldKinds.Subject, text));

        Assert.Null(result.Doubt);
        Assert.Equal(allowed, !result.IsRefused);
        if (!allowed)
            Assert.Equal(move == "stop" ? FieldCheckReasons.RefusedWord : FieldCheckReasons.Always, result.Refusals[0].Reason);
    }

    [Fact]
    public async Task T61_09_NotSureWithStop_EndsTheChainNotSure()
    {
        var bench = new Bench();
        bench.Chain(FieldKinds.Subject, Hold, Step(Terms, onUnsure: "stop"), Step(FieldCheckAdapters.AlwaysAllow));
        Assert.Equal(new FieldDoubt(FieldKinds.Subject, FieldCheckReasons.NotListed), (await bench.CheckAsync(Text(FieldKinds.Subject, "Bike"))).Doubt);
    }

    [Theory]
    [InlineData(Allow)]
    [InlineData(Hold)]
    [InlineData(Refuse)]
    public async Task T61_09_StepsRunOut_TheEndRuleDecides(string endRule)
    {
        var bench = new Bench();
        bench.Chain(FieldKinds.Subject, endRule, TermsStep);
        var result = await bench.CheckAsync(Text(FieldKinds.Subject, "Bike"));
        Assert.Equal(endRule == Refuse, result.IsRefused);
        Assert.Equal(endRule == Hold ? new FieldDoubt(FieldKinds.Subject, FieldCheckReasons.NotListed) : null, result.Doubt);
        if (endRule == Refuse)
            Assert.Equal(new FieldRefusal("subject 0", FieldCheckReasons.NotListed, "subject 0 was not accepted. Write it another way."), Assert.Single(result.Refusals));

        // The last allow or deny given is the answer when the steps run out, whatever the end rule.
        bench.Entries.Add((FieldKinds.Subject, FieldTermLists.Accept, "bike"));
        bench.Chain(FieldKinds.Subject, endRule, Step(Terms, "next", "next", "next"));
        Assert.Equal(FieldCheckResult.Allowed.Doubt, (await bench.CheckAsync(Text(FieldKinds.Subject, "Bike"))).Doubt);
    }

    [Fact]
    public async Task T61_09_EachTextIsOnItsOwn_AndTheWorstResultWins()
    {
        var bench = new Bench();
        bench.Entries.Add((FieldKinds.Every, FieldTermLists.Refuse, "whatsapp"));
        bench.Entries.Add((FieldKinds.Subject, FieldTermLists.Accept, "road bike"));
        bench.Chain(FieldKinds.Subject, Hold, TermsStep);
        bench.Chain(FieldKinds.Location, Hold, TermsStep);

        // Held: the first held text is named, an allowed one before it is not.
        var held = await bench.CheckAsync(
            Text(FieldKinds.Subject, "Road bike"), Text(FieldKinds.Location, "Austin"), Text(FieldKinds.Subject, "Another"));
        Assert.False(held.IsRefused);
        Assert.Equal(new FieldDoubt(FieldKinds.Location, FieldCheckReasons.NotListed), held.Doubt);

        // Refused wins, names every refused text in the write's order, and says nothing of the hold.
        var refused = await bench.CheckAsync(
            Text(FieldKinds.Location, "Austin"), Text(FieldKinds.Description, "WhatsApp"), Text(FieldKinds.Subject, "a whatsapp"), Text(FieldKinds.Value, "USD"));
        Assert.Null(refused.Doubt);
        Assert.Equal(["description 1", "subject 2"], refused.Refusals.Select(r => r.Field));

        // At most ten are named.
        var many = await bench.CheckAsync(Enumerable.Repeat(("description", "whatsapp"), 12).Select(t => Text(t.Item1, t.Item2)).ToArray());
        Assert.Equal(10, many.Refusals.Count);
    }

    /// <summary>T23-80: a contact detail opens nothing: no refusal, no hold, whatever a row left of the old switch says. A refused word still refuses the same text.</summary>
    [Fact]
    public async Task T23_80_AContactDetail_IsNeitherRefusedNorHeld_AndTheTermListStillReadsItsText()
    {
        var bench = new Bench();
        var texts = new[] { Text(FieldKinds.Subject, "https://example.com"), Text(FieldKinds.Description, "seller@example.com"), Text(FieldKinds.Location, "202-555-0143") };
        foreach (var value in new[] { null, "on", "off", "true" })
        {
            if (value is not null)
                bench.Settings["listing-contact-check"] = value;
            var result = await bench.CheckAsync(texts);
            Assert.Equal((false, null), (result.IsRefused, result.Doubt));
        }

        Assert.Empty(bench.Warnings);

        bench.Entries.Add((FieldKinds.Every, FieldTermLists.Refuse, "whatsapp"));
        var refused = await bench.CheckAsync(Text(FieldKinds.Description, "WhatsApp 202-555-0143"), Text(FieldKinds.Description, "seller@example.com"));
        Assert.Equal(("description 0", FieldCheckReasons.RefusedWord), (Assert.Single(refused.Refusals).Field, refused.Refusals[0].Reason));
    }

    // ---- The outside adapters ----------------------------------------------------------------------

    [Fact]
    public async Task T61_09_AnOutsideAdapter_IsAskedOnce_WithEveryTextThatWaitsForIt_InTheKindsOrder()
    {
        var bench = new Bench();
        bench.Entries.Add((FieldKinds.Subject, FieldTermLists.Accept, "road bike"));
        bench.Outside(Jev, _ => FieldFinding.NotSure(FieldCheckReasons.LowConfidence));
        bench.Outside(Model, t => t.Text == "Austin" ? FieldFinding.Deny(FieldCheckReasons.WrongKind) : FieldFinding.Allow(FieldCheckReasons.Fits));
        foreach (var kind in FieldKinds.All)
            bench.Chain(kind, Hold, TermsStep, Step(Jev), Step(Model));

        var result = await bench.CheckAsync(
            Text(FieldKinds.Subject, "Road bike"),
            Text(FieldKinds.Description, "A steel frame"),
            Text(FieldKinds.Property, "green"),
            Text(FieldKinds.Intent, "part with"),
            Text(FieldKinds.Value, "USD"),
            Text(FieldKinds.Location, "Austin"),
            Text(FieldKinds.Subject, "Helmet"));

        // Jev once, then the model once with the texts Jev was not sure of; not the accepted name.
        Assert.Equal([Jev, Model], bench.Calls.Select(c => c.Adapter));
        foreach (var (_, call) in bench.Calls)
        {
            Assert.Equal(
                [(3, FieldKinds.Intent), (6, FieldKinds.Subject), (5, FieldKinds.Location), (4, FieldKinds.Value), (2, FieldKinds.Property), (1, FieldKinds.Description)],
                call.Texts.Select(t => (t.Position, t.Kind)));
            Assert.Equal(("participant:x", FieldCheckSetting.DailyCallsDefault), (call.ParticipantId, call.DailyCalls));
        }

        Assert.Equal(["location 5"], result.Refusals.Select(r => r.Field));
        Assert.Equal((FieldCheckReasons.WrongKind, "location 5 was not accepted. Write it another way."), (result.Refusals[0].Reason, result.Refusals[0].Message));
    }

    [Fact]
    public async Task T61_09_ASureJev_IsTheLast()
    {
        var bench = new Bench();
        bench.Outside(Jev, _ => FieldFinding.Deny(FieldCheckReasons.WrongKind));
        bench.Outside(Model);
        bench.Chain(FieldKinds.Description, Hold, Step(Jev), Step(Model));
        Assert.Single((await bench.CheckAsync(Text(FieldKinds.Description, "asdf qwer"))).Refusals);
        Assert.Equal([Jev], bench.Calls.Select(c => c.Adapter));
    }

    /// <summary>T23-81: with the service on, a text with a contact detail stays here and counts as allowed, under every end rule.</summary>
    [Theory]
    [InlineData(Allow)]
    [InlineData(Hold)]
    [InlineData(Refuse)]
    public async Task T23_81_ATextWithAContactDetail_IsNeverSent_AndIsNeitherHeldNorRefused(string endRule)
    {
        var bench = new Bench();
        bench.Outside(Jev, _ => FieldFinding.NotSure(FieldCheckReasons.LowConfidence));
        bench.Outside(Model, _ => FieldFinding.NotSure(FieldCheckReasons.LowConfidence));
        bench.Chain(FieldKinds.Description, endRule, TermsStep, Step(Jev), Step(Model));

        // Also an address in full-width letters, and a number with a zero-width space in it.
        foreach (var text in new[]
                 {
                     "seller@example.com", "202-555-0143", "see www.example.com",
                     "\uFF53\uFF45\uFF4C\uFF4C\uFF45\uFF52\uFF20\uFF45\uFF58\uFF41\uFF4D\uFF50\uFF4C\uFF45\uFF0E\uFF43\uFF4F\uFF4D",
                     "call 202-55\u200B5-0143"
                 })
        {
            var result = await bench.CheckAsync(Text(FieldKinds.Description, text));
            Assert.Equal((false, null), (result.IsRefused, result.Doubt));
        }

        Assert.Empty(bench.Calls);

        // Beside an ordinary text, only that one goes.
        await bench.CheckAsync(Text(FieldKinds.Description, "seller@example.com"), Text(FieldKinds.Description, "A steel frame"));
        Assert.Equal([Jev, Model], bench.Calls.Select(c => c.Adapter));
        Assert.All(bench.Calls, c => Assert.Equal(["A steel frame"], c.Call.Texts.Select(t => t.Text)));

    }

    /// <summary>T23-81: the word lists read a text with a contact detail wherever they stand in the chain, though the service's allow ends it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T23_81_ARefusedWordBesideAContactDetail_IsRefused_WithTheListsBeforeTheServiceAndAfterIt(bool listsFirst)
    {
        var bench = new Bench();
        bench.Entries.Add((FieldKinds.Every, FieldTermLists.Refuse, "whatsapp"));
        bench.Entries.Add((FieldKinds.Subject, FieldTermLists.Refuse, "frame"));
        bench.Outside(Jev);
        bench.Chain(FieldKinds.Description, Hold, listsFirst ? [TermsStep, Step(Jev)] : [Step(Jev), TermsStep]);

        var refused = await bench.CheckAsync(Text(FieldKinds.Description, "whatsapp 202-555-0143"));
        var refusal = Assert.Single(refused.Refusals);
        Assert.Equal((FieldCheckReasons.RefusedWord, "description 0 cannot contain \"whatsapp\"."), (refusal.Reason, refusal.Message));

        // A word refused for another kind of field refuses nothing here.
        var fine = await bench.CheckAsync(Text(FieldKinds.Description, "A frame, 202-555-0143"));
        Assert.Equal((false, null), (fine.IsRefused, fine.Doubt));
        Assert.Empty(bench.Calls);
    }

    /// <summary>T23-81: a daily cap of 0 stops the service as its switch does: a text has the same outcome with an address and without.</summary>
    [Theory]
    [InlineData(Allow)]
    [InlineData(Hold)]
    [InlineData(Refuse)]
    public async Task T23_81_WithADailyCapOf0_TheSameTextWithAndWithoutAContactDetail_HasOneOutcome(string endRule)
    {
        var bench = new Bench();
        bench.Outside(Jev);
        bench.Settings[FieldCheckSetting.DailyCallsKey] = "0";
        bench.Chain(FieldKinds.Description, endRule, TermsStep, Step(Jev));

        foreach (var text in new[] { "A steel frame", "A steel frame, seller@example.com" })
        {
            var result = await bench.CheckAsync(Text(FieldKinds.Description, text));
            Assert.Equal(endRule == Hold ? new FieldDoubt(FieldKinds.Description, FieldCheckReasons.Capped) : null, result.Doubt);
            Assert.Equal(endRule == Refuse ? [FieldCheckReasons.Capped] : [], result.Refusals.Select(r => r.Reason));
        }

        Assert.Empty(bench.Calls);
    }

    /// <summary>
    /// T23-81: an email address gets no text past the end rule: at a service with no key, or turned
    /// off, an ordinary text and the same text with an address have the same outcome.
    /// </summary>
    [Theory]
    [InlineData(false, "on", Hold)]
    [InlineData(true, "off", Hold)]
    [InlineData(true, null, Hold)]
    [InlineData(false, "on", Refuse)]
    [InlineData(true, "off", Refuse)]
    [InlineData(true, "off", Allow)]
    public async Task T23_81_AtALockedService_TheSameTextWithAndWithoutAContactDetail_HasOneOutcome(bool registered, string? value, string endRule)
    {
        var bench = new Bench();
        if (registered)
            bench.Outside(Jev);
        bench.Settings.Remove(FieldCheckSetting.JevKey);
        if (value is not null)
            bench.Settings[FieldCheckSetting.JevKey] = value;
        bench.Chain(FieldKinds.Description, endRule, TermsStep, Step(Jev));

        var plain = await bench.CheckAsync(Text(FieldKinds.Description, "A steel frame"));
        var with = await bench.CheckAsync(Text(FieldKinds.Description, "A steel frame, seller@example.com"));

        Assert.Equal(endRule == Hold ? new FieldDoubt(FieldKinds.Description, FieldCheckReasons.Locked) : null, plain.Doubt);
        Assert.Equal(plain.Doubt, with.Doubt);
        Assert.Equal(endRule == Refuse, plain.IsRefused);
        Assert.Equal(plain.Refusals, with.Refusals);
        Assert.Empty(bench.Calls);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(true, "off")]
    [InlineData(true, "ON")]
    [InlineData(true, "true")]
    [InlineData(false, "on")]
    public async Task T61_09_ALockedAdapter_IsNotSure_AndIsNotAsked(bool registered, string? value)
    {
        var bench = new Bench();
        if (registered)
            bench.Outside(Jev);
        bench.Settings.Remove(FieldCheckSetting.JevKey);
        if (value is not null)
            bench.Settings[FieldCheckSetting.JevKey] = value;
        bench.Chain(FieldKinds.Description, Hold, Step(Jev));

        var asked = false;
        var result = await bench.CheckAsync(_ => { asked = true; return Task.FromResult(false); }, Text(FieldKinds.Description, "A steel frame"));

        Assert.Empty(bench.Calls);
        Assert.False(asked);
        Assert.Equal(new FieldDoubt(FieldKinds.Description, FieldCheckReasons.Locked), result.Doubt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T61_09_AWriteThatWouldBeRefusedAnyway_MakesNoCall(bool refusedAnyway)
    {
        var bench = new Bench();
        bench.Outside(Jev, _ => FieldFinding.NotSure(FieldCheckReasons.LowConfidence));
        bench.Outside(Model);
        bench.Chain(FieldKinds.Description, Hold, Step(Jev), Step(Model));

        var asked = 0;
        var result = await bench.CheckAsync(_ => { asked++; return Task.FromResult(refusedAnyway); }, Text(FieldKinds.Description, "A steel frame"));

        // Asked once for the two adapters.
        Assert.Equal(1, asked);
        Assert.Equal(refusedAnyway ? 0 : 2, bench.Calls.Count);
        Assert.Equal((refusedAnyway, null), (result.NotAsked, result.Doubt));
        Assert.False(result.IsRefused);
    }

    /// <summary>
    /// What was not asked is neither the end rule's refusal nor a hold: the caller gives the refusal the
    /// write was going to have. A real denial of another text still comes first, a chain that allows what
    /// it is not sure of asks nothing more, and a later step that is sure settles the text.
    /// </summary>
    [Fact]
    public async Task T61_22_WhatWasNotAsked_IsLeftToTheBuiltRefusal_ButADenialStands()
    {
        var bench = new Bench();
        bench.Entries.Add((FieldKinds.Subject, FieldTermLists.Refuse, "sword"));
        bench.Outside(Jev);
        bench.Chain(FieldKinds.Subject, Refuse, TermsStep, Step(Jev));
        bench.Chain(FieldKinds.Value, FieldCheckEndRules.Allow, Step(Jev));
        bench.Chain(FieldKinds.Location, Refuse, Step(Jev), Step(FieldCheckAdapters.AlwaysAllow));
        Task<FieldCheckResult> CheckAsync(params (string, string)[] texts) => bench.CheckAsync(_ => Task.FromResult(true), texts);

        var left = await CheckAsync(Text(FieldKinds.Subject, "A steel frame"));
        Assert.Equal((true, false, null), (left.NotAsked, left.IsRefused, left.Doubt));

        var denied = await CheckAsync(Text(FieldKinds.Subject, "A steel frame"), Text(FieldKinds.Subject, "A sword"));
        Assert.Equal(["subject 1 cannot contain \"sword\"."], denied.Messages);
        Assert.False(denied.NotAsked);

        var allowed = await CheckAsync(Text(FieldKinds.Value, "USD"), Text(FieldKinds.Location, "near the river"));
        Assert.Equal((false, false, null), (allowed.NotAsked, allowed.IsRefused, allowed.Doubt));
        Assert.Empty(bench.Calls);
    }

    [Fact]
    public async Task T61_09_OneCall_HoldsAtMost16000Characters_WholeTexts_TheShortFieldsFirst()
    {
        var bench = new Bench();
        bench.Outside(Jev);
        bench.Chain(FieldKinds.Description, Hold, Step(Jev));
        bench.Chain(FieldKinds.Subject, Hold, Step(Jev));

        var result = await bench.CheckAsync(
            Text(FieldKinds.Description, new string('a', 9_000)),
            Text(FieldKinds.Description, new string('b', 8_000)),
            Text(FieldKinds.Description, new string('c', 6_990)),
            Text(FieldKinds.Subject, "0123456789"));

        var (_, call) = Assert.Single(bench.Calls);
        Assert.Equal([3, 0, 2], call.Texts.Select(t => t.Position));
        Assert.Equal(FieldCheckRunner.MaxCallCharacters, call.Texts.Sum(t => t.Text.Length));
        Assert.Equal(new FieldDoubt(FieldKinds.Description, FieldCheckReasons.OverLimit), result.Doubt);
    }

    /// <summary>35 texts for Jev; 11 for the AI model, which has to write its answer within the time.</summary>
    [Theory]
    [InlineData(Jev, 35)]
    [InlineData(Model, 11)]
    public async Task T61_22_OneCall_HoldsAtMostSoManyTexts_TheShortFieldsFirst(string adapter, int most)
    {
        var bench = new Bench();
        bench.Outside(adapter);
        bench.Chain(FieldKinds.Property, Hold, Step(adapter));
        bench.Chain(FieldKinds.Subject, Hold, Step(adapter));

        var texts = Enumerable.Range(0, 40).Select(i => Text(FieldKinds.Property, $"value {i}")).Append(Text(FieldKinds.Subject, "Bike")).ToArray();
        var result = await bench.CheckAsync(texts);

        var (_, call) = Assert.Single(bench.Calls);
        Assert.Equal([40, .. Enumerable.Range(0, most - 1)], call.Texts.Select(t => t.Position));
        Assert.Equal(new FieldDoubt(FieldKinds.Property, FieldCheckReasons.OverLimit), result.Doubt);

        // One text past the limit is enough for the end rule: here it refuses, and names that text.
        bench.Chain(FieldKinds.Property, Refuse, Step(adapter));
        bench.Calls.Clear();
        var refused = await bench.CheckAsync(texts[..(most + 1)]);
        Assert.Equal(most, Assert.Single(bench.Calls).Call.Texts.Count);
        Assert.Equal((FieldCheckReasons.OverLimit, $"property {most}"), (Assert.Single(refused.Refusals).Reason, refused.Refusals[0].Field));
        Assert.False((await bench.CheckAsync(texts[..most])).IsRefused);
    }

    /// <summary>The live run of the accuracy test times a call to the AI model of the size the engine sends at most.</summary>
    [Fact]
    public void T61_22_TheLargestCallToTheModel_IsOneTheAccuracyTestTimes()
        => Assert.Equal(FieldCheckRunner.MaxModelCallTexts, ExampleSet.Read(ExampleSet.DefaultFolder).Calls.Max(c => c.Texts.Count));

    /// <summary>1,500 ms for each adapter and 2,000 ms for both: the second gets what the first left, and nothing when none is left.</summary>
    [Theory]
    [InlineData(100, 1_500)]
    [InlineData(500, 1_500)]
    [InlineData(1_200, 800)]
    [InlineData(2_000, 0)]
    [InlineData(2_300, -300)]
    public async Task T61_22_TheTimeOfAWrite_IsSharedByTheTwoAdapters(int firstTakes, int leftForTheSecond)
    {
        var bench = new Bench();
        bench.Outside(Jev, _ => { bench.Time.Pass(TimeSpan.FromMilliseconds(firstTakes)); return FieldFinding.NotSure(FieldCheckReasons.Timeout); });
        bench.Outside(Model);
        bench.Chain(FieldKinds.Description, Hold, Step(Jev), Step(Model));

        await bench.CheckAsync(Text(FieldKinds.Description, "A steel frame"));

        Assert.Equal([1_500, leftForTheSecond], bench.Calls.Select(c => c.Call.TimeLimit.TotalMilliseconds));
    }

    [Fact]
    public async Task T61_20_AProposedWord_IsKeptInItsMatchingForm_WithItsKind_OnlyWhenItStandsInItsText()
    {
        var bench = new Bench();
        bench.Outside(Model);
        bench.Chain(FieldKinds.Description, Hold, Step(Model));
        var texts = new[] { Text(FieldKinds.Subject, "Lamp"), Text(FieldKinds.Description, "Steel frame, as new"), Text(FieldKinds.Description, "Call bell") };

        bench.Proposal = new ProposedWord(1, FieldTermLists.Accept, "STEEL frame");
        Assert.Equal(
            new FieldTermSuggestion(FieldKinds.Description, FieldTermLists.Accept, "steel frame", Model),
            Assert.Single((await bench.CheckAsync(texts)).Suggestions));

        foreach (var none in new ProposedWord?[]
                 {
                     null,
                     new(1, FieldTermLists.Accept, "wooden frame"),
                     new(1, FieldTermLists.Accept, "tee"),
                     new(1, "maybe", "steel frame"),
                     // A text of another position, one that was not sent, and one there is not.
                     new(2, FieldTermLists.Accept, "steel frame"),
                     new(0, FieldTermLists.Accept, "lamp"),
                     new(7, FieldTermLists.Accept, "steel frame")
                 })
        {
            bench.Proposal = none;
            Assert.Empty((await bench.CheckAsync(texts)).Suggestions);
        }
    }

    /// <summary>
    /// A word is kept by its own form alone (<see cref="ProposedWords"/>), whatever was answered of
    /// its text: one that hides a contact detail too, but no digit, number in words or address.
    /// </summary>
    [Fact]
    public async Task T61_20_AWordIsKept_FromADeniedText_AndFromOneThatHidesAContactDetail_ByItsOwnFormAlone()
    {
        var bench = new Bench();
        bench.Outside(Model, _ => FieldFinding.Deny(FieldCheckReasons.WrongKind));
        bench.Chain(FieldKinds.Description, Hold, Step(Model));
        bench.Proposal = new ProposedWord(0, FieldTermLists.Refuse, "ring me");
        var refused = await bench.CheckAsync(Text(FieldKinds.Description, "ring me, two oh two or jane at example dot com"));
        Assert.True(refused.IsRefused);
        Assert.Equal("ring me", Assert.Single(refused.Suggestions).Word);

        foreach (var (word, text) in new[] { ("two oh two", "ring me, two oh two"), ("line 5", "ring line 5") })
        {
            bench.Proposal = new ProposedWord(0, FieldTermLists.Refuse, word);
            Assert.Empty((await bench.CheckAsync(Text(FieldKinds.Description, text))).Suggestions);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T61_09_AnAdapterThatThrows_OrAnswersTooFewTexts_IsNotSure_AndIsWarnedOfWithNoText(bool throws)
    {
        var bench = new Bench();
        bench.Outside(Jev, throws ? _ => throw new InvalidOperationException("secret words") : null, answers: throws ? null : 0);
        bench.Chain(FieldKinds.Description, Hold, Step(Jev));

        var result = await bench.CheckAsync(Text(FieldKinds.Description, "a private text"));

        Assert.Equal(new FieldDoubt(FieldKinds.Description, FieldCheckReasons.Error), result.Doubt);
        var warning = Assert.Single(bench.Warnings);
        Assert.Contains(Jev, warning, StringComparison.Ordinal);
        Assert.DoesNotContain("secret words", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("private text", warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T61_09_ACallersCancel_IsNotAnAdaptersFailure()
    {
        var bench = new Bench();
        using var gone = new CancellationTokenSource();
        bench.Outside(Jev, _ => { gone.Cancel(); throw new OperationCanceledException(gone.Token); });
        bench.Chain(FieldKinds.Description, Hold, Step(Jev));
        await Assert.ThrowsAsync<OperationCanceledException>(() => bench.CheckAsync(gone.Token, Text(FieldKinds.Description, "A steel frame")));
        Assert.Empty(bench.Warnings);
    }

    // ---- Intents (T61-10) ---------------------------------------------------------------------------

    [Fact]
    public async Task T61_10_AnUnknownIntent_PassesWithTheStartingSetup()
    {
        foreach (var intent in new[] { "part with", "give away", "adopt" })
        {
            Assert.False(IntentComplement.IsInTable(intent));
            var result = await new Bench().CheckAsync(Text(FieldKinds.Intent, intent));
            Assert.Equal((false, null), (result.IsRefused, result.Doubt));
        }
    }

    [Fact]
    public async Task T61_10_The44WordsOfTheTable_AreAccepted_AndNeverReachAnOutsideAdapter()
    {
        var words = IntentComplement.GetAllIntents().ToList();
        Assert.Equal(44, words.Count);
        var bench = new Bench();
        bench.Outside(Jev, _ => FieldFinding.Deny(FieldCheckReasons.WrongKind));

        // With and without the term list in the chain.
        foreach (var steps in new[] { new[] { TermsStep, Step(Jev) }, [Step(Jev)] })
        {
            bench.Chain(FieldKinds.Intent, Refuse, steps);
            foreach (var word in words)
            {
                var result = await bench.CheckAsync(Text(FieldKinds.Intent, word));
                Assert.False(result.IsRefused, word);
                Assert.Null(result.Doubt);
            }

            Assert.Empty(bench.Calls);
        }

        // A word of the table in another field is not an intent; an entry can refuse one of them.
        bench.Chain(FieldKinds.Subject, Hold, Step(Jev));
        Assert.True((await bench.CheckAsync(Text(FieldKinds.Subject, "sell"))).IsRefused);
        bench.Chain(FieldKinds.Intent, Allow, TermsStep);
        bench.Entries.Add((FieldKinds.Intent, FieldTermLists.Refuse, "sell"));
        Assert.Equal(FieldCheckReasons.RefusedWord, Assert.Single((await bench.CheckAsync(Text(FieldKinds.Intent, "Sell"))).Refusals).Reason);
    }

    // ---- The cost of one write ----------------------------------------------------------------------

    /// <summary>
    /// The largest listing a request can hold, of the characters that cost the checking form the most:
    /// combining marks in the wrong order, and a character that form KC writes as 18. With a refused
    /// word stored, so that the term list reads every text, it is allowed in
    /// about the time that the same characters take in short texts.
    /// </summary>
    [Theory]
    [InlineData('\u0300', '\u0316', 127)]
    [InlineData('\uFDFA', '\uFDFA', 85)]
    public async Task T61_09_TheLargestListing_OfTheCostliestCharacters_TakesNoLongerThanItsLength(char first, char second, int count)
    {
        var text = new string(first, 2048) + new string(second, 2048);
        var request = new CreateArtifactRequest
        {
            Intent = "sell",
            Entities = Enumerable.Repeat(text, count).Chunk(ArtifactValidator.MaxFactsPerEntity)
                .Select(facts => new CreateSubjectEntityDto { Name = "Lamp", Facts = [.. facts] })
                .ToList()
        };
        Assert.True(ArtifactValidator.Validate(request).IsValid);
        var size = JsonSerializer.SerializeToUtf8Bytes(request, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).Length;
        Assert.InRange(size, BodySizeMiddleware.MaxBytes - 10_000, BodySizeMiddleware.MaxBytes);

        var bench = new Bench();
        bench.Entries.Add((FieldKinds.Every, FieldTermLists.Refuse, "whatsapp"));
        await ListingContactRulesTests.AssertTimeGrowsWithTheLengthAsync(
            ListingFieldTexts.Of(request).Select(t => t.Text).ToList(),
            async texts =>
            {
                var result = await bench.CheckAsync(texts.Select(t => Text(FieldKinds.Description, t)).ToArray());
                Assert.False(result.IsRefused);
            });
    }

    /// <summary>T23: a setting's value that is not allowed is read as the default, and said once a minute however many writes meet it.</summary>
    [Fact]
    public async Task T23_80_ABadSettingValue_IsWarnedOfOnceAMinute()
    {
        var bench = new Bench();
        bench.Settings[FieldCheckSetting.JevKey] = "zyxwvalue";
        for (var i = 0; i < 3; i++)
            await bench.CheckAsync(Text(FieldKinds.Subject, "Bike"));
        var warning = Assert.Single(bench.Warnings);
        Assert.Contains(FieldCheckSetting.JevKey, warning, StringComparison.Ordinal);
        Assert.DoesNotContain("zyxwvalue", warning, StringComparison.Ordinal);

        bench.Time.Pass(TimeSpan.FromSeconds(59));
        await bench.CheckAsync(Text(FieldKinds.Subject, "Bike"));
        Assert.Single(bench.Warnings);

        bench.Time.Pass(TimeSpan.FromSeconds(1));
        for (var i = 0; i < 3; i++)
            await bench.CheckAsync(Text(FieldKinds.Subject, "Bike"));
        Assert.Equal([warning, warning], bench.Warnings);
    }

    // ---- The chain's own rules ----------------------------------------------------------------------

    [Fact]
    public async Task T61_09_AStoredChainThatBreaksTheRules_IsReadAsTheStartingSetup_WithAWarning()
    {
        var bench = new Bench();
        bench.StoreRaw(FieldKinds.Subject, """[{"adapter":"guess","onAllow":"stop","onDeny":"stop","onUnsure":"next"}]""", Hold);
        bench.StoreRaw(FieldKinds.Description, "not json", Hold);
        var result = await bench.CheckAsync(Text(FieldKinds.Subject, "Bike"), Text(FieldKinds.Description, "Steel"));
        Assert.Equal((false, null), (result.IsRefused, result.Doubt));
        Assert.Equal(2, bench.Warnings.Count);
        await bench.CheckAsync(Text(FieldKinds.Subject, "Bike"));
        Assert.Equal(2, bench.Warnings.Count);
    }

    [Fact]
    public void T61_09_TheRulesOfAChain()
    {
        static int Faults(string endRule, params FieldCheckStep[] steps) => FieldCheckChain.Faults(steps, endRule).Count;

        Assert.Equal(0, Faults(Allow, TermsStep));
        Assert.Equal(0, Faults(Hold, TermsStep, Step(Jev), Step(Model), Step(FieldCheckAdapters.AlwaysDeny)));
        Assert.Equal(1, Faults(Allow));
        Assert.Equal(1, Faults("maybe", TermsStep));
        Assert.Equal(1, Faults(Allow, Step(Model), Step(Jev)));
        Assert.Equal(1, Faults(Allow, TermsStep, TermsStep));
        Assert.Equal(1, Faults(Allow, Step(FieldCheckAdapters.AlwaysAllow), TermsStep));
        Assert.Equal(1, Faults(Allow, Step("guess")));
        Assert.Equal(1, Faults(Allow, Step(Terms, onAllow: "go")));
        Assert.Single(FieldCheckChain.Faults(null, Allow));
        // The longest chain the rules allow fits its column.
        var longest = FieldCheckChain.Starting(FieldKinds.Description);
        longest.Edit(FieldCheckAdapters.All.Where(a => a != FieldCheckAdapters.AlwaysAllow).Select(a => Step(a)).ToList(), Refuse, DateTimeOffset.UtcNow);
        Assert.InRange(longest.Steps.Length, 1, FieldCheckChain.MaxStepsLength);
        Assert.Equal(1u, longest.Version);
        Assert.Throws<ArgumentException>(() => longest.Edit([], Allow, DateTimeOffset.UtcNow));
        Assert.All(FieldCheckReasons.All, r => Assert.InRange(r.Length, 1, FieldCheckReasons.MaxLength));
    }

    private static (string Kind, string Text) Text(string kind, string text) => (kind, text);

    /// <summary>A runner over a setup held in memory, with fake outside adapters that keep their calls.</summary>
    private sealed class Bench : IFieldCheckRepository, IEngineSettingRepository, ILogger<FieldCheckWarnings>
    {
        private readonly Dictionary<string, FieldCheckChain> _chains = [];
        private readonly List<IOutsideFieldCheck> _outside = [];
        private readonly FieldCheckWarnings _warnings;

        public Bench()
        {
            _warnings = new FieldCheckWarnings(Time, this);
        }

        public List<(string Kind, string List, string Term)> Entries { get; } = [];

        public Dictionary<string, string> Settings { get; } = [];

        public List<(string Adapter, OutsideFieldCall Call)> Calls { get; } = [];

        public List<string> Warnings { get; } = [];

        /// <summary>The word the AI model's fake proposes.</summary>
        public ProposedWord? Proposal { get; set; }

        /// <summary>The time the runner measures the calls by, and the warnings' minute; it stands still unless a fake moves it.</summary>
        public StillClock Time { get; } = new();

        public int Reads { get; private set; }

        public void Chain(string kind, string endRule, params FieldCheckStep[] steps)
        {
            var chain = FieldCheckChain.Starting(kind);
            chain.Edit(steps, endRule, DateTimeOffset.UtcNow);
            _chains[kind] = chain;
        }

        /// <summary>A row as only a hand edit of the database can leave it.</summary>
        public void StoreRaw(string kind, string steps, string endRule)
        {
            Chain(kind, endRule, TermsStep);
            typeof(FieldCheckChain).GetProperty(nameof(FieldCheckChain.Steps))!.SetValue(_chains[kind], steps);
        }

        /// <summary>An outside adapter that is registered and on; it allows unless told otherwise.</summary>
        public void Outside(string name, Func<OutsideFieldText, FieldFinding>? answer = null, int? answers = null)
        {
            _outside.Add(new Fake(this, name, answer ?? (_ => FieldFinding.Allow(FieldCheckReasons.Fits)), answers));
            Settings[name == Jev ? FieldCheckSetting.JevKey : FieldCheckSetting.ModelKey] = FieldCheckSetting.On;
        }

        public Task<FieldCheckResult> CheckAsync(params (string Kind, string Text)[] texts) => CheckAsync(null, default, texts);

        public Task<FieldCheckResult> CheckAsync(CancellationToken ct, params (string Kind, string Text)[] texts) => CheckAsync(null, ct, texts);

        public Task<FieldCheckResult> CheckAsync(Func<CancellationToken, Task<bool>>? refusedAnyway, params (string Kind, string Text)[] texts)
            => CheckAsync(refusedAnyway, default, texts);

        private Task<FieldCheckResult> CheckAsync(Func<CancellationToken, Task<bool>>? refusedAnyway, CancellationToken ct, (string Kind, string Text)[] texts)
            => new FieldCheckRunner(this, this, new FieldCheckSettings(_warnings), _warnings, Time, _outside).CheckAsync(
                new FieldCheckRequest(texts.Select((t, i) => new CheckedText(t.Kind, $"{t.Kind} {i}", t.Text)).ToList())
                {
                    ParticipantId = "participant:x",
                    RefusedAnyway = refusedAnyway
                },
                ct);

        public Task<IReadOnlyList<FieldCheckChain>> GetChainsAsync(CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult<IReadOnlyList<FieldCheckChain>>(_chains.Values.ToList());
        }

        public Task<IReadOnlyList<(string Kind, string List, string Term)>> GetTermsAsync(CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult<IReadOnlyList<(string, string, string)>>(Entries);
        }

        public Task<int> DeleteTermAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<string?> GetValueAsync(string key, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, string>> GetValuesAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult<IReadOnlyDictionary<string, string>>(Settings.Where(s => keys.Contains(s.Key)).ToDictionary());
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Warnings.Add(formatter(state, exception) + exception);

        private sealed class Fake(Bench bench, string name, Func<OutsideFieldText, FieldFinding> answer, int? answers) : IOutsideFieldCheck
        {
            public string Name => name;

            public Task<OutsideFieldAnswer> AskAsync(OutsideFieldCall call, CancellationToken cancellationToken)
            {
                bench.Calls.Add((name, call));
                var findings = call.Texts.Take(answers ?? call.Texts.Count).Select(answer).ToList();
                return Task.FromResult(new OutsideFieldAnswer(findings, name == Model ? bench.Proposal : null));
            }
        }

        /// <summary>A clock whose time moves only when told to.</summary>
        public sealed class StillClock : TimeProvider
        {
            private long _timestamp;

            public override long TimestampFrequency => TimeSpan.TicksPerSecond;

            public override long GetTimestamp() => _timestamp;

            public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero).AddTicks(_timestamp);

            public void Pass(TimeSpan time) => _timestamp += time.Ticks;
        }
    }
}
