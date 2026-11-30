namespace Erp.Api.Dtos;

// ASSETS request DTOs — validated in the controllers via Guards before the services run
public record CreateAssetRequest(string Tag, string Serial, string Name, string Category, decimal Cost, string LocationId);
public record CapitalizeAssetRequest(string? SourceProjectId, decimal Amount);
// P1 (048 ext): Book is optional — null/absent keeps the landed default (the corporate book)
// so the landed call sites and smoke keep working
public record RunDepreciationRequest(string PeriodId, string? Book = null);
public record TransferAssetRequest(string ToLocationId, DateTimeOffset EffectiveAt);
public record ImpairAssetRequest(decimal Amount, string Reason);
// 055 ext: RetiredOn bounds the retirement date (not before available-for-use, not inside a
// closed period boundary); ProceedsEstimated flags the zero/estimate path — final settlement
// stays pending until a receipt links to the disposal (056 edge)
public record DisposeAssetRequest(decimal Proceeds, string Reason, DateOnly? RetiredOn = null, bool ProceedsEstimated = false);

public record CreateProjectRequest(string Name, decimal Budget, string ManagerId, string? CustomerId);
public record CreateTaskRequest(string Name, decimal HoursEstimate);
public record CompleteTaskRequest(decimal HoursActual);

public record CreateCaseRequest(string Title, string Channel, string RequesterId, CasePriority Priority);
public record AssignCaseRequest(string AssigneeId);
public record TransitionCaseRequest(CaseStatus Status, string? Reason, string? ResolutionCode = null);
public record ResolveCaseRequest(string ResolutionCode);

// --- P1: books & depreciation engine (ERP-ASSETS-042/046/047/049/050) -------------------------

public record CreateAssetBookRequest(string Code, string Name, string Currency, string Basis);
public record AddBookPolicyRequest(string Method, int UsefulLifeMonths, decimal? Rate, decimal? ResidualRate, DateOnly EffectiveFrom);
public record ProposeLifeReassessmentRequest(DateOnly EffectiveFrom, int UsefulLifeMonths, decimal? ResidualRate, string Reason, string? BookCode);
// NOT CreateTaxProfileRequest — FINANCE-deep P2 already owns that name (Dtos/FinanceRequests.cs)
public record CreateAssetTaxProfileRequest(string BookCode, string Jurisdiction, string ProfileVersion, DateOnly EffectiveFrom, DateOnly? EffectiveTo, string? Convention);

// --- P2: capitalization depth, components, counts, timeline (ERP-ASSETS-043/044/045/052/054) ---

// 043: line-level proposal referencing PROC receipt lines by id (Q-A5 — read-only sources);
// 044 ext: exclusive allocations mode splitting the CIP amount across resulting assets.
// Exactly one of lines/allocations — amount-only proposals stay on the landed per-asset route.
public record ProposeAssetCapitalizationRequest(string AssetId, string? SourceProjectId,
    List<CapitalizationLineRequest>? Lines, List<CapitalizationAllocationRequest>? Allocations);
public record CapitalizationLineRequest(string ReceiptLineId, bool Included, decimal Amount, string? Reason);
public record CapitalizationAllocationRequest(string AssetId, decimal Amount, decimal ResidualRate);

public record AddComponentRequest(string ComponentAssetId);

public record CreateCountCampaignRequest(string Name, DateOnly SnapshotDate, string? LocationId);
public record RecordCountScanRequest(string AssetId, string? CountedLocationId, string? Note);

public record CreateTimelineLinkRequest(string SourceId, string Treatment, string? CapitalizationEventId, string? Reason);
public record UnlinkTimelineLinkRequest(string Reason);

// --- ASSETS-deep P3 (051/053/055/056/057/058/059) ---------------------------------------------
// landed disposal request extended ADDITIVELY (055 ext): the retirement date bounds and the
// unknown-proceeds estimate flag — existing two-field call sites/bindings compile unchanged
public record ProposeRevaluationRequest(string? BookCode, decimal AdjustmentAmount, string EvidenceRef, string Reason, string? ReversalOfRevaluationId);

public record CreateDisposalHandoffRequest(string AssetId, string DisposalEventId, string ExternalTransactionId,
    string? CorrelationId, string? ReceiptRef, List<DisposalHandoffLineRequest>? Lines);
public record DisposalHandoffLineRequest(string AccountCode, string AccountName, decimal Debit, decimal Credit);
public record LinkHandoffReceiptRequest(string ReceiptRef);

// LeaseLiability/LeaseTermMonths exist ONLY so the module can REFUSE them (057 AC3) — a payload
// carrying either is measurement the fixed-asset module must never derive.
public record CreateAssetLeaseRequest(string AssetId, string ContractRef, string? Lessor, DateOnly StartDate,
    DateOnly? EndDate, DateOnly EffectiveDate, string? BookCode, string SourceVersion,
    decimal? LeaseLiability = null, int? LeaseTermMonths = null);

public record CreateInsurancePolicyRequest(string AssetId, string PolicyNumber, string Provider,
    decimal InsuredValue, DateOnly ValuationDate, DateOnly EffectiveFrom, DateOnly? EffectiveTo,
    string? CoverageScope, string? EvidenceRef);

public record CreateRegisterReconciliationRequest(string PeriodId, string? BookCode);
