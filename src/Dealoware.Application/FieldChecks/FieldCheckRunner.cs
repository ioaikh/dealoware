using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Settings;

namespace Dealoware.Application.FieldChecks;

/// <summary>
/// T61 (E1.8, PRD decisions 86 and 88, task document 2.2 to 2.5): the field check of one write. The
/// contact rules come first; a write they refuse goes no further. Then each text passes the chain of
/// its kind on its own, and the write's answer is the worst of its texts. It needs a kind and a text
/// and no listing. It runs before the write's transaction, so that no row is held while an outside
/// service answers, and it stores nothing.
/// <para>
/// Reads: the settings, and, when no contact rule refused, the chains and the entries: three short
/// reads. Each outside adapter is asked at most once, with every text that waits for it.
/// </para>
/// </summary>
public sealed class FieldCheckRunner
{
    /// <summary>The most characters of text in one call to an outside adapter.</summary>
    public const int MaxCallCharacters = 16_000;

    /// <summary>The most texts in one call to an outside adapter.</summary>
    public const int MaxCallTexts = 35;

    /// <summary>
    /// The most texts in one call to the AI model, which writes its answer out, about 15 tokens for
    /// each text and 12 around them. Of <see cref="CallLimit"/> about 0.9 seconds are left once the
    /// answer begins: some 180 tokens at the 200 a second published for the model, so 11 texts. With
    /// more, the time would run out and no text of the call would have an answer. An estimate until
    /// the accuracy test's live run, whose largest call has as many texts and is timed.
    /// </summary>
    public const int MaxModelCallTexts = 11;

    /// <summary>The longest one outside adapter may take in a write.</summary>
    public static readonly TimeSpan CallLimit = TimeSpan.FromMilliseconds(1_500);

    /// <summary>The longest both outside adapters may take together in a write.</summary>
    public static readonly TimeSpan WriteLimit = TimeSpan.FromMilliseconds(2_000);

    private readonly IFieldCheckRepository _setup;
    private readonly IEngineSettingRepository _settingRows;
    private readonly FieldCheckSettings _settings;
    private readonly FieldCheckWarnings _warnings;
    private readonly TimeProvider _clock;
    private readonly IReadOnlyList<IOutsideFieldCheck> _outside;

    public FieldCheckRunner(
        IFieldCheckRepository setup,
        IEngineSettingRepository settingRows,
        FieldCheckSettings settings,
        FieldCheckWarnings warnings,
        TimeProvider clock,
        IEnumerable<IOutsideFieldCheck> outside)
    {
        _setup = setup;
        _settingRows = settingRows;
        _settings = settings;
        _warnings = warnings;
        _clock = clock;
        _outside = outside.ToList();
    }

    public async Task<FieldCheckResult> CheckAsync(FieldCheckRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Texts.Count == 0)
            return FieldCheckResult.Allowed;

        var switches = await _settings.ForListingsAsync(_settingRows, cancellationToken);
        // One checking form for each text, read by the contact rules and by the term lists.
        var forms = request.Texts.Select(t => CheckingForm.Of(t.Text)).ToList();
        if (switches.ListingContactCheck)
        {
            var refused = request.Texts
                .Where((_, position) => ListingContactRules.FindsInForm(forms[position]))
                .Take(FieldCheckCopy.MaxRefusals)
                .Select(t => new FieldRefusal(t.Field, FieldCheckReasons.ContactDetails, FieldCheckCopy.PlainContactDetails(t.Field)))
                .ToList();
            if (refused.Count > 0)
                return new FieldCheckResult(refused, null);
        }

        var chains = await ReadChainsAsync(cancellationToken);
        var matcher = new FieldTextMatcher(await _setup.GetTermsAsync(cancellationToken));

        var paths = request.Texts
            .Select((text, position) => new TextPath(position, text, forms[position], chains[text.Kind].Steps, chains[text.Kind].EndRule))
            .ToList();
        var outside = new OutsideCalls(request, switches);
        foreach (var adapter in FieldCheckAdapters.Outside)
        {
            TakeOwnSteps(paths, matcher);
            var waiting = paths.Where(p => p.Adapter == adapter).ToList();
            if (waiting.Count > 0)
                await AskAsync(adapter, waiting, outside, cancellationToken);
        }

