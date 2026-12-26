using Dealoware.Application.FieldChecks;
using Dealoware.Domain.FieldChecks;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dealoware.Infrastructure.FieldChecks;

/// <summary>
/// T61 (E1.8, A6, PRD decision 88, task document 2.7): keeps the words the AI model proposed, for the
/// operator to decide on. It runs once the write is over, in a context and a short statement of its
/// own, and a failure here never fails the write. A word that is an entry for its kind or for every
/// kind, or was proposed for the kind before (a rejected one by its hash), is not kept, and none is
/// while <see cref="FieldTermProposal.MaxPending"/> wait. The waiting ones are counted without a
/// lock, so two words at the same moment can pass that number by one.
/// </summary>
public sealed class FieldTermIntake
{
    /// <summary>The longest it may keep an answer waiting.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

    private readonly IServiceScopeFactory _scopes;
    private readonly FieldCheckWarnings _warnings;
    private readonly TimeProvider _clock;

    public FieldTermIntake(IServiceScopeFactory scopes, FieldCheckWarnings warnings, TimeProvider clock)
    {
        _scopes = scopes;
        _warnings = warnings;
        _clock = clock;
    }

    /// <summary>Keeps a check's proposed words. Most checks have none, and then nothing is read.</summary>
    public async Task KeepAsync(FieldCheckResult check)
    {
        ArgumentNullException.ThrowIfNull(check);
        if (check.Suggestions.Count == 0)
            return;

        try
        {
            using var limit = new CancellationTokenSource(Limit);
            foreach (var suggestion in check.Suggestions)
                await KeepAsync(suggestion, limit.Token).WaitAsync(limit.Token);
        }
        catch (Exception ex)
        {
            _warnings.ProposalNotKept(ex.GetType().Name);
        }
    }

    private async Task KeepAsync(FieldTermSuggestion suggestion, CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var proposal = FieldTermProposal.Propose(suggestion.Kind, suggestion.List, suggestion.Word, suggestion.Adapter, _clock.GetUtcNow());

        if (await db.FieldCheckTerms.AnyAsync(
                t => t.Term == proposal.Term && (t.Kind == proposal.Kind || t.Kind == FieldKinds.Every), cancellationToken)
            || await db.FieldTermProposals.AnyAsync(
                p => p.Kind == proposal.Kind && p.TermHash == proposal.TermHash, cancellationToken)
            || await db.FieldTermProposals.CountAsync(
                p => p.State == FieldTermProposal.Pending, cancellationToken) >= FieldTermProposal.MaxPending)
        {
            return;
        }

        db.FieldTermProposals.Add(proposal);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // The same word at the same moment: the unique index kept the other one.
            db.ChangeTracker.Clear();
            if (!await db.FieldTermProposals.AnyAsync(p => p.Kind == proposal.Kind && p.TermHash == proposal.TermHash, cancellationToken))
                throw;
        }
    }
}
