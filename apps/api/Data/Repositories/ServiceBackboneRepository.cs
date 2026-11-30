using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Data.Repositories;

// ASSETS-deep P6 store (see IServiceBackboneRepository). State flips go through entry.Property
// writes so positional records update via backing fields (house AssetsRepository pattern).
public sealed class ServiceBackboneRepository(ErpDbContext db, EntityContext ec) : IServiceBackboneRepository
{
    private IQueryable<T> Scoped<T>(IQueryable<T> set) where T : class =>
        set.Where(e => EF.Property<string>(e!, "TenantId") == ec.TenantId
                    && EF.Property<string>(e!, "LegalEntityId") == ec.EntityId);

    // offerings
    public void AddOffering(ServiceOffering offering) => db.ServiceOfferings.Add(offering);
    public ServiceOffering? FindOffering(string offeringId) =>
        Scoped(db.ServiceOfferings).FirstOrDefault(o => o.Id == offeringId);
    public List<ServiceOffering> AllOfferings() =>
        Scoped(db.ServiceOfferings).OrderBy(o => o.Code).ThenBy(o => o.Version).ToList();
    public ServiceOffering? FindOfferingVersion(string code, int version) =>
        Scoped(db.ServiceOfferings).FirstOrDefault(o => o.Code == code && o.Version == version);
    public void SetOfferingStatus(object offering, OfferingStatus status) =>
        Set(offering, nameof(ServiceOffering.Status), status);

    // installed base
    public void AddInstalledBase(InstalledBaseAsset asset) => db.InstalledBaseAssets.Add(asset);
    public InstalledBaseAsset? FindInstalledBase(string id) =>
        Scoped(db.InstalledBaseAssets).FirstOrDefault(a => a.Id == id);
    // entity scope (default): same serial within this legal entity
    public List<InstalledBaseAsset> InstalledBaseBySerial(string serial, string? accountId) =>
        Scoped(db.InstalledBaseAssets).Where(a => a.Serial == serial
                && (accountId == null || a.AccountId == accountId)).ToList();
    public List<InstalledBaseAsset> InstalledBaseTenantWide(string serial) =>
        db.InstalledBaseAssets.Where(a => a.TenantId == ec.TenantId && a.Serial == serial).ToList();
    public List<InstalledBaseAsset> InstalledBaseByAccount(string accountId) =>
        Scoped(db.InstalledBaseAssets).Where(a => a.AccountId == accountId).ToList();
    public void SetInstalledBaseState(object asset, string status, string? locationId, string historyJson)
    {
        Set(asset, nameof(InstalledBaseAsset.Status), status);
        Set(asset, nameof(InstalledBaseAsset.LocationId), locationId);
        Set(asset, nameof(InstalledBaseAsset.HistoryJson), historyJson);
    }
    // SALES-owned customers, read-only: a cross-entity account id simply does not resolve here,
    // which is exactly the 022 AC2 access check (scope resolved from verified claims)
    public Customer? FindCustomer(string accountId) =>
        db.Customers.FirstOrDefault(c => c.Id == accountId
            && c.TenantId == ec.TenantId && c.LegalEntityId == ec.EntityId);

    // entitlements
    public void AddEntitlementRule(EntitlementRule rule) => db.EntitlementRules.Add(rule);
    public List<EntitlementRule> ActiveEntitlementRules(DateTimeOffset at) =>
        Scoped(db.EntitlementRules).Where(r => r.EffectiveFrom <= at
                && (r.EffectiveTo == null || at <= r.EffectiveTo)).ToList();
    public void AddEntitlementResult(EntitlementResult result) => db.EntitlementResults.Add(result);

    // SLA calendars/instances/pauses
    public void AddCalendar(SlaCalendar calendar) => db.SlaCalendars.Add(calendar);
    public List<SlaCalendar> AllCalendars() =>
        Scoped(db.SlaCalendars).OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToList();
    public SlaCalendar? FindCalendar(string calendarId) =>
        Scoped(db.SlaCalendars).FirstOrDefault(c => c.Id == calendarId);
    public void AddInstance(SlaCalendarInstance instance) => db.SlaInstances.Add(instance);
    public SlaCalendarInstance? FindInstanceForCase(string caseId, string clock) =>
        Scoped(db.SlaInstances).Where(i => i.CaseId == caseId && i.Clock == clock)
            .OrderByDescending(i => i.CreatedAt).FirstOrDefault();
    public void SetInstanceDue(object instance, DateTimeOffset dueAt) =>
        Set(instance, nameof(SlaCalendarInstance.DueAt), dueAt);
    public void AddPause(SlaPause pause) => db.SlaPauses.Add(pause);
    public SlaPause? FindOpenPause(string caseId, string clock) =>
        Scoped(db.SlaPauses).FirstOrDefault(p => p.CaseId == caseId && p.Clock == clock && p.ResumedAt == null);
    public List<SlaPause> PausesFor(string caseId, string clock) =>
        Scoped(db.SlaPauses).Where(p => p.CaseId == caseId && p.Clock == clock)
            .OrderBy(p => p.StartedAt).ToList();
    public void SetPauseResumed(object pause, DateTimeOffset resumedAt, string by)
    {
        Set(pause, nameof(SlaPause.ResumedAt), resumedAt);
        Set(pause, nameof(SlaPause.ResumedBy), by);
    }

