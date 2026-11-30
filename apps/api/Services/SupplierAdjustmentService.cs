using Erp.Api.Data;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

// FINANCE-deep P3 (026): supplier credit/debit adjustments — separately approved documents
// linked to their invoice, posted through the configured AP rules in ONE SaveChanges. A credit
// exceeding the remaining invoice balance applies only up to the balance and RETAINS the rest
// as unapplied (never silently discarded); a tax treatment inconsistent with the invoice's
// jurisdictional rule needs an ap:override approver (026 AC2).
public sealed class SupplierAdjustmentService(
    ErpDbContext db, EntityContext ec, INumberSeries numbers, IAuditRepository audit,
    IAccountRepository accounts, ITaxCodeRepository taxCodes) : ISupplierAdjustmentService
{
    private const string ApAccount = "2100";
    private const string InputVatAccount = "1450";

    public object List() => Scoped<SupplierAdjustment>().OrderBy(a => a.Id).ToList();

    public (SupplierAdjustment?, string?, string?) Create(CurrentUser user, CreateSupplierAdjustmentRequest request)
    {
        if (Guards.Check(request.Reason, "Reason", 500) is { } reasonError)
            return (null, "VALIDATION_ERROR", reasonError);
        if (request.Amount <= 0)
            return (null, "VALIDATION_ERROR", "Amount must be greater than 0.");
        var invoice = Scoped<SupplierInvoice>().FirstOrDefault(i => i.Id == request.InvoiceId);
        if (invoice is null) return (null, "AP_INVOICE_NOT_FOUND", $"Supplier invoice {request.InvoiceId} does not exist.");
        if (invoice.Status is not (SupplierInvoiceStatus.Approved or SupplierInvoiceStatus.Settled))
            return (null, "AP_ADJUSTMENT_STATE_ERROR",
                $"Invoice {request.InvoiceId} is {invoice.Status}; adjustments attach to approved payables (026).");

        var adjustment = new SupplierAdjustment(numbers.Next("SAD"), ec.TenantId, ec.EntityId, invoice.Id,
            request.Kind, request.Amount, 0m, 0m, 0m, request.Reason.Trim(), request.TaxTreatmentOverride,
            SupplierAdjustmentStatus.Proposed, user.Id, DateTimeOffset.UtcNow);
        db.SupplierAdjustments.Add(adjustment);
        audit.Log(user, "create", "supplier_adjustment", adjustment.Id,
            $"Supplier {request.Kind} adjustment {adjustment.Id} drafted on invoice {invoice.Id}: {invoice.Currency} {request.Amount:0.00} — \"{request.Reason.Trim()}\"" +
            (request.TaxTreatmentOverride is null ? "" : $" (tax treatment override: {request.TaxTreatmentOverride})") + ".");
        db.SaveChanges();
        return (adjustment, null, null);
    }

    public (object?, string?, string?) Approve(CurrentUser user, string adjustmentId)
    {
        if (!user.Has("ap:approve"))
            return (null, "FORBIDDEN", "ap:approve permission required.");
        var adjustment = Scoped<SupplierAdjustment>().FirstOrDefault(a => a.Id == adjustmentId);
        if (adjustment is null) return (null, "SUPPLIER_ADJUSTMENT_NOT_FOUND", $"Supplier adjustment {adjustmentId} does not exist.");
        if (adjustment.Status != SupplierAdjustmentStatus.Proposed)
            return (null, "SUPPLIER_ADJUSTMENT_APPROVAL_ERROR", $"Adjustment {adjustmentId} is already {adjustment.Status}; approvals are maker-checked and terminal.");
        if (adjustment.PreparedBy == user.Id)
            return (null, "SUPPLIER_ADJUSTMENT_APPROVAL_ERROR", "Maker-checker: the preparer cannot approve their own supplier adjustment.");
        if (adjustment.TaxTreatmentOverride is not null && !user.Has("ap:override"))
            return (null, "FORBIDDEN",
                "A jurisdiction-inconsistent tax treatment needs an authorized exception approval (ap:override) — 026 AC2.");

        var invoice = Scoped<SupplierInvoice>().First(i => i.Id == adjustment.InvoiceId);
        var (guardCode, guardMsg) = FinanceGuards.EnsurePeriodOpen(db, ec, DateOnly.FromDateTime(DateTime.UtcNow));
        if (guardCode is not null) return (null, guardCode, guardMsg);

        // M7 backstop: serialize approvals per invoice behind a transaction-scoped advisory lock,
        // then read the balance INSIDE it — two concurrent approvals can no longer both clamp
        // against the full remaining balance and jointly over-apply.
        // join Idem.Wrap's transaction when it opened one (nested BeginTransaction throws — the
        // approvals endpoint is keyed; same shape as ApInvoiceService.Capture)
        var ownsTx = db.Database.CurrentTransaction is null;
        using var tx = ownsTx ? db.Database.BeginTransaction() : null;
        db.Database.ExecuteSql($"SELECT pg_advisory_xact_lock(hashtext({LockKey($"adj:{invoice.Id}")})::bigint)");

        // 026 AC1: the credit applies only up to the REMAINING invoice balance; the excess is
        // retained as unapplied on the document (never silently discarded). Debits increase the
        // payable and always apply in full. O-8: applied rounds here (AwayFromZero per
        // ERP-FINANCE-010) so the journal carries exactly the Round(applied,2)+tax the AP recon
        // expects — an unrounded leg used to mislabel its own control line as a mismatch.
        var credits = Scoped<SupplierAdjustment>()
            .Where(a => a.InvoiceId == invoice.Id && a.Status == SupplierAdjustmentStatus.Approved).ToList();
        var appliedCredits = credits.Where(a => a.Kind == SupplierAdjustmentKind.Credit).Sum(a => a.AppliedAmount);
        var appliedDebits = credits.Where(a => a.Kind == SupplierAdjustmentKind.Debit).Sum(a => a.AppliedAmount);
        var remaining = invoice.AmountTotal - appliedCredits + appliedDebits;
        var applied = decimal.Round(adjustment.Kind == SupplierAdjustmentKind.Credit
            ? Math.Min(adjustment.Amount, Math.Max(0m, remaining))
            : adjustment.Amount, 2, MidpointRounding.AwayFromZero);
        var unapplied = decimal.Round(adjustment.Amount - applied, 2);

        // tax components follow the invoice's resolved rule at its tax point (026 linked components)
        var taxAmount = 0m;
        string? taxCodeId = null;
        if (invoice.TaxResolution == ApTaxResolution.Resolved
            && taxCodes.EffectiveFor(invoice.TaxCodeCode!, invoice.InvoiceDate) is { } revision)
        {
            var method = Scoped<TaxJurisdiction>().FirstOrDefault(j => j.Code == invoice.TaxJurisdictionCode)?.RoundingMethod
                ?? TaxRoundingMethod.HalfUp;
            taxCodeId = revision.Id;
            taxAmount = TaxMath.Component(applied, revision.RatePct, method);
        }

        // O-7/M16': every line is stamped with the parent invoice's currency — the GL labels
        // unmarked lines BDT, so an unstamped 2100 leg mislabels a non-BDT payable in AP recon.
        var expenseLines = ProportionalExpenseLines(invoice, applied, taxCodeId, taxAmount,
            credit: adjustment.Kind == SupplierAdjustmentKind.Credit);
        var journalLines = adjustment.Kind == SupplierAdjustmentKind.Credit
            ? new List<JournalLine>
                {
                    new(ApAccount, accounts.FindByCode(ApAccount)!.Name, applied + taxAmount, 0m, taxCodeId, taxAmount,
                        invoice.Currency),
                    new(InputVatAccount, accounts.FindByCode(InputVatAccount)!.Name, 0m, taxAmount, taxCodeId,
                        -taxAmount, invoice.Currency),
                }
                .Concat(expenseLines).ToList()
            : expenseLines.Concat(new List<JournalLine>
                {
                    new(InputVatAccount, accounts.FindByCode(InputVatAccount)!.Name, taxAmount, 0m, taxCodeId, taxAmount,
                        invoice.Currency),
                    new(ApAccount, accounts.FindByCode(ApAccount)!.Name, 0m, applied + taxAmount, taxCodeId, taxAmount,
                        invoice.Currency),
                }).ToList();
        var journal = new Journal(numbers.Next("J"), ec.TenantId, ec.EntityId, JournalStatus.Posted,
            $"Supplier adjustment {adjustment.Id} {adjustment.Kind} on invoice {invoice.Id}",
            journalLines, DateTimeOffset.UtcNow, user.Id);
        db.Journals.Add(journal);

        var approvedAdjustment = adjustment with
        {
            Status = SupplierAdjustmentStatus.Approved,
            TaxAmount = taxAmount,
            AppliedAmount = decimal.Round(applied, 2),
            UnappliedAmount = unapplied,
            ApprovedBy = user.Id,
            ApprovedAt = DateTimeOffset.UtcNow,
            JournalId = journal.Id,
        };
        db.SupplierAdjustments.Entry(adjustment).CurrentValues.SetValues(approvedAdjustment);
        audit.Log(user, "approve", "supplier_adjustment", adjustmentId,
            $"Adjustment {adjustmentId} approved by {user.Email}: journal {journal.Id} posted, applied {applied:0.00}" +
            (unapplied > 0m ? $", unapplied {unapplied:0.00} RETAINED on the document (026 edge)" : "") +
            (adjustment.TaxTreatmentOverride is null ? "" : $" — authorized tax-treatment exception: {adjustment.TaxTreatmentOverride}") + ".");
        try
        {
            db.SaveChanges(); // adjustment flip + journal + audit in ONE write
            if (ownsTx) tx!.Commit(); // releases the per-invoice advisory lock; keyed requests commit in Idem.Wrap
        }
        catch (DbUpdateConcurrencyException)
        {
            return (null, "SUPPLIER_ADJUSTMENT_APPROVAL_ERROR",
                $"Adjustment {adjustmentId} was approved concurrently; the retry carried a stale snapshot and wrote nothing.");
        }
        return (approvedAdjustment, null, null);
    }

    // tenant+entity-scoped advisory-lock key (M7): identical keys serialize, distinct keys never
    private string LockKey(string scope) => $"{ec.TenantId}:{ec.EntityId}:{scope}";

    // M1 (ruled): the applied amount splits across the invoice's line accounts proportional to
    // each line's share of the invoice net — AwayFromZero 2dp per ERP-FINANCE-010, with the
    // largest-remainder residual on the LAST line so the legs still sum to applied exactly.
    // Tax bookkeeping is unchanged: the whole ±tax stays on the last line (as it sat on the
    // single expense line before) against the 1450 leg.
    private List<JournalLine> ProportionalExpenseLines(SupplierInvoice invoice, decimal applied,
        string? taxCodeId, decimal taxAmount, bool credit)
    {
        var net = invoice.Lines.Sum(l => l.Amount);
        var shares = invoice.Lines.Select(l => net > 0m
            ? decimal.Round(applied * l.Amount / net, 2, MidpointRounding.AwayFromZero)
            : 0m).ToList();
        if (shares.Count > 0)
            shares[^1] = applied - shares.Take(shares.Count - 1).Sum();
        return invoice.Lines.Zip(shares, (line, share) => (Line: line, Share: share))
            .Select((x, i) => x.Share == 0m && i < shares.Count - 1 ? null : new JournalLine(
                x.Line.AccountCode, accounts.FindByCode(x.Line.AccountCode)!.Name,
                credit ? 0m : x.Share, credit ? x.Share : 0m,
                taxCodeId, i == shares.Count - 1 ? (credit ? -taxAmount : taxAmount) : 0m,
                invoice.Currency))
            .Where(l => l is not null).Cast<JournalLine>().ToList();
    }

    private IQueryable<T> Scoped<T>() where T : class => db.Set<T>().Where(t =>
        EF.Property<string>(t, "TenantId") == ec.TenantId && EF.Property<string>(t, "LegalEntityId") == ec.EntityId);
}
