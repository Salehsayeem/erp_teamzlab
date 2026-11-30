namespace Erp.Api.Dtos;

// ASSETS-deep P7 — field-ops request records (ERP-ASSETS-031/032/034/035/036/038/039/040)

// 031 parts
public sealed record CreatePartReservationRequest(string ItemSku, string LocationId, decimal Qty,
    DateTimeOffset ReservedUntil);
public sealed record CreatePartIssueRequest(string ReservationId, decimal Qty);
public sealed record CreatePartReturnRequest(string IssueId, decimal Qty);

// 032 labor/expenses
public sealed record CreateLaborLineRequest(string TechnicianId, DateTimeOffset StartAt,
    DateTimeOffset EndAt, string? CostCategory, string? ChargeCategory, bool Exception,
    string? ExceptionReason);
public sealed record ApproveLaborLineRequest(string CostCategory, string ChargeCategory);
public sealed record CreateExpenseLineRequest(string TechnicianId, string Category, decimal Amount,
    bool Billable);
public sealed record ApproveExpenseLineRequest(string ChargeCategory);

// 034 notes
public sealed record CreateCaseNoteRequest(string Body, NoteVisibility Visibility,
    string? AttachmentChecksum);
public sealed record ChangeNoteVisibilityRequest(NoteVisibility Visibility, string Reason);

// 035 notifications
public sealed record UpsertNotificationPreferenceRequest(string RecipientId, string Language,
    IReadOnlyList<string> Channels, IReadOnlyList<string> OptedOutEvents);
public sealed record SendNotificationRequest(string CaseId, string RecipientId, string Event,
    string? Language, bool Mandatory, string? CorrelationId);

// 036 offline sync
public sealed record CreateFieldSyncBatchRequest(string DeviceId,
    IReadOnlyList<SyncMutationRequest> Mutations);
public sealed record SyncMutationRequest(string ClientMutationId, string EntityType, string EntityId,
    string BaseStatus, DateTimeOffset CapturedAt, Dictionary<string, object?> Payload);

// 038 charge candidates (billing preparation only — Q-A3)
public sealed record CreateChargeCandidatesRequest(string RateRuleId,
    IReadOnlyList<ChargeLineRequest> Lines);
public sealed record ChargeLineRequest(string SourceEntryType, string SourceEntryId,
    ChargeClassification Classification, decimal Quantity, decimal UnitPrice);

// 039 acceptance evidence (+066 checksum minimal)
public sealed record CreateAcceptanceEvidenceRequest(EvidenceMethod Method, string? SignerName,
    string Checksum, string? ReasonCode);

// 040 PM plans
public sealed record CreatePmPlanRequest(string? InstalledBaseAssetId, string ResourceCode,
    PmPlanKind Kind, string Title, int IntervalDays, decimal MeterThreshold, PmRolloverPolicy RolloverPolicy,
    int? EstimatedHours, DateTimeOffset EffectiveFrom);
public sealed record RevisePmPlanRequest(int IntervalDays, string Reason);
public sealed record GeneratePmRequest(decimal? MeterReading, DateTimeOffset? ReadingAt);
