namespace Erp.Api;

// ASSETS domain records + enums (ERP-ASSETS-001/003/019/023/024/026/037/041/043/044/046-048/051/053/055/056)
// — EF-mappable: every table carries tenant_id + legal_entity_id, records stay positional.

public enum AssetStatus { Cip, Draft, Active, Disposed }

// AccumulatedDepreciation carries depreciation AND approved impairment (R-T4k: impairment posts
// Cr 1500 Accumulated Depreciation, not Cr 1600) so bookValue = Cost − AccumulatedDepreciation
// and the disposal's Dr 1500 write-off cancels both exactly
public record FixedAsset(string Id, string TenantId, string LegalEntityId, string Tag, string Serial,
    string Name, string Category, decimal Cost, decimal AccumulatedDepreciation, string LocationId,
    AssetStatus Status, string? SourceProjectId, DateTimeOffset? InServiceDate, string CreatedBy, DateTimeOffset CreatedAt,
    bool SettlementPending = false); // 055 ext: retirement approved on estimated/unknown proceeds — cleared when the receipt links

// one history row per asset state change (051 AC1/AC3, 053 AC3); JournalId "" = proposal not yet
// approved — the linked journal id is stamped on approval, which is what makes the event "Posted"
public record AssetEvent(string Id, string TenantId, string LegalEntityId, string AssetId, string EventType,
    decimal Amount, string JournalId, string ActorId, DateTimeOffset At,
    string? FromLocationId = null, string? ToLocationId = null);

// monthly straight-line run over the whole register (048): the Idempotency-Key of the posting
// request IS the run id — a retried run id cannot post duplicate journals. P1: runs post PER
// BOOK (042/048 ext) — BookId is the run↔journal↔book reconciliation key.
public record DepreciationRun(string Id, string TenantId, string LegalEntityId, string PeriodId,
    decimal TotalAmount, string JournalId, string CreatedBy, DateTimeOffset CreatedAt, string BookId);

// --- P1: books & depreciation engine (ERP-ASSETS-042/046/047/049/050) -------------------------

public enum DepreciationMethod { StraightLine, ReducingBalance }
public enum ReassessmentStatus { Pending, Approved }

// A book is a separate value holder (042 AC1/AC2): corporate-basis books cover every active
// asset with the register's landed values; tax-basis books cover only assets carrying an
// active tax profile (050 — never a silent corporate substitution). Basis is "corporate"| "tax"
// (Q-A1 ruling: two books max, corporate + tax).
public record AssetBook(string Id, string TenantId, string LegalEntityId, string Code, string Name,
    string Currency, string Basis, string CreatedBy, DateTimeOffset CreatedAt);

// Effective-dated method policy per book (046): append-only versions — a new version is
// prospective, posted schedule history keeps its version. Rate is the reducing-balance monthly
// fraction (0 for straight line); ResidualRate is a fraction of cost. Composite natural key.
public record AssetBookPolicy(string TenantId, string LegalEntityId, string BookId, DateOnly EffectiveFrom,
    DepreciationMethod Method, int UsefulLifeMonths, decimal Rate, decimal ResidualRate);

// One planned/posted depreciation line per asset+book+period (047 AC2): carries the basis
// inputs, the method version that produced it and the period. JournalId null = planned;
// the run stamps the posting journal id, which freezes the line (posted history immutable).
public record DepreciationSchedule(string Id, string TenantId, string LegalEntityId, string AssetId,
    string BookId, string PeriodId, DateOnly PeriodStart, decimal Basis, string MethodVersion,
    decimal Amount, string? JournalId, DateTimeOffset CreatedAt);

// Effective-dated life/residual reassessment (049): approval recalculates FUTURE periods only
// from its effective month; the prior assumptions are stored for the variance view (049 AC3).
public record AssetLifeReassessment(string Id, string TenantId, string LegalEntityId, string AssetId,
    string BookId, DateOnly EffectiveFrom, int NewUsefulLifeMonths, decimal NewResidualRate, string Reason,
    ReassessmentStatus Status, string ProposedBy, DateTimeOffset ProposedAt, string? ApprovedBy,
    DateTimeOffset? ApprovedAt, int PriorUsefulLifeMonths, decimal PriorResidualRate);

