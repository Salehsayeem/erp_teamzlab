namespace Erp.Api;

// ASSETS-deep P6 — service backbone records + enums (ERP-ASSETS-021/022/025/026/027/028/029/030/033/037)
// — EF-mappable: every table carries tenant_id + legal_entity_id, records stay positional.
// JSON-shaped list/dictionary columns (channels, intervals, targets, skills, history…) convert
// to text/jsonb via HasConversion in ErpDbContext.ConfigureServiceBackbone (Population precedent).

public enum OfferingStatus { Active, Retired }
public enum WorkOrderStatus { Open, Completed }
public enum TaxonomyCodeKind { Diagnosis, Cause, Action, Resolution }

// --- 021: versioned service catalog -----------------------------------------------------------
// A catalog row is ONE version of an offering (code+version identity). Retired rows stay
// queryable (history) but resolve() only ever returns Active rows inside their window.
public record ServiceOffering(string Id, string TenantId, string LegalEntityId, string Code, string Name,
    int Version, string Category, List<string> Channels, string DefaultPriority,
    OfferingStatus Status, DateTimeOffset EffectiveFrom, DateTimeOffset? EffectiveTo,
    string CreatedBy, DateTimeOffset CreatedAt);

// --- 022: customer installed-base asset -------------------------------------------------------
// SerialScope pins the uniqueness scope the record was registered under ("entity"|"tenant"|
// "account"); HistoryJson is the effective-dated status/location trail with prior values.
public record InstalledBaseAsset(string Id, string TenantId, string LegalEntityId, string AccountId,
    string Serial, string Tag, string Model, string? LocationId, string Status, string SerialScope,
    string HistoryJson, string CreatedBy, DateTimeOffset CreatedAt);

// --- 025: entitlement rules + determinations --------------------------------------------------
// Precedence: LOWER number wins (the configured precedence rule); equal lowest among active
// matches is an AMBIGUOUS_COVERAGE exception, never a silent pick. Null rule dimension = wildcard.
public record EntitlementRule(string Id, string TenantId, string LegalEntityId, string ContractId,
    int ContractVersion, string? AccountId, string? AssetTag, string? OfferingCode, string? Geography,
    int Precedence, DateTimeOffset EffectiveFrom, DateTimeOffset? EffectiveTo,
    string CreatedBy, DateTimeOffset CreatedAt);

// One persisted determination (AC3): matched inputs + reason code + the reported selection.
public record EntitlementResult(string Id, string TenantId, string LegalEntityId, string AccountId,
    string InputsJson, string Coverage, string ReasonCode, string? SelectedContractId,
    int? SelectedContractVersion, string MatchedRuleIdsJson, bool ExcludedFromCoveredBilling,
    string DeterminedBy, DateTimeOffset DeterminedAt);

// --- 026/027: SLA calendars, instances, pauses ------------------------------------------------
// Intervals/Targets/Holidays are JSON columns. Intervals with end <= start are OVERNIGHT
// (spill into the next day). Version stamps the target-rule inputs an instance was computed
// with (AC2). The landed flat priority→hours SlaWindow stays the fallback when no instance exists.
public record SlaCalendar(string Id, string TenantId, string LegalEntityId, string Code, string Name,
    string TimeZone, string IntervalsJson, string HolidaysJson, string TargetsJson, int Version,
    string CreatedBy, DateTimeOffset CreatedAt);

public record SlaCalendarInstance(string Id, string TenantId, string LegalEntityId, string CaseId,
    string Clock, string CalendarId, int TargetRuleVersion, string InputsJson, DateTimeOffset StartedAt,
    DateTimeOffset DueAt, string CreatedBy, DateTimeOffset CreatedAt);

