namespace Erp.Api.Dtos;

// ASSETS-deep P6 — service backbone request records (ERP-ASSETS-021/022/025/026/027/028/029/030/033/037)

// 021 catalog
public sealed record CreateServiceOfferingRequest(string Code, string Name, int Version, string Category,
    IReadOnlyList<string> Channels, string DefaultPriority, DateTimeOffset EffectiveFrom, DateTimeOffset? EffectiveTo);

// 022 installed base
public sealed record CreateInstalledBaseAssetRequest(string AccountId, string Serial, string Tag,
    string Model, string? LocationId, string Status, string? SerialScope);
public sealed record IbaStatusChangeRequest(string Status, string? LocationId, DateTimeOffset EffectiveAt);

// 025 entitlements
public sealed record CreateEntitlementRuleRequest(string ContractId, int ContractVersion, string? AccountId,
    string? AssetTag, string? OfferingCode, string? Geography, int Precedence,
    DateTimeOffset EffectiveFrom, DateTimeOffset? EffectiveTo);
public sealed record EntitlementDeterminationRequest(string AccountId, string? AssetTag,
    string? OfferingCode, string? Geography, DateTimeOffset? At);

// 026/027 SLA calendars + pauses
public sealed record CreateSlaCalendarRequest(string Code, string Name, string TimeZone,
    IReadOnlyList<SlaIntervalDto> Intervals, IReadOnlyList<string>? Holidays,
    IReadOnlyDictionary<string, decimal> Targets);
public sealed record SlaIntervalDto(int[] Days, string Start, string End);
public sealed record CreateSlaInstanceRequest(string CaseId, string Clock, string Priority, DateTimeOffset StartAt);
public sealed record CasePauseRequest(string Reason, string? Clock, DateTimeOffset? StartedAt);
public sealed record CaseResumeRequest(string? Reason, DateTimeOffset? ResumedAt);

// 028 routing
public sealed record CreateServiceRouteRequest(string CaseId, RulesetDto Ruleset, string ExceptionQueueId,
    RuleDimensionsDto? Dimensions);
public sealed record RulesetDto(string Id, IReadOnlyList<RouteRuleDto> Rules);
public sealed record RouteRuleDto(string RuleId, string QueueId, RuleWhenDto? When);
public sealed record RuleWhenDto(string? Channel, string? Category, string? Region, string? Skill);
public sealed record RuleDimensionsDto(string? Category, string? Region, string? Skill);
public sealed record RouteReassignmentRequest(string QueueId, string Reason);

// 029 work orders
public sealed record CreateWorkOrderRequest(string CaseId, string SourceLink, string Title,
    string? RequestedWork, string? LocationId, bool RequiresLabor, bool RequiresParts,
    bool RequiresInspection, bool RequiresEvidence);
public sealed record CompleteWorkOrderRequest(decimal? LaborHours, int? PartsCount,
    string? InspectionResult, string? EvidenceRef, string? DiagnosisCode,
    // ASSETS-deep P7 (032 AC3): an explicit zero-work reason discharges the labor/parts
    // requirements — completion must report missing labor or the zero-work reason
    string? ZeroWorkReason = null);

// 030 dispatch
public sealed record UpsertTechnicianProfileRequest(string TechnicianId, IReadOnlyList<string> Skills,
    int MaxConcurrent, IReadOnlyList<UnavailableWindowDto>? Unavailable);
public sealed record UnavailableWindowDto(DateTimeOffset Start, DateTimeOffset End);
public sealed record CreateTechnicianAssignmentRequest(string WorkOrderId, string TechnicianId,
    IReadOnlyList<string> RequiredSkills, DateTimeOffset WindowStart, DateTimeOffset WindowEnd);
public sealed record RescheduleAssignmentRequest(DateTimeOffset WindowStart, DateTimeOffset WindowEnd);

// 033 taxonomy
public sealed record CreateTaxonomyCodeRequest(string Code, TaxonomyCodeKind Kind, string? Description);
