namespace Erp.Api;

// ASSETS-deep P7 — field-ops records + enums (ERP-ASSETS-031/032/034/035/036/038/039/040/066min)
// — EF-mappable: every table carries tenant_id + legal_entity_id, records stay positional.
// List-valued JSON columns convert via HasConversion in ErpDbContext.ConfigureServiceFieldOps.

public enum WoPartTxKind { Reserve, Issue, Return }
public enum WoPartTxStatus { Reserved, Issued, Returned, Released, Expired }
public enum WoLineStatus { Submitted, Approved, Rejected }
public enum NoteVisibility { Internal, CustomerVisible }
public enum FieldSyncBatchStatus { Committed, Partial }
public enum ChargeClassification { Covered, Warranty, NoCharge, Billable }
public enum EvidenceMethod { Signature, Photo, Verbal, Exception }
public enum PmPlanKind { Calendar, Meter }
public enum PmRolloverPolicy { None, AtRollover }
public enum PmGenerationStatus { Generated, FlaggedReview }

// --- 031: part reservations/issues/returns ---------------------------------------------------
// The INVENTORY-owned stock ledger stays the single quantity authority — this table only
// carries the WO-side transactions; issues/returns move stock through the inventory
// repository and record the movement reference for reconciliation (AC2).
public record WoPartTransaction(string Id, string TenantId, string LegalEntityId, string WorkOrderId,
    WoPartTxKind Kind, string ItemSku, string LocationId, decimal Qty, WoPartTxStatus Status,
    string? ReservationId, string? MovementRef, DateTimeOffset? ReservedUntil, string? PolicyNote,
    string CreatedBy, DateTimeOffset CreatedAt);

// --- 032: labor + expense capture -------------------------------------------------------------
// StartAt/EndAt keep their submitted offsets (cross-timezone shifts never silently rebase).
// Status is the EF concurrency token behind approval (the approver never edits source values).
public record WoLaborLine(string Id, string TenantId, string LegalEntityId, string WorkOrderId,
    string TechnicianId, DateTimeOffset StartAt, DateTimeOffset EndAt, bool ExceptionFlag,
    string? ExceptionReason, WoLineStatus Status, string? CostCategory, string? ChargeCategory,
    string? ApprovedBy, DateTimeOffset? ApprovedAt, string CreatedBy, DateTimeOffset CreatedAt);

public record WoExpenseLine(string Id, string TenantId, string LegalEntityId, string WorkOrderId,
    string TechnicianId, string Category, decimal Amount, bool Billable, WoLineStatus Status,
    string? ChargeCategory, string? ApprovedBy, DateTimeOffset? ApprovedAt,
    string CreatedBy, DateTimeOffset CreatedAt);

// --- 034: customer-visible vs internal notes (+ 066 minimal checksum) -------------------------
// Visibility flips stamp who/when; reads filter server-side (internal-only rows never leave
// the service for callers without the approval-class right). AttachmentChecksum is the 066
// minimal: checksum-linked evidence only, no binary storage.
public record ServiceCaseNote(string Id, string TenantId, string LegalEntityId, string CaseId,
    string Body, NoteVisibility Visibility, string? AttachmentChecksum,
    string? VisibilityChangedBy, DateTimeOffset? VisibilityChangedAt,
    string CreatedBy, DateTimeOffset CreatedAt);

// --- 035: notification log + per-recipient preferences ----------------------------------------
// Every send stores template version/recipient/language/event/result/correlation id (AC1);
// fallback language carries fallbackUsed=true (AC2); opt-out blocks non-mandatory sends (AC3).
public record ServiceNotificationLog(string Id, string TenantId, string LegalEntityId, string CaseId,
    string RecipientId, string Event, string TemplateId, int TemplateVersion, string Language,
    string Channel, bool Mandatory, string Result, bool FallbackUsed, string CorrelationId,
    string? DecisionReason, DateTimeOffset SentAt, string CreatedBy);

