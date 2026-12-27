using System.Globalization;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Knowledge;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Settings;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Speed;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Doorway;

/// <summary>
/// T47 (E9.4, KNO-7, KNO-8, S1, task document 2.5, 2.7, 3.4): <c>suggest_knowledge</c>, a write that
/// is no negotiation move, so none of the guard's rules applies to it. In 3.4's order: what the call
/// names, else 404 (the negotiation the caller is a party to; the file, always one of the caller's
/// own side); T16's replay; the side's daily counter when a negotiation is named; the filter
/// (<see cref="KnowledgeFilter"/>); for a public text the count of what already waits for the file,
/// so that nothing goes to an outside service for a call refused anyway (T61's task document 2.4),
/// and its checks, with no transaction open. Then one transaction: the key's claim, that count for
/// every text, and
/// <list type="bullet">
/// <item>a public suggestion waits for the owner, always;</item>
/// <item>a private one waits while "private additions wait" is on, read there, and is added at once
/// while it is off (<see cref="AddAtOnceAsync"/>); it waits too when the file has no room.</item>
/// </list>
/// Once it has committed, the owner of one that waits is told so, once a day
/// (<see cref="KnowledgeWaitingTeller"/>). The answer, which is also the receipt, says what became of
/// the suggestion and holds none of its text. A write that lost to another is answered as a move's:
/// the committed twin of its key, else 503. No text is logged.
/// </summary>
public sealed class DoorwayKnowledgeSuggestions
{
    /// <summary>The most suggestions that wait for one file (question 14).</summary>
    public const int MaxWaiting = 50;

    public const string NothingKeptReason = "nothingKept";

    public const string NothingKeptText = "Nothing in this suggestion could be kept: each line was empty or read like an instruction.";

    /// <summary>The reason of a refusal by the checks of a public text; its text is the check's.</summary>
    public const string PublicCheckReason = "publicCheck";

    public const string SuggestionsFullReason = "suggestionsFull";

    public const string SuggestionsFullText = "Too many suggestions already wait for your owner on this file.";

    public const string WaitsText = "The suggestion waits for your owner.";

    public const string FileFullText = "Your owner's file is full; the suggestion waits for your owner.";

    public const string AddedText = "Added to your owner's private file.";

    /// <summary>
    /// What a receipt holds for a suggestion that waits because the file is full. It is answered as
    /// <see cref="DoorwayAccepts.Waits"/>; a repeat of the call then says the same sentence.
    /// </summary>
    private const string WaitsFileFull = "waitsFileFull";

    private readonly KnowledgeAccess _access;
    private readonly KnowledgeRepository _files;
    private readonly PublicKnowledgeChecks _checks;
    private readonly AssistantSettings _settings;
    private readonly IEngineSettingRepository _settingRows;
    private readonly INegotiationRepository _negotiations;
    private readonly DoorwayLimits _limits;
    private readonly KnowledgeWaitingTeller _teller;
    private readonly IEngineUnitOfWork _unitOfWork;
    private readonly DealowareDbContext _db;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;

    public DoorwayKnowledgeSuggestions(
        KnowledgeAccess access,
        KnowledgeRepository files,
        PublicKnowledgeChecks checks,
        AssistantSettings settings,
        IEngineSettingRepository settingRows,
        INegotiationRepository negotiations,
        DoorwayLimits limits,
        KnowledgeWaitingTeller teller,
        IEngineUnitOfWork unitOfWork,
        DealowareDbContext db,
        TimeProvider clock,
        ILoggerFactory loggerFactory)
    {
        _access = access;
        _files = files;
        _checks = checks;
        _settings = settings;
        _settingRows = settingRows;
        _negotiations = negotiations;
        _limits = limits;
        _teller = teller;
        _unitOfWork = unitOfWork;
        _db = db;
        _clock = clock;
        _logger = loggerFactory.CreateLogger(AssistantEndpoints.DoorwayLogCategory);
    }

    public async Task<ToolResponse> SuggestAsync(
        AgentTool tool,
        DoorwayCaller caller,
        KnowledgeSuggestionParameters sent,
        IDoorwayRequestKey? requestKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(sent);
        try
        {
            return await RunAsync(tool, caller, sent, DoorwayRequestKey.Of(requestKey), cancellationToken);
        }
        catch (Exception exception)
        {
            // As a move's fault: its type only; the gateway answers its fixed text, 500.
            _logger.LogWarning("Doorway fault: {ExceptionType}", exception.GetType().FullName);
            throw;
        }
    }

