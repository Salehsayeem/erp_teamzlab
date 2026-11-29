using System.Text.Json;
using Erp.Api.Data;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

// FINANCE-deep P4 — subledger→GL reconciliation (018). One batch per (subledger, control
// account, period): the stored per-currency control-account totals are the snapshot a marker
// certifies. A mismatch refuses mark-reconciled with the line-level exception report (018 AC2);
// a legitimate timing difference (subledger document whose finance leg has not landed) stays
// Pending — never mislabeled complete. gl:write gates everything (018 lives with R-FIN; it is
// the 063 close-gate evidence). Post-union: the AP ledger joined (018 "by ledger") — the P3
// approval journals are the AP posting events, mirrored on the same Diff semantics as AR.
public sealed class GlReconciliationService(ErpDbContext db, EntityContext ec, INumberSeries numbers,
    IAuditRepository audit) : IGlReconciliationService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private IQueryable<GlReconciliation> Batches => db.GlReconciliations
        .Where(b => b.TenantId == ec.TenantId && b.LegalEntityId == ec.EntityId);

    public object List() => Batches.OrderBy(b => b.Id).Select(BatchView).ToList();

    public (object?, string?, string?) Get(string batchId)
    {
        var batch = Batches.FirstOrDefault(b => b.Id == batchId);
        if (batch is null) return (null, "GL_RECON_NOT_FOUND", "Reconciliation batch not found.");
        var exceptions = db.GlReconExceptions
            .Where(e => e.TenantId == ec.TenantId && e.LegalEntityId == ec.EntityId && e.BatchId == batchId)
            .OrderBy(e => e.Id).ToList();
        return (new
        {
            batch = BatchView(batch),
            exceptions,
        }, null, null);
    }

    private static object BatchView(GlReconciliation b) => new
    {
        b.Id, b.Subledger, b.ControlAccount, b.PeriodId, b.Status, b.ExceptionCount,
        SubledgerTotals = JsonDocument.Parse(b.SubledgerTotalsJson).RootElement.Clone(),
        GlTotals = JsonDocument.Parse(b.GlTotalsJson).RootElement.Clone(),
        b.PreparedBy, b.CreatedAt, b.ReconciledBy, b.ReconciledAt,
    };

    public (object?, string?, string?) Create(CurrentUser user, CreateGlReconciliationRequest request)
    {
        if (!user.Has("gl:write")) return (null, "FORBIDDEN", "gl:write permission required.");
        if (!Enum.TryParse<GlSubledger>(request.Subledger, ignoreCase: true, out var subledger))
            return (null, "VALIDATION_ERROR",
                $"subledger '{request.Subledger}' is not a supported subledger family (AR and AP — asset sources land with their own close phase).");
        if (Guards.Check(request.ControlAccount, "ControlAccount", 20) is { } accountError)
            return (null, "VALIDATION_ERROR", accountError);
        var period = db.FiscalPeriods.FirstOrDefault(p =>
            p.TenantId == ec.TenantId && p.LegalEntityId == ec.EntityId && p.Id == request.PeriodId);
        if (period is null) return (null, "PERIOD_NOT_FOUND", "Fiscal period not found.");

        var (subEntries, glEntries) = CollectEntries(subledger, request.ControlAccount.Trim(), period.StartDate, period.EndDate);
        var exceptions = Diff(subEntries, glEntries, request.ControlAccount.Trim());
        var subTotals = Totals(subEntries);
        var glTotals = Totals(glEntries);

        var batch = new GlReconciliation(numbers.Next("GLR"), ec.TenantId, ec.EntityId, subledger,
            request.ControlAccount.Trim(), period.Id, GlReconStatus.Pending,
            JsonSerializer.Serialize(subTotals, JsonOpts), JsonSerializer.Serialize(glTotals, JsonOpts),
            exceptions.Count, user.Id, DateTimeOffset.UtcNow);
        db.GlReconciliations.Add(batch);
        for (var i = 0; i < exceptions.Count; i++)
        {
            var e = exceptions[i];
            db.GlReconExceptions.Add(new GlReconException($"{batch.Id}:EX:{i + 1}",
                ec.TenantId, ec.EntityId, batch.Id, e.Kind, e.SourceId, e.Amount, e.Currency, e.Note));
        }
        audit.Log(user, "create", "gl_reconciliation", batch.Id,
            $"Reconciliation batch {batch.Id} opened: {subledger} control {batch.ControlAccount} on {period.Id} — " +
            $"{exceptions.Count} exception(s), subledger {subTotals.Length} / GL {glTotals.Length} currency bucket(s)");
        db.SaveChanges();
        return (BatchView(batch), null, null);
    }

    // subledger side (AR/AP): the expected control-account line of every document dated in the
    // period; GL side: every actual posted line on the control account in the period.
    // AR documents post into the source invoice's period, so both legs share the window.
    private (List<ReconEntry> subledger, List<ReconEntry> gl) CollectEntries(
        GlSubledger subledger, string controlAccount, DateOnly from, DateOnly to)
    {
        var sub = new List<ReconEntry>();
        if (subledger == GlSubledger.Ap) return (ApEntries(from, to), GlLines(controlAccount, from, to));
        if (subledger != GlSubledger.Ar) return (sub, GlLines(controlAccount, from, to));

        var invoices = db.Invoices
            .Where(i => i.TenantId == ec.TenantId && i.LegalEntityId == ec.EntityId
                && i.Status == InvoiceStatus.Posted && i.InvoiceDate >= from && i.InvoiceDate <= to)
            .OrderBy(i => i.Id).ToList();
        foreach (var invoice in invoices)
            sub.Add(new ReconEntry(invoice.JournalId, invoice.Id, invoice.Total, 0m, invoice.Currency, "invoice"));

        var notes = db.CreditNotes
            .Where(n => n.TenantId == ec.TenantId && n.LegalEntityId == ec.EntityId && n.Status == CreditNoteStatus.Issued)
            .ToList()
            .Where(n => InvoiceDateOf(n.InvoiceId) is { } d && d >= from && d <= to);
        foreach (var note in notes)
            sub.Add(new ReconEntry(note.JournalId, note.Id, 0m, note.Total, note.Currency, "credit_note"));

        var cancellations = db.InvoiceCancellations
            .Where(c => c.TenantId == ec.TenantId && c.LegalEntityId == ec.EntityId).ToList()
            .Where(c => InvoiceDateOf(c.InvoiceId) is { } d && d >= from && d <= to);
        foreach (var cancellation in cancellations)
            sub.Add(new ReconEntry(cancellation.JournalId, cancellation.Id, 0m, cancellation.Total,
                cancellation.Currency, "cancellation"));

        // fix round 1 (I-2): the AR leg of an allocation is created by its APPROVAL (the
        // settlement journal), so the expected-side window follows that posting event — NOT the
        // invoice's date. A settlement approved in a later month than its invoice counts in
        // exactly one period, and never mislabels a landed leg as a timing difference. (Credit
        // notes and cancellations stay invoice-anchored: their journals post at the invoice date.)
        var allocations = db.ReceiptAllocations
            .Where(a => a.TenantId == ec.TenantId && a.LegalEntityId == ec.EntityId
                && a.Kind == AllocationKind.InvoiceAllocation && a.Status == AllocationStatus.Approved)
            .ToList()
            .Select(a => new { Allocation = a, Posted = a.JournalId is null
                ? null : db.Journals.FirstOrDefault(j => j.Id == a.JournalId
                    && j.TenantId == ec.TenantId && j.LegalEntityId == ec.EntityId) })
            .Where(x => x.Allocation.InvoiceId is not null && x.Posted is { } posted
                && posted.EffectiveDate >= from && posted.EffectiveDate <= to);
        foreach (var x in allocations)
        {
            var applied = (x.Allocation.AmountSettled ?? x.Allocation.Amount) - (x.Allocation.ExchangeDifference ?? 0m);
            sub.Add(new ReconEntry(x.Allocation.JournalId, x.Allocation.Id, 0m, applied,
                x.Allocation.SettledCurrency ?? x.Allocation.Currency, "allocation"));
        }
        return (sub, GlLines(controlAccount, from, to));
    }

    // subledger side (AP, post-union 018): the expected 2100 control credit of every APPROVED
    // supplier invoice — approval is the posting event (the P3 journal posts Dr expense + input
    // VAT 1450 / Cr AP 2100 at the invoice date), so the window follows the journal's
    // EffectiveDate exactly like the P4 allocation re-anchor. Settled invoices keep their posted
    // AP credit until a payment journal lands (P3 posts none), so they stay in the ledger. An
    // approved payable with no journal yet is the timing difference: it anchors at its tax point
    // and Diff labels it subledger_unmatched pending the finance leg.
    //
    // fix round 1: the leg owns its correction family too (026) — an approved adjustment posts
    // Dr 2100 (credit note-down) or Cr 2100 (debit re-bill) of applied+tax at ITS approval, so
    // both kinds are expected lines here; without them the real control lines are mislabeled
    // gl_unmatched and the period can never reconcile.
    private List<ReconEntry> ApEntries(DateOnly from, DateOnly to)
    {
        var invoices = db.SupplierInvoices
            .Where(i => i.TenantId == ec.TenantId && i.LegalEntityId == ec.EntityId
                && (i.Status == SupplierInvoiceStatus.Approved || i.Status == SupplierInvoiceStatus.Settled))
            .OrderBy(i => i.Id).ToList();
        var adjustments = db.SupplierAdjustments
            .Where(a => a.TenantId == ec.TenantId && a.LegalEntityId == ec.EntityId
                && a.Status == SupplierAdjustmentStatus.Approved)
            .OrderBy(a => a.Id).ToList();

        // M18: ONE tenant/entity-scoped fetch of every referenced journal replaces the per-row
        // probes; the accounting-date window stays client-side (EffectiveDate is unmapped)
        var journalIds = invoices.Where(i => i.JournalId is not null).Select(i => i.JournalId!)
            .Concat(adjustments.Where(a => a.JournalId is not null).Select(a => a.JournalId!))
            .Distinct().ToList();
        var postedById = db.Journals
            .Where(j => j.TenantId == ec.TenantId && j.LegalEntityId == ec.EntityId
                && journalIds.Contains(j.Id))
            .ToDictionary(j => j.Id);

        var entries = new List<ReconEntry>();
        foreach (var invoice in invoices)
        {
            // M20, honest anchor: journalled invoices window on the journal's EffectiveDate; an
            // unjournalled payable (the timing difference) anchors at its tax point
            var posted = invoice.JournalId is null ? null : postedById.GetValueOrDefault(invoice.JournalId);
            var anchored = posted is null ? invoice.InvoiceDate : posted.EffectiveDate;
            if (anchored >= from && anchored <= to)
                entries.Add(new ReconEntry(invoice.JournalId, invoice.Id, 0m,
                    invoice.AmountTotal, invoice.Currency, "supplier_invoice"));
        }

        // the adjustment journal posts with no accounting date — EffectiveDate IS the approval
        // date, the posting event. Currency follows the parent invoice (the GL labels unmarked
        // lines BDT, the currency master default, so the fallback mirrors that side).
        foreach (var adjustment in adjustments)
        {
            var posted = adjustment.JournalId is null ? null : postedById.GetValueOrDefault(adjustment.JournalId);
            if (posted is null || posted.EffectiveDate < from || posted.EffectiveDate > to) continue;
            var currency = invoices.FirstOrDefault(i => i.Id == adjustment.InvoiceId)?.Currency ?? "BDT";
            var control = decimal.Round(adjustment.AppliedAmount + adjustment.TaxAmount, 2);
            entries.Add(adjustment.Kind == SupplierAdjustmentKind.Credit
                ? new ReconEntry(adjustment.JournalId, adjustment.Id, control, 0m, currency, "supplier_adjustment")
                : new ReconEntry(adjustment.JournalId, adjustment.Id, 0m, control, currency, "supplier_adjustment"));
        }
        return entries;
    }

    private DateOnly? InvoiceDateOf(string invoiceId) => db.Invoices
        .Where(i => i.TenantId == ec.TenantId && i.LegalEntityId == ec.EntityId)
        .FirstOrDefault(i => i.Id == invoiceId)?.InvoiceDate;

    private List<ReconEntry> GlLines(string controlAccount, DateOnly from, DateOnly to) =>
        db.Journals
            .Where(j => j.TenantId == ec.TenantId && j.LegalEntityId == ec.EntityId
                && j.Status == JournalStatus.Posted)
            .OrderBy(j => j.Id).ToList()
            // EffectiveDate is a computed (unmapped) member — the accounting-date window is
            // applied client-side after the scoped, status-filtered fetch (pilot scale)
            .Where(j => j.EffectiveDate >= from && j.EffectiveDate <= to)
            .SelectMany(j => j.Lines.Where(l => l.AccountCode == controlAccount)
                .Select(l => new ReconEntry(j.Id, j.Id, l.Debit, l.Credit, l.Currency ?? "BDT", "gl_line")))
            .ToList();

    private record ReconEntry(string? JournalId, string SourceId, decimal Debit, decimal Credit,
        string Currency, string Kind);

    // line-level comparison (018 AC2): each expected document line must find its actual GL leg
    // (same journal, same currency, same amounts); leftover actual lines are GL entries the
    // subledger cannot explain; residuals surface as per-currency differences.
    private List<(string Kind, string SourceId, decimal Amount, string Currency, string Note)> Diff(
        List<ReconEntry> sub, List<ReconEntry> gl, string controlAccount)
    {
        var exceptions = new List<(string, string, decimal, string, string)>();
        var glByKey = gl.GroupBy(e => (e.JournalId, e.Currency))
            .ToDictionary(g => g.Key, g => g.ToList());
        foreach (var entry in sub)
        {
            var key = (entry.JournalId, entry.Currency);
            if (entry.JournalId is null || !glByKey.TryGetValue(key, out var candidates)
                || candidates.Count == 0)
            {
                var amount = entry.Debit - entry.Credit;
                exceptions.Add(("subledger_unmatched", entry.SourceId, amount, entry.Currency,
                    $"The {entry.Kind} has no posted line on {controlAccount} in this period — a timing difference that stays pending until its finance leg lands."));
                continue;
            }
            var match = candidates[0];
            candidates.Remove(match);
            var delta = (entry.Debit - entry.Credit) - (match.Debit - match.Credit);
            if (delta != 0m)
                exceptions.Add(("amount_mismatch", entry.SourceId, delta, entry.Currency,
                    $"The {entry.Kind} signed amount differs from its GL leg on {controlAccount} by {delta:0.00} {entry.Currency}."));
        }
        foreach (var leftover in glByKey.Values.SelectMany(v => v))
            exceptions.Add(("gl_unmatched", leftover.SourceId, leftover.Debit - leftover.Credit, leftover.Currency,
                $"A posted GL line on {controlAccount} has no subledger document behind it in this period."));
        foreach (var currency in sub.Select(e => e.Currency).Union(gl.Select(e => e.Currency)).Distinct().Order())
        {
            var subDr = sub.Where(e => e.Currency == currency).Sum(e => e.Debit);
            var subCr = sub.Where(e => e.Currency == currency).Sum(e => e.Credit);
            var glDr = gl.Where(e => e.Currency == currency).Sum(e => e.Debit);
            var glCr = gl.Where(e => e.Currency == currency).Sum(e => e.Credit);
            if (subDr != glDr || subCr != glCr)
                exceptions.Add(("difference", controlAccount, (subDr - glDr) - (subCr - glCr), currency,
                    $"Control totals differ for {currency}: subledger Dr {subDr:0.00}/Cr {subCr:0.00} vs GL Dr {glDr:0.00}/Cr {glCr:0.00} (018 AC1)."));
        }
        return exceptions;
    }

    private static object[] Totals(List<ReconEntry> entries) => entries
        .GroupBy(e => e.Currency).OrderBy(g => g.Key)
        .Select(g => new
        {
            currency = g.Key,
            debit = decimal.Round(g.Sum(e => e.Debit), 2, MidpointRounding.AwayFromZero),
            credit = decimal.Round(g.Sum(e => e.Credit), 2, MidpointRounding.AwayFromZero),
        }).ToArray();

    public (object? batch, string? code, string? message, object[]? items) MarkReconciled(CurrentUser marker, string batchId)
    {
        if (!marker.Has("gl:write")) return (null, "FORBIDDEN", "gl:write permission required.", null);
        var batch = Batches.FirstOrDefault(b => b.Id == batchId);
        if (batch is null) return (null, "GL_RECON_NOT_FOUND", "Reconciliation batch not found.", null);
        if (batch.Status == GlReconStatus.Reconciled)
            return (null, "GL_RECON_STATE_ERROR", $"Batch {batchId} is already reconciled.", null);
        var exceptions = db.GlReconExceptions
            .Where(e => e.TenantId == ec.TenantId && e.LegalEntityId == ec.EntityId && e.BatchId == batchId)
            .OrderBy(e => e.Id).ToList();
        // the mismatch verdict comes BEFORE the maker-checker block: the line-level report is the
        // evidence the marker needs to resolve the exceptions (it is also readable via GET detail)
        if (exceptions.Count > 0)
            // the mismatch BLOCKS with the line-level report inside the error (FailBodyItems)
            return (null, "GL_RECON_MISMATCH",
                $"Batch {batchId} cannot be marked reconciled: {exceptions.Count} exception(s) outstanding — timing differences stay pending until resolved (018 AC2).",
                exceptions.Select(e => (object)new
                {
                    e.Kind, e.SourceId, e.Amount, e.Currency, e.Note,
                }).ToArray());
        if (batch.PreparedBy == marker.Id)
            return (null, "GL_RECON_STATE_ERROR", "Maker-checker: the batch preparer cannot mark their own batch reconciled.", null);
        var reconciled = batch with { Status = GlReconStatus.Reconciled, ReconciledBy = marker.Id,
            ReconciledAt = DateTimeOffset.UtcNow };
        db.GlReconciliations.Entry(batch).CurrentValues.SetValues(reconciled);
        audit.Log(marker, "mark_reconciled", "gl_reconciliation", batch.Id,
            $"Batch {batch.Id} marked reconciled by {marker.Email}: {batch.Subledger} {batch.ControlAccount} on {batch.PeriodId}");
        audit.Emit(marker, "finance.glrecon.reconciled",
            new { batchId = batch.Id, controlAccount = batch.ControlAccount, periodId = batch.PeriodId, reconciledBy = marker.Id });
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateConcurrencyException)
        {
            return (null, "GL_RECON_STATE_ERROR",
                $"Batch {batchId} was already reconciled; the retry carried a stale snapshot and wrote nothing.", null);
        }
        return (reconciled, null, null, null);
    }
}
