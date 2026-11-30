using Erp.Api.Data;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Erp.Api.Services;

// ASSETS-deep P4 — project cost control (ERP-ASSETS-003ext/005/006/007/010/011/012/013/014).
// The money core is the 013 identity: available = budget − actuals − included commitments.
// The budget line's consumed columns carry EF concurrency tokens, so a concurrent pair that
// passes the limit check cannot both commit — the loser's UPDATE matches zero rows
// (DbUpdateConcurrencyException) and is refused with BUDGET_CONCURRENCY (013 AC3; the landed
// depreciation per-period invariant is the precedent). Every multi-write path commits in ONE
// SaveChanges. Posted actuals are immutable — correction is a NEW linked reversal; a reversal
// whose source period has closed routes to TODAY's open period (the current-period adjustment).
public sealed class ProjectCostService(ErpDbContext db, EntityContext ec, INumberSeries numbers,
    IAuditRepository audit, IFxRateResolver fx) : IProjectCostService
{
    // 010 AC2: evidence threshold — the configurable policy home is deferred (Q-A5 precedent:
    // manual policy until a settings surface lands), the pilot constant stays visible here
    public const decimal EvidenceThreshold = 1000m;

    private IQueryable<Project> Projects => db.Projects
        .Where(p => p.TenantId == ec.TenantId && p.LegalEntityId == ec.EntityId);
    private IQueryable<ProjectTask> Tasks => db.Set<ProjectTask>()
        .Where(t => t.TenantId == ec.TenantId && t.LegalEntityId == ec.EntityId);
    private IQueryable<ProjectWbsGroup> WbsGroups => db.Set<ProjectWbsGroup>()
        .Where(g => g.TenantId == ec.TenantId && g.LegalEntityId == ec.EntityId);
    private IQueryable<ProjectBaseline> Baselines => db.Set<ProjectBaseline>()
        .Where(b => b.TenantId == ec.TenantId && b.LegalEntityId == ec.EntityId);
    private IQueryable<ProjectBudgetLine> BudgetLines => db.Set<ProjectBudgetLine>()
        .Where(l => l.TenantId == ec.TenantId && l.LegalEntityId == ec.EntityId);
    private IQueryable<ProjectAssignment> Assignments => db.Set<ProjectAssignment>()
        .Where(a => a.TenantId == ec.TenantId && a.LegalEntityId == ec.EntityId);
    private IQueryable<ProjectExpense> Expenses => db.Set<ProjectExpense>()
        .Where(e => e.TenantId == ec.TenantId && e.LegalEntityId == ec.EntityId);
    private IQueryable<ProjectCommitment> Commitments => db.Set<ProjectCommitment>()
        .Where(c => c.TenantId == ec.TenantId && c.LegalEntityId == ec.EntityId);
    private IQueryable<ProjectActual> Actuals => db.Set<ProjectActual>()
        .Where(a => a.TenantId == ec.TenantId && a.LegalEntityId == ec.EntityId);
    private IQueryable<ProjectChangeRequest> ChangeRequests => db.Set<ProjectChangeRequest>()
        .Where(c => c.TenantId == ec.TenantId && c.LegalEntityId == ec.EntityId);

    private (Project? project, string? code, string? message) FindProject(string projectId)
    {
        var project = Projects.FirstOrDefault(p => p.Id == projectId);
        return project is null ? (null, "PROJECT_NOT_FOUND", "Project not found.") : (project, null, null);
    }

    // closed projects reject new postings (landed 002 AC3); a completed project still takes
    // closing-out costs (commitments/actuals/expenses) but no new planning artifacts
    private static string? ClosedGate(Project project) =>
        project.Status == ProjectStatus.Closed ? "PROJECT_STATE_ERROR" : null;

    // positional-record mutation goes through the EF entry so the backing fields write through
    private void Set<T>(object entity, string name, T value) =>
        db.Entry(entity).Property(name).CurrentValue = value;

    private decimal RoundQuarter(decimal hours) => Math.Round(hours * 4m, MidpointRounding.ToEven) / 4m;

    // ---- 013: the consumption core -----------------------------------------------------

    private enum ConsumeOutcome { Consumed, Pending, NoBudgetLine }

    private (ConsumeOutcome outcome, ProjectBudgetLine? line, string? code, string? message, string? warning)
        TryConsume(Project project, string category, string periodId, decimal amount, bool actuals)
    {
        var line = BudgetLines.FirstOrDefault(l =>
            l.ProjectId == project.Id && l.Category == category && l.PeriodId == periodId);
        if (line is null)
            return (ConsumeOutcome.NoBudgetLine, null, "NO_BUDGET_LINE",
                $"No approved budget line covers category '{category}' in period {periodId} for this project — " +
                "the no-budget policy never treats missing budget as unlimited.", null);

        var field = actuals ? nameof(ProjectBudgetLine.ConsumedActuals) : nameof(ProjectBudgetLine.ConsumedCommitments);
        var available = line.Amount - line.ConsumedActuals - line.ConsumedCommitments;
        var identity = $"budget {line.Amount:0.00} − actuals {line.ConsumedActuals:0.00} − commitments {line.ConsumedCommitments:0.00}";

        if (amount > available)
        {
            if (line.OverLimitPolicy == OverLimitPolicy.Block)
                return (ConsumeOutcome.NoBudgetLine, line, "BUDGET_EXCEEDED",
                    $"Budget line {line.Id} ({category}/{periodId}) has {available:0.00} {line.Currency} available " +
                    $"({identity}); the configured block policy refuses this {amount:0.00} posting.", null);
            if (line.OverLimitPolicy == OverLimitPolicy.Approve)
                return (ConsumeOutcome.Pending, line, null, null, null);
        }
        Consume(line, amount, field);
        var warning = amount > available
            ? $"Budget line {line.Id} ({category}/{periodId}) is over limit by {amount - available:0.00} {line.Currency} " +
              $"under the warn policy (available was {available:0.00}: {identity})."
            : null;
        return (ConsumeOutcome.Consumed, line, null, null, warning);
    }

    private void Consume(ProjectBudgetLine line, decimal amount, string field) =>
        db.Entry(line).Property(field).CurrentValue = (decimal)db.Entry(line).Property(field).CurrentValue + amount;

    // consumption commits carry the concurrency catch — the race loser is refused, never doubled
    private string? SaveConsumption(out bool uniqueRace)
    {
        uniqueRace = false;
        try
        {
            db.SaveChanges();
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return "BUDGET_CONCURRENCY";
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            uniqueRace = true;
            return null;
        }
    }

    private static string ConcurrenceMessage =>
        "A concurrent posting consumed the same remaining budget; this posting was refused — " +
        "re-read the budget line and retry (013 AC3).";

    // ---- 003ext: single-level WBS groups ------------------------------------------------

    public object ListWbsGroups(string projectId) =>
        WbsGroups.Where(g => g.ProjectId == projectId).OrderBy(g => g.Code).ToList()
            .Select(g =>
            {
                var children = Tasks.Where(t => t.WbsGroupId == g.Id).OrderBy(t => t.Id).ToList();
                return new
                {
                    g.Id, g.ProjectId, g.Code, g.Name, g.BudgetAmount, g.Status,
                    rollupHoursEstimate = children.Sum(t => t.HoursEstimate),
                    rollupHoursActual = children.Sum(t => t.HoursActual),
                    tasks = children.Select(t => new { t.Id, t.Name, t.Status, t.HoursEstimate, t.HoursActual }),
                };
            }).ToList();

    public (object? data, string? code, string? message) CreateWbsGroup(CurrentUser user, string projectId, CreateWbsGroupRequest request)
    {
        var err = Guards.Check(request.Code, "Code", 40) ?? Guards.Check(request.Name, "Name")
            ?? (request.BudgetAmount < 0 ? "BudgetAmount must be 0 or greater." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var (project, code, message) = FindProject(projectId);
        if (project is null) return (null, code!, message!);
        if (ClosedGate(project) is { } gate) return (null, gate, "A closed project rejects new postings.");
        if (WbsGroups.Any(g => g.ProjectId == projectId && g.Code == request.Code))
            return (null, "VALIDATION_ERROR", $"WBS group code '{request.Code}' already exists on this project.");

        var group = new ProjectWbsGroup(numbers.Next("pwg"), ec.TenantId, ec.EntityId, projectId,
            request.Code, request.Name, request.BudgetAmount, ProjectWbsStatus.Active, user.Id, DateTimeOffset.UtcNow);
        db.Add(group);
        audit.Log(user, "create", "project_wbs_group", group.Id,
            $"WBS group '{request.Code}' added to project {projectId} (budget {request.BudgetAmount:0.00}).");
        db.SaveChanges();
        return (group, null, null);
    }

    public (object? data, string? code, string? message) Reclassify(CurrentUser user, string projectId, string groupId, ReclassifyTaskRequest request)
    {
        // reclassification of POSTED work is an authorized event (003ext) — approve role + reason
        if (!user.Has("projects:approve"))
            return (null, "FORBIDDEN", "projects:approve permission required.");
        var err = Guards.Check(request.TaskId, "TaskId") ?? Guards.Check(request.Reason, "Reason");
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        if (WbsGroups.FirstOrDefault(g => g.Id == groupId && g.ProjectId == projectId) is null)
            return (null, "PROJECT_WBS_GROUP_NOT_FOUND", "WBS group not found on this project.");
        var task = Tasks.FirstOrDefault(t => t.Id == request.TaskId && t.ProjectId == projectId);
        if (task is null) return (null, "TASK_NOT_FOUND", "Project task not found.");

        var from = task.WbsGroupId;
        Set(task, nameof(ProjectTask.WbsGroupId), groupId);
        audit.Log(user, "reclassify", "project_task", task.Id,
            $"Task {task.Id} reclassified {from ?? "(none)"} → {groupId} ('{request.Reason}'); prior linkage retained in audit.");
        audit.Emit(user, "assets.project.wbs.reclassified",
            new { projectId, taskId = task.Id, fromGroupId = from, toGroupId = groupId, reason = request.Reason, by = user.Id });
        db.SaveChanges();
        return (new { taskId = task.Id, fromGroupId = from, toGroupId = groupId }, null, null);
    }

    // ---- 005: versioned baselines --------------------------------------------------------

    public object ListBaselines(string projectId) =>
        Baselines.Where(b => b.ProjectId == projectId).OrderByDescending(b => b.Version).ToList();

    public object BaselineVariance(string projectId)
    {
        var latest = Baselines.Where(b => b.ProjectId == projectId && b.Status == BaselineStatus.Approved)
            .OrderByDescending(b => b.Version).FirstOrDefault();
        if (latest is null)
            return new { basis = "unbaselined" }; // 005 edge: never report zero variance as a baseline
        var current = Projects.FirstOrDefault(p => p.Id == projectId);
        return new
        {
            basis = "baselined",
            latest.Id,
            latest.Version,
            snapshot = new { latest.EffectiveDate, latest.BudgetAmount, latest.FinishDate, latest.ScopeNote },
            current = new { budgetAmount = current?.Budget ?? 0m },
            variance = new { budget = (current?.Budget ?? 0m) - latest.BudgetAmount },
        };
    }

    public (object? data, string? code, string? message) CreateBaseline(CurrentUser user, string projectId, CreateBaselineRequest request)
    {
        var (project, code, message) = FindProject(projectId);
        if (project is null) return (null, code!, message!);
        if (ClosedGate(project) is { } gate) return (null, gate, "A closed project rejects new postings.");
        var existing = Baselines.Where(b => b.ProjectId == projectId).ToList();
        // 005 AC3: re-baselining (a baseline already exists) demands the reason; snapshots are
        // immutable so the re-baseline is a NEW version, never an overwrite
        var reasonError = existing.Count > 0 ? Guards.Check(request.Reason, "Reason") : null;
        if (reasonError is not null)
            return (null, "BASELINE_REASON_REQUIRED", $"Re-baselining requires a reason: {reasonError}");
        var err = request.EffectiveDate == default ? "EffectiveDate is required." : null;
        if (err is not null) return (null, "VALIDATION_ERROR", err);

        var baseline = new ProjectBaseline(numbers.Next("pbs"), ec.TenantId, ec.EntityId, projectId,
            existing.Count + 1, request.EffectiveDate, request.BudgetAmount, request.FinishDate, request.ScopeNote,
            BaselineStatus.Pending, user.Id, DateTimeOffset.UtcNow, null, null, user.Id, DateTimeOffset.UtcNow);
        db.Add(baseline);
        audit.Log(user, "propose", "project_baseline", baseline.Id,
            $"Baseline v{baseline.Version} proposed for project {projectId} (budget {request.BudgetAmount:0.00}, effective {request.EffectiveDate:yyyy-MM-dd}){(existing.Count > 0 ? $"; re-baseline reason '{request.Reason}'" : "")}.");
        db.SaveChanges();
        return (baseline, null, null);
    }

    public (object? data, string? code, string? message) ApproveBaseline(CurrentUser approver, string projectId, string baselineId)
    {
        if (!approver.Has("projects:approve"))
            return (null, "FORBIDDEN", "projects:approve permission required.");
        var baseline = Baselines.FirstOrDefault(b => b.Id == baselineId && b.ProjectId == projectId);
        if (baseline is null) return (null, "BASELINE_NOT_FOUND", "Baseline not found.");
        if (baseline.Status != BaselineStatus.Pending)
            return (null, "BASELINE_STATE_ERROR", "Only a pending baseline can be approved.");
        if (baseline.ProposedBy == approver.Id)
            return (null, "APPROVAL_MAKER_CHECKER", "Maker-checker: the proposer cannot approve their own baseline.");

        Set(baseline, nameof(ProjectBaseline.Status), BaselineStatus.Approved);
        Set(baseline, nameof(ProjectBaseline.ApprovedBy), approver.Id);
        Set(baseline, nameof(ProjectBaseline.ApprovedAt), DateTimeOffset.UtcNow);
        audit.Log(approver, "approve", "project_baseline", baseline.Id,
            $"Baseline v{baseline.Version} approved by {approver.Email} — snapshot is immutable from here.");
        db.SaveChanges();
        return (baseline, null, null);
    }

    // ---- 006/013: budget lines ------------------------------------------------------------

    public object ListBudgetLines(string projectId) =>
        BudgetLines.Where(l => l.ProjectId == projectId).OrderBy(l => l.Category).ThenBy(l => l.PeriodId).ToList()
            .Select(l => new
            {
                l.Id, l.ProjectId, l.Category, l.PeriodId, l.PeriodStart, l.PeriodEnd, l.Currency,
                l.Amount, l.ConsumedActuals, l.ConsumedCommitments, l.OverLimitPolicy,
                available = l.Amount - l.ConsumedActuals - l.ConsumedCommitments,
            }).ToList();

    public (object? data, string? code, string? message) CreateBudgetLine(CurrentUser user, string projectId, CreateBudgetLineRequest request)
    {
        var err = Guards.Check(request.Category, "Category", 60) ?? Guards.Check(request.PeriodId, "PeriodId", 20)
            ?? (request.Amount < 0 ? "Amount must be 0 or greater." : null)
            ?? (request.PeriodEnd < request.PeriodStart ? "PeriodEnd must not precede PeriodStart." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var (project, code, message) = FindProject(projectId);
        if (project is null) return (null, code!, message!);
        if (ClosedGate(project) is { } gate) return (null, gate, "A closed project rejects new postings.");
        // 006 AC1: a work package from another project is rejected — the optional dimension here is
        // the period window itself, which must sit inside the declared period
        if (BudgetLines.Any(l => l.ProjectId == projectId && l.Category == request.Category && l.PeriodId == request.PeriodId))
            return (null, "BUDGET_LINE_EXISTS",
                $"A budget line for category '{request.Category}' in period {request.PeriodId} already exists — revise it through change requests, never a duplicate control line.");

        var line = new ProjectBudgetLine(numbers.Next("pjbl"), ec.TenantId, ec.EntityId, projectId,
            request.Category, request.PeriodId, request.PeriodStart, request.PeriodEnd, project.Currency,
            request.Amount, 0m, 0m, request.OverLimitPolicy, user.Id, DateTimeOffset.UtcNow);
        db.Add(line);
        audit.Log(user, "create", "project_budget_line", line.Id,
            $"Budget line {request.Category}/{request.PeriodId} = {request.Amount:0.00} {project.Currency} (over-limit policy {request.OverLimitPolicy}).");
        db.SaveChanges();
        return (line, null, null);
    }

    // ---- 007: assignments ------------------------------------------------------------------

    public object ListAssignments(string projectId) =>
        Assignments.Where(a => a.ProjectId == projectId).OrderBy(a => a.FromDate).ToList()
            .Select(a => new
            {
                a.Id, a.ProjectId, a.WorkerId, a.RoleDemand, a.CapacityPercent, a.FromDate, a.ToDate,
                unfilled = a.WorkerId is null,
                // person-scoped (007 AC1): the flag reads the worker's capacity across the entity
                overCapacity = a.WorkerId is not null && OverlappingCapacity(a).capacity + a.CapacityPercent > 100m
                    && OverlappingCapacity(a).rows.Any(),
            }).ToList();

    public (object? data, string? code, string? message) CreateAssignment(CurrentUser user, string projectId, CreateAssignmentRequest request)
    {
        var err = (request.WorkerId is null && request.RoleDemand is null
                ? "Either WorkerId or RoleDemand is required (role demand may stand before a named person)." : null)
            ?? (request.CapacityPercent <= 0 || request.CapacityPercent > 100 ? "CapacityPercent must be within (0, 100]." : null)
            ?? (request.ToDate < request.FromDate ? "ToDate must not precede FromDate." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var (project, code, message) = FindProject(projectId);
        if (project is null) return (null, code!, message!);
        if (ClosedGate(project) is { } gate) return (null, gate, "A closed project rejects new postings.");
        if (request.WorkerId is not null &&
            !db.Employments.Any(e => e.Id == request.WorkerId && e.TenantId == ec.TenantId && e.LegalEntityId == ec.EntityId))
            return (null, "WORKER_NOT_FOUND", "Worker not found.");

        if (request.WorkerId is not null)
        {
            var (capacity, rows) = OverlappingCapacity(request.WorkerId, projectId, request.FromDate, request.ToDate);
            if (rows.Count > 0 && capacity + request.CapacityPercent > 100m)
                return (null, "ASSIGNMENT_OVER_CAPACITY",
                    $"Worker {request.WorkerId} already carries {capacity:0.##}% capacity over {request.FromDate:yyyy-MM-dd}..{request.ToDate:yyyy-MM-dd}; adding {request.CapacityPercent:0.##}% exceeds the 100% ceiling.");
        }

        var assignment = new ProjectAssignment(numbers.Next("pas"), ec.TenantId, ec.EntityId, projectId,
            request.WorkerId, request.RoleDemand, request.CapacityPercent, request.FromDate, request.ToDate,
            user.Id, DateTimeOffset.UtcNow);
        db.Add(assignment);
        audit.Log(user, "create", "project_assignment", assignment.Id,
            request.WorkerId is null
                ? $"Role demand '{request.RoleDemand}' ({request.CapacityPercent:0.##}%) opened on project {projectId} (unfilled)."
                : $"Worker {request.WorkerId} assigned {request.CapacityPercent:0.##}% to project {projectId}.");
        db.SaveChanges();
        return (assignment, null, null);
    }

    private (decimal capacity, List<ProjectAssignment> rows) OverlappingCapacity(
        string workerId, string projectId, DateOnly fromDate, DateOnly toDate) =>
        OverlappingCapacity(new ProjectAssignment("", ec.TenantId, ec.EntityId, projectId,
            workerId, null, 0m, fromDate, toDate, "", DateTimeOffset.UtcNow));

    // 007 AC1: capacity is PERSON-scoped ("for a person") — the probe matches the worker
    // across every project in the entity, so a 100% booking on project A refuses a second
    // 100% booking on project B; the over-capacity report stays per-project
    private (decimal capacity, List<ProjectAssignment> rows) OverlappingCapacity(ProjectAssignment probe)
    {
        var rows = Assignments.Where(a => a.WorkerId == probe.WorkerId && probe.WorkerId != null
                && a.Id != probe.Id
                && a.FromDate <= probe.ToDate && a.ToDate >= probe.FromDate)
            .ToList();
        return (rows.Sum(a => a.CapacityPercent), rows);
    }

    // ---- 010: expenses ---------------------------------------------------------------------

    public object ListExpenses(string projectId) =>
        Expenses.Where(e => e.ProjectId == projectId).OrderByDescending(e => e.ExpenseDate).ToList();

    public (object? data, string? code, string? message) CreateExpense(CurrentUser user, string projectId, CreateExpenseRequest request)
    {
        var err = Guards.Check(request.Category, "Category", 60)
            ?? (request.Amount <= 0 ? "Amount must be greater than 0." : null)
            ?? (request.ExpenseDate == default ? "ExpenseDate is required." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var (project, code, message) = FindProject(projectId);
        if (project is null) return (null, code!, message!);
        if (ClosedGate(project) is { } gate) return (null, gate, "A closed project rejects new postings.");
        if (request.TaskId is not null && Tasks.FirstOrDefault(t => t.Id == request.TaskId && t.ProjectId == projectId) is null)
            return (null, "TASK_NOT_FOUND", "Project task not found.");
        var currency = request.Currency.Trim().ToUpperInvariant();
        // 010 AC1: invalid currency (unknown or inactive in the master) rejects
        if (!db.Currencies.Any(c => c.Code == currency && c.Active
                && c.TenantId == ec.TenantId && c.LegalEntityId == ec.EntityId))
            return (null, "VALIDATION_ERROR", $"Currency {currency} is not an active currency in the master.");

        // 010 AC2: above the evidence threshold the expense needs an attachment or a waiver,
        // and the waiver needs the authorized role — the submitter cannot self-waive without it
        var waiving = request.WaiverReason is not null;
        if (waiving && !user.Has("projects:approve"))
            return (null, "EXPENSE_EVIDENCE_REQUIRED",
                "A waiver for an over-threshold expense requires the projects:approve role.");
        var needsEvidence = request.Amount > EvidenceThreshold
            && string.IsNullOrWhiteSpace(request.AttachmentRef) && !waiving;
        if (needsEvidence)
            return (null, "EXPENSE_EVIDENCE_REQUIRED",
                $"Expenses above {EvidenceThreshold:0.00} {project.Currency} require an attachment reference or an authorized waiver (010 AC2).");

        decimal functional;
        string? fxRateRef = null;
        DateOnly? fxRateDate = null;
        if (currency == project.Currency)
        {
            functional = request.Amount;
        }
        else
        {
            // the landed FINANCE exactly-one-or-block resolver — no silent fallback (010 AC3/edge)
            var (rate, fxCode, fxMessage) = fx.Resolve(currency, project.Currency, request.ExpenseDate, FxRateType.Spot);
            if (rate is null) return (null, fxCode!, fxMessage!);
            functional = decimal.Round(request.Amount * rate.Rate, 2, MidpointRounding.ToEven);
            fxRateRef = rate.Id;
            fxRateDate = rate.RateDate;
        }

        var expense = new ProjectExpense(numbers.Next("pex"), ec.TenantId, ec.EntityId, projectId,
            request.Category, request.ExpenseDate, request.Amount, currency, functional, project.Currency,
            fxRateRef, fxRateDate, request.Reimbursable ?? false, request.Billable ?? false,
            request.AttachmentRef, request.WaiverReason, waiving ? user.Id : null, waiving ? DateTimeOffset.UtcNow : null,
            user.Id, DateTimeOffset.UtcNow);
        db.Add(expense);
        audit.Log(user, "create", "project_expense", expense.Id,
            $"Expense {request.Category} {request.Amount:0.00} {currency} → {functional:0.00} {project.Currency}" +
            (fxRateRef is not null ? $" at FX {fxRateRef} ({fxRateDate:yyyy-MM-dd})" : "") +
            (waiving ? $", waived by {user.Email} ('{request.WaiverReason}')" : "") + ".");
        db.SaveChanges();
        return (expense, null, null);
    }

    // ---- 011: commitments -------------------------------------------------------------------

    public object ListCommitments(string projectId) =>
        Commitments.Where(c => c.ProjectId == projectId).OrderByDescending(c => c.CreatedAt).ToList();

    public (object? data, string? code, string? message, bool replay) CreateCommitment(
        CurrentUser user, string projectId, CreateCommitmentRequest request)
    {
        var err = Guards.Check(request.SourceSystemId, "SourceSystemId") ?? Guards.Check(request.SourceType, "SourceType")
            ?? Guards.Check(request.Category, "Category") ?? Guards.Check(request.PeriodId, "PeriodId")
            ?? (request.SourceVersion <= 0 ? "SourceVersion must be greater than 0." : null)
            ?? (request.Amount <= 0 ? "Amount must be greater than 0." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err, false);
        var (project, code, message) = FindProject(projectId);
        if (project is null) return (null, code!, message!, false);
        if (ClosedGate(project) is { } gate) return (null, gate, "A closed project rejects new postings.", false);

        // 011 AC1: the source id+version posts ONCE — a same-payload replay returns the original
        var existing = Commitments.FirstOrDefault(c =>
            c.ProjectId == projectId && c.SourceSystemId == request.SourceSystemId && c.SourceVersion == request.SourceVersion);
        if (existing is not null)
            return existing.OpenAmount == request.Amount
                ? (existing, null, null, true)
                : (null, "COMMITMENT_SOURCE_CONFLICT",
                    $"Commitment for {request.SourceSystemId} v{request.SourceVersion} already exists with open amount {existing.OpenAmount:0.00}; a differing amount needs an amendment (011 AC2).", false);

        var (outcome, line, consumeCode, consumeMessage, warning) =
            TryConsume(project, request.Category, request.PeriodId, request.Amount, actuals: false);
        if (consumeCode is not null) return (null, consumeCode, consumeMessage, false);

        var commitment = new ProjectCommitment(numbers.Next("pcmt"), ec.TenantId, ec.EntityId, projectId,
            request.SourceSystemId, request.SourceVersion, request.SourceType, request.Category, request.PeriodId,
            request.Amount, 0m, 0, outcome == ConsumeOutcome.Pending ? CommitmentStatus.Pending : CommitmentStatus.Open,
            user.Id, DateTimeOffset.UtcNow);
        db.Add(commitment);
        audit.Log(user, "create", "project_commitment", commitment.Id,
            $"Commitment {request.SourceSystemId} v{request.SourceVersion} ({request.SourceType}) {request.Amount:0.00} on {request.Category}/{request.PeriodId}" +
            (outcome == ConsumeOutcome.Pending ? " — over limit under the approve policy, PENDING override approval." : "."));
        var race = SaveConsumption(out var unique);
        if (race is not null) return (null, race, ConcurrenceMessage, false);
        if (unique) // the unique (project, source, version) race lost — answer with the winner
        {
            var winner = Commitments.FirstOrDefault(c =>
                c.ProjectId == projectId && c.SourceSystemId == request.SourceSystemId && c.SourceVersion == request.SourceVersion);
            return (winner, null, null, true);
        }
        return (WrapWarning(commitment, warning), null, null, false);
    }

    public (object? data, string? code, string? message) AmendCommitment(
        CurrentUser user, string projectId, string commitmentId, AmendCommitmentRequest request)
    {
        var err = Guards.Check(request.Reason, "Reason")
            ?? (request.NewVersion <= 0 ? "NewVersion must be greater than 0." : null)
            ?? (request.Amount <= 0 ? "Amount must be greater than 0." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var commitment = Commitments.FirstOrDefault(c => c.Id == commitmentId && c.ProjectId == projectId);
        if (commitment is null) return (null, "COMMITMENT_NOT_FOUND", "Commitment not found.");
        if (commitment.Status is CommitmentStatus.Released or CommitmentStatus.Pending)
            return (null, "COMMITMENT_STATE_ERROR", "Only an open/amended commitment can be amended.");
        if (commitment.SourceVersion == request.NewVersion)
            return (null, "COMMITMENT_SOURCE_CONFLICT",
                $"Version {request.NewVersion} is already posted for this source — amendments need a NEW source version (011 AC1).");

        var project = Projects.First(p => p.Id == projectId);
        var delta = request.Amount - commitment.OpenAmount;
        if (delta != 0m)
        {
            var (outcome, line, consumeCode, consumeMessage, _) =
                TryConsume(project, commitment.Category, commitment.PeriodId, delta, actuals: false);
            if (consumeCode is not null) return (null, consumeCode, consumeMessage);
            if (outcome == ConsumeOutcome.Pending)
                return (null, "COMMITMENT_STATE_ERROR", "Amendments post against the open commitment; over-limit growth follows the approve policy via a new commitment.");
        }

        // 011 AC2: the open value updates; the former value stays on the row as history
        Set(commitment, nameof(ProjectCommitment.PriorAmount), commitment.OpenAmount);
        Set(commitment, nameof(ProjectCommitment.PriorVersion), commitment.SourceVersion);
        Set(commitment, nameof(ProjectCommitment.OpenAmount), request.Amount);
        Set(commitment, nameof(ProjectCommitment.SourceVersion), request.NewVersion);
        Set(commitment, nameof(ProjectCommitment.Status), CommitmentStatus.Amended);
        audit.Log(user, "amend", "project_commitment", commitment.Id,
            $"Commitment {commitment.SourceSystemId} amended v{commitment.PriorVersion}→v{request.NewVersion}, {commitment.PriorAmount:0.00}→{request.Amount:0.00} ('{request.Reason}'); former value retained.");
        db.SaveChanges();
        return (commitment, null, null);
    }

    public (object? data, string? code, string? message) ReleaseCommitment(
        CurrentUser user, string projectId, string commitmentId, ReleaseCommitmentRequest request)
    {
        var err = Guards.Check(request.Reason, "Reason")
            ?? (request.Amount <= 0 ? "Amount must be greater than 0." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var commitment = Commitments.FirstOrDefault(c => c.Id == commitmentId && c.ProjectId == projectId);
        if (commitment is null) return (null, "COMMITMENT_NOT_FOUND", "Commitment not found.");
        if (commitment.Status is CommitmentStatus.Released or CommitmentStatus.Pending)
            return (null, "COMMITMENT_STATE_ERROR", "Only an open/amended commitment can be released.");
        if (request.Amount > commitment.OpenAmount)
            return (null, "COMMITMENT_STATE_ERROR",
                $"Release {request.Amount:0.00} exceeds the open commitment {commitment.OpenAmount:0.00} — release only the remaining open value (011 AC3).");

        var line = BudgetLines.FirstOrDefault(l =>
            l.ProjectId == projectId && l.Category == commitment.Category && l.PeriodId == commitment.PeriodId);
        if (line is not null) Consume(line, -request.Amount, nameof(ProjectBudgetLine.ConsumedCommitments));

        var released = commitment.OpenAmount - request.Amount;
        Set(commitment, nameof(ProjectCommitment.OpenAmount), released);
        Set(commitment, nameof(ProjectCommitment.Status), released == 0m ? CommitmentStatus.Released : CommitmentStatus.Amended);
        audit.Log(user, "release", "project_commitment", commitment.Id,
            $"Released {request.Amount:0.00} from commitment {commitment.SourceSystemId} ('{request.Reason}'); open {released:0.00}.");
        db.SaveChanges();
        return (commitment, null, null);
    }

    public (object? data, string? code, string? message) ApproveCommitment(CurrentUser approver, string projectId, string commitmentId)
    {
        if (!approver.Has("projects:approve"))
            return (null, "FORBIDDEN", "projects:approve permission required.");
        var commitment = Commitments.FirstOrDefault(c => c.Id == commitmentId && c.ProjectId == projectId);
        if (commitment is null) return (null, "COMMITMENT_NOT_FOUND", "Commitment not found.");
        if (commitment.Status != CommitmentStatus.Pending)
            return (null, "COMMITMENT_STATE_ERROR", "Only a pending commitment can be approved.");
        if (commitment.CreatedBy == approver.Id)
            return (null, "APPROVAL_MAKER_CHECKER", "Maker-checker: the proposer cannot approve their own commitment.");

        var line = BudgetLines.FirstOrDefault(l =>
            l.ProjectId == projectId && l.Category == commitment.Category && l.PeriodId == commitment.PeriodId);
        if (line is not null) Consume(line, commitment.OpenAmount, nameof(ProjectBudgetLine.ConsumedCommitments));
        Set(commitment, nameof(ProjectCommitment.Status), CommitmentStatus.Open);
        audit.Log(approver, "approve", "project_commitment", commitment.Id,
            $"Over-limit commitment {commitment.SourceSystemId} approved by {approver.Email} (budget override, consumes {commitment.OpenAmount:0.00}).");
        var race = SaveConsumption(out _);
        return race is not null ? (null, race, ConcurrenceMessage) : (commitment, null, null);
    }

    // ---- 012: actuals -------------------------------------------------------------------------

    public object ListActuals(string projectId) =>
        Actuals.Where(a => a.ProjectId == projectId).OrderByDescending(a => a.AccountingDate).ToList();

    public (object? data, string? code, string? message, bool replay) CreateActual(
        CurrentUser user, string projectId, CreateActualRequest request)
    {
        var err = Guards.Check(request.SourceKey, "SourceKey") ?? Guards.Check(request.Category, "Category")
            ?? Guards.Check(request.PeriodId, "PeriodId")
            ?? (request.Amount <= 0 ? "Amount must be greater than 0 — budget credits ride the linked-reversal path only (012 correction discipline)." : null)
            ?? (request.AccountingDate == default ? "AccountingDate is required." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err, false);
        var (project, code, message) = FindProject(projectId);
        if (project is null) return (null, code!, message!, false);
        if (ClosedGate(project) is { } gate) return (null, gate, "A closed project rejects new postings.", false);

        // 012 AC1: the same source key posts ONCE — replays return the original actual
        var existing = Actuals.FirstOrDefault(a => a.ProjectId == projectId && a.SourceKey == request.SourceKey);
        if (existing is not null) return (existing, null, null, true);

        // posting path period lock (FinanceGuards) — closed periods refuse at the door
        var (periodCode, periodMessage) = FinanceGuards.EnsurePeriodOpen(db, ec, request.AccountingDate);
        if (periodCode is not null) return (null, periodCode, periodMessage, false);

        var (outcome, line, consumeCode, consumeMessage, warning) =
            TryConsume(project, request.Category, request.PeriodId, request.Amount, actuals: true);
        if (consumeCode is not null) return (null, consumeCode, consumeMessage, false);

        var actual = new ProjectActual(numbers.Next("pac"), ec.TenantId, ec.EntityId, projectId,
            request.SourceKey, request.Category, request.PeriodId, request.AccountingDate, request.Amount,
            null, outcome == ConsumeOutcome.Pending ? ActualStatus.Pending : ActualStatus.Posted,
            user.Id, DateTimeOffset.UtcNow);
        db.Add(actual);
        audit.Log(user, "create", "project_actual", actual.Id,
            $"Actual {request.SourceKey} {request.Amount:0.00} on {request.Category}/{request.PeriodId}" +
            (outcome == ConsumeOutcome.Pending ? " — over limit under the approve policy, PENDING override approval." : " posted."));
        var race = SaveConsumption(out var unique);
        if (race is not null) return (null, race, ConcurrenceMessage, false);
        if (unique)
        {
            var winner = Actuals.FirstOrDefault(a => a.ProjectId == projectId && a.SourceKey == request.SourceKey);
            return (winner, null, null, true);
        }
        return (WrapWarning(actual, warning), null, null, false);
    }

    public (object? data, string? code, string? message) ReverseActual(
        CurrentUser user, string projectId, string actualId, ReverseActualRequest request)
    {
        var err = Guards.Check(request.Reason, "Reason");
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var original = Actuals.FirstOrDefault(a => a.Id == actualId && a.ProjectId == projectId);
        if (original is null) return (null, "ACTUAL_NOT_FOUND", "Actual not found.");
        if (original.Status != ActualStatus.Posted)
            return (null, "ACTUAL_STATE_ERROR", "A posted actual is corrected by ONE linked reversal; reversed/pending actuals cannot reverse again.");

        // 012 edge: a correction whose source period has closed routes to the CURRENT open
        // period (dated today) — it never backdates into the locked month
        var reversalDate = DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime);
        var (periodCode, periodMessage) = FinanceGuards.EnsurePeriodOpen(db, ec, reversalDate);
        if (periodCode is not null) return (null, periodCode, periodMessage);

        var line = BudgetLines.FirstOrDefault(l =>
            l.ProjectId == projectId && l.Category == original.Category && l.PeriodId == original.PeriodId);
        if (line is not null) Consume(line, -original.Amount, nameof(ProjectBudgetLine.ConsumedActuals));

        var reversal = new ProjectActual(numbers.Next("pac"), ec.TenantId, ec.EntityId, projectId,
            $"{original.SourceKey}-REV", original.Category, original.PeriodId, reversalDate, -original.Amount,
            original.Id, ActualStatus.Posted, user.Id, DateTimeOffset.UtcNow);
        db.Add(reversal);
        Set(original, nameof(ProjectActual.Status), ActualStatus.Reversed);
        audit.Log(user, "reverse", "project_actual", reversal.Id,
            $"Reversal of {original.Id} ({original.SourceKey}) for {-original.Amount:0.00}, dated {reversalDate:yyyy-MM-dd} in the current open period ('{request.Reason}'); the posted actual itself is immutable.");
        db.SaveChanges();
        return (reversal, null, null);
    }

    public (object? data, string? code, string? message) ApproveActual(CurrentUser approver, string projectId, string actualId)
    {
        if (!approver.Has("projects:approve"))
            return (null, "FORBIDDEN", "projects:approve permission required.");
        var actual = Actuals.FirstOrDefault(a => a.Id == actualId && a.ProjectId == projectId);
        if (actual is null) return (null, "ACTUAL_NOT_FOUND", "Actual not found.");
        if (actual.Status != ActualStatus.Pending)
            return (null, "ACTUAL_STATE_ERROR", "Only a pending actual can be approved.");
        if (actual.CreatedBy == approver.Id)
            return (null, "APPROVAL_MAKER_CHECKER", "Maker-checker: the proposer cannot approve their own actual.");

        var line = BudgetLines.FirstOrDefault(l =>
            l.ProjectId == projectId && l.Category == actual.Category && l.PeriodId == actual.PeriodId);
        if (line is not null) Consume(line, actual.Amount, nameof(ProjectBudgetLine.ConsumedActuals));
        Set(actual, nameof(ProjectActual.Status), ActualStatus.Posted);
        audit.Log(approver, "approve", "project_actual", actual.Id,
            $"Over-limit actual {actual.SourceKey} approved by {approver.Email} (budget override, consumes {actual.Amount:0.00}).");
        var race = SaveConsumption(out _);
        return race is not null ? (null, race, ConcurrenceMessage) : (actual, null, null);
    }

    // ---- 014: change requests -------------------------------------------------------------------

    public object ListChangeRequests(string projectId) =>
        ChangeRequests.Where(c => c.ProjectId == projectId).OrderByDescending(c => c.ProposedAt).ToList();

    public (object? data, string? code, string? message) CreateChangeRequest(
        CurrentUser user, string projectId, CreateChangeRequestRequest request)
    {
        var err = Guards.Check(request.Title, "Title", 200)
            ?? (request.BudgetImpact is < 0 ? "BudgetImpact must be 0 or greater." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var (project, code, message) = FindProject(projectId);
        if (project is null) return (null, code!, message!);
        if (ClosedGate(project) is { } gate) return (null, gate, "A closed project rejects new postings.");

        var cr = new ProjectChangeRequest(numbers.Next("pcr"), ec.TenantId, ec.EntityId, projectId,
            request.Title, request.ScopeImpact, request.BudgetImpact ?? 0m, request.RequestedEffectiveDate,
            null, ChangeRequestStatus.Pending, null, user.Id, DateTimeOffset.UtcNow, null, null,
            user.Id, DateTimeOffset.UtcNow);
        db.Add(cr);
        audit.Log(user, "propose", "project_change_request", cr.Id,
            $"Change request '{request.Title}' proposed (budget impact {cr.BudgetImpact:0.00}); non-effective until decided (014 AC1).");
        db.SaveChanges();
        return (cr, null, null);
    }

    public (object? data, string? code, string? message) ApproveChangeRequest(
        CurrentUser approver, string projectId, string changeRequestId)
    {
        if (!approver.Has("projects:approve"))
            return (null, "FORBIDDEN", "projects:approve permission required.");
        var cr = ChangeRequests.FirstOrDefault(c => c.Id == changeRequestId && c.ProjectId == projectId);
        if (cr is null) return (null, "CHANGE_REQUEST_NOT_FOUND", "Change request not found.");
        if (cr.Status != ChangeRequestStatus.Pending)
            return (null, "CHANGE_REQUEST_STATE_ERROR", "Only a pending change request can be approved.");
        if (cr.ProposedBy == approver.Id)
            return (null, "APPROVAL_MAKER_CHECKER", "Maker-checker: the proposer cannot approve their own change request.");

        var project = Projects.First(p => p.Id == projectId);
        // 014 AC2: approval writes the EFFECTIVE revision — the budget impact lands and the
        // effective date is stamped (requested date, else the approval-date rule)
        if (cr.BudgetImpact != 0m)
            db.Entry(project).Property(nameof(Project.Budget)).CurrentValue =
                (decimal)db.Entry(project).Property(nameof(Project.Budget)).CurrentValue + cr.BudgetImpact;
        var effective = cr.RequestedEffectiveDate ?? DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime);
        Set(cr, nameof(ProjectChangeRequest.Status), ChangeRequestStatus.Approved);
        Set(cr, nameof(ProjectChangeRequest.EffectiveDate), effective);
        Set(cr, nameof(ProjectChangeRequest.ApprovedBy), approver.Id);
        Set(cr, nameof(ProjectChangeRequest.ApprovedAt), DateTimeOffset.UtcNow);
        audit.Log(approver, "approve", "project_change_request", cr.Id,
            $"Change request '{cr.Title}' approved by {approver.Email}: budget {project.Budget - cr.BudgetImpact:0.00} → {project.Budget:0.00}, effective {effective:yyyy-MM-dd}.");
        db.SaveChanges();
        return (new
        {
            cr.Id, cr.Title, cr.Status, cr.EffectiveDate, cr.ApprovedBy, cr.ApprovedAt,
            appliedBudgetImpact = cr.BudgetImpact, projectBudget = project.Budget,
        }, null, null);
    }

    public (object? data, string? code, string? message) RejectChangeRequest(
        CurrentUser approver, string projectId, string changeRequestId, RejectChangeRequestRequest request)
    {
        if (!approver.Has("projects:approve"))
            return (null, "FORBIDDEN", "projects:approve permission required.");
        var err = Guards.Check(request.Rationale, "Rationale");
        if (err is not null) return (null, "DECISION_REASON_REQUIRED", $"Reviewer rationale is required: {err}");
        var cr = ChangeRequests.FirstOrDefault(c => c.Id == changeRequestId && c.ProjectId == projectId);
        if (cr is null) return (null, "CHANGE_REQUEST_NOT_FOUND", "Change request not found.");
        if (cr.Status != ChangeRequestStatus.Pending)
            return (null, "CHANGE_REQUEST_STATE_ERROR", "Only a pending change request can be rejected.");
        if (cr.ProposedBy == approver.Id)
            return (null, "APPROVAL_MAKER_CHECKER", "Maker-checker: the proposer cannot decide their own change request.");

        // 014 AC3: rejection preserves the request AND the plan values — nothing effective moves
        Set(cr, nameof(ProjectChangeRequest.Status), ChangeRequestStatus.Rejected);
        Set(cr, nameof(ProjectChangeRequest.RejectionRationale), request.Rationale);
        Set(cr, nameof(ProjectChangeRequest.ApprovedBy), approver.Id);
        Set(cr, nameof(ProjectChangeRequest.ApprovedAt), DateTimeOffset.UtcNow);
        audit.Log(approver, "reject", "project_change_request", cr.Id,
            $"Change request '{cr.Title}' rejected by {approver.Email} ('{request.Rationale}'); plan values untouched.");
        db.SaveChanges();
        return (cr, null, null);
    }

    // the warn policy posts through and reports the overshoot beside the row (013 AC2);
    // unwarned rows stay bare so reads keep the landed flat shape
    private static object WrapWarning(object row, string? warning) =>
        warning is null ? row : new { item = row, warning };
}
