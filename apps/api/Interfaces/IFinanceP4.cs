using Erp.Api.Dtos;

namespace Erp.Api.Interfaces;

// FINANCE-deep P4 — AR close services.
public interface IArCloseService
{
    // 028 — credit notes + cancellations (correction documents for issued invoices)
    object ListCreditNotes(string? invoiceId);
    (object? history, string? code, string? message) InvoiceCorrectionHistory(string invoiceId);
    (CreditNote? note, string? code, string? message) CreateCreditNote(CurrentUser user, string invoiceId, CreateCreditNoteRequest request);
    (CreditNote? note, string? code, string? message) ApproveCreditNote(CurrentUser approver, string invoiceId, string noteId);
    (InvoiceCancellation? cancellation, string? code, string? message) CancelInvoice(CurrentUser user, string invoiceId, CreateCancellationRequest request);

    // 029 — receipt allocation; 030 AC2 — apply/refund unapplied receipts
    (object? worklist, string? code, string? message) UnappliedCash();
    object AllocationLedger(string receiptCandidateId);
    (ReceiptAllocation? allocation, string? code, string? message) Allocate(CurrentUser user, string receiptCandidateId, AllocateReceiptRequest request);
    (ReceiptAllocation? allocation, string? code, string? message) ApproveAllocation(CurrentUser approver, string receiptCandidateId, string allocationId);
    (ReceiptAllocation? application, string? code, string? message) ApplyOnAccount(CurrentUser user, string receiptCandidateId, ApplyReceiptRequest request);
    (ReceiptAllocation? application, string? code, string? message) ApproveApplication(CurrentUser approver, string receiptCandidateId, string applicationId);
    (ReceiptAllocation? refund, string? code, string? message) Refund(CurrentUser user, string receiptCandidateId, RefundReceiptRequest request);
    (ReceiptAllocation? refund, string? code, string? message) ApproveRefund(CurrentUser approver, string receiptCandidateId, string refundId);
}

// 018 — subledger→GL control-account reconciliation batches
public interface IGlReconciliationService
{
    object List();
    (object? batch, string? code, string? message) Get(string batchId);
    (object? batch, string? code, string? message) Create(CurrentUser user, CreateGlReconciliationRequest request);
    (object? batch, string? code, string? message, object[]? items) MarkReconciled(CurrentUser marker, string batchId);
}

// 012 — approved recurring-journal templates + generation
public interface IRecurringJournalService
{
    object List();
    object Generations(string templateId);
    (RecurringJournalTemplate? template, string? code, string? message) Create(CurrentUser user, CreateRecurringTemplateRequest request);
    (RecurringJournalTemplate? template, string? code, string? message) Approve(CurrentUser approver, string templateId);
    (object? result, string? code, string? message) Generate(CurrentUser user, string templateId, GenerateRecurringRequest request);
}
