using Erp.Api.Dtos;
using Erp.Api.Interfaces;

namespace Erp.Api.Services;

// Projects with a minimal WBS (tasks) and the ERP-ASSETS-019 closure gate — closure is
// maker-checked and rejected while any task is open, listing the offending task ids.
public sealed class ProjectService(IAssetsRepository projects, INumberSeries numbers, IAuditRepository audit, EntityContext ec) : IProjectService
{
    public object List(ProjectStatus? status) => projects.AllProjects(status).Select(Proj).ToList();

    public (object? data, string? code, string? message) Create(CurrentUser user, CreateProjectRequest request)
    {
        // ERP-ASSETS-001 AC2: owner (manager) and currency are identity fields — currency defaults
        // to the entity currency (BDT) since the pilot exposes no per-project currency input
        var project = new Project(numbers.Next("PRJ"), ec.TenantId, ec.EntityId, request.Name, ProjectStatus.Planned,
            request.Budget, request.ManagerId, EntityContext.SeedEntity.Currency, request.CustomerId,
            user.Id, DateTimeOffset.UtcNow);
        projects.AddProject(project);
        audit.Log(user, "create", "project", project.Id, $"Project '{request.Name}' created with budget {request.Budget:0.00} {project.Currency}, manager {request.ManagerId}");
        projects.Save();
        return (Proj(project), null, null);
    }

    public (object? data, string? code, string? message) AddTask(CurrentUser user, string projectId, CreateTaskRequest request)
    {
        var project = projects.FindProject(projectId);
        if (project is null) return (null, "PROJECT_NOT_FOUND", "Project not found.");
        // ERP-ASSETS-002 AC3: a closed project rejects new postings
        if (project.Status == ProjectStatus.Closed)
            return (null, "PROJECT_STATE_ERROR", "A closed project rejects new postings.");

        var task = new ProjectTask(numbers.Next("TSK"), ec.TenantId, ec.EntityId, projectId, request.Name,
            ProjectTaskStatus.Open, request.HoursEstimate, 0m);
        projects.AddTask(task);
        audit.Log(user, "create", "project_task", task.Id, $"Task '{request.Name}' added to project {projectId} (estimate {request.HoursEstimate}h)");
        projects.Save();
        return (ProjTask(task), null, null);
    }

    public (object? data, string? code, string? message) CompleteTask(CurrentUser user, string projectId, string taskId, decimal hoursActual)
    {
        var task = projects.FindTask(projectId, taskId);
        if (task is null) return (null, "TASK_NOT_FOUND", "Project task not found.");
        if (task.Status == ProjectTaskStatus.Done)
            return (null, "TASK_STATE_ERROR", "Task is already done.");

        projects.SetTaskDone(task, hoursActual);
        audit.Log(user, "complete", "project_task", taskId, $"Task {taskId} done with {hoursActual}h actual (estimate {task.HoursEstimate}h)");
        projects.Save();
        return (ProjTask(task), null, null);
    }

    public (object? data, string? code, string? message) Close(CurrentUser closer, string projectId)
    {
        var project = projects.FindProject(projectId);
        if (project is null) return (null, "PROJECT_NOT_FOUND", "Project not found.");
        if (project.Status == ProjectStatus.Closed)
            return (null, "PROJECT_STATE_ERROR", "Project is already closed.");
        if (project.CreatedBy == closer.Id)
            return (null, "APPROVAL_MAKER_CHECKER", "Maker-checker: the creator cannot close their own project.");
        if (!closer.Has("projects:approve"))
            return (null, "FORBIDDEN", "projects:approve permission required.");

        // ERP-ASSETS-019 AC1: closure gate returns gate results with source references (task ids).
        // 019ext: an UNEXPIRED authorized waiver authorizes closing across the gate; an expired
        // waiver reruns the gate (edge) — closure then still demands current authorization.
        var open = projects.TasksForProject(projectId).Where(t => t.Status != ProjectTaskStatus.Done).ToList();
        var now = DateTimeOffset.UtcNow;
        var waiverActive = project.ClosureWaiverExpiresAt is { } exp && exp > now;
        if (open.Count > 0 && !waiverActive)
        {
            var expiredNote = project.ClosureWaiverExpiresAt is { } past && past <= now
                ? " The closure waiver has expired — the gate reruns and a current authorization is required."
                : "";
            return (null, "PROJECT_CLOSE_ERROR",
                $"All tasks must be Done before closing; {open.Count} open task(s) remain: {string.Join(", ", open.Select(t => t.Id))}.{expiredNote}");
        }

        projects.SetProjectStatus(project, ProjectStatus.Closed);
        projects.SetProjectClosureStamp(project, closer.Id, now);
        audit.Log(closer, "close", "project", projectId, waiverActive
            ? $"Project {projectId} closed by {closer.Email} under closure waiver granted by {project.ClosureWaiverBy} ('{project.ClosureWaiverReason}', expires {project.ClosureWaiverExpiresAt:u})"
            : $"Project {projectId} closed by {closer.Email}");
        audit.Emit(closer, "assets.project.closed", new
        {
            projectId,
            closedBy = closer.Id,
            waiver = waiverActive
                ? new { reason = project.ClosureWaiverReason, grantedBy = project.ClosureWaiverBy, expiresAt = project.ClosureWaiverExpiresAt }
                : null,
        });
        projects.Save();
        return (Proj(project), null, null);
    }

    // ---- P4 002ext: the lifecycle machine — every transition returns its guard codes -------

