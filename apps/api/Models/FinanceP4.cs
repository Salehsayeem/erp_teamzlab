namespace Erp.Api;

// --- FINANCE-deep P4 — AR close (028/029/030/018/012): correction documents for issued
// invoices, receipt allocation with the exact applied+unapplied identity, subledger→GL
// reconciliation batches and recurring journal templates.
// Tenant+entity on every table; credit notes / receipt allocations / GL batches / recurring
// templates carry their own doc_ numbering (doc_crn/doc_can/doc_ral/doc_glr/doc_rjt);
// cancellations carry a per-invoice unique index for the once-only rule.

// 028: a drafted credit note carries reason + amounts; approval (invoices:approve, approver ≠
// preparer) ISSUES it — posting the balanced correction journal. Status is an EF concurrency
// token (finance.md rule): a stale second approval writes ZERO rows → 409.
public enum CreditNoteStatus { Draft, Issued }

public record CreditNote(string Id, string TenantId, string LegalEntityId, string InvoiceId, string Reason,
    decimal SubTotal, decimal TaxTotal, decimal Total, string Currency, CreditNoteStatus Status,
    string CreatedBy, DateTimeOffset CreatedAt,
    string? JournalId = null, string? IssuedBy = null, DateTimeOffset? IssuedAt = null);

// 028: the legally configured full-void document — one per issued invoice (unique index), own
// CAN- numbering, reason mandatory, posts the source invoice's full reversal at approval time.
public record InvoiceCancellation(string Id, string TenantId, string LegalEntityId, string InvoiceId,
    string Reason, decimal SubTotal, decimal TaxTotal, decimal Total, string Currency,
    string JournalId, string CancelledBy, DateTimeOffset CreatedAt);

// 029/030: one allocation family — InvoiceAllocation (029, invoice-targeted settlement),
// AccountApplication and Refund (030 AC2 on-account flows). Each row links the original receipt
// (ReceiptCandidateId) and carries its own approval (maker-checked). Cross-currency rows store
// BOTH values + the resolved rate + the exchange difference (029 edge). Status is an EF
// concurrency token.
public enum AllocationKind { InvoiceAllocation, AccountApplication, Refund }
public enum AllocationStatus { Pending, Approved }

public record ReceiptAllocation(string Id, string TenantId, string LegalEntityId, AllocationKind Kind,
    string ReceiptCandidateId, string? InvoiceId, string? TargetRef, decimal Amount, string Currency,
    decimal? AmountSettled, string? SettledCurrency, decimal? RateUsed, decimal? ExchangeDifference,
    string Reason, AllocationStatus Status, string PreparedBy, DateTimeOffset CreatedAt,
    string? ApprovedBy = null, DateTimeOffset? ApprovedAt = null, string? JournalId = null);

// 018: one reconciliation batch per (entity, subledger, control account, period) attempt — the
// stored per-currency totals are the snapshot the marker certifies; exceptions are the
// line-level report. Status is an EF concurrency token (Pending → Reconciled).
// Ap joined post-union (018 "by ledger"): the P3 approval journals are the AP posting events.
public enum GlSubledger { Ar, Ap }
public enum GlReconStatus { Pending, Reconciled }

public record GlReconciliation(string Id, string TenantId, string LegalEntityId, GlSubledger Subledger,
    string ControlAccount, string PeriodId, GlReconStatus Status,
    string SubledgerTotalsJson, string GlTotalsJson, int ExceptionCount,
    string PreparedBy, DateTimeOffset CreatedAt,
    string? ReconciledBy = null, DateTimeOffset? ReconciledAt = null);

// 018 AC2: the line-level exception report — one row per offending line (subledger document
// with no GL leg, GL line with no subledger document, or a per-currency difference).
public record GlReconException(string Id, string TenantId, string LegalEntityId, string BatchId,
    string Kind, string SourceId, decimal Amount, string Currency, string Note);

// 012: approved recurring-journal templates. LinesJson carries the line definitions; Version is
// the template revision every generated draft records. Status is an EF concurrency token.
public enum RecurringTemplateStatus { Draft, Approved }
public enum GenerationStatus { Generated, Held }

public record RecurringJournalTemplate(string Id, string TenantId, string LegalEntityId, string Name,
    string Memo, string LinesJson, string StartPeriod, int Version, RecurringTemplateStatus Status,
    string CreatedBy, DateTimeOffset CreatedAt,
    string? ApprovedBy = null, DateTimeOffset? ApprovedAt = null);

// 012 AC1: one generation row per (template, period key) — the id IS the once-per-period
// guarantee. Held rows record a schedule that fell in a closed/unconfigured period: held, not
// shifted, no journal created.
public record RecurringJournalGeneration(string Id, string TenantId, string LegalEntityId,
    string TemplateId, int TemplateVersion, string PeriodKey, DateOnly ScheduledDate,
    GenerationStatus Status, string? JournalId, string? Note, string GeneratedBy, DateTimeOffset CreatedAt);