// One bounded pause interval: ResumedAt null = clock currently paused (one open interval per
// case+clock is the AC1 bound — enforced in the service, unique open interval is race-guarded
// by the non-overlap pre-check inside the idempotency transaction).
public record SlaPause(string Id, string TenantId, string LegalEntityId, string CaseId, string Clock,
    string Reason, DateTimeOffset StartedAt, DateTimeOffset? ResumedAt, string PausedBy,
    string? ResumedBy, string CreatedBy, DateTimeOffset CreatedAt);

// --- 028: ruleset routing ---------------------------------------------------------------------
// The ruleset rides the route row (RulesetJson) so outcomes stay explainable and reproducible;
// a no-match routes to the configured exception queue naming the missing dimension.
public record ServiceRoute(string Id, string TenantId, string LegalEntityId, string CaseId,
    string RulesetId, string RulesetJson, string QueueId, string? RuleId, string? MissingDimension,
    string RoutedBy, DateTimeOffset RoutedAt, string? ReassignedToQueue, string? ReassignedBy,
    DateTimeOffset? ReassignedAt, string? ReassignReason);

// --- 029: case-linked work orders -------------------------------------------------------------
// Unique (case, sourceLink) is the conversion-idempotency guard: a retried conversion returns
// the EXISTING row. Requires* flags configure the mandatory completion evidence; completion
// flips Status (EF concurrency token — closure right is swo:approve, creation is swo:write).
public record WorkOrder(string Id, string TenantId, string LegalEntityId, string CaseId,
    string SourceLink, string Title, string? RequestedWork, string? LocationId,
    bool RequiresLabor, bool RequiresParts, bool RequiresInspection, bool RequiresEvidence,
    WorkOrderStatus Status, string? DiagnosisCode, string? CompletedBy, DateTimeOffset? CompletedAt,
    string? CompletionJson, string CreatedBy, DateTimeOffset CreatedAt);

// --- 030: technician capacity config + appointments ------------------------------------------
// The profile is the capacity/skill configuration the dispatch checks against (card 030
// "respecting shift, skill, travel-zone, and capacity configuration"); technicians are PEOPLE
// workers consumed by id (P7 binds the labor lines). Reschedules stamp the prior window.
public record TechnicianProfile(string TechnicianId, string TenantId, string LegalEntityId,
    List<string> Skills, int MaxConcurrent, string UnavailabilityJson, string CreatedBy, DateTimeOffset CreatedAt);

public record TechnicianAppointment(string Id, string TenantId, string LegalEntityId, string WorkOrderId,
    string TechnicianId, string RequiredSkillsJson, DateTimeOffset WindowStart, DateTimeOffset WindowEnd,
    DateTimeOffset? PreviousStart, DateTimeOffset? PreviousEnd, string CreatedBy, DateTimeOffset CreatedAt);

// --- 033: diagnosis/resolution taxonomy -------------------------------------------------------
// Inactive codes are historical-only: stored resolutions keep them, new selections are rejected.
public record ServiceTaxonomyCode(string Id, string TenantId, string LegalEntityId, string Code,
    TaxonomyCodeKind Kind, string? Description, bool Active, string CreatedBy, DateTimeOffset CreatedAt);

// --- 037: escalations -------------------------------------------------------------------------
// Unique (case, stepId) caps ONE escalation event per step; only Fired rows are terminal —
// NotCrossed/RetainedClosedCase rows re-evaluate on later calls and flip in place on a crossing.
// Notification rides the outbox; attempts/outcome are recorded on the row.
public record ServiceEscalation(string Id, string TenantId, string LegalEntityId, string CaseId,
    string StepId, int RuleVersion, decimal ThresholdHours, bool Fired, string Outcome,
    DateTimeOffset? FiredAt, string? FiredBy, int NotificationAttempts, string CreatedBy, DateTimeOffset CreatedAt);

// JSON column shapes (serialized with default options into text columns)
public record SlaInterval(int[] Days, string Start, string End);
public record UnavailableWindow(DateTimeOffset Start, DateTimeOffset End);
public record IbaHistoryEntry(DateTimeOffset At, string Status, string? LocationId,
    string PriorStatus, string? PriorLocationId);