    private static readonly IReadOnlyDictionary<ProjectStatus, ProjectStatus[]> AllowedTransitions =
        new Dictionary<ProjectStatus, ProjectStatus[]>
        {
            [ProjectStatus.Planned] = [ProjectStatus.Active, ProjectStatus.OnHold],
            [ProjectStatus.Active] = [ProjectStatus.OnHold, ProjectStatus.Completed],
            [ProjectStatus.OnHold] = [ProjectStatus.Active, ProjectStatus.Completed],
            [ProjectStatus.Completed] = [ProjectStatus.Closed], // via the gated closure endpoint
            [ProjectStatus.Closed] = [], // terminal except the distinct audited reopen
        };

    public (object? data, string? code, string? message) Transition(CurrentUser user, string projectId, ProjectStatus to)
    {
        if (!user.Has("projects:write"))
            return (null, "FORBIDDEN", "projects:write permission required.");
        var project = projects.FindProject(projectId);
        if (project is null) return (null, "PROJECT_NOT_FOUND", "Project not found.");
        if (to == ProjectStatus.Closed)
            return (null, "PROJECT_TRANSITION_INVALID",
                $"Transition {project.Status} → Closed runs through the gated closure endpoint so the open-work gate and waiver always apply; allowed targets from {project.Status}: {string.Join(", ", AllowedTransitions[project.Status])}.");
        var allowed = AllowedTransitions[project.Status];
        if (!allowed.Contains(to))
            return (null, "PROJECT_TRANSITION_INVALID",
                $"Transition {project.Status} → {to} is not allowed; allowed targets from {project.Status}: {string.Join(", ", allowed)}.");

        projects.SetProjectStatus(project, to);
        audit.Log(user, "transition", "project", projectId, $"Project {projectId} {project.Status} → {to} by {user.Email}");
        audit.Emit(user, "assets.project.transitioned", new { projectId, from = project.Status, to, by = user.Id });
        projects.Save();
        return (Proj(project), null, null);
    }

    // ---- P4 019ext: closure waiver + the distinct audited reopen -----------------------------

    public (object? data, string? code, string? message) GrantWaiver(CurrentUser grantor, string projectId, ClosureWaiverRequest request)
    {
        if (!grantor.Has("projects:approve"))
            return (null, "FORBIDDEN", "projects:approve permission required.");
        var project = projects.FindProject(projectId);
        if (project is null) return (null, "PROJECT_NOT_FOUND", "Project not found.");
        var err = Guards.Check(request.Reason, "Reason")
            ?? (request.ExpiresAt == default ? "ExpiresAt is required." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);

        projects.SetProjectWaiver(project, request.Reason, grantor.Id, request.ExpiresAt);
        audit.Log(grantor, "grant", "project_closure_waiver", projectId,
            $"Closure waiver granted by {grantor.Email} ('{request.Reason}'), expires {request.ExpiresAt:u}; an expired waiver reruns the closure gate.");
        audit.Emit(grantor, "assets.project.closure_waiver",
            new { projectId, reason = request.Reason, grantedBy = grantor.Id, expiresAt = request.ExpiresAt });
        projects.Save();
        return (Waiver(projectId, request.Reason, grantor.Id, DateTimeOffset.UtcNow, request.ExpiresAt), null, null);
    }

    public (object? data, string? code, string? message) GetWaiver(string projectId)
    {
        var project = projects.FindProject(projectId);
        if (project is null) return (null, "PROJECT_NOT_FOUND", "Project not found.");
        return project.ClosureWaiverExpiresAt is { } exp
            ? (Waiver(projectId, project.ClosureWaiverReason!, project.ClosureWaiverBy!, null, exp), null, null)
            : (null, null, null);
    }

    public (object? data, string? code, string? message) Reopen(CurrentUser reopener, string projectId, ReopenProjectRequest request)
    {
        if (!reopener.Has("projects:approve"))
            return (null, "FORBIDDEN", "projects:approve permission required.");
        var project = projects.FindProject(projectId);
        if (project is null) return (null, "PROJECT_NOT_FOUND", "Project not found.");
        if (project.Status != ProjectStatus.Closed)
            return (null, "PROJECT_STATE_ERROR", "Only a closed project can be reopened.");
        var err = Guards.Check(request.Reason, "Reason");
        if (err is not null) return (null, "VALIDATION_ERROR", err);

        // distinct audited transition: closure data (ClosedBy/ClosedAt) is never erased
        projects.SetProjectReopenStamp(project, reopener.Id, DateTimeOffset.UtcNow, request.Reason);
        audit.Log(reopener, "reopen", "project", projectId,
            $"Project {projectId} reopened by {reopener.Email} ('{request.Reason}'); closure data from {project.ClosedAt:u} retained.");
        audit.Emit(reopener, "assets.project.reopened",
            new { projectId, reason = request.Reason, reopenedBy = reopener.Id, closedBy = project.ClosedBy, closedAt = project.ClosedAt });
        projects.Save();
        return (Proj(project), null, null);
    }

    private static object Waiver(string projectId, string reason, string grantedBy, DateTimeOffset? grantedAt, DateTimeOffset expiresAt) => new
    {
        projectId, reason, grantedBy, grantedAt, expiresAt,
    };

    private static object Proj(Project p) => new
    {
        p.Id, p.Name, p.Status, p.Budget, p.ManagerId, p.Currency, p.CustomerId, p.CreatedBy, p.CreatedAt,
        // P4 additive: closure/waiver/reopen state (019ext — reopen never erases closure data)
        p.ClosedBy, p.ClosedAt, p.ReopenedBy, p.ReopenedAt, p.ReopenReason,
        p.ClosureWaiverReason, p.ClosureWaiverBy, p.ClosureWaiverExpiresAt,
    };

    private static object ProjTask(ProjectTask t) => new
    {
        t.Id, t.ProjectId, t.Name, t.Status, t.HoursEstimate, t.HoursActual,
    };
}
