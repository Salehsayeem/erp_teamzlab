using Erp.Api.Dtos;

namespace Erp.Api.Interfaces;

// FINANCE-deep P3 AP (019–026): supplier invoice capture/matching/approval, payment proposal
// build/amend/approve/release over the provider stub, supplier credit/debit adjustments, and
// the 019 supplier tax-registration subroutes (FINANCE logic, PROC file subroutes).
public interface IApInvoiceService
{
    object List();
    object? Find(string invoiceId);
    // review fix I-3: the stored match must be readable — the UI reloads it after any navigation
    object? FindMatch(string invoiceId);
    (SupplierInvoice? invoice, string? priorInvoiceId, string? code, string? message) Capture(CurrentUser user, CaptureSupplierInvoiceRequest request);
    (object? match, string? code, string? message) Match(CurrentUser user, string invoiceId, MatchSupplierInvoiceRequest request);
    // O-1 (ruled): re-run the two-way match on a post-capture invoice (clears/refreshes holds)
    (object? match, string? code, string? message) Rematch(CurrentUser user, string invoiceId, MatchSupplierInvoiceRequest request);
    (object? approved, string? code, string? message) Approve(CurrentUser user, string invoiceId);
    (SupplierInvoice? invoice, string? code, string? message) OverrideDuplicate(CurrentUser user, string invoiceId, DuplicateOverrideRequest request);

    // 019 — supplier tax registration + activation gate (PROC-owned file, additive subroutes)
    (SupplierTaxRegistration? registration, string? code, string? message) RegisterTax(CurrentUser user, string supplierId, SupplierTaxRegistrationRequest request);
    (object? supplier, string? code, string? message) ActivateTax(CurrentUser user, string supplierId);
}

public interface IPaymentProposalService
{
    object List();
    object? Find(string proposalId);
    (object? proposal, string? code, string? message) Create(CurrentUser user, CreatePaymentProposalRequest request);
    (object? proposal, string? code, string? message) Amend(CurrentUser user, string proposalId, AmendPaymentProposalRequest request);
    (object? proposal, string? code, string? message) Revalidate(CurrentUser user, string proposalId);
    (object? proposal, string? code, string? message) Approve(CurrentUser user, string proposalId);
    (object? release, string? code, string? message) Release(CurrentUser user, string proposalId, ReleasePaymentProposalRequest request);
    object ListInstructions();
    object ListExceptions();
}

// Q-F4 stub boundary — the real provider adapter implements this; the outcome state machine
// and idempotent external references live in the release flow, not the adapter.
public interface IPaymentProvider
{
    PaymentInstructionStatus Submit(string proposalId, string invoiceId, string externalRef, string? outcomeHint);
}

public interface ISupplierAdjustmentService
{
    object List();
    (SupplierAdjustment? adjustment, string? code, string? message) Create(CurrentUser user, CreateSupplierAdjustmentRequest request);
    (object? approved, string? code, string? message) Approve(CurrentUser user, string adjustmentId);
}
