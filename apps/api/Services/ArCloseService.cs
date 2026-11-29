using Erp.Api.Data;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

// FINANCE-deep P4 — AR close (028/029/030). FINANCE owns the credit-note/cancellation DOCUMENT
// and its journal (Q-F8): corrections are NEW linked documents that never touch the issued
// invoice row. Money invariants: applied + unapplied = received exactly (029 AC1); wrong
// targets rejected (029 AC2); cross-currency allocations store both values + rate + exchange
// difference (029 edge, resolved through the P5 exactly-one-or-block FX resolver); apply/refund
// change the receipt state only at independent approval with the original receipt linked
// (030 AC2). Every posting path = FinanceGuards + balanced journal in ONE SaveChanges.
public sealed class ArCloseService(
    ErpDbContext db, EntityContext ec, INumberSeries numbers, IAuditRepository audit,
    IFxRateResolver fx) : IArCloseService
{
    private const string ArAccount = "1200";
    private const string RevenueAccount = "4000";
    private const string OutputVatAccount = "2200";
    private const string BankAccount = "1000";             // P4 seed: Cash at Bank
    private const string UnappliedCashAccount = "2400";    // P4 seed: Unapplied Customer Cash

    private IQueryable<Invoice> Invoices => db.Invoices
        .Where(i => i.TenantId == ec.TenantId && i.LegalEntityId == ec.EntityId);
    private IQueryable<CreditNote> Notes => db.CreditNotes
        .Where(n => n.TenantId == ec.TenantId && n.LegalEntityId == ec.EntityId);
    private IQueryable<InvoiceCancellation> Cancellations => db.InvoiceCancellations
        .Where(c => c.TenantId == ec.TenantId && c.LegalEntityId == ec.EntityId);
    private IQueryable<ReceiptCandidate> Candidates => db.ReceiptCandidates
        .Where(c => c.TenantId == ec.TenantId && c.LegalEntityId == ec.EntityId);
    private IQueryable<ReceiptAllocation> Allocations => db.ReceiptAllocations
        .Where(a => a.TenantId == ec.TenantId && a.LegalEntityId == ec.EntityId);

    // 028 open basis: the landed CreditMath open (posted total − SALES approved credits + debits)
    // minus FINANCE-owned issued credit notes and cancellations — the two correction families
    // stay independent records (Q-F8) but cannot both spend the same open amount.
    private decimal ArOpen(Invoice invoice)
    {
        var adjustments = db.SalesAdjustments
            .Where(a => a.TenantId == ec.TenantId && a.LegalEntityId == ec.EntityId
                && a.InvoiceId == invoice.Id).ToList();
        var credits = Notes.Where(n => n.InvoiceId == invoice.Id && n.Status == CreditNoteStatus.Issued)
            .Sum(n => n.Total);
        var cancelled = Cancellations.Where(c => c.InvoiceId == invoice.Id).Sum(c => c.Total);
        return decimal.Round(
            CreditMath.InvoiceOpen(invoice, adjustments) - credits - cancelled, 2, MidpointRounding.AwayFromZero);
    }

    // cash-settled open: the credit open basis minus what approved allocations already applied
    private decimal SettledOpen(Invoice invoice) => Round2(ArOpen(invoice)
        - Allocations.Where(a => a.InvoiceId == invoice.Id && a.Status == AllocationStatus.Approved)
            .ToList().Sum(a => (a.AmountSettled ?? a.Amount) - (a.ExchangeDifference ?? 0m)));

    private static decimal Round2(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);

    // ---------------------------------------------------------------- 028 credit notes

    public object ListCreditNotes(string? invoiceId) => (string.IsNullOrWhiteSpace(invoiceId)
            ? Notes : Notes.Where(n => n.InvoiceId == invoiceId))
        .OrderBy(n => n.Id).ToList().Select(CreditNoteView).ToList();

    public (object?, string?, string?) InvoiceCorrectionHistory(string invoiceId)
    {
        if (!Invoices.Any(i => i.Id == invoiceId))
            return (null, "INVOICE_NOT_FOUND", "Invoice not found.");
        var notes = Notes.Where(n => n.InvoiceId == invoiceId).OrderBy(n => n.Id)
            .ToList().Select(CreditNoteView).ToList();
        var cancellations = Cancellations.Where(c => c.InvoiceId == invoiceId).OrderBy(c => c.Id)
            .ToList().Select(c => new
            {
                c.Id, c.InvoiceId, c.Reason, c.SubTotal, c.TaxTotal, c.Total, c.Currency,
                c.JournalId, c.CancelledBy, c.CreatedAt, SignedImpact = -c.Total,
            }).ToList();
        return (new { invoiceId, creditNotes = notes, cancellations }, null, null);
    }

    private static object CreditNoteView(CreditNote n) => new
    {
        n.Id, n.InvoiceId, n.Reason, n.SubTotal, n.TaxTotal, n.Total, n.Currency, n.Status,
        n.JournalId, n.IssuedBy, n.IssuedAt, n.CreatedBy, n.CreatedAt, SignedImpact = -n.Total,
    };

    public (CreditNote?, string?, string?) CreateCreditNote(CurrentUser user, string invoiceId, CreateCreditNoteRequest request)
    {
        if (!user.Has("ar:write")) return (null, "FORBIDDEN", "ar:write permission required.");
        var reason = request.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
            return (null, "VALIDATION_ERROR", "A credit note requires the configured correction reason.");
        if (reason.Length > 500) return (null, "VALIDATION_ERROR", "Reason must be 500 characters or fewer.");
        var invoice = Invoices.FirstOrDefault(i => i.Id == invoiceId);
        if (invoice is null) return (null, "INVOICE_NOT_FOUND", "Invoice not found.");
        // wrong-source rejection: corrections hang off ISSUED invoices only (028 verification)
        if (invoice.Status != InvoiceStatus.Posted)
            return (null, "CREDIT_NOTE_SOURCE_INVALID", $"Only issued (Posted) invoices can be credit-noted (current: {invoice.Status}).");
        var open = ArOpen(invoice);
        var amount = request.Amount is { } asked ? Round2(asked) : open;
        if (amount <= 0)
            return (null, "VALIDATION_ERROR", $"Credit amount must be greater than 0 (invoice open amount {open:0.00}).");
        if (amount > open)
            return (null, "VALIDATION_ERROR", $"Credit {amount:0.00} exceeds the invoice open amount {open:0.00}.");

        var note = new CreditNote(numbers.Next("CRN"), ec.TenantId, ec.EntityId, invoice.Id, reason,
            Round2(amount - CreditTax(invoice, amount)), CreditTax(invoice, amount), amount, invoice.Currency,
            CreditNoteStatus.Draft, user.Id, DateTimeOffset.UtcNow);
        db.CreditNotes.Add(note);
        audit.Log(user, "create", "credit_note", note.Id,
            $"Credit note {note.Id} drafted against invoice {invoice.Id}: −{amount:0.00} {invoice.Currency} — {reason}");
        db.SaveChanges();
        return (note, null, null);
    }

    // proportional tax reversal: the note reverses the invoice's own tax ratio
    private static decimal CreditTax(Invoice invoice, decimal amount) =>
        invoice.SubTotal > 0 ? Round2(amount * invoice.TaxTotal / invoice.SubTotal) : 0m;

    public (CreditNote?, string?, string?) ApproveCreditNote(CurrentUser approver, string invoiceId, string noteId)
    {
        if (!approver.Has("invoices:approve")) return (null, "FORBIDDEN", "invoices:approve permission required.");
        var note = Notes.FirstOrDefault(n => n.Id == noteId && n.InvoiceId == invoiceId);
        if (note is null) return (null, "CREDIT_NOTE_NOT_FOUND", "Credit note not found.");
        if (note.Status != CreditNoteStatus.Draft)
            return (null, "CREDIT_NOTE_STATE_ERROR", $"Only draft credit notes can be issued (current: {note.Status}).");
        if (note.CreatedBy == approver.Id)
            return (null, "CREDIT_NOTE_APPROVAL_ERROR", "Maker-checker: the preparer cannot issue their own credit note.");
        var invoice = Invoices.FirstOrDefault(i => i.Id == invoiceId);
        if (invoice is null) return (null, "INVOICE_NOT_FOUND", "Invoice not found.");

        var (guardCode, guardMsg) = FinanceGuards.EnsurePeriodOpen(db, ec, invoice.InvoiceDate);
        if (guardCode is not null) return (null, guardCode, guardMsg);
        // re-check at commit (finance.md): another note issued between draft and approval may
        // have consumed the open amount — never issue past it
        if (ArOpen(invoice) < note.Total)
            return (null, "CREDIT_NOTE_STATE_ERROR",
                $"Credit note {note.Id} for {note.Total:0.00} no longer fits the invoice open amount; a concurrent correction consumed it.");

        var lines = new List<JournalLine>
        {
            new(RevenueAccount, "Sales Revenue", note.SubTotal, 0, Currency: note.Currency, AmountInCurrency: note.SubTotal),
            new(ArAccount, "Accounts Receivable", 0, note.Total, Currency: note.Currency, AmountInCurrency: note.Total),
        };
        if (note.TaxTotal != 0m)
            lines.Insert(1, new JournalLine(OutputVatAccount, "VAT Payable", note.TaxTotal, 0,
                Currency: note.Currency, AmountInCurrency: note.TaxTotal));
        var journal = new Journal(numbers.Next("J"), ec.TenantId, ec.EntityId, JournalStatus.Posted,
            $"Credit note {note.Id} for invoice {invoice.Id}", lines, DateTimeOffset.UtcNow, approver.Id,
            accountingDate: invoice.InvoiceDate);
        db.Journals.Add(journal);

        var issued = note with { Status = CreditNoteStatus.Issued, JournalId = journal.Id,
            IssuedBy = approver.Id, IssuedAt = DateTimeOffset.UtcNow };
        db.CreditNotes.Entry(note).CurrentValues.SetValues(issued);
        audit.Log(approver, "approve", "credit_note", note.Id,
            $"Credit note {note.Id} issued against invoice {invoice.Id}: −{note.Total:0.00} {note.Currency}; journal {journal.Id}");
        audit.Emit(approver, "finance.creditnote.issued",
            new { creditNoteId = note.Id, invoiceId = invoice.Id, total = note.Total, currency = note.Currency, journalId = journal.Id });
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateConcurrencyException)
        {
            // the Draft→Issued flip is a status-guarded UPDATE: a concurrent issuer wrote nothing twice
            return (null, "CREDIT_NOTE_STATE_ERROR",
                $"Credit note {noteId} was already issued; the retry carried a stale snapshot and wrote nothing.");
        }
        return (issued, null, null);
    }

    // ---------------------------------------------------------------- 028 cancellations

    public (InvoiceCancellation?, string?, string?) CancelInvoice(CurrentUser user, string invoiceId, CreateCancellationRequest request)
    {
        if (!user.Has("ar:write")) return (null, "FORBIDDEN", "ar:write permission required.");
        var reason = request.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
            return (null, "VALIDATION_ERROR", "A cancellation requires the configured correction reason.");
        if (reason.Length > 500) return (null, "VALIDATION_ERROR", "Reason must be 500 characters or fewer.");
        var invoice = Invoices.FirstOrDefault(i => i.Id == invoiceId);
        if (invoice is null) return (null, "INVOICE_NOT_FOUND", "Invoice not found.");
        if (invoice.Status != InvoiceStatus.Posted)
            return (null, "CREDIT_NOTE_SOURCE_INVALID", $"Only issued (Posted) invoices can be cancelled (current: {invoice.Status}).");
        if (Cancellations.Any(c => c.InvoiceId == invoice.Id))
            return (null, "CANCELLATION_STATE_ERROR", $"Invoice {invoice.Id} is already cancelled; corrections are new linked documents, never a re-void.");

        var (guardCode, guardMsg) = FinanceGuards.EnsurePeriodOpen(db, ec, invoice.InvoiceDate);
        if (guardCode is not null) return (null, guardCode, guardMsg);

        // the reversal mirrors the invoice's own posted lines (or its totals when the finance
        // leg has not landed yet — the timing-difference case recon still flags)
        var lines = new List<JournalLine>();
        var source = invoice.JournalId is null ? null
            : db.Journals.FirstOrDefault(j => j.Id == invoice.JournalId
                && j.TenantId == ec.TenantId && j.LegalEntityId == ec.EntityId);
        if (source is not null)
            lines.AddRange(source.Lines.Select(l => new JournalLine(l.AccountCode, l.AccountName, l.Credit, l.Debit,
                l.TaxCodeId, l.TaxAmount, l.Currency, l.AmountInCurrency, l.Dimensions)));
        else
        {
            lines.Add(new JournalLine(RevenueAccount, "Sales Revenue", invoice.SubTotal, 0));
            if (invoice.TaxTotal != 0m)
                lines.Add(new JournalLine(OutputVatAccount, "VAT Payable", invoice.TaxTotal, 0));
            lines.Add(new JournalLine(ArAccount, "Accounts Receivable", 0, invoice.Total));
        }
        var journal = new Journal(numbers.Next("J"), ec.TenantId, ec.EntityId, JournalStatus.Posted,
            $"Cancellation of invoice {invoice.Id}", lines, DateTimeOffset.UtcNow, user.Id,
            accountingDate: invoice.InvoiceDate);
        db.Journals.Add(journal);

        var cancellation = new InvoiceCancellation(numbers.Next("CAN"), ec.TenantId, ec.EntityId,
            invoice.Id, reason, invoice.SubTotal, invoice.TaxTotal, invoice.Total, invoice.Currency,
            journal.Id, user.Id, DateTimeOffset.UtcNow);
        db.InvoiceCancellations.Add(cancellation);
        audit.Log(user, "cancel", "invoice", invoice.Id,
            $"Invoice {invoice.Id} cancelled by {user.Email}: −{invoice.Total:0.00} {invoice.Currency} — {reason}; reversal journal {journal.Id}");
        audit.Emit(user, "finance.invoice.cancelled",
            new { invoiceId = invoice.Id, cancellationId = cancellation.Id, total = invoice.Total, journalId = journal.Id });
        db.SaveChanges();
        return (cancellation, null, null);
    }

    // ---------------------------------------------------------------- 029/030 allocation family

    public (object?, string?, string?) UnappliedCash()
    {
        var rows = Candidates.Where(c => c.Status == ReceiptCandidateStatus.Unapplied)
            .OrderBy(c => c.ValueDate).ThenBy(c => c.Id).ToList();
        var appliedByReceipt = Allocations
            .Where(a => a.Status == AllocationStatus.Approved)
            .GroupBy(a => a.ReceiptCandidateId)
            .ToDictionary(g => g.Key, g => Round2(g.Sum(a => a.Amount)));
        var worklist = rows.Select(c =>
        {
            var applied = appliedByReceipt.GetValueOrDefault(c.Id);
            return new
            {
                c.Id, c.CustomerId, c.BankRef, c.Amount, c.Currency, c.ValueDate, c.Channel,
                Applied = applied, Unapplied = Round2(c.Amount - applied),
            };
        }).ToList();
        return (worklist, null, null);
    }

    public object AllocationLedger(string receiptCandidateId) => Allocations
        .Where(a => a.ReceiptCandidateId == receiptCandidateId).OrderBy(a => a.Id).ToList()
        .Select(AllocationView).ToList();

    private static object AllocationView(ReceiptAllocation a) => new
    {
        a.Id, a.Kind, a.ReceiptCandidateId, a.InvoiceId, a.TargetRef, a.Amount, a.Currency,
        a.AmountSettled, a.SettledCurrency, a.RateUsed, a.ExchangeDifference, a.Reason, a.Status,
        a.PreparedBy, a.ApprovedBy, a.ApprovedAt, a.JournalId, a.CreatedAt,
    };

    public (ReceiptAllocation?, string?, string?) Allocate(CurrentUser user, string receiptCandidateId, AllocateReceiptRequest request)
    {
        if (!user.Has("ar:write")) return (null, "FORBIDDEN", "ar:write permission required.");
        var candidate = Candidates.FirstOrDefault(c => c.Id == receiptCandidateId);
        if (candidate is null) return (null, "RECEIPT_CANDIDATE_NOT_FOUND", "Receipt candidate not found.");
        var invoice = Invoices.FirstOrDefault(i => i.Id == request.InvoiceId);
        if (invoice is null) return (null, "INVOICE_NOT_FOUND", "Invoice not found.");

        // 029 AC2 — target identity: issued, not cancelled, same customer, still open
        var open = SettledOpen(invoice);
        var targetValid = invoice.Status == InvoiceStatus.Posted
            && !Cancellations.Any(c => c.InvoiceId == invoice.Id)
            && candidate.CustomerId is not null && invoice.CustomerId == candidate.CustomerId
            && open > 0;
        if (!targetValid)
            return (null, "ALLOCATION_TARGET_INVALID",
                $"Invoice {invoice.Id} is not a valid allocation target for receipt {candidate.Id} (issued, uncancelled, same payer, open amount required; open {open:0.00}).");

        var remainder = ReceiptRemainder(candidate);
        var amount = request.Amount is { } asked ? Round2(asked) : remainder;
        if (amount <= 0)
            return (null, "VALIDATION_ERROR", $"Allocation amount must be greater than 0 (unapplied remainder {remainder:0.00}).");
        if (amount > remainder)
            return (null, "VALIDATION_ERROR",
                $"Allocation {amount:0.00} {candidate.Currency} exceeds the unapplied remainder {remainder:0.00} {candidate.Currency} — applied + unapplied must equal received exactly.");

        // 029 edge — cross-currency: resolve through the exactly-one-or-block resolver, store
        // both values + the rate + the exchange difference; no silent conversion ever happens
        decimal? rateUsed = null;
        decimal settled = amount;
        string settledCurrency = candidate.Currency;
        if (!string.Equals(candidate.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase))
        {
            var (rate, code, message) = fx.Resolve(candidate.Currency, invoice.Currency, candidate.ValueDate, FxRateType.Spot);
            if (rate is null) return (null, code, message);
            rateUsed = rate.Rate;
            settledCurrency = invoice.Currency;
            settled = Round2(amount * rate.Rate);
        }
        var applied = Math.Min(settled, open);
        var exchangeDifference = Round2(settled - applied);

        var allocation = new ReceiptAllocation(numbers.Next("RAL"), ec.TenantId, ec.EntityId,
            AllocationKind.InvoiceAllocation, candidate.Id, invoice.Id, null, amount, candidate.Currency,
            settled, settledCurrency, rateUsed, exchangeDifference,
            request.Reason?.Trim() ?? "receipt allocation", AllocationStatus.Pending, user.Id, DateTimeOffset.UtcNow);
        db.ReceiptAllocations.Add(allocation);
        audit.Log(user, "create", "receipt_allocation", allocation.Id,
            $"Allocation {allocation.Id} drafted: receipt {candidate.Id} → invoice {invoice.Id}, {amount:0.00} {candidate.Currency}" +
            (rateUsed is null ? "" : $" @ {rateUsed} = {settled:0.00} {settledCurrency} (exchange difference {exchangeDifference:0.00})"));
        db.SaveChanges();
        return (allocation, null, null);
    }

    private decimal ReceiptRemainder(ReceiptCandidate candidate)
    {
        var applied = Allocations.Where(a => a.ReceiptCandidateId == candidate.Id && a.Status == AllocationStatus.Approved)
            .Sum(a => a.Amount);
        return Round2(candidate.Amount - applied);
    }

    public (ReceiptAllocation?, string?, string?) ApproveAllocation(CurrentUser approver, string receiptCandidateId, string allocationId)
    {
        var (allocation, code, message) = LoadPending(approver, receiptCandidateId, allocationId, invoicesApprove: true);
        if (allocation is null) return (null, code, message);
        var invoice = Invoices.FirstOrDefault(i => i.Id == allocation.InvoiceId);
        if (invoice is null) return (null, "INVOICE_NOT_FOUND", "Invoice not found.");

        // fix round 1 (I-2): the settlement journal posts at TODAY — the approval is the money
        // moment — so the period guard checks the posting date, not the invoice's. Settling an
        // old invoice works while its own period stays closed, and the GL leg lands in the
        // approval month that the 018 window reads.
        var (guardCode, guardMsg) = FinanceGuards.EnsurePeriodOpen(db, ec, DateOnly.FromDateTime(DateTime.UtcNow));
        if (guardCode is not null) return (null, guardCode, guardMsg);
        // re-check at commit: a concurrent allocation approval may have consumed the open amount
        var appliedNow = Round2((allocation.AmountSettled ?? allocation.Amount) - (allocation.ExchangeDifference ?? 0m));
        if (SettledOpen(invoice) < appliedNow)
            return (null, "ALLOCATION_STATE_ERROR",
                $"Allocation {allocation.Id} applies {appliedNow:0.00} but the invoice open was consumed by a concurrent approval.");

        var journal = SettlementJournal(approver, allocation, invoice.Id, $"Allocation {allocation.Id}: receipt {receiptCandidateId} settles invoice {invoice.Id}");
        db.Journals.Add(journal); // fix round 1: the settlement leg must actually persist (the response id alone was never committed)
        var approved = allocation with { Status = AllocationStatus.Approved, ApprovedBy = approver.Id,
            ApprovedAt = DateTimeOffset.UtcNow, JournalId = journal.Id };
        db.ReceiptAllocations.Entry(allocation).CurrentValues.SetValues(approved);
        FlipCandidateIfFullyApplied(approver, allocation.ReceiptCandidateId, approved.Amount);
        audit.Log(approver, "approve", "receipt_allocation", allocation.Id,
            $"Allocation {allocation.Id} approved by {approver.Email}: invoice {invoice.Id} settled {allocation.AmountSettled:0.00} {allocation.SettledCurrency}; journal {journal.Id}");
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateConcurrencyException)
        {
            return (null, "ALLOCATION_STATE_ERROR",
                $"Allocation {allocationId} was already approved; the retry carried a stale snapshot and wrote nothing.");
        }
        return (approved, null, null);
    }

    // the settlement entry: Dr bank (settled value), Cr AR (applied), the over-settled residue
    // becomes the payer's on-account credit (Cr unapplied customer cash) — balanced by construction
    private Journal SettlementJournal(CurrentUser approver, ReceiptAllocation allocation, string docRef, string memo)
    {
        var settled = Round2(allocation.AmountSettled ?? allocation.Amount);
        var settledCurrency = allocation.SettledCurrency ?? allocation.Currency;
        var applied = Round2(settled - (allocation.ExchangeDifference ?? 0m));
        var lines = new List<JournalLine>
        {
            new(BankAccount, "Cash at Bank", settled, 0, Currency: settledCurrency, AmountInCurrency: settled),
            new(ArAccount, "Accounts Receivable", 0, applied, Currency: settledCurrency, AmountInCurrency: applied),
        };
        if (allocation.ExchangeDifference is { } diff && diff != 0m)
            lines.Add(new JournalLine(UnappliedCashAccount, "Unapplied Customer Cash", 0, diff,
                Currency: settledCurrency, AmountInCurrency: diff));
        return new Journal(numbers.Next("J"), ec.TenantId, ec.EntityId, JournalStatus.Posted,
            $"{memo} ({docRef})", lines, DateTimeOffset.UtcNow, approver.Id);
    }

    public (ReceiptAllocation?, string?, string?) ApplyOnAccount(CurrentUser user, string receiptCandidateId, ApplyReceiptRequest request)
    {
        if (!user.Has("ar:write")) return (null, "FORBIDDEN", "ar:write permission required.");
        var candidate = Candidates.FirstOrDefault(c => c.Id == receiptCandidateId);
        if (candidate is null) return (null, "RECEIPT_CANDIDATE_NOT_FOUND", "Receipt candidate not found.");
        if (candidate.CustomerId is null)
            return (null, "VALIDATION_ERROR", "Link the payer to the receipt before an on-account application.");
        if (string.IsNullOrWhiteSpace(request.Reason))
            return (null, "VALIDATION_ERROR", "An on-account application requires a reason.");
        var (prep, code, message) = PrepareNonInvoiceAllocation(user, candidate, request.Amount, request.Reason!.Trim(), AllocationKind.AccountApplication);
        if (prep is null) return (null, code, message);
        db.SaveChanges();
        return (prep, null, null);
    }

    public (ReceiptAllocation?, string?, string?) Refund(CurrentUser user, string receiptCandidateId, RefundReceiptRequest request)
    {
        if (!user.Has("ar:write")) return (null, "FORBIDDEN", "ar:write permission required.");
        var candidate = Candidates.FirstOrDefault(c => c.Id == receiptCandidateId);
        if (candidate is null) return (null, "RECEIPT_CANDIDATE_NOT_FOUND", "Receipt candidate not found.");
        if (string.IsNullOrWhiteSpace(request.Reason))
            return (null, "VALIDATION_ERROR", "A refund requires a reason.");
        var (prep, code, message) = PrepareNonInvoiceAllocation(user, candidate, request.Amount, request.Reason!.Trim(), AllocationKind.Refund);
        if (prep is null) return (null, code, message);
        db.SaveChanges();
        return (prep, null, null);
    }

    // shared intake for the two 030 flows — state changes happen at approval, never here
    private (ReceiptAllocation?, string?, string?) PrepareNonInvoiceAllocation(
        CurrentUser user, ReceiptCandidate candidate, decimal? asked, string reason, AllocationKind kind)
    {
        var remainder = ReceiptRemainder(candidate);
        var amount = asked is { } value ? Round2(value) : remainder;
        if (amount <= 0)
            return (null, "VALIDATION_ERROR", $"Amount must be greater than 0 (unapplied remainder {remainder:0.00}).");
        if (amount > remainder)
            return (null, "VALIDATION_ERROR",
                $"Amount {amount:0.00} exceeds the unapplied remainder {remainder:0.00} — applied + unapplied must equal received exactly.");
        var allocation = new ReceiptAllocation(numbers.Next("RAL"), ec.TenantId, ec.EntityId, kind,
            candidate.Id, null, candidate.CustomerId, amount, candidate.Currency, null, null, null, null,
            reason, AllocationStatus.Pending, user.Id, DateTimeOffset.UtcNow);
        db.ReceiptAllocations.Add(allocation);
        audit.Log(user, "create", "receipt_allocation", allocation.Id,
            $"{kind} {allocation.Id} drafted on receipt {candidate.Id}: {amount:0.00} {candidate.Currency} — {reason}");
        return (allocation, null, null);
    }

    public (ReceiptAllocation?, string?, string?) ApproveApplication(CurrentUser approver, string receiptCandidateId, string applicationId)
    {
        var (allocation, code, message) = LoadPending(approver, receiptCandidateId, applicationId, invoicesApprove: true, AllocationKind.AccountApplication);
        if (allocation is null) return (null, code, message);
        // on-account credit: a state change with provenance, not a posting — the cash was
        // already received; the GL moves only when a refund pays it out
        var approved = allocation with { Status = AllocationStatus.Approved, ApprovedBy = approver.Id,
            ApprovedAt = DateTimeOffset.UtcNow };
        db.ReceiptAllocations.Entry(allocation).CurrentValues.SetValues(approved);
        FlipCandidateIfFullyApplied(approver, receiptCandidateId, approved.Amount);
        audit.Log(approver, "approve", "receipt_allocation", allocation.Id,
            $"On-account application {allocation.Id} approved by {approver.Email}: receipt {receiptCandidateId} applied {allocation.Amount:0.00} {allocation.Currency} to payer {allocation.TargetRef}");
        audit.Emit(approver, "finance.receipt.applied",
            new { allocationId = allocation.Id, receiptId = receiptCandidateId, amount = allocation.Amount, approvedBy = approver.Id });
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateConcurrencyException)
        {
            return (null, "ALLOCATION_STATE_ERROR",
                $"Application {applicationId} was already approved; the retry carried a stale snapshot and wrote nothing.");
        }
        return (approved, null, null);
    }

    public (ReceiptAllocation?, string?, string?) ApproveRefund(CurrentUser approver, string receiptCandidateId, string refundId)
    {
        // refund initiation requires payment-control permissions (030: independent approval)
        if (!approver.Has("refunds:approve")) return (null, "FORBIDDEN", "refunds:approve permission required.");
        var (allocation, code, message) = LoadPending(approver, receiptCandidateId, refundId, invoicesApprove: false, AllocationKind.Refund);
        if (allocation is null) return (null, code, message);
        var candidate = Candidates.FirstOrDefault(c => c.Id == receiptCandidateId);
        if (candidate is null) return (null, "RECEIPT_CANDIDATE_NOT_FOUND", "Receipt candidate not found.");

        // fix round 2 (mirror of the allocation fix): the cash-out journal posts at TODAY — the
        // approval is the money moment — so the period guard checks the posting date, not the
        // receipt's value date. A closed current month cannot swallow the bank leg.
        var (guardCode, guardMsg) = FinanceGuards.EnsurePeriodOpen(db, ec, DateOnly.FromDateTime(DateTime.UtcNow));
        if (guardCode is not null) return (null, guardCode, guardMsg);

        var journal = new Journal(numbers.Next("J"), ec.TenantId, ec.EntityId, JournalStatus.Posted,
            $"Refund {allocation.Id}: receipt {receiptCandidateId} returned to payer",
            new JournalLine[]
            {
                new(UnappliedCashAccount, "Unapplied Customer Cash", allocation.Amount, 0,
                    Currency: allocation.Currency, AmountInCurrency: allocation.Amount),
                new(BankAccount, "Cash at Bank", 0, allocation.Amount,
                    Currency: allocation.Currency, AmountInCurrency: allocation.Amount),
            }, DateTimeOffset.UtcNow, approver.Id);
        db.Journals.Add(journal);

        var approved = allocation with { Status = AllocationStatus.Approved, ApprovedBy = approver.Id,
            ApprovedAt = DateTimeOffset.UtcNow, JournalId = journal.Id };
        db.ReceiptAllocations.Entry(allocation).CurrentValues.SetValues(approved);
        FlipCandidateIfFullyApplied(approver, receiptCandidateId, approved.Amount);
        audit.Log(approver, "approve", "receipt_allocation", allocation.Id,
            $"Refund {allocation.Id} approved by {approver.Email}: receipt {receiptCandidateId} refunded {allocation.Amount:0.00} {allocation.Currency}; journal {journal.Id}");
        audit.Emit(approver, "finance.receipt.refunded",
            new { allocationId = allocation.Id, receiptId = receiptCandidateId, amount = allocation.Amount, journalId = journal.Id });
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateConcurrencyException)
        {
            return (null, "ALLOCATION_STATE_ERROR",
                $"Refund {refundId} was already approved; the retry carried a stale snapshot and wrote nothing.");
        }
        return (approved, null, null);
    }

    // shared pending-load: right kind, still Pending, preparer ≠ approver (maker-checker), and
    // the receipt-side identity re-checked AT COMMIT — draft-time checks only see APPROVED
    // allocations, so pending drafts can jointly over-allocate; the losing approval must write
    // nothing (same family as the invoice-side SettledOpen guard)
    private (ReceiptAllocation?, string?, string?) LoadPending(
        CurrentUser approver, string receiptCandidateId, string allocationId,
        bool invoicesApprove, AllocationKind? kind = null)
    {
        if (invoicesApprove && !approver.Has("invoices:approve"))
            return (null, "FORBIDDEN", "invoices:approve permission required.");
        var allocation = Allocations.FirstOrDefault(a => a.Id == allocationId && a.ReceiptCandidateId == receiptCandidateId);
        if (allocation is null) return (null, "ALLOCATION_NOT_FOUND", "Allocation not found.");
        if (kind is not null && allocation.Kind != kind)
            return (null, "ALLOCATION_NOT_FOUND", $"Allocation {allocationId} is not a {kind} record.");
        if (allocation.Status != AllocationStatus.Pending)
            return (null, "ALLOCATION_STATE_ERROR", $"Only pending allocations can be approved (current: {allocation.Status}).");
        if (allocation.PreparedBy == approver.Id)
            return (null, "ALLOCATION_STATE_ERROR", "Maker-checker: the preparer cannot approve their own allocation.");
        var candidate = Candidates.FirstOrDefault(c => c.Id == receiptCandidateId);
        if (candidate is null) return (null, "RECEIPT_CANDIDATE_NOT_FOUND", "Receipt candidate not found.");
        var remainder = ReceiptRemainder(candidate);
        if (Round2(remainder - allocation.Amount) < 0)
            return (null, "ALLOCATION_STATE_ERROR",
                $"Allocation {allocationId} asks for {allocation.Amount:0.00} {allocation.Currency} but receipt {receiptCandidateId} has only {remainder:0.00} {candidate.Currency} unapplied at commit; a concurrent approval consumed the remainder (applied + unapplied must equal received exactly).");
        return (allocation, null, null);
    }

    // the receipt flips to Applied when nothing remains unapplied (030 AC1 worklist identity).
    // justApproved carries the in-flight approval: the DB does not hold it yet, and every
    // money write above still commits in this single SaveChanges.
    private void FlipCandidateIfFullyApplied(CurrentUser approver, string receiptCandidateId, decimal justApproved)
    {
        var candidate = Candidates.FirstOrDefault(c => c.Id == receiptCandidateId);
        if (candidate is null || candidate.Status != ReceiptCandidateStatus.Unapplied) return;
        if (Round2(ReceiptRemainder(candidate) - justApproved) != 0m) return;
        // provenance lives in the allocation rows + audit — the SALES-visible PayerRef is untouched
        db.ReceiptCandidates.Entry(candidate).CurrentValues.SetValues(candidate with
        {
            Status = ReceiptCandidateStatus.Applied,
        });
    }
}
