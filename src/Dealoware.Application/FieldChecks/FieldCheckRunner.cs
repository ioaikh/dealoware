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

    private readonly IFieldCheckRepository _setup;
    private readonly IEngineSettingRepository _settingRows;
    private readonly FieldCheckSettings _settings;
    private readonly FieldCheckWarnings _warnings;
    private readonly IReadOnlyList<IOutsideFieldCheck> _outside;

    public FieldCheckRunner(
        IFieldCheckRepository setup,
        IEngineSettingRepository settingRows,
        FieldCheckSettings settings,
        FieldCheckWarnings warnings,
        IEnumerable<IOutsideFieldCheck> outside)
    {
        _setup = setup;
        _settingRows = settingRows;
        _settings = settings;
        _warnings = warnings;
        _outside = outside.ToList();
    }

    public async Task<FieldCheckResult> CheckAsync(FieldCheckRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Texts.Count == 0)
            return FieldCheckResult.Allowed;

        var switches = await _settings.ForListingsAsync(_settingRows, cancellationToken);
        if (switches.ListingContactCheck)
        {
            var refused = request.Texts
                .Where(t => ListingContactRules.Finds(t.Text))
                .Take(FieldCheckCopy.MaxRefusals)
                .Select(t => new FieldRefusal(t.Field, FieldCheckReasons.ContactDetails, FieldCheckCopy.PlainContactDetails(t.Field)))
                .ToList();
            if (refused.Count > 0)
                return new FieldCheckResult(refused, null);
        }

        var chains = await ReadChainsAsync(cancellationToken);
        var matcher = new FieldTextMatcher(await _setup.GetTermsAsync(cancellationToken));

        var paths = request.Texts
            .Select((text, position) => new TextPath(position, text, chains[text.Kind].Steps, chains[text.Kind].EndRule))
            .ToList();
        bool? refusedAnyway = null;
        foreach (var adapter in FieldCheckAdapters.Outside)
        {
            TakeOwnSteps(paths, matcher);
            var waiting = paths.Where(p => p.Adapter == adapter).ToList();
            if (waiting.Count > 0)
                refusedAnyway = await AskAsync(adapter, waiting, request, switches, refusedAnyway, cancellationToken);
        }

        TakeOwnSteps(paths, matcher);
        return Worst(paths);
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
                    _ => FindInLists(path.Text, matcher)
                });
            }
        }
    }

    /// <summary>The term list's answer. The 44 words of the intents table are accepted intents, unless an entry refuses one.</summary>
    private static FieldFinding FindInLists(CheckedText text, FieldTextMatcher matcher)
    {
        var finding = matcher.Find(text.Kind, text.Text);
        return finding.Answer == FieldAnswer.NotSure && IsTableIntent(text)
            ? FieldFinding.Allow(FieldCheckReasons.AcceptedWord)
            : finding;
    }

    private static bool IsTableIntent(CheckedText text)
        => text.Kind == FieldKinds.Intent && IntentComplement.IsInTable(text.Text);

    /// <summary>
    /// The one call of a write to an outside adapter. Never sent: an intent of the table, which is
    /// allowed here; a text with a plain contact detail (possible only with the contact check off);
    /// any text while the adapter is locked, or when the write would be refused anyway. The call is
    /// filled in the kinds' order with whole texts, and one that does not fit is not sent. Returns
    /// whether the write would be refused anyway, once that was asked.
    /// </summary>
    private async Task<bool?> AskAsync(
        string adapter,
        List<TextPath> waiting,
        FieldCheckRequest request,
        FieldCheckSwitches switches,
        bool? refusedAnyway,
        CancellationToken cancellationToken)
    {
        var toSend = new List<TextPath>();
        foreach (var path in waiting)
        {
            if (IsTableIntent(path.Text))
                path.Take(FieldFinding.Allow(FieldCheckReasons.AcceptedWord));
            else if (!switches.ListingContactCheck && ListingContactRules.Finds(path.Text.Text))
                path.Take(FieldFinding.NotSure(FieldCheckReasons.ContactDetails));
            else
                toSend.Add(path);
        }

        if (toSend.Count == 0)
            return refusedAnyway;

        var service = _outside.FirstOrDefault(o => o.Name == adapter);
        if (service is null || !switches.IsOn(adapter))
        {
            TakeAll(toSend, FieldCheckReasons.Locked);
            return refusedAnyway;
        }

        refusedAnyway ??= request.RefusedAnyway is { } ask && await ask(cancellationToken);
        if (refusedAnyway == true)
        {
            TakeAll(toSend, FieldCheckReasons.NotAsked);
            return refusedAnyway;
        }

        var sent = new List<TextPath>();
        var room = MaxCallCharacters;
        foreach (var path in toSend.OrderBy(p => IndexInCall(p.Text.Kind)).ThenBy(p => p.Position))
        {
            if (path.Text.Text.Length > room)
            {
                path.Take(FieldFinding.NotSure(FieldCheckReasons.OverLimit));
                continue;
            }

            room -= path.Text.Text.Length;
            sent.Add(path);
        }

        if (sent.Count == 0)
            return refusedAnyway;

        var findings = await FindOutsideAsync(
            service,
            new OutsideFieldCall(
                sent.Select(p => new OutsideFieldText(p.Position, p.Text.Kind, p.Text.Text)).ToList(),
                AskAboutContactDetails: switches.ListingContactCheck,
                request.ParticipantId,
                switches.DailyCalls),
            cancellationToken);
        for (var i = 0; i < sent.Count; i++)
            sent[i].Take(findings is null ? FieldFinding.NotSure(FieldCheckReasons.Error) : findings[i]);
        return refusedAnyway;
    }

    /// <summary>The adapter's findings, one for each text; null when it failed.</summary>
    private async Task<IReadOnlyList<FieldFinding>?> FindOutsideAsync(IOutsideFieldCheck service, OutsideFieldCall call, CancellationToken cancellationToken)
    {
        try
        {
            var findings = await service.AskAsync(call, cancellationToken);
            if (findings.Count == call.Texts.Count)
                return findings;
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
        foreach (var path in paths)
        {
            var finding = path.Result;
            if (finding.Answer == FieldAnswer.Allow)
                continue;
            if (finding.Answer == FieldAnswer.Deny || path.EndRule == FieldCheckEndRules.Refuse)
            {
                if (refusals.Count < FieldCheckCopy.MaxRefusals)
                    refusals.Add(new FieldRefusal(path.Text.Field, finding.Reason, FieldCheckCopy.For(path.Text.Field, finding)));
            }
            else if (path.EndRule == FieldCheckEndRules.Hold)
            {
                doubt ??= new FieldDoubt(path.Text.Kind, finding.Reason);
            }
        }

        return refusals.Count > 0 ? new FieldCheckResult(refusals, null) : new FieldCheckResult([], doubt);
    }

    /// <summary>One text on its way through its chain.</summary>
    private sealed class TextPath(int position, CheckedText text, IReadOnlyList<FieldCheckStep> steps, string endRule)
    {
        private int _step;
        private FieldFinding? _stopped;
        private FieldFinding? _lastSure;
        private FieldFinding _lastUnsure = FieldFinding.NotSure(FieldCheckReasons.NotListed);

        public int Position => position;

        public CheckedText Text => text;

        public string EndRule => endRule;

        /// <summary>The adapter of the step the text waits at; null once its chain has ended.</summary>
        public string? Adapter => _stopped is null && _step < steps.Count ? steps[_step].Adapter : null;

        /// <summary>The answer of the step the text waits at.</summary>
        public void Take(FieldFinding finding)
        {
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