// Natural key = recipient (technician-profile precedent — no doc sequence needed).
public record ServiceNotificationPreference(string RecipientId, string TenantId, string LegalEntityId,
    string Language, List<string> Channels, List<string> OptedOutEvents, string UpdatedBy,
    DateTimeOffset UpdatedAt);

// --- 036: offline field-sync batches + conflicts ----------------------------------------------
// clientMutationId is unique per tenant/entity — the at-most-once upload guarantee (AC1);
// conflicts keep BOTH versions (AC2), never last-write-wins on controlled fields.
// Every PROCESSED mutation writes a row here: Applied=true rows are the idempotency ledger
// (the client id is consumed by the applying batch — at-most-once, AC1); Applied=false rows
// are the conflicts surfaced to the sync worklist.
public record FieldSyncBatch(string Id, string TenantId, string LegalEntityId, string DeviceId,
    string ActorId, int MutationCount, int AppliedCount, int DuplicateCount, int ConflictCount,
    FieldSyncBatchStatus Status, string CreatedBy, DateTimeOffset CreatedAt);

public record FieldSyncConflict(string Id, string TenantId, string LegalEntityId, string BatchId,
    string ClientMutationId, string EntityType, string EntityId, string ClientPayloadJson,
    string ServerVersionJson, bool Applied, DateTimeOffset CreatedAt);

// --- 038: charge candidates -------------------------------------------------------------------
// Each candidate links its source entry + the effective rate/price rule (AC1); classification
// per line drives charge eligibility (AC2); unique (wo, type, entry) makes duplicate processing
// a no-op (AC3). Invoice documents stay FINANCE/SALES-owned (Q-A3) — preparation only.
public record WoChargeCandidate(string Id, string TenantId, string LegalEntityId, string WorkOrderId,
    string SourceEntryType, string SourceEntryId, ChargeClassification Classification,
    decimal Quantity, decimal UnitPrice, decimal Amount, bool ChargeEligible, string RateRuleId,
    string CreatedBy, DateTimeOffset CreatedAt);

// --- 039 (+066 minimal): acceptance evidence --------------------------------------------------
// ServerTime is stamped by the server (never accepted from the client); capture uploads are
// checksum-linked; the exception method requires a reason code and an authorized approver and
// carries no upload, so its checksum stays null.
public record WoAcceptanceEvidence(string Id, string TenantId, string LegalEntityId, string WorkOrderId,
    EvidenceMethod Method, string? SignerName, string? Checksum, string? ReasonCode,
    DateTimeOffset ServerTime, string CreatedBy, DateTimeOffset CreatedAt);

// --- 040: preventive maintenance plans + generations ------------------------------------------
// Generations snapshot the plan version that produced them — a revision never rewrites
// created work orders (AC3); flagged rows carry the meter-policy reason (stale/regressive/
// missing) instead of extrapolating. Emission rides the FROZEN MF7 contract (MFG-owned).
public record PmPlan(string Id, string TenantId, string LegalEntityId, string? InstalledBaseAssetId,
    string ResourceCode, PmPlanKind Kind, string Title, int IntervalDays, decimal MeterThreshold,
    PmRolloverPolicy RolloverPolicy, int EstimatedHours, DateTimeOffset EffectiveFrom,
    int Version, string CreatedBy, DateTimeOffset CreatedAt);

public record PmGeneration(string Id, string TenantId, string LegalEntityId, string PlanId,
    int PlanVersion, int Cycle, DateTimeOffset DueAt, PmGenerationStatus Status, string? FlagReason,
    string? WorkOrderId, string? MaintenanceEventId, string? MeterNote, string CreatedBy,
    DateTimeOffset CreatedAt);

// JSON column shapes
public record SyncMutationDto(string ClientMutationId, string EntityType, string EntityId,
    string BaseStatus, DateTimeOffset CapturedAt, Dictionary<string, object?> Payload);
