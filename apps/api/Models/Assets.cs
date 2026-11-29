namespace Erp.Api;

// ASSETS domain records + enums (ERP-ASSETS-001/003/019/023/024/026/037/041/043/044/046-048/051/053/055/056)
// — EF-mappable: every table carries tenant_id + legal_entity_id, records stay positional.

public enum AssetStatus { Cip, Draft, Active, Disposed }

// AccumulatedDepreciation carries depreciation AND approved impairment (R-T4k: impairment posts
// Cr 1500 Accumulated Depreciation, not Cr 1600) so bookValue = Cost − AccumulatedDepreciation
// and the disposal's Dr 1500 write-off cancels both exactly
public record FixedAsset(string Id, string TenantId, string LegalEntityId, string Tag, string Serial,
    string Name, string Category, decimal Cost, decimal AccumulatedDepreciation, string LocationId,
    AssetStatus Status, string? SourceProjectId, DateTimeOffset? InServiceDate, string CreatedBy, DateTimeOffset CreatedAt);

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