// Jurisdiction/profile metadata for a tax book (050): tax schedules name it; a missing or
// expired profile blocks tax processing (validation error), never a corporate substitution.
public record AssetTaxProfile(string Id, string TenantId, string LegalEntityId, string AssetId, string BookId,
    string Jurisdiction, string ProfileVersion, string Convention, DateOnly EffectiveFrom, DateOnly? EffectiveTo,
    string CreatedBy, DateTimeOffset CreatedAt);

// --- P2: capitalization depth, components, counts, timeline (ERP-ASSETS-043/044/045/052/054) ---

// Source-line traceability for a capitalization proposal (043 AC2): each line names a PROC
// receipt (read-only by id — ruling Q-A5, no auto-drafted assets) as included or excluded with
// the reason. The partial unique index over INCLUDED receipt lines is the 043 AC3 guarantee —
// the same source line can never fund a second addition.
public record AssetCapitalizationLine(string Id, string TenantId, string LegalEntityId, string AssetId,
    string EventId, string ReceiptLineId, bool Included, decimal Amount, string Reason,
    string CreatedBy, DateTimeOffset CreatedAt);

// One share of a multi-asset CIP settlement (044 AC1): the allocations of an approved
// settlement sum EXACTLY to the CIP amount, each carrying its explicit residual policy; the
// approval stamps the in-service date and resulting asset ids (044 AC2).
public record AssetCapitalizationAllocation(string Id, string TenantId, string LegalEntityId, string EventId,
    string AssetId, decimal Amount, decimal ResidualRate, string CreatedBy, DateTimeOffset CreatedAt);

// Parent/component structure (045): components are themselves register assets; the link is
// never deleted so link history survives replacements.
public record AssetComponent(string Id, string TenantId, string LegalEntityId, string ParentAssetId,
    string ComponentAssetId, string CreatedBy, DateTimeOffset CreatedAt);

public enum CountCampaignStatus { Open, Proposed, Approved }

// Physical verification campaign (052 AC1): the population is snapshotted at creation (json
// array of asset ids) so later register changes never silently move the goalposts. ReconJson
// holds the proposed master changes / investigation cases — proposals only, never applied.
public record AssetCountCampaign(string Id, string TenantId, string LegalEntityId, string Name,
    string? LocationId, DateOnly SnapshotDate, List<string> Population, CountCampaignStatus Status,
    int DuplicateScans, string? ReconJson, string? ProposedBy, DateTimeOffset? ProposedAt,
    string? ApprovedBy, DateTimeOffset? ApprovedAt, string CreatedBy, DateTimeOffset CreatedAt);

// One scan within a campaign (052 AC2): UNIQUE (campaign, asset) — a second scan of the same
// tag is answered with duplicate=true and never inserts a second row.
public record AssetCountScan(string Id, string TenantId, string LegalEntityId, string CampaignId,
    string AssetId, string? CountedLocationId, string? Note, string ScannedBy, DateTimeOffset At);

public enum TimelineLinkTreatment { Repair, Capitalize }

// Maintenance-history link (054): an MF7 feed row attached to the asset as Repair (expense)
// or Capitalize (referencing an APPROVED capitalization event — the authorization anchor).
// Unlink is a dated correction stamped on the row; the row is never deleted (054 AC3).
public record AssetTimelineLink(string Id, string TenantId, string LegalEntityId, string AssetId,
    string MaintenanceEventId, TimelineLinkTreatment Treatment, string? CapitalizationEventId,
    string? Reason, DateTimeOffset? UnlinkedAt, string? UnlinkedBy, string? UnlinkReason,
    string CreatedBy, DateTimeOffset CreatedAt);

