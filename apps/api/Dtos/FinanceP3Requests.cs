namespace Erp.Api.Dtos;

// FINANCE-deep P3 AP request shapes (019–026). Nullable optionals keep the envelope validation
// in one place (Guards/service tuple errors), mirroring the P2 request records.

// 020/021: capture — identity/dates/currency/coded lines/PO-ref; optional jurisdiction tax
// facts (resolved through the P2 engine, never an assumed rate), reverse-charge switch and
// early-payment discount terms (023 discount column).
public record CaptureSupplierInvoiceRequest(string SupplierId, string SupplierDocumentNo, DateOnly InvoiceDate,
    string Currency, IReadOnlyList<ApInvoiceLineInput> Lines, DateOnly? DueDate = null, string? PoId = null,
    string? TaxCountry = null, Dictionary<string, string>? TaxFacts = null, bool? ReverseCharge = null,
    int? DiscountDays = null, decimal? DiscountPct = null);

public record ApInvoiceLineInput(string ItemSku, string Description, decimal Qty, decimal UnitPrice, string AccountCode);

// 020/Q-F2: two-way match tolerances — configurable per call, house defaults qty 5% / price 2%
public record MatchSupplierInvoiceRequest(decimal? QtyTolerancePct = null, decimal? PriceTolerancePct = null);

// 022: override keeps the duplicate warning (never deleted) and records reason + approver.
public record DuplicateOverrideRequest(string Reason);

// 023: proposal build + the amendment that invalidates/revalidates before approval
public record CreatePaymentProposalRequest(string BankAccount, DateOnly? AsOf = null);
public record AmendPaymentProposalRequest(string? BankAccount = null, string? AddItemInvoiceId = null, string? RemoveInvoiceId = null);

// 025/Q-F4: the provider stub resolves the outcome from this hint when present (screening-
// adapter pattern — real integration swaps the adapter, the state machine stays).
// 024 edge: emergency = true bypasses the above-limit approval gate under ap:override with a
// mandatory reason — recorded on the batch + the outbox for post-event review, never silent.
public record ReleasePaymentProposalRequest(string? ProviderOutcome = null, bool? Emergency = null, string? Reason = null);

// 026: supplier credit/debit linked to its invoice; a tax-treatment override needs an
// ap:override approver (jurisdiction-inconsistent treatment = authorized exception)
public record CreateSupplierAdjustmentRequest(string InvoiceId, SupplierAdjustmentKind Kind, decimal Amount,
    string Reason, string? TaxTreatmentOverride = null);

// 019: supplier tax registration (PROC-owned supplier file, FINANCE-owned subroute)
public record SupplierTaxRegistrationRequest(string JurisdictionCode, string RegistrationNo,
    DateOnly ValidFrom, DateOnly ValidTo);