    // routes
    public void AddRoute(ServiceRoute route) => db.ServiceRoutes.Add(route);
    public ServiceRoute? FindRoute(string routeId) =>
        Scoped(db.ServiceRoutes).FirstOrDefault(r => r.Id == routeId);
    public void SetRouteReassignment(object route, string queueId, string by, DateTimeOffset at, string reason)
    {
        Set(route, nameof(ServiceRoute.ReassignedToQueue), queueId);
        Set(route, nameof(ServiceRoute.ReassignedBy), by);
        Set(route, nameof(ServiceRoute.ReassignedAt), at);
        Set(route, nameof(ServiceRoute.ReassignReason), reason);
    }

    // work orders
    public void AddWorkOrder(WorkOrder workOrder) => db.WorkOrders.Add(workOrder);
    public WorkOrder? FindWorkOrder(string workOrderId) =>
        Scoped(db.WorkOrders).FirstOrDefault(w => w.Id == workOrderId);
    public WorkOrder? FindWorkOrderBySource(string caseId, string sourceLink) =>
        Scoped(db.WorkOrders).FirstOrDefault(w => w.CaseId == caseId && w.SourceLink == sourceLink);
    public List<WorkOrder> WorkOrdersFor(string caseId) =>
        Scoped(db.WorkOrders).Where(w => w.CaseId == caseId).OrderBy(w => w.Id).ToList();
    public void SetWorkOrderCompleted(object workOrder, string? diagnosisCode, string by, DateTimeOffset at, string completionJson)
    {
        Set(workOrder, nameof(WorkOrder.Status), WorkOrderStatus.Completed);
        Set(workOrder, nameof(WorkOrder.DiagnosisCode), diagnosisCode);
        Set(workOrder, nameof(WorkOrder.CompletedBy), by);
        Set(workOrder, nameof(WorkOrder.CompletedAt), at);
        Set(workOrder, nameof(WorkOrder.CompletionJson), completionJson);
    }
    // PEOPLE seam, read-only — dispatch validates the technician id resolves to a worker
    public List<Employment> Workers() =>
        db.Employments.Where(w => w.TenantId == ec.TenantId && w.LegalEntityId == ec.EntityId).ToList();

    // technician profiles + appointments
    public void UpsertProfile(TechnicianProfile profile)
    {
        var existing = FindProfile(profile.TechnicianId);
        if (existing is null) db.TechnicianProfiles.Add(profile);
        else
        {
            Set(existing, nameof(TechnicianProfile.Skills), profile.Skills);
            Set(existing, nameof(TechnicianProfile.MaxConcurrent), profile.MaxConcurrent);
            Set(existing, nameof(TechnicianProfile.UnavailabilityJson), profile.UnavailabilityJson);
        }
    }
    public TechnicianProfile? FindProfile(string technicianId) =>
        Scoped(db.TechnicianProfiles).FirstOrDefault(p => p.TechnicianId == technicianId);
    public void AddAppointment(TechnicianAppointment appointment) => db.TechnicianAppointments.Add(appointment);
    public TechnicianAppointment? FindAppointment(string appointmentId) =>
        Scoped(db.TechnicianAppointments).FirstOrDefault(a => a.Id == appointmentId);
    public List<TechnicianAppointment> AppointmentsFor(string technicianId) =>
        Scoped(db.TechnicianAppointments).Where(a => a.TechnicianId == technicianId).ToList();
    public void SetAppointmentWindow(object appointment, DateTimeOffset start, DateTimeOffset end,
        DateTimeOffset prevStart, DateTimeOffset prevEnd)
    {
        Set(appointment, nameof(TechnicianAppointment.PreviousStart), prevStart);
        Set(appointment, nameof(TechnicianAppointment.PreviousEnd), prevEnd);
        Set(appointment, nameof(TechnicianAppointment.WindowStart), start);
        Set(appointment, nameof(TechnicianAppointment.WindowEnd), end);
    }

    // taxonomy
    public void AddTaxonomyCode(ServiceTaxonomyCode code) => db.ServiceTaxonomyCodes.Add(code);
    public ServiceTaxonomyCode? FindTaxonomyCode(string codeId) =>
        Scoped(db.ServiceTaxonomyCodes).FirstOrDefault(c => c.Id == codeId);
    public ServiceTaxonomyCode? FindTaxonomyCodeByCode(string code, TaxonomyCodeKind kind) =>
        Scoped(db.ServiceTaxonomyCodes).FirstOrDefault(c => c.Code == code && c.Kind == kind);
    public void SetTaxonomyCodeActive(object code, bool active) =>
        Set(code, nameof(ServiceTaxonomyCode.Active), active);

    // escalations
    public void AddEscalation(ServiceEscalation escalation) => db.ServiceEscalations.Add(escalation);
    public ServiceEscalation? FindEscalation(string caseId, string stepId) =>
        Scoped(db.ServiceEscalations).FirstOrDefault(e => e.CaseId == caseId && e.StepId == stepId);
    // a fresh crossing flips the same (case,step) row to Fired — never a second row/event
    public void SetEscalationFired(object escalation, DateTimeOffset firedAt, string by)
    {
        Set(escalation, nameof(ServiceEscalation.Fired), true);
        Set(escalation, nameof(ServiceEscalation.Outcome), "Fired");
        Set(escalation, nameof(ServiceEscalation.FiredAt), firedAt);
        Set(escalation, nameof(ServiceEscalation.FiredBy), by);
        Set(escalation, nameof(ServiceEscalation.NotificationAttempts), 1);
    }

    public int Save() => db.SaveChanges();

    private void Set<T>(object entity, string name, T value) => db.Entry(entity).Property(name).CurrentValue = value;
}
