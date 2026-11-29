namespace Erp.Api.Dtos;

// task-5 finance requests — validated via Guards in the controller before the service runs.
// Trailing optional parameters keep positional construction compatible with the brief shapes.

public record CreatePeriodRequest(string Name, DateOnly StartDate, DateOnly EndDate);
// WaiveBlockers=true is the 063 AC2 waiver variant: unresolved mandatory close tasks are waived
// (reason mandatory) and retained in close evidence instead of blocking the close.
public record ClosePeriodRequest(string? Reason, bool? WaiveBlockers = null);
public record ReopenPeriodRequest(string Reason);

public record CreateAccountRequest(string Code, string Name, AccountType Type, NormalBalance NormalBalance, bool DirectPostingAllowed);

// Reason is required for Basis Zero/Exempt (032 edge: distinct from an unconfigured rate)
public record CreateTaxCodeRequest(string Code, decimal RatePct, TaxBasis Basis, bool Recoverable, DateOnly EffectiveFrom, DateOnly? EffectiveTo, string? Reason = null);

// Date is the journal's accounting date — the period lock and tax revisions resolve against it.
// Optional trailing (011 source idempotency keys on the whole payload; approval defaults it to
// creation date when absent).
public record CreateJournalRequest(string Memo, IReadOnlyList<JournalLineInput> Lines, DateOnly? Date = null);
// P5: currency (null = functional), the independently-stored transaction amount, and the line's
// dimension assignments — JournalService.Create validates account eligibility (002), currency
// existence/activity + settlement scale (006) and required-dimension coverage (003) per line.
public record JournalLineInput(string AccountCode, string AccountName, decimal Debit, decimal Credit, string? TaxCodeId = null,
    string? Currency = null, decimal? AmountInCurrency = null, Dictionary<string, string>? Dimensions = null);
public record ApproveJournalRequest(string? Reason);

// --- FINANCE-deep P5 foundations (006/007/008/003/016) ---

public record CreateCurrencyRequest(string Code, string Name, int DecimalScale, bool? Active = null);

public record CreateFxRateRequest(string BaseCurrency, string QuoteCurrency, DateOnly RateDate, FxRateType RateType,
    decimal Rate, int? Precision = null, string? Source = null);

// 008 fix round: withdraw a Pending/Approved rate out of the exactly-one window; reason mandatory
public record WithdrawFxRateRequest(string Reason);

public record CreateDimensionSetRequest(string Code, string Name, bool? Required = null);

public record CreateDimensionValueRequest(string SetCode, string Value, DateOnly EffectiveFrom, DateOnly? EffectiveTo = null, bool? Active = null);

// 007: upsert; finance.functional_currency values must cite an active seeded currency
public record UpsertFinanceSettingRequest(string Key, string Value, DateOnly? EffectiveFrom = null);

// 016: void a doc number with a mandatory reason; the sequence never reissues it
public record VoidNumberRequest(string Number, string Reason);

// --- FINANCE-deep P1 (004 calendars, 062/063 close) ---

public record CreateFiscalCalendarRequest(string Name, int Year, string Pattern, DateOnly StartDate);

public record CloseTaskInput(string Title, bool Mandatory, DateOnly? DueDate = null, string? DependsOnTaskId = null);
public record CreateCloseChecklistRequest(string PeriodId, IReadOnlyList<CloseTaskInput> Tasks);
public record AddCloseTaskRequest(string Title, bool Mandatory, DateOnly? DueDate = null, string? DependsOnTaskId = null);

// 062 AC1: completion needs an evidence ref OR an authorized waiver reason — both absent is a 400
public record CompleteCloseTaskRequest(string? EvidenceRef, string? WaiverReason);

// 062 AC3: N/A carries a reason; the row is retained, never silently removed
public record NaCloseTaskRequest(string Reason);

// --- FINANCE-deep P2 tax (033/034/036/039/040/041/042) ---