    private async Task<ToolResponse> RunAsync(
        AgentTool tool, DoorwayCaller caller, KnowledgeSuggestionParameters sent, DealKey? key, CancellationToken cancellationToken)
    {
        // A refused keyed call whose twin has committed meanwhile answers the twin, as a move does.
        async Task<ToolResponse> RefusedAsync(ToolRefusal refusal, DoorwayLimits.DailyStop? stop = null)
        {
            if (key is not null && await key.ReplayStoredAsync(cancellationToken) is { } twin)
                return FromStored(tool, twin);
            if (stop is not null)
                await _limits.TellDailyAsync(stop, cancellationToken);
            return ToolResponse.Refused(tool.Name, refusal);
        }

        Negotiation? negotiation = null;
        if (sent.NegotiationId is { } negotiationId)
        {
            negotiation = await _negotiations.GetByIdForPartyAsync(negotiationId, caller.Sub, cancellationToken);
            if (negotiation is null)
                return ToolResponse.Refused(tool.Name, ToolRefusal.NotFound);
        }

        var owner = new KnowledgeReader(caller.Sub, caller.ParticipantId);
        var subjectId = sent.Target switch
        {
            KnowledgeSubjectKind.Participant => caller.ParticipantId,
            KnowledgeSubjectKind.Bot => caller.BotId,
            _ => sent.ArtifactId ?? throw new InvalidOperationException("A suggestion for a listing names it.")
        };
        if (await _access.OwnSubjectAsync(owner, sent.Target, subjectId, cancellationToken) is not { } subject)
            return ToolResponse.Refused(tool.Name, ToolRefusal.NotFound);

        if (key is not null && await key.ReplayStoredAsync(cancellationToken) is { } stored)
            return FromStored(tool, stored);

        if (negotiation is not null && await _limits.TakeDailyAsync(negotiation, caller.Sub, cancellationToken) is { } limited)
            return await RefusedAsync(limited.Refusal, limited.Stop);

        var kept = KnowledgeFilter.Apply(sent.Text);
        if (kept.Lines.Count == 0)
        {
            Log(caller, sent, kept, "refused " + NothingKeptReason);
            return await RefusedAsync(ToolRefusal.ByRule(NothingKeptReason, NothingKeptText));
        }

        Task<ToolResponse> FullAsync()
        {
            Log(caller, sent, kept, "refused " + SuggestionsFullReason);
            return RefusedAsync(ToolRefusal.ByRule(SuggestionsFullReason, SuggestionsFullText));
        }

        if (sent.Audience == KnowledgeAudience.Public)
        {
            // Before any transaction: a registered check may ask another service, and none is asked
            // about a text that cannot be stored anyway.
            if (await WaitingAsync(owner, subject, sent.Audience, cancellationToken) >= MaxWaiting)
                return await FullAsync();
            if (await _checks.RefusalAsync(kept.Text, sent.Audience, cancellationToken) is { } fault)
            {
                Log(caller, sent, kept, "refused " + PublicCheckReason);
                return await RefusedAsync(ToolRefusal.ByRule(PublicCheckReason, fault));
            }
        }

        KnowledgeSuggestion? suggestion = null;
        DoorwayMoveReceipt? receipt = null;
        try
        {
            await _unitOfWork.ExecuteAsync(
                async ct =>
                {
                    await DealIdempotency.ClaimAsync(key, ct);
                    if (await WaitingAsync(owner, subject, sent.Audience, ct) >= MaxWaiting)
                        return false;

                    (suggestion, var outcome) = await StoreAsync(caller, owner, subject, sent, kept, ct);
                    receipt = ReceiptOf(suggestion, outcome, kept);
                    DealIdempotency.Fill(key, StatusCodes.Status200OK, receipt, null, sent.NegotiationId, null);
                    return true;
                },
                cancellationToken);
        }
        catch (Exception exception) when (DealIdempotency.IsReceiptRace(exception)
                                          || exception is DbUpdateConcurrencyException
                                          || DatabaseErrors.IsTransactionCollision(exception))
        {
            if (key is not null && await key.ReplayStoredAsync(cancellationToken) is { } twin)
                return FromStored(tool, twin);
            // 2.13: an addition that met another write of the file is made by trying again.
            return ToolResponse.Refused(tool.Name, DealIdempotency.IsReceiptRace(exception)
                ? ToolRefusal.MoveRefused(StatusCodes.Status409Conflict, DealIdempotency.InProgress)
                : DoorwayMoveRunner.Collision);
        }

        if (suggestion is null || receipt is null)
            return await FullAsync();

        Log(caller, sent, kept, receipt.Outcome);
        // 2.10: on its own, now that the suggestion stands; nothing it meets changes the answer.
        await _teller.TellAsync(suggestion);
        return DoorwayMoveRunner.Moved(tool, receipt, Said);
    }

    /// <summary>The suggestions that wait for the owner on one file.</summary>
    private Task<int> WaitingAsync(KnowledgeReader owner, OwnKnowledgeSubject subject, string audience, CancellationToken cancellationToken)
        => _db.KnowledgeSuggestions.AsNoTracking().CountAsync(
            s => s.ParticipantId == owner.ParticipantId && s.Status == KnowledgeSuggestion.Waiting
                 && s.SubjectKind == subject.Kind && s.SubjectId == subject.Id && s.Audience == audience,
            cancellationToken);