// P4 002ext: the lifecycle adds Completed before the gated closure; the additive trailing
// columns are the 019ext closure/waiver/reopen stamps — reopening never erases closure data
// --- P3: asset events depth (ERP-ASSETS-051/053/055/056/057/058/059) ---------------------------

public enum AssetRevaluationStatus { Pending, Approved }

// Book-specific revaluation (053): evidence-gated, preview carried (prior + adjustment =
// resulting), posted events immutable — a correction is a NEW linked reversal (ReversalOfId)
// whose adjustment pairs the target exactly. JournalId "" = pending; approval stamps it, and
// the status column is the maker-checker token (stale second approval matches zero rows).
public record AssetRevaluation(string Id, string TenantId, string LegalEntityId, string AssetId,
    string BookId, decimal AdjustmentAmount, string EvidenceRef, string Reason,
    AssetRevaluationStatus Status, string JournalId, string ProposedBy, DateTimeOffset ProposedAt,
    string? ApprovedBy, DateTimeOffset? ApprovedAt, string? ReversalOfId);

public enum DisposalHandoffStatus { Acknowledged, Exception }

// External disposal handoff (056): replay-safe by external transaction id (unique per
// tenant+entity — the index is the guard, the pre-check names the collision); payload hash +
// correlation id retained; a later receipt links to the SAME disposal without reposting.
public record AssetDisposalHandoff(string Id, string TenantId, string LegalEntityId,
    string ExternalTransactionId, string AssetId, string DisposalEventId, decimal Proceeds,
    decimal CarryingValue, string JournalId, DisposalHandoffStatus Status, string PayloadHash,
    string? CorrelationId, string? ReceiptRef, string CreatedBy, DateTimeOffset CreatedAt);

// Exception-queue row (056 AC2): an unbalanced/unmapped candidate lands here with its reason —
// never silently dropped, never posted.
public record AssetDisposalHandoffException(string Id, string TenantId, string LegalEntityId,
    string HandoffId, string ReasonCode, string Detail, string CreatedBy, DateTimeOffset CreatedAt);

// Lease fact row (057): reference data ONLY — the module never derives lease liability or term
// (057 AC3); measurement stays with the lease/accounting policy component. The import validates
// contract/asset/book/effective date/source version.
public record AssetLease(string Id, string TenantId, string LegalEntityId, string AssetId,
    string ContractRef, string? Lessor, DateOnly StartDate, DateOnly? EndDate, DateOnly EffectiveDate,
    string BookId, string SourceVersion, string CreatedBy, DateTimeOffset CreatedAt);

// Insurance policy version (058): append-only effective-dated facts — coverage is NEVER a book
// value input; an update creates a NEW row and prior rows keep their values + evidence.
public record AssetInsurancePolicy(string Id, string TenantId, string LegalEntityId, string AssetId,
    string PolicyNumber, string Provider, decimal InsuredValue, DateOnly ValuationDate,
    string? CoverageScope, string? EvidenceRef, DateOnly EffectiveFrom, DateOnly? EffectiveTo,
    string CreatedBy, DateTimeOffset CreatedAt);

public enum RegisterReconStatus { Provisional, Completed }

// Register-vs-GL reconciliation (059): register-minus-ledger variance per entity+book+period
// with drill-down rows in the snapshot; GL period not final → provisional and final sign-off
// blocked; a non-zero variance blocks sign-off; completion stores preparer/reviewer/snapshot id.
public record AssetRegisterReconciliation(string Id, string TenantId, string LegalEntityId,
    string BookId, string PeriodId, RegisterReconStatus Status, decimal RegisterCost,
    decimal RegisterAccumulated, decimal LedgerCost, decimal LedgerAccumulated, decimal Variance,
    int UnpostedCount, int RejectedCount, int OutOfBalanceCount, string SnapshotId, string SnapshotJson,
    string PreparedBy, DateTimeOffset PreparedAt, string? ReviewedBy, DateTimeOffset? ReviewedAt,
    string CreatedBy, DateTimeOffset CreatedAt);