// 033: minimal jurisdiction registry (Q-F1) — required facts + evidence policy are profile attrs
public record CreateTaxJurisdictionRequest(string Code, string Name, string Country,
    TaxRoundingMethod RoundingMethod = TaxRoundingMethod.HalfUp, string[]? RequiredFacts = null,
    bool? AllowProvisionalEvidence = null);

// 033: an explicit jurisdiction + treatment + rule reference — resolution never falls back
public record CreateTaxProfileRequest(string JurisdictionCode, string Name, TaxTreatment Treatment,
    string TaxCodeCode, decimal? WithholdingRatePct = null);

// 033/034: resolve a transaction's profile from business facts; Zero/Exempt treatments gate on
// evidence (expiry + counterparty scope on the test date) with an explicit provisional-hold path
public record ResolveTaxProfileRequest(string Country, Dictionary<string, string>? Facts = null,
    TaxTreatment? Treatment = null, string? CounterpartyId = null, DateOnly? TestDate = null,
    string? EvidenceRef = null, bool? ProvisionalHold = null);

// 034: certificate registry — expiry/scope validation happens against a transaction at resolve
public record CreateTaxEvidenceRequest(TaxEvidenceKind Kind, string JurisdictionCode, string CounterpartyId,
    string Reason, string EvidenceRef, DateOnly ValidFrom, DateOnly ValidTo);

// 042: a controlled rule change drafted against a code family ({id} anchors the family);
// publication materializes a Version++ revision from EffectiveFrom on approval
public record DraftTaxPublicationRequest(decimal RatePct, TaxBasis Basis, bool Recoverable,
    DateOnly? EffectiveFrom = null, DateOnly? EffectiveTo = null, string? Reason = null);

// 036: a versioned mapping of tax code families to return boxes; direction is output|input
public record TaxReturnBoxInput(string Box, string TaxCodeCode, string Direction);
public record CreateTaxReturnMappingRequest(string JurisdictionCode, IReadOnlyList<TaxReturnBoxInput> Boxes);

public record CreateTaxWorkpaperRequest(string MappingId);

// 039: one recovery decision per posted source line; recoverable + nonrecoverable == source
public record CreateRecoveryClassificationRequest(string JournalId, int LineIndex, decimal RecoverablePct,
    string? Reason = null);

// 040 (Q-F9 ratified): per-transaction withholding compute with certificate gating
public record CreateWithholdingRequest(string PaymentRef, string JurisdictionCode, string CounterpartyId,
    decimal Basis, DateOnly TestDate, string? CertificateRef = null);

// --- FINANCE-deep P4 — AR close (028/029/030/018/012) ---

// 028: correction documents against an issued invoice; reason is the configured correction
// reason (mandatory), amount defaults to the invoice's open amount
public record CreateCreditNoteRequest(string? Reason, decimal? Amount = null);
public record CreateCancellationRequest(string? Reason);

// 029: invoice-targeted allocation; amount is in the RECEIPT currency and defaults to the
// unapplied remainder; 030: on-account application / refund of the unapplied remainder
public record AllocateReceiptRequest(string? InvoiceId, decimal? Amount = null, string? Reason = null);
public record ApplyReceiptRequest(string? Reason, decimal? Amount = null);
public record RefundReceiptRequest(string? Reason, decimal? Amount = null);

// 018: one reconciliation batch attempt per subledger + control account + period
public record CreateGlReconciliationRequest(string? Subledger, string? ControlAccount, string? PeriodId);

// 012: recurring template (lines must balance) + generation windows (yyyy-MM schedule keys)
public record RecurringLineInput(string AccountCode, string AccountName, decimal Debit, decimal Credit,
    Dictionary<string, string>? Dimensions = null);
public record CreateRecurringTemplateRequest(string? Name, string? Memo, IReadOnlyList<RecurringLineInput>? Lines,
    string? StartPeriod);
public record GenerateRecurringRequest(IReadOnlyList<string>? Periods);