        TakeOwnSteps(paths, matcher);
        var result = Worst(paths);
        return outside.Proposals.Count == 0 ? result : result with { Suggestions = Kept(outside.Proposals, paths) };
    }

    /// <summary>The chain of each kind: the stored row's, or the starting setup.</summary>
    private async Task<Dictionary<string, (IReadOnlyList<FieldCheckStep> Steps, string EndRule)>> ReadChainsAsync(CancellationToken cancellationToken)
    {
        var chains = FieldKinds.All.ToDictionary(
            kind => kind,
            _ => (FieldCheckChain.StartingSteps, FieldCheckChain.StartingEndRule),
            StringComparer.Ordinal);
        foreach (var row in await _setup.GetChainsAsync(cancellationToken))
        {
            if (!chains.ContainsKey(row.Kind))
                continue;
            if (row.ReadSteps() is { } steps)
                chains[row.Kind] = (steps, row.EndRule);
            else
                _warnings.BadChain(row.Kind);
        }

        return chains;
    }

    /// <summary>Takes every text as far as it goes without an outside adapter.</summary>
    private static void TakeOwnSteps(List<TextPath> paths, FieldTextMatcher matcher)
    {
        foreach (var path in paths)
        {
            while (path.Adapter is { } adapter && !FieldCheckAdapters.IsOutside(adapter))
            {
                path.Take(adapter switch
                {
                    FieldCheckAdapters.AlwaysAllow => FieldFinding.Allow(FieldCheckReasons.Always),
                    FieldCheckAdapters.AlwaysDeny => FieldFinding.Deny(FieldCheckReasons.Always),
                    _ => FindInLists(path, matcher)
                });
            }
        }
    }

    /// <summary>The term list's answer. The 44 words of the intents table are accepted intents, unless an entry refuses one.</summary>
    private static FieldFinding FindInLists(TextPath path, FieldTextMatcher matcher)
    {
        var finding = matcher.FindInForm(path.Text.Kind, path.Form);
        return finding.Answer == FieldAnswer.NotSure && IsTableIntent(path.Text)
            ? FieldFinding.Allow(FieldCheckReasons.AcceptedWord)
            : finding;
    }

    private static bool IsTableIntent(CheckedText text)
        => text.Kind == FieldKinds.Intent && IntentComplement.IsInTable(text.Text);

    /// <summary>
    /// The one call of a write to an outside adapter. Never sent: an intent of the table, which is
    /// allowed here; a text with a plain contact detail (possible only with the contact check off);
    /// any text while the adapter is locked, or when the write would be refused anyway. The call is
    /// filled in the kinds' order with whole texts, and one that does not fit is not sent.
    /// </summary>
    private async Task AskAsync(string adapter, List<TextPath> waiting, OutsideCalls outside, CancellationToken cancellationToken)
    {
        var switches = outside.Switches;
        var toSend = new List<TextPath>();
        foreach (var path in waiting)
        {
            if (IsTableIntent(path.Text))
                path.Take(FieldFinding.Allow(FieldCheckReasons.AcceptedWord));
            else if (!switches.ListingContactCheck && ListingContactRules.FindsInForm(path.Form))
                path.Take(FieldFinding.NotSure(FieldCheckReasons.ContactDetails));
            else
                toSend.Add(path);
        }

        if (toSend.Count == 0)
            return;

        var service = _outside.FirstOrDefault(o => o.Name == adapter);
        if (service is null || !switches.IsOn(adapter))
        {
            TakeAll(toSend, FieldCheckReasons.Locked);
            return;
        }

        outside.RefusedAnyway ??= outside.Request.RefusedAnyway is { } ask && await ask(cancellationToken);
        if (outside.RefusedAnyway == true)
        {
            TakeAll(toSend, FieldCheckReasons.NotAsked);
            return;
        }

        var sent = new List<TextPath>();
        var room = MaxCallCharacters;
        var most = adapter == FieldCheckAdapters.Model ? MaxModelCallTexts : MaxCallTexts;
        foreach (var path in toSend.OrderBy(p => IndexInCall(p.Text.Kind)).ThenBy(p => p.Position))
        {
            if (sent.Count == most || path.Text.Text.Length > room)
            {
                path.Take(FieldFinding.NotSure(FieldCheckReasons.OverLimit));
                continue;
            }

            room -= path.Text.Text.Length;
            sent.Add(path);
        }

        if (sent.Count == 0)
            return;

        var left = WriteLimit - outside.Taken;
        var started = _clock.GetTimestamp();
        var answer = await FindOutsideAsync(
            service,
            new OutsideFieldCall(
                sent.Select(p => new OutsideFieldText(p.Position, p.Text.Kind, p.Text.Text)).ToList(),
                AskAboutContactDetails: switches.ListingContactCheck,
                outside.Request.ParticipantId,
                switches.DailyCalls,
                left < CallLimit ? left : CallLimit),
            cancellationToken);
        outside.Taken += _clock.GetElapsedTime(started);

        for (var i = 0; i < sent.Count; i++)
            sent[i].Take(answer is null ? FieldFinding.NotSure(FieldCheckReasons.Error) : answer.Findings[i]);
        // With the contact check off nobody was asked whether a text hides a contact detail, so no word is taken from any.
        if (switches.ListingContactCheck && answer?.Proposal is { } word && sent.Any(p => p.Position == word.Position))
            outside.Proposals.Add((adapter, word));
    }

    /// <summary>
    /// The proposed words that may wait for the operator (2.7), by the engine's own rules
    /// (<see cref="ProposedWords"/>). None from a text an adapter denied for a hidden contact detail,
    /// and none at all while the listing contact check is off (<see cref="AskAsync"/>).
    /// </summary>
    private static List<FieldTermSuggestion> Kept(List<(string Adapter, ProposedWord Word)> proposals, List<TextPath> paths)
    {
        var kept = new List<FieldTermSuggestion>();
        foreach (var (adapter, word) in proposals)
        {
            var path = paths[word.Position];
            if (FieldTermLists.IsList(word.List) && !path.HidContactDetails && ProposedWords.MayWait(word.Word, path.Text.Text))
                kept.Add(new FieldTermSuggestion(path.Text.Kind, word.List, FieldTextMatcher.MatchingForm(word.Word), adapter));
        }

        return kept;
    }

    /// <summary>The adapter's answer, with a finding for each text; null when it failed.</summary>
    private async Task<OutsideFieldAnswer?> FindOutsideAsync(IOutsideFieldCheck service, OutsideFieldCall call, CancellationToken cancellationToken)
    {
        try
        {
            var answer = await service.AskAsync(call, cancellationToken);
            if (answer.Findings.Count == call.Texts.Count)
                return answer;
            _warnings.AdapterFailed(service.Name, "wrong number of findings");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _warnings.AdapterFailed(service.Name, ex.GetType().Name);
        }

        return null;
    }

    private static int IndexInCall(string kind)
    {
        for (var i = 0; i < FieldKinds.CallOrder.Count; i++)
        {
            if (FieldKinds.CallOrder[i] == kind)
                return i;
        }

        return FieldKinds.CallOrder.Count;
    }

    private static void TakeAll(List<TextPath> paths, string reason)
    {
        foreach (var path in paths)
            path.Take(FieldFinding.NotSure(reason));
    }

    private static FieldCheckResult Worst(List<TextPath> paths)
    {
        var refusals = new List<FieldRefusal>();
        FieldDoubt? doubt = null;
        var notAsked = false;
        foreach (var path in paths)
        {
            var finding = path.Result;
            if (finding.Answer == FieldAnswer.Allow)
                continue;
            if (finding.Answer == FieldAnswer.NotSure && path.WasNotAsked && path.EndRule != FieldCheckEndRules.Allow)
                notAsked = true;
            else if (finding.Answer == FieldAnswer.Deny || path.EndRule == FieldCheckEndRules.Refuse)
            {
                if (refusals.Count < FieldCheckCopy.MaxRefusals)
                    refusals.Add(new FieldRefusal(path.Text.Field, finding.Reason, FieldCheckCopy.For(path.Text.Field, finding)));
            }
            else if (path.EndRule == FieldCheckEndRules.Hold)
            {
                doubt ??= new FieldDoubt(path.Text.Kind, finding.Reason);
            }
        }

        return refusals.Count > 0 ? new FieldCheckResult(refusals, null) : new FieldCheckResult([], doubt) { NotAsked = notAsked };
    }

    /// <summary>What the outside calls of one write share.</summary>
    private sealed class OutsideCalls(FieldCheckRequest request, FieldCheckSwitches switches)
    {
        public FieldCheckRequest Request => request;

        public FieldCheckSwitches Switches => switches;

        /// <summary>Whether the write would be refused anyway, once that was asked.</summary>
        public bool? RefusedAnyway { get; set; }

        /// <summary>The time the calls have taken together.</summary>
        public TimeSpan Taken { get; set; }

        public List<(string Adapter, ProposedWord Word)> Proposals { get; } = [];
    }

    /// <summary>One text on its way through its chain.</summary>
    private sealed class TextPath(int position, CheckedText text, string form, IReadOnlyList<FieldCheckStep> steps, string endRule)
    {
        private int _step;
        private FieldFinding? _stopped;
        private FieldFinding? _lastSure;
        private FieldFinding _lastUnsure = FieldFinding.NotSure(FieldCheckReasons.NotListed);

        public int Position => position;

        public CheckedText Text => text;

        /// <summary>The text in its checking form (<see cref="CheckingForm"/>). Never sent and never stored.</summary>
        public string Form => form;

        public string EndRule => endRule;

        /// <summary>Whether a step denied it for a contact detail.</summary>
        public bool HidContactDetails { get; private set; }

        /// <summary>Whether an outside step was passed over because the write would be refused anyway.</summary>
        public bool WasNotAsked { get; private set; }

        /// <summary>The adapter of the step the text waits at; null once its chain has ended.</summary>
        public string? Adapter => _stopped is null && _step < steps.Count ? steps[_step].Adapter : null;

        /// <summary>The answer of the step the text waits at.</summary>
        public void Take(FieldFinding finding)
        {
            if (finding is { Answer: FieldAnswer.Deny, Reason: FieldCheckReasons.ContactDetails })
                HidContactDetails = true;
            if (finding.Reason == FieldCheckReasons.NotAsked)
                WasNotAsked = true;
            if (finding.Answer == FieldAnswer.NotSure)
                _lastUnsure = finding;
            else
                _lastSure = finding;
            if (steps[_step].StopsOn(finding.Answer))
                _stopped = finding;
            _step++;
        }

        /// <summary>The answer of the step that stopped; when the steps ran out, the last allow or deny, otherwise not sure.</summary>
        public FieldFinding Result => _stopped ?? _lastSure ?? _lastUnsure;
    }
}