public record Project(string Id, string TenantId, string LegalEntityId, string Name, ProjectStatus Status,
    decimal Budget, string ManagerId, string Currency, string? CustomerId, string CreatedBy, DateTimeOffset CreatedAt,
    string? ClosedBy = null, DateTimeOffset? ClosedAt = null, string? ReopenedBy = null,
    DateTimeOffset? ReopenedAt = null, string? ReopenReason = null, string? ClosureWaiverReason = null,
    string? ClosureWaiverBy = null, DateTimeOffset? ClosureWaiverExpiresAt = null);

public enum ProjectStatus { Planned, Active, OnHold, Closed, Completed }
public enum ProjectTaskStatus { Open, Done }

// unchanged from the wip slice: minimal WBS — Open/Done with hours estimate/actual.
// P4 003ext: the additive WbsGroupId classifies the task into its single-level WBS group.
public record ProjectTask(string Id, string TenantId, string LegalEntityId, string ProjectId, string Name,
    ProjectTaskStatus Status, decimal HoursEstimate, decimal HoursActual, string? WbsGroupId = null);

// --- P4: project cost control (ERP-ASSETS-002ext/003ext/005..014/019ext) -----------------------
// Prefixes pwg/pbs/pjbl/pas/pte/pts/pex/pcmt/pac/pcr are grep-verified free of the landed doc_
// registry (ErpDbContext.cs); the budget identity (013 AC1) lives on the line's consumed columns,
// which carry EF concurrency tokens so concurrent consumption cannot double-spend.

public enum ProjectWbsStatus { Active, Retired }

// single-level WBS group (Q-A6 ruling): rollup = Σ its child tasks; no n-ary tree
public record ProjectWbsGroup(string Id, string TenantId, string LegalEntityId, string ProjectId,
    string Code, string Name, decimal BudgetAmount, ProjectWbsStatus Status,
    string CreatedBy, DateTimeOffset CreatedAt);

public enum BaselineStatus { Pending, Approved }

// immutable numbered snapshot (005): post-baseline changes are variance, never overwrites
public record ProjectBaseline(string Id, string TenantId, string LegalEntityId, string ProjectId,
    int Version, DateOnly EffectiveDate, decimal BudgetAmount, DateOnly? FinishDate, string? ScopeNote,
    BaselineStatus Status, string ProposedBy, DateTimeOffset ProposedAt, string? ApprovedBy,
    DateTimeOffset? ApprovedAt, string CreatedBy, DateTimeOffset CreatedAt);

public enum OverLimitPolicy { Block, Warn, Approve }

// budget control at project+category+period (Q-A6); the consumed columns are the concurrency
// tokens that make the available identity race-safe
public record ProjectBudgetLine(string Id, string TenantId, string LegalEntityId, string ProjectId,
    string Category, string PeriodId, DateOnly PeriodStart, DateOnly PeriodEnd, string Currency,
    decimal Amount, decimal ConsumedActuals, decimal ConsumedCommitments, OverLimitPolicy OverLimitPolicy,
    string CreatedBy, DateTimeOffset CreatedAt);

// 007: role/skill demand stands alone (WorkerId null = unfilled); capacity is normalized %
public record ProjectAssignment(string Id, string TenantId, string LegalEntityId, string ProjectId,
    string? WorkerId, string? RoleDemand, decimal CapacityPercent, DateOnly FromDate, DateOnly ToDate,
    string CreatedBy, DateTimeOffset CreatedAt);

// Q-A4: ASSETS-owned project time capture consuming PEOPLE workers — payroll time untouched.
// P5: the billable flag persists additively (P4 echoed it response-only) — the 016 run selects
// billable approved lines; existing rows read false (exclude-nonbillable is the safe default).
public record ProjectTimeEntry(string Id, string TenantId, string LegalEntityId, string ProjectId,
    string? TaskId, string WorkerId, DateOnly WorkDate, decimal EnteredHours, decimal? ApprovedHours,
    string? TimesheetId, bool Billable, string CreatedBy, DateTimeOffset CreatedAt);

