using System.Security.Claims;
using Dealoware.Domain.Admin;
using Dealoware.Domain.FieldChecks;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Admin;

/// <summary>
/// T61 (E1.8): the operator keeps the term lists, the unsure rule, and the proposal queue.
/// Each change is an audit row. Jev and an AI model can be switched on here; neither is called.
/// </summary>
public static class FieldCheckAdminEndpoints
{
    public static void MapFieldCheckAdmin(this WebApplication app)
    {
        var api = app.MapGroup("/admin/api/field-checks")
            .RequireAuthorization(AdminSessionMiddleware.PolicyName);
        api.MapGet("/terms", List);
        api.MapPost("/terms", Add);
        api.MapDelete("/terms/{id:guid}", Remove);
        api.MapPut("/chains/{fieldKind}", EditChain);
        api.MapGet("/proposals", ListProposals);
        api.MapPost("/proposals", Propose);
        api.MapPost("/proposals/{id:guid}/approve", Approve);
        api.MapPost("/proposals/{id:guid}/reject", Reject);
    }

    private static async Task<IResult> List(DealowareDbContext db, CancellationToken cancellationToken)
    {
        var terms = await db.FieldTerms.AsNoTracking().OrderBy(term => term.FieldKind).ThenBy(term => term.Word).ToListAsync(cancellationToken);
        return Results.Ok(terms.Select(term => new { term.Id, term.FieldKind, term.Word, term.Verdict }));
    }

    private static async Task<IResult> Add(HttpContext context, TermBody body, DealowareDbContext db, CancellationToken cancellationToken)
    {
        if (!FieldCheck.KnownKind(body.FieldKind) || !FieldCheck.KnownVerdict(body.Verdict) || string.IsNullOrWhiteSpace(body.Word))
            return Results.BadRequest(new { error = "fieldKind, word and verdict are required." });
        var term = FieldTerm.Create(body.FieldKind!, body.Word!, body.Verdict!, DateTimeOffset.UtcNow);
        db.FieldTerms.Add(term);
        Audit(context, db, term.Id, null, $"{term.FieldKind} {term.Verdict} {term.Word}");
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { term.Id });
    }

    private static async Task<IResult> Remove(HttpContext context, Guid id, DealowareDbContext db, CancellationToken cancellationToken)
    {
        var term = await db.FieldTerms.FirstOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (term is null)
            return Results.NotFound();
        var before = $"{term.FieldKind} {term.Verdict} {term.Word}";
        db.FieldTerms.Remove(term);
        Audit(context, db, id, before, null);
        await db.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> EditChain(HttpContext context, string fieldKind, ChainBody body, DealowareDbContext db, CancellationToken cancellationToken)
    {
        if (!FieldCheck.KnownKind(fieldKind) || !FieldCheck.KnownUnsure(body.UnsureOutcome))
            return Results.BadRequest(new { error = "The field kind or the unsure rule is not one the engine knows." });
        var chain = await db.FieldCheckChains.FirstOrDefaultAsync(row => row.FieldKind == fieldKind, cancellationToken);
        var before = chain is null ? null : $"{chain.UnsureOutcome} jev={chain.JevEnabled} llm={chain.LlmEnabled}";
        if (chain is null)
            db.FieldCheckChains.Add(FieldCheckChain.Create(fieldKind, body.UnsureOutcome!, body.JevEnabled, body.LlmEnabled, DateTimeOffset.UtcNow));
        else
            chain.Edit(body.UnsureOutcome!, body.JevEnabled, body.LlmEnabled, DateTimeOffset.UtcNow);
        Audit(context, db, Guid.Empty, before, $"{body.UnsureOutcome} jev={body.JevEnabled} llm={body.LlmEnabled}");
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { fieldKind, body.UnsureOutcome, body.JevEnabled, body.LlmEnabled });
    }

    private static async Task<IResult> ListProposals(DealowareDbContext db, CancellationToken cancellationToken)
    {
        var rows = await db.FieldCheckProposals.AsNoTracking().Where(row => row.Status == "pending").ToListAsync(cancellationToken);
        return Results.Ok(rows.Select(row => new { row.Id, row.FieldKind, row.Word, row.Verdict }));
    }

    private static async Task<IResult> Propose(TermBody body, DealowareDbContext db, CancellationToken cancellationToken)
    {
        if (!FieldCheck.KnownKind(body.FieldKind) || !FieldCheck.KnownVerdict(body.Verdict) || string.IsNullOrWhiteSpace(body.Word))
            return Results.BadRequest(new { error = "fieldKind, word and verdict are required." });
        var proposal = FieldCheckProposal.Propose(body.FieldKind!, body.Word!, body.Verdict!, DateTimeOffset.UtcNow);
        db.FieldCheckProposals.Add(proposal);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { proposal.Id, status = "pending" });
    }

    private static async Task<IResult> Approve(HttpContext context, Guid id, DealowareDbContext db, CancellationToken cancellationToken)
    {
        var proposal = await db.FieldCheckProposals.FirstOrDefaultAsync(row => row.Id == id && row.Status == "pending", cancellationToken);
        if (proposal is null)
            return Results.NotFound();
        proposal.Approve(DateTimeOffset.UtcNow);
        var term = FieldTerm.Create(proposal.FieldKind, proposal.Word, proposal.Verdict, DateTimeOffset.UtcNow);
        db.FieldTerms.Add(term);
        Audit(context, db, term.Id, null, $"{term.FieldKind} {term.Verdict} {term.Word}");
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { status = "approved", term.Id });
    }

    private static async Task<IResult> Reject(Guid id, DealowareDbContext db, CancellationToken cancellationToken)
    {
        var proposal = await db.FieldCheckProposals.FirstOrDefaultAsync(row => row.Id == id && row.Status == "pending", cancellationToken);
        if (proposal is null)
            return Results.NotFound();
        proposal.Reject(DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { status = "rejected" });
    }

    private static void Audit(HttpContext context, DealowareDbContext db, Guid id, string? before, string? after)
    {
        var email = context.User.FindFirstValue(ClaimTypes.Email) ?? "operator";
        db.AdminAuditLog.Add(AdminAuditEntry.CreateEntityEvent(
            "entity_edit", email, AdminAuditEntry.CommandOrigin, "FieldTerm", id == Guid.Empty ? Guid.NewGuid() : id, before, after));
    }

    public sealed class TermBody
    {
        public string? FieldKind { get; set; }
        public string? Word { get; set; }
        public string? Verdict { get; set; }
    }

    public sealed class ChainBody
    {
        public string? UnsureOutcome { get; set; }
        public bool JevEnabled { get; set; }
        public bool LlmEnabled { get; set; }
    }
}
