using Erp.Api.Dtos;

namespace Erp.Api.Interfaces;

// ASSETS-deep P6 store: offerings (021), installed base (022), entitlements (025), SLA
// calendars/instances/pauses (026/027), routes (028), work orders (029), technician
// profiles/appointments (030), taxonomy (033), escalations (037). Every lookup is tenant+entity
// scoped; mutations stage into the caller's SaveChanges. PEOPLE workers and SALES customers are
// read-only seams (consumed by id); MF7/inventory untouched.
public interface IServiceBackboneRepository
{
    // offerings
    void AddOffering(ServiceOffering offering);
    ServiceOffering? FindOffering(string offeringId);
    List<ServiceOffering> AllOfferings();
    ServiceOffering? FindOfferingVersion(string code, int version);
    void SetOfferingStatus(object offering, OfferingStatus status);

    // installed base
    void AddInstalledBase(InstalledBaseAsset asset);
    InstalledBaseAsset? FindInstalledBase(string id);
    List<InstalledBaseAsset> InstalledBaseBySerial(string serial, string? accountId);
    List<InstalledBaseAsset> InstalledBaseTenantWide(string serial);
    List<InstalledBaseAsset> InstalledBaseByAccount(string accountId);
    void SetInstalledBaseState(object asset, string status, string? locationId, string historyJson);
    Customer? FindCustomer(string accountId); // SALES-owned, read-only

    // entitlements
    void AddEntitlementRule(EntitlementRule rule);
    List<EntitlementRule> ActiveEntitlementRules(DateTimeOffset at);
    void AddEntitlementResult(EntitlementResult result);

    // SLA calendars/instances/pauses
    void AddCalendar(SlaCalendar calendar);
    List<SlaCalendar> AllCalendars();
    SlaCalendar? FindCalendar(string calendarId);
    void AddInstance(SlaCalendarInstance instance);
    SlaCalendarInstance? FindInstanceForCase(string caseId, string clock);
    void SetInstanceDue(object instance, DateTimeOffset dueAt);
    void AddPause(SlaPause pause);
    SlaPause? FindOpenPause(string caseId, string clock);
    List<SlaPause> PausesFor(string caseId, string clock);
    void SetPauseResumed(object pause, DateTimeOffset resumedAt, string by);

    // routes
    void AddRoute(ServiceRoute route);
    ServiceRoute? FindRoute(string routeId);
    void SetRouteReassignment(object route, string queueId, string by, DateTimeOffset at, string reason);

    // work orders
    void AddWorkOrder(WorkOrder workOrder);
    WorkOrder? FindWorkOrder(string workOrderId);
    WorkOrder? FindWorkOrderBySource(string caseId, string sourceLink);
    List<WorkOrder> WorkOrdersFor(string caseId);
    void SetWorkOrderCompleted(object workOrder, string diagnosisCode, string by, DateTimeOffset at, string completionJson);
    List<Employment> Workers(); // PEOPLE seam, read-only (technician existence)

    // technician profiles + appointments
    void UpsertProfile(TechnicianProfile profile);
    TechnicianProfile? FindProfile(string technicianId);
    void AddAppointment(TechnicianAppointment appointment);
    TechnicianAppointment? FindAppointment(string appointmentId);
    List<TechnicianAppointment> AppointmentsFor(string technicianId);
    void SetAppointmentWindow(object appointment, DateTimeOffset start, DateTimeOffset end, DateTimeOffset prevStart, DateTimeOffset prevEnd);

    // taxonomy
    void AddTaxonomyCode(ServiceTaxonomyCode code);
    ServiceTaxonomyCode? FindTaxonomyCode(string codeId);
    ServiceTaxonomyCode? FindTaxonomyCodeByCode(string code, TaxonomyCodeKind kind);
    void SetTaxonomyCodeActive(object code, bool active);

    // escalations
    void AddEscalation(ServiceEscalation escalation);
    ServiceEscalation? FindEscalation(string caseId, string stepId);
    void SetEscalationFired(object escalation, DateTimeOffset firedAt, string by);

    int Save();
}

// 021/022/025/033 — catalog, installed base, entitlements, taxonomy
public interface IServiceOfferingService
{
    (object? data, string? code, string? message) CreateOffering(CurrentUser user, CreateServiceOfferingRequest request);
    object ListOfferings();
    (object? data, string? code, string? message) ResolveOffering(string channel, string category, string? code);
    (object? data, string? code, string? message) RetireOffering(CurrentUser user, string offeringId);
    (object? data, string? code, string? message) CreateInstalledBase(CurrentUser user, CreateInstalledBaseAssetRequest request);
    (object? data, string? code, string? message) InstalledBaseDetail(string id);
    (object? data, string? code, string? message) ChangeInstalledBaseState(CurrentUser user, string id, IbaStatusChangeRequest request);
    (object? data, string? code, string? message) AddEntitlementRule(CurrentUser user, CreateEntitlementRuleRequest request);
    (object? data, string? code, string? message) DetermineEntitlement(CurrentUser user, EntitlementDeterminationRequest request);
    (object? data, string? code, string? message) CreateTaxonomyCode(CurrentUser user, CreateTaxonomyCodeRequest request);
    (object? data, string? code, string? message) RetireTaxonomyCode(CurrentUser user, string codeId);
    // 033 helper used by the case resolution + WO completion gates
    (bool ok, string? code, string? message) ValidateTaxonomyCode(string? code, TaxonomyCodeKind kind);
}

// 026/027/028/037 — SLA clocks, pauses, routing, escalations
public interface ISlaService
{
    (object? data, string? code, string? message) CreateCalendar(CurrentUser user, CreateSlaCalendarRequest request);
    (object? data, string? code, string? message) CreateInstance(CurrentUser user, string calendarId, CreateSlaInstanceRequest request);
    (object? data, string? code, string? message) Pause(CurrentUser user, string caseId, CasePauseRequest request);
    (object? data, string? code, string? message) Resume(CurrentUser user, string caseId, CaseResumeRequest request);
    (object? data, string? code, string? message) Route(CurrentUser user, CreateServiceRouteRequest request);
    (object? data, string? code, string? message) Reassign(CurrentUser user, string routeId, RouteReassignmentRequest request);
    (object? data, string? code, string? message) Escalate(CurrentUser approver, string caseId, int ruleVersion, IReadOnlyList<EscalationStepRequest> steps);
}

public sealed record EscalationStepRequest(string StepId, decimal ThresholdHours);

// 029/030 — work orders, completions, dispatch
public interface IWorkOrderService
{
    (object? data, bool existing, string? code, string? message) Create(CurrentUser user, CreateWorkOrderRequest request); // data also carries `existing` (029 retry)
    (object? data, string? code, string? message) Complete(CurrentUser user, string workOrderId, CompleteWorkOrderRequest request);
    object ListForCase(string caseId);
    object SummaryForCase(string caseId); // 029 AC3 derived {total, open, completed}
    (object? data, string? code, string? message) UpsertProfile(CurrentUser user, UpsertTechnicianProfileRequest request);
    (object? data, string? code, string? message) Assign(CurrentUser user, CreateTechnicianAssignmentRequest request);
    (object? data, string? code, string? message) Reschedule(CurrentUser user, string appointmentId, RescheduleAssignmentRequest request);
}
