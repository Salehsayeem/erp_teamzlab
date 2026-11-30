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
    decimal Budget, string ManagerId, string Currency, string? CustomerId, string CreatedBy, DateTimeOffset CreatedAt);

public enum ProjectStatus { Planned, Active, OnHold, Closed }
public enum ProjectTaskStatus { Open, Done }

// unchanged from the wip slice: minimal WBS — Open/Done with hours estimate/actual
public record ProjectTask(string Id, string TenantId, string LegalEntityId, string ProjectId, string Name,
    ProjectTaskStatus Status, decimal HoursEstimate, decimal HoursActual);

public enum CasePriority { Low, Medium, High }
public enum CaseStatus { Open, InProgress, Waiting, Resolved, Closed }

// DueAt computed at intake from priority (026, R8d flat hours); BreachState derived on read (037)
public record ServiceCase(string Id, string TenantId, string LegalEntityId, string Title, string Channel,
    string RequesterId, CasePriority Priority, CaseStatus Status, string? AssignedTo, DateTimeOffset DueAt,
    string? ResolutionCode, string? BreachState, string CreatedBy, DateTimeOffset CreatedAt);
