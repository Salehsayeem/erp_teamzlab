namespace Erp.Api;

// --- FINANCE-deep P3 AP (019–026): supplier invoice capture with two-way match + duplicate
// control, jurisdictional tax determination (P2 resolve engine consumed supplier-side), payment
// proposal → independent approval → idempotent release over a provider stub, and supplier
// credit/debit adjustments. Tenant+entity on every table; APV/PPP/PRI/SAD ids come from the
// shared doc_ sequences; match/exception/registration ids are deterministic natural ids
// (EinvoiceSubmission convention) so a concurrent double-act surfaces as the global-PK 23505
// → 409, never a silent overwrite.

// capture → match (Matched | OnHold w/ named reason) → approval posts the journal → Settled by
// a Settled provider outcome. Non-PO invoices approve straight from Captured (policy + coding).
public enum SupplierInvoiceStatus { Captured, Matched, OnHold, Approved, Settled }

// 021: None = no tax requested; Resolved = P2 resolve picked the profile + rule family;
// Unresolved = resolve refused (facts/country/conflict) — flagged at capture, blocking approval.
public enum ApTaxResolution { None, Resolved, Unresolved }

// one two-way match per invoice (qty + price tolerance vs procurement balances, Q-F2)
public enum InvoiceMatchResult { Matched, OnHold }

// 023: Invalidated = bank/membership changed after creation; revalidation returns Proposed.
public enum PaymentProposalStatus { Proposed, Approved, Released, Invalidated }

// 025/Q-F4: the full provider outcome state machine — the stub resolves synchronously to a
// terminal outcome; Rejected/Returned never settle the payable and raise a reconciliation
// exception; Unknown stays pending and is never auto-paid.
public enum PaymentInstructionStatus { Submitted, Accepted, Rejected, Settled, Returned, Unknown }

// 026: credit (supplier owes us back) or debit (we owe the supplier more), separately approved
public enum SupplierAdjustmentKind { Credit, Debit }
public enum SupplierAdjustmentStatus { Proposed, Approved }

public record SupplierInvoiceLine(string ItemSku, string Description, decimal Qty, decimal UnitPrice,
    decimal Amount, string AccountCode);

// 019/020/021/022 — one captured supplier invoice. AmountNet is the capture-time line sum and
// the duplicate-key amount; TaxAmount/AmountTotal materialize at approval from the effective
// rule revision (never an assumed rate). Status is an EF concurrency token (finance.md rule).
public record SupplierInvoice(string Id, string TenantId, string LegalEntityId, string SupplierId,
    string SupplierDocumentNo, DateOnly InvoiceDate, DateOnly DueDate, string Currency,
    decimal AmountNet, decimal TaxAmount, decimal AmountTotal, string? PoId, SupplierInvoiceStatus Status,
    ApTaxResolution TaxResolution, string? TaxJurisdictionCode, string? TaxCodeCode, bool ReverseCharge,
    int DiscountDays, decimal DiscountPct, string? DuplicateOfId, string? DuplicateOverrideReason,
    string? DuplicateOverrideBy, DateTimeOffset? DuplicateOverrideAt, string? TaxFlagReason, string? HoldReason,
    string PreparedBy, DateTimeOffset CreatedAt,
    string? ApprovedBy = null, DateTimeOffset? ApprovedAt = null, string? JournalId = null,
    string? SettledBy = null, DateTimeOffset? SettledAt = null)
{
    public List<SupplierInvoiceLine> Lines { get; set; } = [];
}

public record InvoiceMatch(string Id, string TenantId, string LegalEntityId, string InvoiceId, string PoId,
    decimal QtyOrdered, decimal QtyAccepted, decimal QtyInvoiced, decimal QtyTolerancePct,
    decimal PriceVariancePct, decimal PriceTolerancePct, InvoiceMatchResult Result, string? HoldReason,
    string CreatedBy, DateTimeOffset CreatedAt);

public record PaymentProposalItem(string InvoiceId, decimal Amount, decimal DiscountAmount,
    DateOnly DueDate, string Currency);

// 023/024 — the payment batch. Status is an EF concurrency token: any beneficiary/amount/
// membership change resets (or invalidates) approval, and a stale release/approve writes ZERO rows.
// AsOf is the persisted scan anchor (M5 carryover): null only for rows created before the column.
public record PaymentProposal(string Id, string TenantId, string LegalEntityId, string BankAccount,
    PaymentProposalStatus Status, string PreparedBy, DateTimeOffset CreatedAt,
    string? ApprovedBy = null, DateTimeOffset? ApprovedAt = null, string? EmergencyReason = null,
    string? EmergencyBy = null, DateTimeOffset? EmergencyAt = null, DateOnly? AsOf = null)
{
    public List<PaymentProposalItem> Items { get; set; } = [];
}

public record PaymentInstruction(string Id, string TenantId, string LegalEntityId, string ProposalId,
    string InvoiceId, decimal Amount, string Currency, string ExternalRef, PaymentInstructionStatus Status,
    string? ProviderReason, bool Emergency, string ReleasedBy, DateTimeOffset ReleasedAt);

public record PaymentReconciliationException(string Id, string TenantId, string LegalEntityId,
    string InstructionId, string ProposalId, string InvoiceId, decimal Amount, string ProviderReason,
    string CreatedBy, DateTimeOffset CreatedAt);

public record SupplierAdjustment(string Id, string TenantId, string LegalEntityId, string InvoiceId,
    SupplierAdjustmentKind Kind, decimal Amount, decimal TaxAmount, decimal AppliedAmount,
    decimal UnappliedAmount, string Reason, string? TaxTreatmentOverride, SupplierAdjustmentStatus Status,
    string PreparedBy, DateTimeOffset CreatedAt,
    string? ApprovedBy = null, DateTimeOffset? ApprovedAt = null, string? JournalId = null);

// 019: supplier tax registration — jurisdiction fields are mandatory at creation (a tax-registered
// supplier can never activate with missing jurisdiction fields); validity is resolved against the
// invoice tax-point date at capture. Deterministic id {supplier}:{jurisdiction}:{validFrom}.
public record SupplierTaxRegistration(string Id, string TenantId, string LegalEntityId, string SupplierId,
    string JurisdictionCode, string RegistrationNo, DateOnly ValidFrom, DateOnly ValidTo,
    string CreatedBy, DateTimeOffset CreatedAt);
