using Erp.Api.Data;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Erp.Api.Services;

// Q-A4 (ratified): ASSETS owns project/task-dimensioned project time as separate rows consuming
// PEOPLE workers — the landed PEOPLE time-entries are untouched, no cross-updates.
// 008: zero/negative duration, closed periods, inactive projects and disallowed task codes
// reject; the applied precision rule is exposed; entered vs approved durations stay separate.
// 009: submission freezes the submitted lines from author edits until return; approval records
// the approver, the decision and the included line ids; self-approval is maker-checker-blocked.
public sealed class ProjectTimesheetService(ErpDbContext db, EntityContext ec, INumberSeries numbers,
    IAuditRepository audit) : IProjectTimesheetService
{
    private IQueryable<ProjectTimeEntry> Entries => db.Set<ProjectTimeEntry>()
        .Where(e => e.TenantId == ec.TenantId && e.LegalEntityId == ec.EntityId);
    private IQueryable<ProjectTimesheet> Sheets => db.Set<ProjectTimesheet>()
        .Where(t => t.TenantId == ec.TenantId && t.LegalEntityId == ec.EntityId);
    private IQueryable<ProjectTask> Tasks => db.Set<ProjectTask>()
        .Where(t => t.TenantId == ec.TenantId && t.LegalEntityId == ec.EntityId);

    private void Set<T>(object entity, string name, T value) =>
        db.Entry(entity).Property(name).CurrentValue = value;

    private decimal RoundQuarter(decimal hours) => Math.Round(hours * 4m, MidpointRounding.ToEven) / 4m;

    public const string PrecisionRule = "0.25h-round-half-even";

    // ---- 008: capture -------------------------------------------------------------------

    public object ListTimeEntries(string projectId) =>
        Entries.Where(e => e.ProjectId == projectId).OrderByDescending(e => e.WorkDate).ToList();

    public (object? data, string? code, string? message) CreateTimeEntry(CurrentUser user, string projectId, CreateProjectTimeEntryRequest request)
    {
        var err = Guards.Check(request.WorkerId, "WorkerId")
            ?? (request.Hours <= 0 ? "Hours must be greater than 0 — zero/negative durations are rejected (008 AC1)." : null)
            ?? (request.WorkDate == default ? "WorkDate is required." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var project = db.Projects.FirstOrDefault(p => p.Id == projectId
            && p.TenantId == ec.TenantId && p.LegalEntityId == ec.EntityId);
        if (project is null) return (null, "PROJECT_NOT_FOUND", "Project not found.");
        // 008 AC1: inactive projects (Planned/OnHold/Completed/Closed) take no time capture
        if (project.Status != ProjectStatus.Active)
            return (null, "PROJECT_STATE_ERROR",
                $"Time capture requires an Active project; this project is {project.Status}.");
        if (!db.Employments.Any(e => e.Id == request.WorkerId
                && e.TenantId == ec.TenantId && e.LegalEntityId == ec.EntityId))
            return (null, "WORKER_NOT_FOUND", "Worker not found.");
        if (request.TaskId is not null && Tasks.FirstOrDefault(t => t.Id == request.TaskId && t.ProjectId == projectId) is null)
            return (null, "TASK_NOT_FOUND", "Task code is not a task of this project (008 AC1 disallowed task codes).");

        var (periodCode, periodMessage) = FinanceGuards.EnsurePeriodOpen(db, ec, request.WorkDate);
        if (periodCode is not null) return (null, periodCode, periodMessage);

        var entry = new ProjectTimeEntry(numbers.Next("pte"), ec.TenantId, ec.EntityId, projectId,
            request.TaskId, request.WorkerId, request.WorkDate, request.Hours, null, null,
            request.Billable ?? false, user.Id, DateTimeOffset.UtcNow);
        db.Add(entry);
        audit.Log(user, "create", "project_time_entry", entry.Id,
            $"Time entry {request.Hours:0.##}h on {request.WorkDate:yyyy-MM-dd} for worker {request.WorkerId} (rule {PrecisionRule}); approved duration pending.");
        db.SaveChanges();
        return (new
        {
            entry.Id, entry.ProjectId, entry.TaskId, entry.WorkerId, entry.WorkDate,
            enteredHours = entry.EnteredHours, approvedHours = entry.ApprovedHours,
            appliedRule = PrecisionRule, billable = request.Billable ?? false,
        }, null, null);
    }

    public (object? data, string? code, string? message) AdjustTimeEntry(CurrentUser user, string projectId, string entryId, AdjustProjectTimeEntryRequest request)
    {
        if (request.Hours <= 0)
            return (null, "VALIDATION_ERROR", "Hours must be greater than 0.");
        var entry = Entries.FirstOrDefault(e => e.Id == entryId && e.ProjectId == projectId);
        if (entry is null) return (null, "TIME_ENTRY_NOT_FOUND", "Time entry not found.");
        if (entry.TimesheetId is { } sheetId)
        {
            var sheet = Sheets.First(t => t.Id == sheetId);
            if (sheet.Status == TimesheetStatus.Submitted)
                return (null, "TIMESHEET_FROZEN",
                    "Submission froze this line — the author cannot edit it until the sheet is returned (009 AC1).");
            if (sheet.Status == TimesheetStatus.Approved)
                return (null, "TIMESHEET_STATE_ERROR", "Approved lines are immutable; corrections ride the next sheet.");
        }

        var prior = entry.EnteredHours;
        Set(entry, nameof(ProjectTimeEntry.EnteredHours), request.Hours);
        audit.Log(user, "adjust", "project_time_entry", entry.Id,
            $"Entered duration {prior:0.##}h → {request.Hours:0.##}h before submission (008 AC3: the original stays in audit).");
        db.SaveChanges();
        return (new
        {
            entry.Id, entry.ProjectId, entry.TaskId, entry.WorkerId, entry.WorkDate,
            enteredHours = entry.EnteredHours, approvedHours = entry.ApprovedHours,
            appliedRule = PrecisionRule,
        }, null, null);
    }

    // ---- 009: sheets ----------------------------------------------------------------------

    public object ListTimesheets(string projectId) =>
        Sheets.Where(t => t.ProjectId == projectId).OrderByDescending(t => t.PeriodStart).ToList();

    public (object? data, string? code, string? message) CreateTimesheet(CurrentUser user, string projectId, CreateTimesheetRequest request)
    {
        var err = Guards.Check(request.WorkerId, "WorkerId")
            ?? (request.PeriodEnd < request.PeriodStart ? "PeriodEnd must not precede PeriodStart." : null)
            ?? (request.PeriodStart == default ? "PeriodStart is required." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var project = db.Projects.FirstOrDefault(p => p.Id == projectId
            && p.TenantId == ec.TenantId && p.LegalEntityId == ec.EntityId);
        if (project is null) return (null, "PROJECT_NOT_FOUND", "Project not found.");
        if (project.Status != ProjectStatus.Active)
            return (null, "PROJECT_STATE_ERROR", "Timesheets require an Active project.");
        if (!db.Employments.Any(e => e.Id == request.WorkerId
                && e.TenantId == ec.TenantId && e.LegalEntityId == ec.EntityId))
            return (null, "WORKER_NOT_FOUND", "Worker not found.");

        var sheet = new ProjectTimesheet(numbers.Next("pts"), ec.TenantId, ec.EntityId, projectId,
            request.WorkerId, request.PeriodStart, request.PeriodEnd, TimesheetStatus.Draft,
            null, null, null, null, null, null, null, user.Id, DateTimeOffset.UtcNow);
        db.Add(sheet);
        audit.Log(user, "create", "project_timesheet", sheet.Id,
            $"Timesheet {request.PeriodStart:yyyy-MM-dd}..{request.PeriodEnd:yyyy-MM-dd} drafted for worker {request.WorkerId}.");
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return (null, "TIMESHEET_EXISTS",
                "One timesheet per worker and period — the existing sheet owns this period.");
        }
        return (sheet, null, null);
    }

    public (object? data, string? code, string? message) Submit(CurrentUser user, string projectId, string timesheetId, SubmitTimesheetRequest request)
    {
        var sheet = Sheets.FirstOrDefault(t => t.Id == timesheetId && t.ProjectId == projectId);
        if (sheet is null) return (null, "TIMESHEET_NOT_FOUND", "Timesheet not found.");
        if (sheet.Status is TimesheetStatus.Submitted or TimesheetStatus.Approved)
            return (null, "TIMESHEET_STATE_ERROR", $"A {sheet.Status} sheet cannot be submitted.");
        if (request.EntryIds is null || request.EntryIds.Count == 0)
            return (null, "VALIDATION_ERROR", "At least one time entry is required for submission.");

        var ids = request.EntryIds.Distinct().ToList();
        var entries = Entries.Where(e => ids.Contains(e.Id) && e.ProjectId == projectId).ToList();
        var missing = ids.Where(id => entries.All(e => e.Id != id)).ToList();
        var foreign = entries.Where(e => e.WorkerId != sheet.WorkerId
            || (e.TimesheetId is not null && e.TimesheetId != sheet.Id)).Select(e => e.Id).ToList();
        if (missing.Count > 0 || foreign.Count > 0)
            return (null, "VALIDATION_ERROR",
                $"Submission rejected — missing: [{string.Join(", ", missing)}], foreign/attached: [{string.Join(", ", foreign)}].");

        // 009 AC1: the submitted set is frozen from author edits until return
        foreach (var entry in entries) Set(entry, nameof(ProjectTimeEntry.TimesheetId), sheet.Id);
        Set(sheet, nameof(ProjectTimesheet.Status), TimesheetStatus.Submitted);
        Set(sheet, nameof(ProjectTimesheet.SubmittedBy), user.Id);
        Set(sheet, nameof(ProjectTimesheet.SubmittedAt), DateTimeOffset.UtcNow);
        audit.Log(user, "submit", "project_timesheet", sheet.Id,
            $"Timesheet {sheet.Id} submitted with {entries.Count} frozen line(s) [{string.Join(", ", ids)}].");
        db.SaveChanges();
        return (new { sheet.Id, sheet.Status, sheet.SubmittedBy, lineIds = ids }, null, null);
    }

    public (object? data, string? code, string? message) Approve(CurrentUser approver, string projectId, string timesheetId, ApproveTimesheetRequest request)
    {
        if (!approver.Has("projects:approve"))
            return (null, "FORBIDDEN", "projects:approve permission required.");
        var sheet = Sheets.FirstOrDefault(t => t.Id == timesheetId && t.ProjectId == projectId);
        if (sheet is null) return (null, "TIMESHEET_NOT_FOUND", "Timesheet not found.");
        if (sheet.Status != TimesheetStatus.Submitted)
            return (null, "TIMESHEET_STATE_ERROR", "Only a submitted timesheet can be approved.");
        // 009 AC3: self-approval is disabled — the creator can never approve their own sheet
        if (sheet.CreatedBy == approver.Id)
            return (null, "APPROVAL_MAKER_CHECKER", "Maker-checker: the creator cannot approve their own timesheet.");

        var entries = Entries.Where(e => e.TimesheetId == sheet.Id).OrderBy(e => e.Id).ToList();
        var adjustments = request.Adjustments ?? [];
        foreach (var adjustment in adjustments)
        {
            if (entries.All(e => e.Id != adjustment.EntryId))
                return (null, "VALIDATION_ERROR", $"Adjustment names entry {adjustment.EntryId} which is not on this sheet.");
            if (adjustment.ApprovedHours < 0)
                return (null, "VALIDATION_ERROR", "ApprovedHours must be 0 or greater.");
        }

        // 008 AC3: entered vs approved stay separate — the adjustment stamps only ApprovedHours
        foreach (var entry in entries)
        {
            var adjusted = adjustments.FirstOrDefault(a => a.EntryId == entry.Id);
            Set(entry, nameof(ProjectTimeEntry.ApprovedHours),
                adjusted is not null ? adjusted.ApprovedHours : RoundQuarter(entry.EnteredHours));
        }
        Set(sheet, nameof(ProjectTimesheet.Status), TimesheetStatus.Approved);
        Set(sheet, nameof(ProjectTimesheet.ApprovedBy), approver.Id);
        Set(sheet, nameof(ProjectTimesheet.ApprovedAt), DateTimeOffset.UtcNow);
        audit.Log(approver, "approve", "project_timesheet", sheet.Id,
            $"Timesheet {sheet.Id} approved by {approver.Email} — lines [{string.Join(", ", entries.Select(e => e.Id))}]" +
            (adjustments.Count > 0 ? $" with {adjustments.Count} approved-duration adjustment(s)." : " at the entered (rounded) durations."));
        db.SaveChanges();
        return (new
        {
            sheet.Id,
            status = sheet.Status.ToString(),
            approvedBy = approver.Id,
            approvedAt = sheet.ApprovedAt,
            lines = entries.Select(e => new { entryId = e.Id, e.EnteredHours, e.ApprovedHours }),
        }, null, null);
    }

    public (object? data, string? code, string? message) Return(CurrentUser approver, string projectId, string timesheetId, ReturnTimesheetRequest request)
    {
        if (!approver.Has("projects:approve"))
            return (null, "FORBIDDEN", "projects:approve permission required.");
        var err = Guards.Check(request.Reason, "Reason");
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var sheet = Sheets.FirstOrDefault(t => t.Id == timesheetId && t.ProjectId == projectId);
        if (sheet is null) return (null, "TIMESHEET_NOT_FOUND", "Timesheet not found.");
        if (sheet.Status != TimesheetStatus.Submitted)
            return (null, "TIMESHEET_STATE_ERROR", "Only a submitted timesheet can be returned.");

        Set(sheet, nameof(ProjectTimesheet.Status), TimesheetStatus.Returned);
        Set(sheet, nameof(ProjectTimesheet.ReturnedBy), approver.Id);
        Set(sheet, nameof(ProjectTimesheet.ReturnedAt), DateTimeOffset.UtcNow);
        Set(sheet, nameof(ProjectTimesheet.ReturnReason), request.Reason);
        audit.Log(approver, "return", "project_timesheet", sheet.Id,
            $"Timesheet {sheet.Id} returned by {approver.Email} ('{request.Reason}') — lines released for correction, history retained.");
        db.SaveChanges();
        return (sheet, null, null);
    }
}
