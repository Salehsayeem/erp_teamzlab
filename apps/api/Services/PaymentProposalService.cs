using Erp.Api.Data;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

// FINANCE-deep P3 (023/024/025): payment proposals built from approved due undisputed payables
// (each exactly once, with due/discount/currency/hold + exclusion reasons), amendments that
// invalidate and revalidations that re-derive before approval (023 AC2), maker-checked batch
// approval with any membership/beneficiary change resetting the approval state via the EF
// status concurrency token (024), and idempotent release over the provider-outcome stub —
// rejected/returned never settle the payable and raise reconciliation exceptions; unknown
// stays pending and is never auto-paid (025, Q-F4). Every multi-step write commits in ONE
// SaveChanges.
public sealed class PaymentProposalService(
    ErpDbContext db, EntityContext ec, INumberSeries numbers, IAuditRepository audit,
    IPaymentProvider provider) : IPaymentProposalService
{
    // 024 AC1: batches above this FinanceSetting limit are not releasable until an approver who
    // is not the preparer approves the batch; the code default only covers a missing setting
    private const string ApprovalLimitKey = "finance.payment_approval_limit";
    private const decimal DefaultApprovalLimit = 100000m;

    // Review fix I-2: the board reads `exclusions` off every proposal row — the raw records carry
    // no exclusions member, so list/detail return the same View shape the create/amend flows do.
    public object List() => Scoped<PaymentProposal>().OrderBy(p => p.Id).ToList()
        .Select(p => View(p, ExclusionsFor(p))).ToList();

    public object? Find(string proposalId) => Scoped<PaymentProposal>().FirstOrDefault(p => p.Id == proposalId)
        is { } proposal ? View(proposal, ExclusionsFor(proposal)) : null;

    // ---------- 023: proposal build ----------

    public (object? proposal, string? code, string? message) Create(CurrentUser user, CreatePaymentProposalRequest request)
    {
        if (Guards.Check(request.BankAccount, "BankAccount", 100) is { } bankError)
            return (null, "VALIDATION_ERROR", bankError);
        var asOf = request.AsOf ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var (items, exclusions) = Scan(asOf, OpenProposalInvoiceIds(), assignFreeToItems: true);
        if (items.Count == 0)
            return (null, "VALIDATION_ERROR",
                $"No approved due undisputed payable exists as of {asOf:yyyy-MM-dd}; nothing to propose (023 AC1).");
        var proposal = new PaymentProposal(numbers.Next("PPP"), ec.TenantId, ec.EntityId, request.BankAccount.Trim(),
            PaymentProposalStatus.Proposed, user.Id, DateTimeOffset.UtcNow) { Items = items };
        db.PaymentProposals.Add(proposal);
        audit.Log(user, "create", "payment_proposal", proposal.Id,
            $"Payment proposal {proposal.Id} built for {request.BankAccount.Trim()} as of {asOf:yyyy-MM-dd}: {items.Count} payable(s) totaling {items.Sum(i => i.Amount):0.00}, {exclusions.Count} exclusion(s).");
        db.SaveChanges();
        return (View(proposal, exclusions), null, null);
    }

    // each due undisputed payable exactly once; everything else exposed with a reason (023 AC1).
    // memberIds = invoices already batched elsewhere (another OPEN proposal): never re-itemized.
    // assignFreeToItems: a CREATE picks up every free due payable as an item; for an EXISTING
    // batch the same payable instead reports "not selected on this proposal" (amendment removal
    // / captured after build) — it is a considered payable that is not on the batch.
    private (List<PaymentProposalItem> items, List<object> exclusions) Scan(DateOnly asOf,
        HashSet<string> memberIds, bool assignFreeToItems)
    {
        var items = new List<PaymentProposalItem>();
        var exclusions = new List<object>();
        var payables = Scoped<SupplierInvoice>().ToList()
            .Where(i => i.Status is SupplierInvoiceStatus.Captured or SupplierInvoiceStatus.Matched
                or SupplierInvoiceStatus.OnHold or SupplierInvoiceStatus.Approved);
        foreach (var invoice in payables)
        {
            if (memberIds.Contains(invoice.Id)) continue;
            if (invoice.Status != SupplierInvoiceStatus.Approved)
            {
                exclusions.Add(new { invoiceId = invoice.Id, reason = invoice.Status == SupplierInvoiceStatus.OnHold
                    ? $"on hold: {invoice.HoldReason}"
                    : "not approved" });
                continue;
            }
            var inOtherProposal = Scoped<PaymentProposal>().Any(p =>
                (p.Status == PaymentProposalStatus.Proposed || p.Status == PaymentProposalStatus.Approved)
                && p.Items.Any(i => i.InvoiceId == invoice.Id));
            var discount = EarlyPaymentDiscount(invoice, asOf);
            if (invoice.DueDate > asOf)
                exclusions.Add(new { invoiceId = invoice.Id,
                    reason = $"due {invoice.DueDate:yyyy-MM-dd} after the proposal as-of {asOf:yyyy-MM-dd}" });
            else if (inOtherProposal)
                exclusions.Add(new { invoiceId = invoice.Id, reason = "already in another open proposal" });
            else if (assignFreeToItems)
                items.Add(new PaymentProposalItem(invoice.Id, decimal.Round(invoice.AmountTotal - discount, 2),
                    discount, invoice.DueDate, invoice.Currency));
            else
                exclusions.Add(new { invoiceId = invoice.Id, reason = "not selected on this proposal" });
        }
        return (items, exclusions);
    }

    // exclusions for an EXISTING batch: every payable not among its items, with a reason —
    // a payables removed by an amendment surface here as "not selected on this proposal"
    private List<object> ExclusionsFor(PaymentProposal proposal)
    {
        var members = proposal.Items.Select(i => i.InvoiceId).ToHashSet();
        var (_, exclusions) = Scan(AsOfOrToday(proposal), members, assignFreeToItems: false);
        return exclusions;
    }

    // 023 discount column: selected only when enabled on the invoice terms, shown per item
    private static decimal EarlyPaymentDiscount(SupplierInvoice invoice, DateOnly asOf)
    {
        if (invoice.DiscountPct <= 0m || invoice.DiscountDays <= 0) return 0m;
        if (asOf > invoice.InvoiceDate.AddDays(invoice.DiscountDays)) return 0m;
        return decimal.Round(invoice.AmountTotal * invoice.DiscountPct / 100m, 2);
    }

    private HashSet<string> OpenProposalInvoiceIds() => Scoped<PaymentProposal>()
        .Where(p => p.Status == PaymentProposalStatus.Proposed || p.Status == PaymentProposalStatus.Approved)
        .ToList()
        .SelectMany(p => p.Items)
        .Select(i => i.InvoiceId)
        .ToHashSet();

    // ---------- 023 AC2 / 024 AC2: amend → invalidate, revalidate → re-derive ----------

    public (object?, string?, string?) Amend(CurrentUser user, string proposalId, AmendPaymentProposalRequest request)
    {
        var proposal = Scoped<PaymentProposal>().FirstOrDefault(p => p.Id == proposalId);
        if (proposal is null) return (null, "PAYMENT_PROPOSAL_NOT_FOUND", $"Payment proposal {proposalId} does not exist.");
        if (proposal.Status == PaymentProposalStatus.Released)
            return (null, "PAYMENT_PROPOSAL_STATE_ERROR", $"Proposal {proposalId} is Released; a released batch is immutable evidence.");
        if (request.BankAccount is null && request.AddItemInvoiceId is null && request.RemoveInvoiceId is null)
            return (null, "VALIDATION_ERROR", "An amendment needs a bankAccount, an addItemInvoiceId or a removeInvoiceId.");

        var items = proposal.Items.ToList();
        if (request.AddItemInvoiceId is { } addId)
        {
            var invoice = Scoped<SupplierInvoice>().FirstOrDefault(i => i.Id == addId);
            if (invoice is null) return (null, "AP_INVOICE_NOT_FOUND", $"Supplier invoice {addId} does not exist.");
            if (invoice.Status != SupplierInvoiceStatus.Approved || invoice.DueDate > AsOfOrToday(proposal))
                return (null, "PAYMENT_PROPOSAL_STATE_ERROR", $"Invoice {addId} is not an approved due payable; it cannot join the batch.");
            if (items.Any(i => i.InvoiceId == addId))
                return (null, "PAYMENT_PROPOSAL_STATE_ERROR", $"Invoice {addId} is already in proposal {proposalId} (each payable exactly once, 023 AC1).");
            var discount = EarlyPaymentDiscount(invoice, AsOfOrToday(proposal));
            items.Add(new PaymentProposalItem(addId, decimal.Round(invoice.AmountTotal - discount, 2), discount,
                invoice.DueDate, invoice.Currency));
        }
        if (request.RemoveInvoiceId is { } removeId)
            items = items.Where(i => i.InvoiceId != removeId).ToList();

        // ANY beneficiary (bank) or membership change resets the approval state (024 AC2): the
        // status flips to Invalidated under the concurrency token — a stale concurrent approve
        // matches ZERO rows and cannot double-approve
        var amended = proposal with { BankAccount = request.BankAccount?.Trim() ?? proposal.BankAccount,
            Status = PaymentProposalStatus.Invalidated, ApprovedBy = null, ApprovedAt = null };
        db.PaymentProposals.Entry(proposal).CurrentValues.SetValues(amended);
        proposal.Items = items;
        amended.Items = items; // the response view renders the amended record, not the tracked one
        audit.Log(user, "amend", "payment_proposal", proposalId,
            $"Proposal {proposalId} amended by {user.Email}" +
            (request.BankAccount is null ? "" : $" (bank → {request.BankAccount.Trim()})") +
            (request.AddItemInvoiceId is null ? "" : $" (+{request.AddItemInvoiceId})") +
            (request.RemoveInvoiceId is null ? "" : $" (−{request.RemoveInvoiceId})") +
            " — approval state reset (024 AC2).");
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateConcurrencyException)
        {
            return (null, "PAYMENT_PROPOSAL_STATE_ERROR",
                $"Proposal {proposalId} changed concurrently (approve/amend race); the stale write committed nothing — reload and retry.");
        }
        return (View(amended, ExclusionsFor(amended)), null, null);
    }

    private DateOnly AsOfOrToday(PaymentProposal proposal) => DateOnly.FromDateTime(proposal.CreatedAt.UtcDateTime);

    public (object?, string?, string?) Revalidate(CurrentUser user, string proposalId)
    {
        var proposal = Scoped<PaymentProposal>().FirstOrDefault(p => p.Id == proposalId);
        if (proposal is null) return (null, "PAYMENT_PROPOSAL_NOT_FOUND", $"Payment proposal {proposalId} does not exist.");
        if (proposal.Status == PaymentProposalStatus.Released)
            return (null, "PAYMENT_PROPOSAL_STATE_ERROR", $"Proposal {proposalId} is Released; revalidation does not reopen a released batch.");

        // items stay unless their invoice stopped being a payable; dropped ones surface as exclusions
        var items = proposal.Items.ToList();
        var dropped = new List<string>();
        foreach (var item in items.ToList())
        {
            var invoice = Scoped<SupplierInvoice>().FirstOrDefault(i => i.Id == item.InvoiceId);
            if (invoice is null || invoice.Status != SupplierInvoiceStatus.Approved)
            {
                items.Remove(item);
                dropped.Add($"{item.InvoiceId} (no longer an approved undisputed payable)");
            }
        }
        var revalidated = proposal with { Status = PaymentProposalStatus.Proposed };
        db.PaymentProposals.Entry(proposal).CurrentValues.SetValues(revalidated);
        proposal.Items = items;
        revalidated.Items = items; // response view parity (same reference trap as amend)
        audit.Log(user, "revalidate", "payment_proposal", proposalId,
            $"Proposal {proposalId} revalidated by {user.Email}: {items.Count} payable(s) still due" +
            (dropped.Count == 0 ? "" : $"; dropped: {string.Join(", ", dropped)}") + ".");
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateConcurrencyException)
        {
            return (null, "PAYMENT_PROPOSAL_STATE_ERROR",
                $"Proposal {proposalId} changed concurrently; the stale revalidation committed nothing — reload and retry.");
        }
        return (View(revalidated, ExclusionsFor(revalidated)), null, null);
    }

    // ---------- 024: maker-checker approval ----------

    public (object?, string?, string?) Approve(CurrentUser user, string proposalId)
    {
        if (!user.Has("ap:approve"))
            return (null, "FORBIDDEN", "ap:approve permission required.");
        var proposal = Scoped<PaymentProposal>().FirstOrDefault(p => p.Id == proposalId);
        if (proposal is null) return (null, "PAYMENT_PROPOSAL_NOT_FOUND", $"Payment proposal {proposalId} does not exist.");
        if (proposal.Status != PaymentProposalStatus.Proposed)
            return (null, "PAYMENT_APPROVAL_ERROR",
                $"Proposal {proposalId} is {proposal.Status}; only a Proposed batch can be approved (an amendment invalidates approval, 024 AC2).");
        if (proposal.PreparedBy == user.Id)
            return (null, "PAYMENT_APPROVAL_ERROR", "Maker-checker: the preparer cannot approve their own payment batch.");
        if (proposal.Items.Count == 0)
            return (null, "PAYMENT_APPROVAL_ERROR", "An empty batch cannot be approved.");

        var approved = proposal with { Status = PaymentProposalStatus.Approved, ApprovedBy = user.Id,
            ApprovedAt = DateTimeOffset.UtcNow };
        db.PaymentProposals.Entry(proposal).CurrentValues.SetValues(approved);
        audit.Log(user, "approve", "payment_proposal", proposalId,
            $"Payment batch {proposalId} approved by {user.Email} ({proposal.Items.Count} payable(s), {proposal.Items.Sum(i => i.Amount):0.00}); releasable within the approval limit.");
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateConcurrencyException)
        {
            return (null, "PAYMENT_PROPOSAL_STATE_ERROR",
                $"Proposal {proposalId} changed concurrently (approve/amend race); the stale approval committed nothing.");
        }
        return (View(approved, ExclusionsFor(approved)), null, null);
    }

    // ---------- 025: idempotent release over the provider stub ----------

    public (object?, string?, string?) Release(CurrentUser user, string proposalId, ReleasePaymentProposalRequest request)
    {
        if (!user.Has("ap:approve"))
            return (null, "FORBIDDEN", "ap:approve permission required.");
        var proposal = Scoped<PaymentProposal>().FirstOrDefault(p => p.Id == proposalId);
        if (proposal is null) return (null, "PAYMENT_PROPOSAL_NOT_FOUND", $"Payment proposal {proposalId} does not exist.");
        if (proposal.Status == PaymentProposalStatus.Released)
            return (null, "PAYMENT_PROPOSAL_STATE_ERROR", $"Proposal {proposalId} is already Released; a retry must reuse the original Idempotency-Key (025 AC1).");
        if (proposal.Status == PaymentProposalStatus.Invalidated)
            return (null, "PAYMENT_PROPOSAL_STATE_ERROR", $"Proposal {proposalId} is Invalidated; revalidate and re-approve before release.");
        if (proposal.Items.Count == 0)
            return (null, "PAYMENT_PROPOSAL_STATE_ERROR", "An empty batch cannot be released.");

        // 024 edge: emergency override — a separately-permissioned, reasoned, audited bypass
        var emergency = request.Emergency ?? false;
        if (emergency)
        {
            if (!user.Has("ap:override"))
                return (null, "FORBIDDEN", "ap:override permission is required for an emergency release.");
            if (string.IsNullOrWhiteSpace(request.Reason))
                return (null, "EMERGENCY_REASON_REQUIRED", "An emergency release requires a documented reason for post-event review.");
        }
        else
        {
            var limit = decimal.TryParse(Setting(ApprovalLimitKey), out var parsed) ? parsed : DefaultApprovalLimit;
            var total = proposal.Items.Sum(i => i.Amount);
            if (total > limit)
            {
                if (proposal.Status != PaymentProposalStatus.Approved)
                    return (null, "PAYMENT_RELEASE_BLOCKED",
                        $"Batch total {total:0.00} is above the {limit:0.00} approval limit and the batch is not independently approved (024 AC1).");
                if (proposal.PreparedBy == user.Id)
                    return (null, "PAYMENT_RELEASE_BLOCKED",
                        "Maker-checker: the preparer cannot release an above-limit batch they prepared themselves (024 AC1).");
            }
        }

        if (request.ProviderOutcome is { } hint && !OutcomeIsKnown(hint))
            return (null, "VALIDATION_ERROR",
                $"Provider outcome '{hint}' is not part of the state machine; use Submitted/Accepted/Rejected/Settled/Returned/Unknown.");

        // fix round 2: a credit/debit adjustment approved between batch approval and release makes
        // the stored item amounts stale — re-derive every payable from the live invoice (the
        // build-time formula + the adjustment ledger) and REFUSE to pay a different amount than
        // the approved batch (023 amendment-invalidation semantics: revalidate, never guess).
        foreach (var item in proposal.Items)
        {
            var payable = Scoped<SupplierInvoice>().FirstOrDefault(i => i.Id == item.InvoiceId);
            if (payable is null)
                return (null, "PAYMENT_PROPOSAL_STATE_ERROR",
                    $"Invoice {item.InvoiceId} no longer exists; proposal {proposalId} must be revalidated (amend/re-approve) before release.");
            var adjustments = Scoped<SupplierAdjustment>()
                .Where(a => a.InvoiceId == payable.Id && a.Status == SupplierAdjustmentStatus.Approved).ToList();
            var appliedCredits = adjustments.Where(a => a.Kind == SupplierAdjustmentKind.Credit).Sum(a => a.AppliedAmount);
            var appliedDebits = adjustments.Where(a => a.Kind == SupplierAdjustmentKind.Debit).Sum(a => a.AppliedAmount);
            var expected = decimal.Round(payable.AmountTotal - appliedCredits + appliedDebits
                - EarlyPaymentDiscount(payable, AsOfOrToday(proposal)), 2);
            if (expected != item.Amount)
                return (null, "PAYMENT_PROPOSAL_STATE_ERROR",
                    $"Invoice {payable.Id} changed after batch approval (payable now {expected:0.00} {payable.Currency}, batch item {item.Amount:0.00}); proposal {proposalId} must be revalidated (amend/re-approve) before release.");
        }

        var instructions = new List<PaymentInstruction>();
        var exceptions = new List<PaymentReconciliationException>();
        foreach (var item in proposal.Items)
        {
            var externalRef = $"PAY-{proposal.Id}-{item.InvoiceId}"; // idempotent external reference (025)
            var outcome = provider.Submit(proposal.Id, item.InvoiceId, externalRef, request.ProviderOutcome);
            var instruction = new PaymentInstruction(numbers.Next("PRI"), ec.TenantId, ec.EntityId, proposal.Id,
                item.InvoiceId, item.Amount, item.Currency, externalRef, outcome,
                outcome is PaymentInstructionStatus.Rejected or PaymentInstructionStatus.Returned
                    ? $"provider outcome {outcome}" : null,
                emergency, user.Id, DateTimeOffset.UtcNow);
            instructions.Add(instruction);
            db.PaymentInstructions.Add(instruction);
            if (outcome is PaymentInstructionStatus.Rejected or PaymentInstructionStatus.Returned)
            {
                // 025 AC2: rejected/returned NEVER marks the payable settled — a reconciliation
                // exception carries the provider reason for investigation
                var exception = new PaymentReconciliationException($"{instruction.Id}:EXC", ec.TenantId, ec.EntityId,
                    instruction.Id, proposal.Id, item.InvoiceId, item.Amount, instruction.ProviderReason!,
                    user.Id, DateTimeOffset.UtcNow);
                exceptions.Add(exception);
                db.PaymentReconciliationExceptions.Add(exception);
                continue;
            }
            if (outcome == PaymentInstructionStatus.Settled)
            {
                var invoice = Scoped<SupplierInvoice>().First(i => i.Id == item.InvoiceId);
                db.SupplierInvoices.Entry(invoice).CurrentValues.SetValues(invoice with
                {
                    Status = SupplierInvoiceStatus.Settled,
                    SettledBy = user.Id,
                    SettledAt = DateTimeOffset.UtcNow,
                });
            }
            // Submitted/Accepted/Unknown stay pending — never auto-paid (025 edge)
        }

        var released = proposal with
        {
            Status = PaymentProposalStatus.Released,
            EmergencyReason = emergency ? request.Reason!.Trim() : proposal.EmergencyReason,
            EmergencyBy = emergency ? user.Id : proposal.EmergencyBy,
            EmergencyAt = emergency ? DateTimeOffset.UtcNow : proposal.EmergencyAt,
        };
        db.PaymentProposals.Entry(proposal).CurrentValues.SetValues(released);
        audit.Log(user, "release", "payment_proposal", proposalId,
            (emergency ? "EMERGENCY release" : "Release") + $" of batch {proposalId} by {user.Email}: " +
            $"{instructions.Count} provider instruction(s), {exceptions.Count} reconciliation exception(s)" +
            (emergency ? $", reason: {request.Reason!.Trim()}" : "") + ".");
        if (emergency)
            audit.Emit(user, "finance.payment.emergency_release",
                new { proposalId, user = user.Id, reason = request.Reason!.Trim(), instructions.Count }); // post-review trail (024 edge)
        try
        {
            db.SaveChanges(); // instructions + exceptions + settlements + batch flip in ONE write
        }
        catch (DbUpdateConcurrencyException)
        {
            return (null, "PAYMENT_PROPOSAL_STATE_ERROR",
                $"Proposal {proposalId} changed concurrently (release/approve race); the stale release committed nothing.");
        }
        return (ReleaseView(released, instructions, exceptions), null, null);
    }

    private static bool OutcomeIsKnown(string hint) => hint.Trim() is
        "Submitted" or "Accepted" or "Rejected" or "Settled" or "Returned" or "Unknown";

    private string? Setting(string key) => db.FinanceSettings
        .FirstOrDefault(s => s.TenantId == ec.TenantId && s.LegalEntityId == ec.EntityId && s.Key == key)?.Value;

    public object ListInstructions() => Scoped<PaymentInstruction>().OrderBy(i => i.Id).ToList();
    public object ListExceptions() => Scoped<PaymentReconciliationException>().OrderBy(e => e.Id).ToList();

    // the wire shape flattens the record so `status`/`items` sit at data level, with the
    // 023 AC1 exclusion list alongside
    private static object View(PaymentProposal p, List<object> exclusions) => new
    {
        p.Id, p.TenantId, p.LegalEntityId, p.BankAccount, p.Status, p.PreparedBy, p.CreatedAt,
        p.ApprovedBy, p.ApprovedAt, p.EmergencyReason, p.EmergencyBy, p.EmergencyAt,
        p.Items, Exclusions = exclusions,
    };

    private static object ReleaseView(PaymentProposal p, List<PaymentInstruction> instructions,
        List<PaymentReconciliationException> exceptions) => new
    {
        p.Id, p.TenantId, p.LegalEntityId, p.BankAccount, p.Status, p.PreparedBy, p.CreatedAt,
        p.ApprovedBy, p.ApprovedAt, p.EmergencyReason, p.EmergencyBy, p.EmergencyAt,
        p.Items, Instructions = instructions, Exceptions = exceptions,
    };

    private IQueryable<T> Scoped<T>() where T : class => db.Set<T>().Where(t =>
        EF.Property<string>(t, "TenantId") == ec.TenantId && EF.Property<string>(t, "LegalEntityId") == ec.EntityId);
}
