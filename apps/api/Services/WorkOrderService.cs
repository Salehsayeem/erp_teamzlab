using System.Text.Json;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

// ASSETS-deep P6 — case-linked work orders (029) and technician dispatch (030). Creation is
// swo:write, completion (closure) is swo:approve — the rights are separately granted (029
// security). Conversion retry on the same (case, sourceLink) returns the EXISTING work order.
// WO summaries to the case are DERIVED on read (GET /service-cases/{id}) so case history is
// never overwritten (029 AC3).
public sealed class WorkOrderService(
    IServiceBackboneRepository repo, IAssetsRepository cases, INumberSeries numbers,
    IAuditRepository audit, IFieldOpsRepository fieldOps, EntityContext ec) : IWorkOrderService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public (object? data, bool existing, string? code, string? message) Create(CurrentUser user, CreateWorkOrderRequest request)
    {
        var err = Guards.Check(request.CaseId, "CaseId") ?? Guards.Check(request.SourceLink, "SourceLink")
            ?? Guards.Check(request.Title, "Title");
        if (err is not null) return (null, false, "VALIDATION_ERROR", err);
        if (cases.FindCase(request.CaseId) is null) return (null, false, "CASE_NOT_FOUND", "Service case not found.");
        // edge: retried conversion → the previously created work order, never a second one
        var existingWo = repo.FindWorkOrderBySource(request.CaseId, request.SourceLink);
        if (existingWo is not null)
            return (Proj(existingWo, existing: true), true, null, null);

        var wo = new WorkOrder(numbers.Next("SWO"), ec.TenantId, ec.EntityId, request.CaseId,
            request.SourceLink, request.Title, request.RequestedWork, request.LocationId,
            request.RequiresLabor, request.RequiresParts, request.RequiresInspection,
            request.RequiresEvidence, WorkOrderStatus.Open, null, null, null, null,
            user.Id, DateTimeOffset.UtcNow);
        repo.AddWorkOrder(wo);
        audit.Log(user, "create", "work_order", wo.Id,
            $"Work order from case {request.CaseId} (source {request.SourceLink}) — multiple WOs per case, unique source links (029 AC1)");
        repo.Save();
        return (Proj(wo, existing: false), false, null, null);
    }

    public (object? data, string? code, string? message) Complete(CurrentUser user, string workOrderId, CompleteWorkOrderRequest request)
    {
        var wo = repo.FindWorkOrder(workOrderId);
        if (wo is null) return (null, "WORK_ORDER_NOT_FOUND", "Work order not found.");
        if (wo.Status == WorkOrderStatus.Completed)
            return (null, "ASSET_STATE_ERROR", $"Work order {workOrderId} is already completed.");
        // AC2: completion is blocked while mandatory labor/parts/inspection/evidence is missing.
        // ASSETS-deep P7 refines the discharge rules additively: labor needs an APPROVED labor
        // line (or an explicit zero-work reason — raw hours alone no longer discharge), parts
        // need an ISSUED consumption, evidence needs an acceptance-evidence row (039) or ref.
        var zeroWorkDischarged = !string.IsNullOrWhiteSpace(request.ZeroWorkReason);
        var gaps = new List<string>();
        if (wo.RequiresLabor && request.LaborHours is null or <= 0
            && fieldOps.LaborLinesFor(workOrderId).TrueForAll(l => l.Status != WoLineStatus.Approved)
            && !zeroWorkDischarged) gaps.Add("labor");
        if (wo.RequiresParts && request.PartsCount is null or <= 0
            && !fieldOps.PartTxsFor(workOrderId).Any(t => t.Kind == WoPartTxKind.Issue && t.Status == WoPartTxStatus.Issued)
            && !zeroWorkDischarged) gaps.Add("parts");
        if (wo.RequiresInspection && string.IsNullOrWhiteSpace(request.InspectionResult)) gaps.Add("inspection");
        // F-2: free-text evidence never satisfies the acceptance gate — an evidenceRef must
        // name an existing acceptance-evidence row for this work order (its id or checksum);
        // a non-matching ref is refused even when other evidence exists
        var evidenceRows = fieldOps.EvidenceFor(workOrderId);
        if (wo.RequiresEvidence)
        {
            var refOk = string.IsNullOrWhiteSpace(request.EvidenceRef)
                || evidenceRows.Any(e => e.Id == request.EvidenceRef || e.Checksum == request.EvidenceRef);
            if (evidenceRows.Count == 0 || !refOk) gaps.Add("evidence");
        }
        if (gaps.Count > 0)
            return (null, "WO_COMPLETION_BLOCKED",
                $"Work order {workOrderId} cannot be completed — missing mandatory: {string.Join(", ", gaps)} (029 AC2).");

        // 033: a KNOWN diagnosis code must be active for new selections (inactive = historical-only)
        if (repo.FindTaxonomyCodeByCode(request.DiagnosisCode ?? "", TaxonomyCodeKind.Diagnosis) is { Active: false })
            return (null, "TAXONOMY_CODE_INVALID",
                $"Diagnosis code {request.DiagnosisCode} is retired — historical records keep it, new completions need an active code (033 AC2).");

        var now = DateTimeOffset.UtcNow;
        var completion = new Dictionary<string, object?>
        {
            ["laborHours"] = request.LaborHours, ["partsCount"] = request.PartsCount,
            ["inspectionResult"] = request.InspectionResult, ["evidenceRef"] = request.EvidenceRef,
            ["diagnosisCode"] = request.DiagnosisCode,
            // 032 AC3: a zero-work completion records WHY no labor was required
            ["zeroWorkReason"] = request.ZeroWorkReason,
        };
        repo.SetWorkOrderCompleted(wo, request.DiagnosisCode, user.Id, now,
            JsonSerializer.Serialize(completion, Json));
        // AC3: the summary propagates as a case audit event — the case row is untouched
        audit.Log(user, "work-order-completed", "service_case", wo.CaseId,
            $"Work order {wo.Id} '{wo.Title}' completed by {user.Email} at {now:u}");
        audit.Emit(user, "assets.work_order.completed", new
        {
            workOrderId = wo.Id, caseId = wo.CaseId, completedAt = now, completedBy = user.Id,
        });
        try
        {
            repo.Save();
        }
        catch (DbUpdateConcurrencyException) // Status concurrency token — double-completion race
        {
            return (null, "ASSET_STATE_ERROR", $"Work order {workOrderId} was already completed; the retry wrote nothing.");
        }
        return (Proj(wo, existing: false), null, null);
    }

    public object ListForCase(string caseId) => repo.WorkOrdersFor(caseId).Select(w => Proj(w, existing: false)).ToList();

    public object SummaryForCase(string caseId)
    {
        var orders = repo.WorkOrdersFor(caseId);
        return new
        {
            total = orders.Count,
            open = orders.Count(w => w.Status == WorkOrderStatus.Open),
            completed = orders.Count(w => w.Status == WorkOrderStatus.Completed),
        };
    }

    // --- 030 dispatch ----------------------------------------------------------------

    public (object? data, string? code, string? message) UpsertProfile(CurrentUser user, UpsertTechnicianProfileRequest request)
    {
        var err = Guards.Check(request.TechnicianId, "TechnicianId")
            ?? (request.MaxConcurrent < 1 ? "MaxConcurrent must be >= 1." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var existing = repo.FindProfile(request.TechnicianId);
        var profile = new TechnicianProfile(request.TechnicianId, ec.TenantId, ec.EntityId,
            [.. request.Skills], request.MaxConcurrent,
            JsonSerializer.Serialize(request.Unavailable ?? [], Json), user.Id, DateTimeOffset.UtcNow);
        repo.UpsertProfile(profile);
        audit.Log(user, existing is null ? "create" : "update", "technician_profile", request.TechnicianId,
            $"Capacity config: {request.Skills.Count} skills, max {request.MaxConcurrent} concurrent, {request.Unavailable?.Count ?? 0} unavailable windows");
        repo.Save();
        return (ProjProfile(profile), null, null);
    }

    public (object? data, string? code, string? message) Assign(CurrentUser user, CreateTechnicianAssignmentRequest request)
    {
        var err = Guards.Check(request.WorkOrderId, "WorkOrderId") ?? Guards.Check(request.TechnicianId, "TechnicianId")
            ?? (request.WindowEnd <= request.WindowStart ? "WindowEnd must be after WindowStart." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        if (repo.FindWorkOrder(request.WorkOrderId) is null)
            return (null, "WORK_ORDER_NOT_FOUND", "Work order not found.");
        var profile = repo.FindProfile(request.TechnicianId);
        if (profile is null)
            return (null, "TECHNICIAN_PROFILE_NOT_FOUND",
                $"Technician {request.TechnicianId} has no capacity profile — configure skills/availability first (030).");

        // AC1: mandatory skills must all be present
        var missingSkills = request.RequiredSkills.Where(s => !profile.Skills.Contains(s)).ToList();
        if (missingSkills.Count > 0)
            return (null, "TECHNICIAN_SKILL_MISSING",
                $"Technician {request.TechnicianId} lacks mandatory skill(s): {string.Join(", ", missingSkills)} (030 AC1).");
        // AC1: unavailable in the scheduled interval
        var unavailable = JsonSerializer.Deserialize<List<UnavailableWindow>>(profile.UnavailabilityJson, Json) ?? [];
        if (unavailable.Any(u => u.Start < request.WindowEnd && request.WindowStart < u.End))
            return (null, "TECHNICIAN_UNAVAILABLE",
                $"Technician {request.TechnicianId} is unavailable inside {request.WindowStart:u}–{request.WindowEnd:u} (030 AC1).");
        // AC2: overlap/concurrency cap
        var booked = repo.AppointmentsFor(request.TechnicianId);
        if (booked.Count(a => a.WindowStart < request.WindowEnd && request.WindowStart < a.WindowEnd) >= profile.MaxConcurrent)
            return (null, "APPOINTMENT_OVERLAP",
                $"Technician {request.TechnicianId} already holds overlapping appointment(s) within the concurrency cap {profile.MaxConcurrent} (030 AC2).");

        var appointment = new TechnicianAppointment(numbers.Next("TAP"), ec.TenantId, ec.EntityId,
            request.WorkOrderId, request.TechnicianId, JsonSerializer.Serialize(request.RequiredSkills, Json),
            request.WindowStart.ToUniversalTime(), request.WindowEnd.ToUniversalTime(),
            null, null, user.Id, DateTimeOffset.UtcNow);
        repo.AddAppointment(appointment);
        audit.Log(user, "assign", "technician_appointment", appointment.Id,
            $"{request.TechnicianId} on work order {request.WorkOrderId} ({request.WindowStart:u}–{request.WindowEnd:u})");
        repo.Save();
        return (ProjAppointment(appointment), null, null);
    }

    // AC3: appointment changes record the OLD and NEW window (notification rides the outbox;
    // customer/technician delivery discipline is the 035 send-store slice).
    public (object? data, string? code, string? message) Reschedule(CurrentUser user, string appointmentId, RescheduleAssignmentRequest request)
    {
        var appointment = repo.FindAppointment(appointmentId);
        if (appointment is null) return (null, "APPOINTMENT_NOT_FOUND", "Technician appointment not found.");
        if (request.WindowEnd <= request.WindowStart)
            return (null, "VALIDATION_ERROR", "WindowEnd must be after WindowStart.");
        var profile = repo.FindProfile(appointment.TechnicianId);
        if (profile is null)
            return (null, "TECHNICIAN_PROFILE_NOT_FOUND",
                $"Technician {appointment.TechnicianId} has no capacity profile — configure skills/availability first (030).");
        var start = request.WindowStart.ToUniversalTime();
        var end = request.WindowEnd.ToUniversalTime();
        // AC2: the proposed window is an assignment change — Assign's capacity checks apply to it
        var unavailable = JsonSerializer.Deserialize<List<UnavailableWindow>>(profile.UnavailabilityJson, Json) ?? [];
        if (unavailable.Any(u => u.Start < end && start < u.End))
            return (null, "TECHNICIAN_UNAVAILABLE",
                $"Technician {appointment.TechnicianId} is unavailable inside {start:u}–{end:u} (030 AC1).");
        // the moved appointment itself is excluded from its own overlap count
        var booked = repo.AppointmentsFor(appointment.TechnicianId).Where(a => a.Id != appointmentId);
        if (booked.Count(a => a.WindowStart < end && start < a.WindowEnd) >= profile.MaxConcurrent)
            return (null, "APPOINTMENT_OVERLAP",
                $"Technician {appointment.TechnicianId} already holds overlapping appointment(s) within the concurrency cap {profile.MaxConcurrent} (030 AC2).");

        repo.SetAppointmentWindow(appointment, start, end, appointment.WindowStart, appointment.WindowEnd);
        audit.Log(user, "reschedule", "technician_appointment", appointmentId,
            $"Window {appointment.PreviousStart:u}–{appointment.PreviousEnd:u} → {start:u}–{end:u}");
        audit.Emit(user, "assets.appointment.rescheduled", new
        {
            appointmentId, workOrderId = appointment.WorkOrderId, technicianId = appointment.TechnicianId,
            previous = new { start = appointment.PreviousStart, end = appointment.PreviousEnd },
            current = new { start, end },
            outcome = "Queued",
        });
        repo.Save();
        return (ProjAppointment(appointment), null, null);
    }

    private static object Proj(WorkOrder w, bool existing) => new
    {
        w.Id, w.CaseId, w.SourceLink, w.Title, w.RequestedWork, w.LocationId,
        w.RequiresLabor, w.RequiresParts, w.RequiresInspection, w.RequiresEvidence,
        status = w.Status.ToString(), w.DiagnosisCode, w.CompletedBy, w.CompletedAt,
        w.CreatedBy, w.CreatedAt, existing,
    };

    private static object ProjProfile(TechnicianProfile p) => new
    {
        p.TechnicianId, skills = p.Skills, p.MaxConcurrent, p.CreatedBy, p.CreatedAt,
    };

    private static object ProjAppointment(TechnicianAppointment a) => new
    {
        a.Id, a.WorkOrderId, a.TechnicianId, a.WindowStart, a.WindowEnd,
        previousWindow = a.PreviousStart is null ? null : new { start = a.PreviousStart, end = a.PreviousEnd },
        a.CreatedBy, a.CreatedAt,
    };
}
