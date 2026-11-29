using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

// Fiscal periods (FINANCE-004/005): create with overlap rejection, close through the gates
// (unposted drafts + unresolved mandatory close tasks, 063), reopen only with a reason — every
// transition audited + outboxed (R9d: the reopen IS the correction path; there is no direct
// posting into a locked month).
public sealed class FiscalPeriodService(
    IFiscalPeriodRepository periods, IAuditRepository audit, EntityContext ec, ICloseService close) : IFiscalPeriodService
{
    public object List(PeriodStatus? status, DateOnly? from, DateOnly? to) =>
        periods.All()
            .Where(p => status is null || p.Status == status)
            .Where(p => from is null || p.EndDate >= from)
            .Where(p => to is null || p.StartDate <= to)
            .ToList();

    public (FiscalPeriod? period, string? code, string? message) Create(CurrentUser user, Dtos.CreatePeriodRequest request)
    {
        if (periods.NameExists(request.Name))
            return (null, "PERIOD_OVERLAP", $"Period name {request.Name} already exists for this legal entity.");
        if (periods.Overlaps(request.StartDate, request.EndDate))
            return (null, "PERIOD_OVERLAP",
                $"Requested range {request.StartDate:yyyy-MM-dd}..{request.EndDate:yyyy-MM-dd} overlaps an existing period.");
        var period = new FiscalPeriod($"FP-{request.Name}", ec.TenantId, ec.EntityId, request.Name,
            request.StartDate, request.EndDate, PeriodStatus.Open);
        periods.Add(period);
        audit.Log(user, "create", "fiscal_period", period.Id,
            $"Period {period.Name} created ({period.StartDate:yyyy-MM-dd}..{period.EndDate:yyyy-MM-dd}, Open)");
        audit.Emit(user, "finance.period.created", new { periodId = period.Id, name = period.Name });
        try
        {
            periods.Save();
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            // backstop: two concurrent creates pass the name/range pre-checks and collide on the
            // unique (tenant, entity, name) index — a loud 409, never a raw 500
            return (null, "PERIOD_OVERLAP",
                $"Period name {request.Name} already exists for this legal entity.");
        }
        return (period, null, null);
    }

    public (FiscalPeriod? period, string? code, string? message) Close(CurrentUser user, string periodId, string? reason, bool waiveBlockers = false)
    {
        var period = periods.Find(periodId);
        if (period is null) return (null, "PERIOD_NOT_FOUND", "Fiscal period not found.");
        if (period.Status == PeriodStatus.Closed)
            return (null, "PERIOD_STATUS", $"Period {period.Name} is already closed.");

        // 063 gate 1: any unapproved (Pending) journal dated inside the period blocks close
        var blocking = periods.PendingInRange(period.StartDate, period.EndDate);
        if (blocking.Count > 0)
            return (null, "CLOSE_GATE_BLOCKED",
                $"Period {period.Name} cannot close: {blocking.Count} unposted journal(s) pending: {string.Join(", ", blocking.Select(b => b.Id))}.");

        // 063 gate 2 (money gate): unresolved mandatory close tasks block close, naming each task.
        // The waiver variant (close:approve at the controller) waives them WITH reason/user/time
        // and RETAINS the rows in close evidence instead of deleting them.
        var openTasks = close.UnresolvedMandatory(periodId);
        if (openTasks.Count > 0)
        {
            if (!waiveBlockers)
                return (null, "CLOSE_GATE_BLOCKED",
                    $"Period {period.Name} cannot close: {openTasks.Count} mandatory close task(s) unresolved: {string.Join(", ", openTasks.Select(t => t.Id))}.");
            close.WaiveAllForClose(user, periodId, reason ?? "waived at gate close");
        }

        periods.MarkClosed(period, user.Id);
        audit.Log(user, "close", "fiscal_period", period.Id,
            $"Period {period.Name} closed by {user.Email}{(openTasks.Count > 0 ? $" with WAIVER over {openTasks.Count} unresolved task(s)" : "")}{(string.IsNullOrWhiteSpace(reason) ? "" : $" — {reason}")}");
        audit.Emit(user, "finance.period.closed",
            new { periodId = period.Id, name = period.Name, reason, waivedTaskIds = openTasks.Select(t => t.Id).ToArray() });
        try
        {
            periods.Save();
        }
        catch (DbUpdateConcurrencyException)
        {
            // P1 deferred race: a concurrent close-task resolution made the staged waiver's
            // status-token UPDATE match ZERO rows — the stale close writes nothing and answers
            // 409, never a 500; close evidence stays exactly as the winner left it
            return (null, "CLOSE_TASK_STATE_ERROR",
                $"Period {period.Name} close raced a concurrent close-task resolution; the stale close committed nothing — reload and retry.");
        }
        return (period, null, null);
    }

    public (FiscalPeriod? period, string? code, string? message) Reopen(CurrentUser user, string periodId, string reason)
    {
        var period = periods.Find(periodId);
        if (period is null) return (null, "PERIOD_NOT_FOUND", "Fiscal period not found.");
        if (period.Status == PeriodStatus.Open)
            return (null, "PERIOD_STATUS", $"Period {period.Name} is already open; reopen only applies to soft-closed/closed periods.");

        periods.MarkReopened(period, reason);
        audit.Log(user, "reopen", "fiscal_period", period.Id,
            $"Period {period.Name} reopened by {user.Email}: {reason}");
        audit.Emit(user, "finance.period.reopened", new { periodId = period.Id, name = period.Name, reason, actor = user.Id });
        periods.Save();
        return (period, null, null);
    }
}