public enum TimesheetStatus { Draft, Submitted, Approved, Returned }

// 009: period-based sheet grouping time entries; submission freezes the submitted lines
public record ProjectTimesheet(string Id, string TenantId, string LegalEntityId, string ProjectId,
    string WorkerId, DateOnly PeriodStart, DateOnly PeriodEnd, TimesheetStatus Status,
    string? SubmittedBy, DateTimeOffset? SubmittedAt, string? ApprovedBy, DateTimeOffset? ApprovedAt,
    string? ReturnedBy, DateTimeOffset? ReturnedAt, string? ReturnReason,
    string CreatedBy, DateTimeOffset CreatedAt);

// 010: original receipt currency + functional amount with the FX resolver's rate reference
public record ProjectExpense(string Id, string TenantId, string LegalEntityId, string ProjectId,
    string Category, DateOnly ExpenseDate, decimal OriginalAmount, string Currency,
    decimal FunctionalAmount, string FunctionalCurrency, string? FxRateRef, DateOnly? FxRateDate,
    bool Reimbursable, bool Billable, string? AttachmentRef, string? WaiverReason, string? WaivedBy,
    DateTimeOffset? WaivedAt, string CreatedBy, DateTimeOffset CreatedAt);

public enum CommitmentStatus { Open, Amended, Released, Pending }

// 011: once per (source id, version); amendments keep the former value on the row
public record ProjectCommitment(string Id, string TenantId, string LegalEntityId, string ProjectId,
    string SourceSystemId, int SourceVersion, string SourceType, string Category, string PeriodId,
    decimal OpenAmount, decimal PriorAmount, int PriorVersion, CommitmentStatus Status,
    string CreatedBy, DateTimeOffset CreatedAt);

public enum ActualStatus { Posted, Reversed, Pending }

// 012: idempotent by source key, immutable, corrected only by a linked reversal; a
// closed-period correction routes to the current open period (dated today)
public record ProjectActual(string Id, string TenantId, string LegalEntityId, string ProjectId,
    string SourceKey, string Category, string PeriodId, DateOnly AccountingDate, decimal Amount,
    string? ReversalOfId, ActualStatus Status, string CreatedBy, DateTimeOffset CreatedAt);

public enum ChangeRequestStatus { Pending, Approved, Rejected }

// 014: non-effective until the maker-checked decision; rejection keeps the rationale
public record ProjectChangeRequest(string Id, string TenantId, string LegalEntityId, string ProjectId,
    string Title, string? ScopeImpact, decimal BudgetImpact, DateOnly? RequestedEffectiveDate,
    DateOnly? EffectiveDate, ChangeRequestStatus Status, string? RejectionRationale,
    string ProposedBy, DateTimeOffset ProposedAt, string? ApprovedBy, DateTimeOffset? ApprovedAt,
    string CreatedBy, DateTimeOffset CreatedAt);

// --- P5: project billing & revenue handoff (ERP-ASSETS-015/016/017/020) ------------------------
// Prefixes pms/pbr/prc/tbr/tcl/rrb/pcc are grep-verified free of the landed doc_ registry
// (tcl NOT tmc — that one is taken by MFG counters). Q-A3: ASSETS prepares candidates only —
// nothing here posts an invoice document or a journal (FINANCE/SALES own those).

public enum MilestoneStatus { Pending, InvoiceEligible, EvidenceRevoked }