    /// <summary>In the call's transaction: the suggestion stored, added at once or waiting, and what became of it.</summary>
    private async Task<(KnowledgeSuggestion Stored, string Outcome)> StoreAsync(
        DoorwayCaller caller,
        KnowledgeReader owner,
        OwnKnowledgeSubject subject,
        KnowledgeSuggestionParameters sent,
        KnowledgeFilterResult kept,
        CancellationToken cancellationToken)
    {
        var now = StrategyRules.ToStoredInstant(_clock.GetUtcNow());
        var (outcome, suggestion) = sent.Audience == KnowledgeAudience.Private
            ? await AddAtOnceAsync(caller, owner, subject, kept, sent.NegotiationId, now, cancellationToken)
            : (DoorwayAccepts.Waits, null);
        if (suggestion is null)
        {
            suggestion = KnowledgeSuggestion.Waits(
                owner.ParticipantId, subject.Kind, subject.Id, sent.Audience, kept.Text, caller.BotId, sent.NegotiationId, now);
            _db.KnowledgeSuggestions.Add(suggestion);
        }

        return (suggestion, outcome);
    }

    /// <summary>What the call answers, and its receipt: what became of the suggestion, and none of its text.</summary>
    private static DoorwayMoveReceipt ReceiptOf(KnowledgeSuggestion stored, string outcome, KnowledgeFilterResult kept)
        => new()
        {
            Outcome = outcome,
            Fields =
            [
                Fact("suggestionId", stored.Id),
                Fact("status", stored.Status),
                Fact("linesKept", kept.Lines.Count.ToString(CultureInfo.InvariantCulture)),
                Fact("linesDropped", kept.Dropped.ToString(CultureInfo.InvariantCulture))
            ]
        };

    /// <summary>
    /// The engine's own append (2.5, 3.6): the one write of a knowledge file the rulebook is not
    /// asked about, since an assistant may write none. It takes the lines the filter kept, only for a
    /// private file of the caller's own side, and only while "private additions wait" is off, which
    /// it reads itself, in the same transaction; the former body stays as it is, in front of them.
    /// No suggestion, and nothing written, when the setting is on or the file has no room: they wait.
    /// </summary>
    private async Task<(string Outcome, KnowledgeSuggestion? Added)> AddAtOnceAsync(
        DoorwayCaller caller,
        KnowledgeReader owner,
        OwnKnowledgeSubject subject,
        KnowledgeFilterResult kept,
        Guid? negotiationId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (await _settings.PrivateAdditionsWaitAsync(_settingRows, cancellationToken))
            return (DoorwayAccepts.Waits, null);

        var file = (await _access.OwnFileAsync(owner, subject, KnowledgeAudience.Private, cancellationToken))?.File;
        var body = KnowledgeSuggestion.Join(file?.Body ?? string.Empty, kept.Text);
        if (body.Length > KnowledgeText.MaxLength)
            return (WaitsFileFull, null);

        // The suggestion before the file: the order every path takes the rows in (2.13).
        var suggestion = KnowledgeSuggestion.AddedAtOnce(
            owner.ParticipantId, subject.Kind, subject.Id, kept.Text, caller.BotId, negotiationId, now);
        _db.KnowledgeSuggestions.Add(suggestion);
        await _db.SaveChangesAsync(cancellationToken);
        await _files.WriteAsync(
            new KnowledgeChange(owner.ParticipantId, subject.Kind, subject.Id, KnowledgeAudience.Private, body, file?.Version ?? 0, now),
            written => KnowledgeRevision.ByAssistant(written.Id, written.Version, written.Body, caller.BotId, suggestion.Id, now),
            cancellationToken);
        return (DoorwayMoveRunner.Done, suggestion);
    }

    private static DoorwayStoredField Fact(string name, object value)
        => new() { Name = name, FieldClass = FieldClass.DoorwayFacts.Name, Value = value };

    private static ToolResponse FromStored(AgentTool tool, DoorwayStoredAnswer stored) => DoorwayMoveRunner.FromStored(tool, stored, Said);

    /// <summary>The outcome and the fixed text of the answer whose receipt holds <paramref name="stored"/> (3.2, 3.4).</summary>
    private static (string Outcome, string Text) Said(string stored) => stored switch
    {
        DoorwayMoveRunner.Done => (stored, AddedText),
        DoorwayAccepts.Waits => (stored, WaitsText),
        WaitsFileFull => (DoorwayAccepts.Waits, FileFullText),
        _ => throw new ArgumentOutOfRangeException(nameof(stored), stored, "Not an outcome of a suggestion.")
    };

    /// <summary>4.5: who suggested, for which kind of file, how many lines, and what became of them; never a line.</summary>
    private void Log(DoorwayCaller caller, KnowledgeSuggestionParameters sent, KnowledgeFilterResult kept, string outcome)
        => _logger.LogInformation(
            "Knowledge suggestion: assistant bot {BotId}, {Target} {Audience}, {Kept} lines kept, {Dropped} dropped, outcome {Outcome}",
            caller.BotId, sent.Target, sent.Audience, kept.Lines.Count, kept.Dropped, outcome);
}