// 015: billable milestone with contract reference, amount/percentage, acceptance evidence and
// due rule. Invoice-eligibility requires evidence + a maker-checked approval; revocation never
// deletes a released billing request — the row survives and the milestone flips to
// EvidenceRevoked (the correction workflow rides audit, never deletion).
public record ProjectMilestone(string Id, string TenantId, string LegalEntityId, string ProjectId,
    string ContractVersion, string Name, decimal? Amount, decimal? Percentage, string DueRule,
    MilestoneStatus Status, string? EvidenceType, string? EvidenceRef, DateOnly? EvidencedAt,
    string? EvidenceRevokedBy, DateTimeOffset? EvidenceRevokedAt, string? EvidenceRevokedReason,
    string? ApprovedBy, DateTimeOffset? ApprovedAt, string CreatedBy, DateTimeOffset CreatedAt);

// 015 AC2: at most one request per milestone × contract version (unique index is the guard)
public record ProjectBillingRequest(string Id, string TenantId, string LegalEntityId, string ProjectId,
    string MilestoneId, string ContractVersion, decimal Amount, string Currency,
    string RequestedBy, DateTimeOffset RequestedAt);

// 016: effective-dated rate card; resolution by contract/role/service date with explicit
// precedence — an ambiguity on a service date rejects resolution (fail-closed)
public record ProjectRateCard(string Id, string TenantId, string LegalEntityId, string ProjectId,
    string ContractVersion, string Role, decimal Rate, string Currency,
    DateOnly EffectiveFrom, DateOnly? EffectiveTo, int Precedence,
    string CreatedBy, DateTimeOffset CreatedAt);

public enum ChargeSourceType { Time, Expense }

// 016: T&M billing run header — cap applied over the contract period, balance reported
public record TmBillingRun(string Id, string TenantId, string LegalEntityId, string ProjectId,
    string ContractVersion, DateOnly PeriodStart, DateOnly PeriodEnd, decimal? CapAmount,
    decimal AppliedAmount, decimal? CapBalance, string CreatedBy, DateTimeOffset CreatedAt);

// 016 AC3: every charge line links its source time/expense + rate version; the unique source
// index makes a source row chargeable at most once across runs
public record TmChargeLine(string Id, string TenantId, string LegalEntityId, string ProjectId,
    string RunId, ChargeSourceType SourceType, string SourceId, DateOnly ServiceDate,
    string? RateCardId, decimal? Rate, decimal Quantity, decimal Amount, string Currency,
    string CreatedBy, DateTimeOffset CreatedAt);

// 017: revrec export batch — acknowledged events persist (JSON) so a replay yields the SAME
// ids; exclusions persist with machine-readable reason codes. No accounting conclusion is
// derived here — this is the interface payload, not a journal.
public record RevrecBatch(string Id, string TenantId, string LegalEntityId, string ProjectId,
    string BatchKey, string? ContractVersion, DateOnly? PeriodStart, DateOnly? PeriodEnd,
    string EventsJson, string ExcludedJson, string CreatedBy, DateTimeOffset CreatedAt);

public enum ConversionReason { Initial, Revaluation, Restatement }

// 020: currency conversion lineage — source/target amounts + the FINANCE resolver's rate
// reference/date; revaluation or restatement always writes a NEW linked record, never
// overwrites the booked source conversion
public record ProjectCurrencyConversion(string Id, string TenantId, string LegalEntityId, string ProjectId,
    DateOnly ConversionDate, decimal SourceAmount, string SourceCurrency,
    decimal TargetAmount, string TargetCurrency, string? RateRef, DateOnly? RateDate,
    ConversionReason Reason, string? RevaluationOfId,
    string CreatedBy, DateTimeOffset CreatedAt);

public enum CasePriority { Low, Medium, High }
public enum CaseStatus { Open, InProgress, Waiting, Resolved, Closed }

// DueAt computed at intake from priority (026, R8d flat hours); BreachState derived on read (037)
public record ServiceCase(string Id, string TenantId, string LegalEntityId, string Title, string Channel,
    string RequesterId, CasePriority Priority, CaseStatus Status, string? AssignedTo, DateTimeOffset DueAt,
    string? ResolutionCode, string? BreachState, string CreatedBy, DateTimeOffset CreatedAt);
