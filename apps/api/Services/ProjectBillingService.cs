using System.Text.Json;
using Erp.Api.Data;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Erp.Api.Services;

// ASSETS-deep P5 — project billing & revenue handoff (ERP-ASSETS-015/016/017/020). Q-A3
// (ratified): this is preparation and lineage ONLY — the invoice document and its posting stay
// FINANCE/SALES-owned, so nothing here writes a journal and no FinanceGuards period lock runs.
// Fail-closed everywhere: a missing rate blocks the whole run (nothing partial is stored), an
// ambiguous rate-card pair rejects resolution until precedence is configured, and conversions
// consume the landed FINANCE fx resolver (exactly-one-or-block) — never an assumed rate.
// Every multi-write path commits in ONE SaveChanges; the milestone status is the EF concurrency
// token behind the maker-checked eligibility approval.
public sealed class ProjectBillingService(ErpDbContext db, EntityContext ec, INumberSeries numbers,
    IAuditRepository audit, IFxRateResolver fx) : IProjectBillingService
{
    private IQueryable<Project> Projects => db.Projects
        .Where(p => p.TenantId == ec.TenantId && p.LegalEntityId == ec.EntityId);
    private IQueryable<ProjectMilestone> Milestones => db.Set<ProjectMilestone>()
        .Where(m => m.TenantId == ec.TenantId && m.LegalEntityId == ec.EntityId);
    private IQueryable<ProjectBillingRequest> BillingRequests => db.Set<ProjectBillingRequest>()
        .Where(r => r.TenantId == ec.TenantId && r.LegalEntityId == ec.EntityId);
    private IQueryable<ProjectRateCard> RateCards => db.Set<ProjectRateCard>()
        .Where(c => c.TenantId == ec.TenantId && c.LegalEntityId == ec.EntityId);
    private IQueryable<TmBillingRun> Runs => db.Set<TmBillingRun>()
        .Where(r => r.TenantId == ec.TenantId && r.LegalEntityId == ec.EntityId);
    private IQueryable<TmChargeLine> ChargeLines => db.Set<TmChargeLine>()
        .Where(l => l.TenantId == ec.TenantId && l.LegalEntityId == ec.EntityId);
    private IQueryable<RevrecBatch> Batches => db.Set<RevrecBatch>()
        .Where(b => b.TenantId == ec.TenantId && b.LegalEntityId == ec.EntityId);
    private IQueryable<ProjectCurrencyConversion> Conversions => db.Set<ProjectCurrencyConversion>()
        .Where(c => c.TenantId == ec.TenantId && c.LegalEntityId == ec.EntityId);
    private IQueryable<ProjectTimeEntry> TimeEntries => db.Set<ProjectTimeEntry>()
        .Where(e => e.TenantId == ec.TenantId && e.LegalEntityId == ec.EntityId);
    private IQueryable<ProjectExpense> Expenses => db.Set<ProjectExpense>()
        .Where(e => e.TenantId == ec.TenantId && e.LegalEntityId == ec.EntityId);
    private IQueryable<Employment> Workers => db.Employments
        .Where(w => w.TenantId == ec.TenantId && w.LegalEntityId == ec.EntityId);

    private void Set<T>(object entity, string name, T value) =>
        db.Entry(entity).Property(name).CurrentValue = value;

    private (Project? project, string? code, string? message) FindProject(string projectId)
    {
        var project = Projects.FirstOrDefault(p => p.Id == projectId);
        return project is null ? (null, "PROJECT_NOT_FOUND", "Project not found.") : (project, null, null);
    }

    // closed projects reject new billing preparation (the landed 002 AC3 gate)
    private static string? ClosedGate(Project project) =>
        project.Status == ProjectStatus.Closed ? "PROJECT_STATE_ERROR" : null;

    private static decimal Round2(decimal value) => decimal.Round(value, 2, MidpointRounding.ToEven);

    // fix F-2 — the percentage-total advisory-lock key (per tenant/entity/project/version)
    private string PctLockKey(string projectId, string contractVersion) =>
        $"p5pct:{ec.TenantId}:{ec.EntityId}:{projectId}:{contractVersion}";

    // a priced candidate of the billing run before the cap is applied
    private sealed record Candidate(string SourceType, string SourceId, DateOnly ServiceDate,
        string? RateCardId, decimal? Rate, decimal Quantity, decimal Amount);

    // ---- 015: milestones ------------------------------------------------------------------

    public object ListMilestones(string projectId) =>
        Milestones.Where(m => m.ProjectId == projectId).OrderBy(m => m.CreatedAt).ToList()
            .Select(m => MilestoneView(m,
                BillingRequests.Where(r => r.MilestoneId == m.Id).ToList()))
            .ToList();

    public (object? data, string? code, string? message) CreateMilestone(CurrentUser user, string projectId,
        CreateMilestoneRequest request)
    {
        var err = Guards.Check(request.ContractVersion, "ContractVersion", 40)
            ?? Guards.Check(request.Name, "Name", 200)
            ?? (request.Amount is null && request.Percentage is null
                ? "A milestone needs an amount or a percentage." : null)
            ?? (request.Amount is <= 0 ? "Amount must be greater than 0." : null)
            ?? (request.Percentage is <= 0 or > 100 ? "Percentage must be between 0 and 100." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var (project, code, message) = FindProject(projectId);
        if (project is null) return (null, code!, message!);
        if (ClosedGate(project) is { } gate)
            return (null, gate, "A closed project rejects new billing preparation.");

        // 015 AC3: contract percentage totals are validated against the agreement rule (≤ 100).
        // fix F-2: pg_advisory_xact_lock serializes the committed-percentage read + insert per
        // contract version (the FINANCE carryovers precedent) — join Idem.Wrap's transaction
        // when it opened one, own one otherwise, so the xact-scoped lock lives until THIS
        // request commits and two concurrent creates cannot both read the same committed total.
        var ownsTx = db.Database.CurrentTransaction is null;
        using var tx = ownsTx ? db.Database.BeginTransaction() : null;
        db.Database.ExecuteSql($"SELECT pg_advisory_xact_lock(hashtext({PctLockKey(projectId, request.ContractVersion)})::bigint)");

        if (request.Percentage is { } pct)
        {
            var committed = Milestones.Where(m => m.ProjectId == projectId
                    && m.ContractVersion == request.ContractVersion)
                .ToList().Sum(m => m.Percentage ?? 0m);
            if (committed + pct > 100m)
                return (null, "MILESTONE_PERCENTAGE_TOTAL_INVALID",
                    $"Contract {request.ContractVersion} milestones already commit {committed:0.##}% — " +
                    $"adding {pct:0.##}% would exceed the 100% agreement rule.");
        }

        var milestone = new ProjectMilestone(numbers.Next("pms"), ec.TenantId, ec.EntityId, projectId,
            request.ContractVersion, request.Name, request.Amount, request.Percentage,
            request.DueRule ?? "OnAcceptance", MilestoneStatus.Pending,
            null, null, null, null, null, null, null, null, user.Id, DateTimeOffset.UtcNow);
        db.Add(milestone);
        audit.Log(user, "create", "project_milestone", milestone.Id,
            $"Milestone '{request.Name}' on contract {request.ContractVersion}: " +
            (request.Amount is { } a ? $"{a:0.00} {project.Currency}" : $"{request.Percentage:0.##}%") +
            $", due {milestone.DueRule} — invoice-eligibility pending evidence + approval.");
        db.SaveChanges();
        tx?.Commit();
        return (MilestoneView(milestone, []), null, null);
    }

    public (object? data, string? code, string? message) RecordEvidence(CurrentUser user, string projectId,
        string milestoneId, MilestoneEvidenceRequest request)
    {
        var err = Guards.Check(request.EvidenceType, "EvidenceType", 60)
            ?? Guards.Check(request.EvidenceRef, "EvidenceRef", 120)
            ?? (request.EvidencedAt == default ? "EvidencedAt is required." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var milestone = Milestones.FirstOrDefault(m => m.Id == milestoneId && m.ProjectId == projectId);
        if (milestone is null) return (null, "MILESTONE_NOT_FOUND", "Milestone not found.");
        if (milestone.Status == MilestoneStatus.InvoiceEligible)
            return (null, "MILESTONE_STATE_ERROR",
                "An invoice-eligible milestone cannot take new evidence — revoke the current acceptance first.");

        Set(milestone, nameof(ProjectMilestone.EvidenceType), request.EvidenceType);
        Set(milestone, nameof(ProjectMilestone.EvidenceRef), request.EvidenceRef);
        Set(milestone, nameof(ProjectMilestone.EvidencedAt), request.EvidencedAt);
        Set(milestone, nameof(ProjectMilestone.Status), MilestoneStatus.Pending);
        audit.Log(user, "record-evidence", "project_milestone", milestone.Id,
            $"Acceptance evidence '{request.EvidenceType}' ({request.EvidenceRef}) dated " +
            $"{request.EvidencedAt:yyyy-MM-dd} recorded — approval still required for eligibility.");
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateConcurrencyException)
        {
            // fix M-2: an approval/revocation moved the status token concurrently
            db.ChangeTracker.Clear();
            return (null, "MILESTONE_STATE_ERROR",
                "The milestone moved concurrently; the retry carried a stale snapshot and wrote nothing.");
        }
        return (MilestoneView(milestone,
            BillingRequests.Where(r => r.MilestoneId == milestone.Id).ToList()), null, null);
    }

    public (object? data, string? code, string? message) RevokeEvidence(CurrentUser approver, string projectId,
        string milestoneId, RevokeMilestoneEvidenceRequest request)
    {
        if (!approver.Has("projects:approve"))
            return (null, "FORBIDDEN", "projects:approve permission required.");
        var err = Guards.Check(request.Reason, "Reason", 300);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var milestone = Milestones.FirstOrDefault(m => m.Id == milestoneId && m.ProjectId == projectId);
        if (milestone is null) return (null, "MILESTONE_NOT_FOUND", "Milestone not found.");
        if (milestone.Status == MilestoneStatus.EvidenceRevoked)
            return (null, "MILESTONE_STATE_ERROR", "The milestone evidence is already revoked.");

        // 015 edge: a released billing request is NEVER deleted — the milestone flips to
        // EvidenceRevoked and the correction workflow rides the retained request + audit
        Set(milestone, nameof(ProjectMilestone.Status), MilestoneStatus.EvidenceRevoked);
        Set(milestone, nameof(ProjectMilestone.EvidenceRevokedBy), approver.Id);
        Set(milestone, nameof(ProjectMilestone.EvidenceRevokedAt), DateTimeOffset.UtcNow);
        Set(milestone, nameof(ProjectMilestone.EvidenceRevokedReason), request.Reason);
        audit.Log(approver, "revoke-evidence", "project_milestone", milestone.Id,
            $"Acceptance evidence revoked by {approver.Email} ('{request.Reason}') — released billing " +
            "requests retained for the correction workflow.");
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateConcurrencyException)
        {
            // fix M-2: an approval/revocation moved the status token concurrently
            db.ChangeTracker.Clear();
            return (null, "MILESTONE_STATE_ERROR",
                "The milestone moved concurrently; the retry carried a stale snapshot and wrote nothing.");
        }
        return (MilestoneView(milestone,
            BillingRequests.Where(r => r.MilestoneId == milestone.Id).ToList()), null, null);
    }

    public (object? data, string? code, string? message) ApproveMilestone(CurrentUser approver, string projectId,
        string milestoneId)
    {
        if (!approver.Has("projects:approve"))
            return (null, "FORBIDDEN", "projects:approve permission required.");
        var milestone = Milestones.FirstOrDefault(m => m.Id == milestoneId && m.ProjectId == projectId);
        if (milestone is null) return (null, "MILESTONE_NOT_FOUND", "Milestone not found.");
        if (milestone.Status != MilestoneStatus.Pending)
            return (null, "MILESTONE_STATE_ERROR",
                milestone.Status == MilestoneStatus.EvidenceRevoked
                    ? "Revoked evidence must be re-recorded before the milestone can be approved."
                    : "Only a pending milestone can be approved.");
        // 015 AC1: acceptance evidence is a hard precondition of invoice-eligibility
        if (milestone.EvidenceRef is null)
            return (null, "MILESTONE_NOT_INVOICE_ELIGIBLE",
                "Acceptance evidence is required before the milestone can become invoice-eligible (015 AC1).");
        if (milestone.CreatedBy == approver.Id)
            return (null, "APPROVAL_MAKER_CHECKER",
                "Maker-checker: the creator cannot approve their own milestone.");

        Set(milestone, nameof(ProjectMilestone.ApprovedBy), approver.Id);
        Set(milestone, nameof(ProjectMilestone.ApprovedAt), DateTimeOffset.UtcNow);
        Set(milestone, nameof(ProjectMilestone.Status), MilestoneStatus.InvoiceEligible);
        audit.Log(approver, "approve", "project_milestone", milestone.Id,
            $"Milestone '{milestone.Name}' approved invoice-eligible by {approver.Email} " +
            $"(evidence {milestone.EvidenceRef}).");
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateConcurrencyException)
        {
            // the status token matched zero rows — another approver moved it concurrently
            db.ChangeTracker.Clear();
            return (null, "MILESTONE_STATE_ERROR",
                "The milestone was approved or revoked concurrently; the retry carried a stale snapshot and wrote nothing.");
        }
        return (MilestoneView(milestone,
            BillingRequests.Where(r => r.MilestoneId == milestone.Id).ToList()), null, null);
    }

    public (object? data, string? code, string? message) CreateBillingRequest(CurrentUser user, string projectId,
        string milestoneId)
    {
        var (project, code, message) = FindProject(projectId);
        if (project is null) return (null, code!, message!);
        var milestone = Milestones.FirstOrDefault(m => m.Id == milestoneId && m.ProjectId == projectId);
        if (milestone is null) return (null, "MILESTONE_NOT_FOUND", "Milestone not found.");
        if (milestone.Status != MilestoneStatus.InvoiceEligible)
            return (null, "MILESTONE_NOT_INVOICE_ELIGIBLE",
                "A billing request requires an invoice-eligible milestone (acceptance evidence + approval, 015 AC1).");

        var amount = Round2(milestone.Amount ?? (milestone.Percentage ?? 0m) * project.Budget);
        var request = new ProjectBillingRequest(numbers.Next("pbr"), ec.TenantId, ec.EntityId, projectId,
            milestone.Id, milestone.ContractVersion, amount, project.Currency,
            user.Id, DateTimeOffset.UtcNow);
        db.Add(request);
        audit.Log(user, "create", "project_billing_request", request.Id,
            $"Billing request {amount:0.00} {project.Currency} prepared for milestone '{milestone.Name}' " +
            $"(contract {milestone.ContractVersion}) — invoice document remains FINANCE/SALES-owned (Q-A3).");
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return (null, "BILLING_REQUEST_EXISTS",
                "At most one billing request per milestone and contract version (015 AC2) — one already exists.");
        }
        return (request, null, null);
    }

    private static object MilestoneView(ProjectMilestone m, List<ProjectBillingRequest> requests) => new
    {
        m.Id, m.ProjectId, m.ContractVersion, m.Name, m.Amount, m.Percentage, m.DueRule,
        status = m.Status.ToString(), m.EvidenceType, m.EvidenceRef, m.EvidencedAt,
        m.ApprovedBy, m.ApprovedAt, m.EvidenceRevokedReason, billingRequests = requests,
    };

    // ---- 016: rate cards + T&M billing run -------------------------------------------------

    public object ListRateCards(string projectId) =>
        RateCards.Where(c => c.ProjectId == projectId).OrderBy(c => c.EffectiveFrom).ToList();

    public (object? data, string? code, string? message) CreateRateCard(CurrentUser user, string projectId,
        CreateRateCardRequest request)
    {
        var err = Guards.Check(request.ContractVersion, "ContractVersion", 40)
            ?? Guards.Check(request.Role, "Role", 60)
            ?? (request.Rate <= 0 ? "Rate must be greater than 0." : null)
            ?? (request.EffectiveFrom == default ? "EffectiveFrom is required." : null)
            ?? (request.EffectiveTo is { } to && to < request.EffectiveFrom
                ? "EffectiveTo must not precede EffectiveFrom." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var (project, code, message) = FindProject(projectId);
        if (project is null) return (null, code!, message!);
        var currency = request.Currency.Trim().ToUpperInvariant();
        // rate cards price in the project currency — a cross-currency card is a configuration
        // error, not a conversion opportunity (fail-closed, 016)
        if (currency != project.Currency)
            return (null, "VALIDATION_ERROR",
                $"Rate cards price in the project currency ({project.Currency}); {currency} was supplied.");

        var card = new ProjectRateCard(numbers.Next("prc"), ec.TenantId, ec.EntityId, projectId,
            request.ContractVersion, request.Role, request.Rate, currency,
            request.EffectiveFrom, request.EffectiveTo, request.Precedence ?? 0,
            user.Id, DateTimeOffset.UtcNow);
        db.Add(card);
        audit.Log(user, "create", "project_rate_card", card.Id,
            $"Rate card {request.Role} at {request.Rate:0.00} {currency}/unit for contract " +
            $"{request.ContractVersion}, effective {request.EffectiveFrom:yyyy-MM-dd}.." +
            $"{request.EffectiveTo?.ToString("yyyy-MM-dd") ?? "open"} (precedence {card.Precedence}).");
        db.SaveChanges();
        return (card, null, null);
    }

    public object ListTmBillingRuns(string projectId) =>
        Runs.Where(r => r.ProjectId == projectId).OrderByDescending(r => r.CreatedAt).ToList()
            .Select(r => RunView(r, ChargeLines.Where(l => l.RunId == r.Id).ToList(), []))
            .ToList();

    // rate resolution by contract/role/service date; the worker's employment category is the
    // billing role (Q-A4 seam — the PEOPLE classification is the documented join, never a guess)
    private static (ProjectRateCard? card, string? code, string? message) ResolveRate(
        List<ProjectRateCard> cards, string role, DateOnly serviceDate)
    {
        var matching = cards.Where(c => c.Role == role && c.EffectiveFrom <= serviceDate
                && (c.EffectiveTo is null || serviceDate <= c.EffectiveTo))
            .ToList();
        if (matching.Count == 0) return (null, "RATE_MISSING",
            $"No effective rate card covers role {role} on {serviceDate:yyyy-MM-dd} — billing is blocked (016 AC1, fail-closed).");
        var top = matching.Where(c => c.Precedence == matching.Max(x => x.Precedence)).ToList();
        // 016 edge: same-precedence cards with differing rates on one service date are an
        // ambiguous configuration — resolution rejects until precedence is explicit
        if (top.Select(c => c.Rate).Distinct().Count() > 1)
            return (null, "RATE_AMBIGUOUS",
                $"Multiple rate cards cover role {role} on {serviceDate:yyyy-MM-dd} with differing rates — " +
                "configure explicit precedence before billing (016 edge).");
        return (top.OrderByDescending(c => c.EffectiveFrom).First(), null, null);
    }

    public (object? data, string? code, string? message) CreateTmBillingRun(CurrentUser user, string projectId,
        CreateTmBillingRunRequest request)
    {
        var err = Guards.Check(request.ContractVersion, "ContractVersion", 40)
            ?? (request.PeriodStart == default ? "PeriodStart is required." : null)
            ?? (request.PeriodEnd < request.PeriodStart ? "PeriodEnd must not precede PeriodStart." : null)
            ?? (request.CapAmount is <= 0 ? "CapAmount must be greater than 0 when supplied." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var (project, code, message) = FindProject(projectId);
        if (project is null) return (null, code!, message!);
        if (ClosedGate(project) is { } gate)
            return (null, gate, "A closed project rejects new billing preparation.");

        var cards = RateCards.Where(c => c.ProjectId == projectId
                && c.ContractVersion == request.ContractVersion).ToList();
        var charged = ChargedSources(projectId);

        // ---- select candidates: billable time + billable expenses in the window -----------
        var timeCandidates = TimeEntries.Where(e => e.ProjectId == projectId
                && e.Billable && e.WorkDate >= request.PeriodStart && e.WorkDate <= request.PeriodEnd)
            .OrderBy(e => e.WorkDate).ThenBy(e => e.Id).ToList();
        var expenseCandidates = Expenses.Where(e => e.ProjectId == projectId
                && e.Billable && e.ExpenseDate >= request.PeriodStart && e.ExpenseDate <= request.PeriodEnd)
            .OrderBy(e => e.ExpenseDate).ThenBy(e => e.Id).ToList();

        var excluded = new List<object>();
        foreach (var entry in timeCandidates.Where(e => e.ApprovedHours is null or 0m))
            excluded.Add(new { sourceType = "Time", sourceId = entry.Id, reason = "TIME_NOT_APPROVED" });
        foreach (var entry in timeCandidates.Where(e => e.ApprovedHours > 0m && charged.Contains($"Time|{e.Id}")))
            excluded.Add(new { sourceType = "Time", sourceId = entry.Id, reason = "ALREADY_CHARGED" });
        foreach (var expense in expenseCandidates.Where(e => charged.Contains($"Expense|{e.Id}")))
            excluded.Add(new { sourceType = "Expense", sourceId = expense.Id, reason = "ALREADY_CHARGED" });

        var workerRoles = Workers.ToList()
            .Where(w => timeCandidates.Any(e => e.WorkerId == w.Id))
            .GroupBy(w => w.Id).ToDictionary(g => g.Key, g => g.First().CategoryCode);

        // ---- resolve rates BEFORE writing anything: missing/ambiguous aborts the whole run --
        var candidates = new List<Candidate>();
        foreach (var entry in timeCandidates.Where(e => e.ApprovedHours > 0m && !charged.Contains($"Time|{e.Id}")))
        {
            if (!workerRoles.TryGetValue(entry.WorkerId, out var role))
                return (null, "RATE_MISSING",
                    $"Worker {entry.WorkerId} has no employment record — no billing role, run blocked.");
            var (card, rateCode, rateMessage) = ResolveRate(cards, role, entry.WorkDate);
            if (card is null) return (null, rateCode!, rateMessage!);
            candidates.Add(new Candidate("Time", entry.Id, entry.WorkDate, card.Id, card.Rate,
                entry.ApprovedHours!.Value, Round2(card.Rate * entry.ApprovedHours.Value)));
        }
        foreach (var expense in expenseCandidates.Where(e => !charged.Contains($"Expense|{e.Id}")))
        {
            // expense lines recover at the booked functional amount (the expense's own fx
            // lineage rides on the source row — no rate card applies)
            candidates.Add(new Candidate("Expense", expense.Id, expense.ExpenseDate, null, null,
                1m, expense.FunctionalAmount));
        }

        // ---- fix F-1: the cap is a CONTRACT-period budget — prior runs' charge lines for the
        // same (project, contract version) count against it before this run starts
        var versionRunIds = Runs.Where(r => r.ProjectId == projectId
                && r.ContractVersion == request.ContractVersion).Select(r => r.Id).ToList();
        var priorConsumed = ChargeLines.Where(l => l.ProjectId == projectId
                && versionRunIds.Contains(l.RunId)).Sum(l => (decimal?)l.Amount) ?? 0m;

        var attempt = 0;
        while (true)
        {
            var (included, capExclusions, applied) = ApplyCap(candidates, request.CapAmount, priorConsumed);
            var exclusions = excluded.Concat(capExclusions).ToList();

            var run = new TmBillingRun(numbers.Next("tbr"), ec.TenantId, ec.EntityId, projectId,
                request.ContractVersion, request.PeriodStart, request.PeriodEnd, request.CapAmount,
                Round2(applied),
                request.CapAmount is { } capValue ? Round2(capValue - priorConsumed - applied) : null,
                user.Id, DateTimeOffset.UtcNow);
            foreach (var candidate in included)
            {
                db.Add(new TmChargeLine(numbers.Next("tcl"), ec.TenantId, ec.EntityId, projectId, run.Id,
                    Enum.Parse<ChargeSourceType>(candidate.SourceType), candidate.SourceId,
                    candidate.ServiceDate, candidate.RateCardId, candidate.Rate,
                    candidate.Quantity, candidate.Amount, project.Currency,
                    user.Id, DateTimeOffset.UtcNow));
            }
            db.Add(run);
            audit.Log(user, "create", "tm_billing_run", run.Id,
                $"T&M billing run for contract {request.ContractVersion} " +
                $"{request.PeriodStart:yyyy-MM-dd}..{request.PeriodEnd:yyyy-MM-dd}: " +
                $"{included.Count} charge line(s), {Round2(applied):0.00} {project.Currency}" +
                (request.CapAmount is { } c
                    ? $" against contract cap {c:0.00} with {Round2(priorConsumed):0.00} already consumed " +
                      $"(balance {Round2(c - priorConsumed - applied):0.00})"
                    : "") +
                $", {exclusions.Count} excluded source(s).");
            try
            {
                db.SaveChanges(); // run + all charge lines in ONE transaction
            }
            catch (DbUpdateException ex) when (attempt++ == 0
                && ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // fix M-1: a concurrent run charged a source line first — re-read the charged
                // set (and the contract consumption), drop the newly-charged candidates as
                // ALREADY_CHARGED, rebuild, retry once
                db.ChangeTracker.Clear();
                charged = ChargedSources(projectId);
                var dropped = candidates.Where(c2 => charged.Contains($"{c2.SourceType}|{c2.SourceId}")).ToList();
                candidates = candidates.Where(c2 => !charged.Contains($"{c2.SourceType}|{c2.SourceId}")).ToList();
                foreach (var d in dropped)
                    excluded.Add(new { sourceType = d.SourceType, sourceId = d.SourceId,
                        reason = "ALREADY_CHARGED" });
                versionRunIds = Runs.Where(r => r.ProjectId == projectId
                        && r.ContractVersion == request.ContractVersion).Select(r => r.Id).ToList();
                priorConsumed = ChargeLines.Where(l => l.ProjectId == projectId
                        && versionRunIds.Contains(l.RunId)).Sum(l => (decimal?)l.Amount) ?? 0m;
                continue;
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // fix M-1: still colliding on the retry — conflict honestly, never double-charge
                db.ChangeTracker.Clear();
                return (null, "TM_RUN_SOURCE_CONFLICT",
                    "The source lines collided with the persisted charge set on the retry — the run conflicts rather than double-charges.");
            }

            var lines = ChargeLines.Where(l => l.RunId == run.Id).ToList();
            return (RunView(run, lines, exclusions), null, null);
        }
    }

    // a source time/expense row is chargeable at most once across runs (fix M-1 re-reads this)
    private HashSet<string> ChargedSources(string projectId) =>
        ChargeLines.Where(l => l.ProjectId == projectId)
            .Select(l => $"{l.SourceType}|{l.SourceId}").ToHashSet();

    // fix F-1 — cap application over the CONTRACT period: priorConsumed = Σ charge lines of
    // prior runs on the same (project, contract version); within-run, candidates apply in
    // date order with a 0.01h partial floor for time lines (expenses exclude whole)
    private static (List<Candidate> included, List<object> capExclusions, decimal applied) ApplyCap(
        List<Candidate> candidates, decimal? cap, decimal priorConsumed)
    {
        var included = new List<Candidate>();
        var capExclusions = new List<object>();
        decimal applied = 0m;
        foreach (var candidate in candidates)
        {
            if (cap is not { } limit)
            {
                applied += candidate.Amount;
                included.Add(candidate);
                continue;
            }
            var remaining = limit - priorConsumed - applied;
            if (candidate.Amount <= remaining)
            {
                applied += candidate.Amount;
                included.Add(candidate);
                continue;
            }
            // partial charge up to the cap remainder; the uncharged rest is reason-coded
            var partial = candidate.Rate is > 0 ? Math.Floor(remaining / candidate.Rate.Value * 100m) / 100m : 0m;
            if (partial > 0m)
            {
                var partialAmount = Round2(candidate.Rate!.Value * partial);
                applied += partialAmount;
                included.Add(candidate with { Quantity = partial, Amount = partialAmount });
            }
            capExclusions.Add(new { sourceType = candidate.SourceType, sourceId = candidate.SourceId,
                reason = "CAP_EXHAUSTED" });
        }
        return (included, capExclusions, applied);
    }

    private static object RunView(TmBillingRun r, List<TmChargeLine> lines, List<object> excluded) => new
    {
        r.Id, r.ProjectId, r.ContractVersion, r.PeriodStart, r.PeriodEnd, r.CapAmount,
        r.AppliedAmount, r.CapBalance,
        lines = lines.Select(l => new
        {
            l.Id, sourceType = l.SourceType.ToString(), sourceId = l.SourceId, l.ServiceDate,
            l.RateCardId, l.Rate, l.Quantity, l.Amount, l.Currency,
        }),
        excluded,
    };

    // ---- 017: revenue-recognition export ----------------------------------------------------

    public (object? data, string? code, string? message) GetRevrecExport(string projectId, string batchId)
    {
        var batch = Batches.FirstOrDefault(b => b.Id == batchId && b.ProjectId == projectId);
        return batch is null ? (null, "BATCH_NOT_FOUND", "Revrec batch not found.") : (BatchView(batch), null, null);
    }

    public (object? data, string? code, string? message, bool replay) CreateRevrecExport(CurrentUser user,
        string projectId, CreateRevrecExportRequest request)
    {
        var err = Guards.Check(request.BatchKey, "BatchKey", 80);
        if (err is not null) return (null, "VALIDATION_ERROR", err, false);
        var (project, code, message) = FindProject(projectId);
        if (project is null) return (null, code!, message!, false);

        // 017 AC2: the batch key is the replay handle — the stored row returns the SAME ids,
        // but a replay with DIFFERING filters conflicts instead of silently returning the
        // stored batch (fix M-4; the stored columns are the persisted filter fingerprint)
        if (Batches.FirstOrDefault(b => b.ProjectId == projectId && b.BatchKey == request.BatchKey)
                is { } stored)
        {
            if (!SameFilter(stored, request))
                return (null, "BATCH_FILTER_CONFLICT",
                    "This batch key was already used with a different contract version or period — replays must repeat the original filters.", false);
            return (BatchView(stored), null, null, true);
        }

        var batchId = numbers.Next("rrb");
        var runVersions = Runs.Where(r => r.ProjectId == projectId).ToDictionary(r => r.Id, r => r.ContractVersion);
        var milestones = Milestones.Where(m => m.ProjectId == projectId
                && (request.ContractVersion == null || m.ContractVersion == request.ContractVersion))
            .OrderBy(m => m.CreatedAt).ToList();
        var versionRunIds = request.ContractVersion is null ? null : runVersions
            .Where(kv => kv.Value == request.ContractVersion).Select(kv => kv.Key).ToList();
        // fix M-3: a supplied period also filters the charge-line events by service date
        // (milestone events keep their own date semantics — contract-version-scoped, dated
        // at approval, never period-filtered)
        var chargeLines = ChargeLines.Where(l => l.ProjectId == projectId
                && (versionRunIds == null || versionRunIds.Contains(l.RunId))
                && (request.PeriodStart == null || l.ServiceDate >= request.PeriodStart)
                && (request.PeriodEnd == null || l.ServiceDate <= request.PeriodEnd))
            .OrderBy(l => l.ServiceDate).ToList();

        var events = new List<Dictionary<string, object?>>();
        var excluded = new List<object>();
        // milestone events: eligible milestones acknowledge; everything else is reason-coded
        foreach (var m in milestones)
        {
            var amount = Round2(m.Amount ?? (m.Percentage ?? 0m) * project.Budget);
            switch (m.Status)
            {
                case MilestoneStatus.InvoiceEligible when amount > 0m:
                    events.Add(Event(batchId, events.Count, "MILESTONE_BILLING", projectId,
                        m.ContractVersion,
                        m.ApprovedAt?.UtcDateTime.ToString("yyyy-MM-dd")
                            ?? m.CreatedAt.UtcDateTime.ToString("yyyy-MM-dd"),
                        amount, project.Currency,
                        new { amount, percentage = m.Percentage, dueRule = m.DueRule },
                        "project_milestones", m.Id,
                        new { milestoneId = m.Id, evidenceRef = m.EvidenceRef }));
                    break;
                case MilestoneStatus.InvoiceEligible:
                    // 017 edge: no measurable amount (percentage × zero contract value) —
                    // returned unprocessable, never derived into an accounting conclusion
                    excluded.Add(new { sourceType = "project_milestones", sourceId = m.Id,
                        reason = "MEASURE_INPUT_MISSING" });
                    break;
                case MilestoneStatus.Pending when m.EvidenceRef is null:
                    excluded.Add(new { sourceType = "project_milestones", sourceId = m.Id,
                        reason = "EVIDENCE_MISSING" });
                    break;
                case MilestoneStatus.Pending:
                    excluded.Add(new { sourceType = "project_milestones", sourceId = m.Id,
                        reason = "APPROVAL_MISSING" });
                    break;
                default:
                    excluded.Add(new { sourceType = "project_milestones", sourceId = m.Id,
                        reason = "EVIDENCE_REVOKED" });
                    break;
            }
        }

        // charge-line events carry the full lineage: run, rate card, source time/expense row
        foreach (var l in chargeLines)
        {
            var expense = l.SourceType == ChargeSourceType.Expense
                ? Expenses.FirstOrDefault(e => e.Id == l.SourceId)
                : null;
            var source = l.SourceType == ChargeSourceType.Time
                ? TimeEntries.FirstOrDefault(e => e.Id == l.SourceId)
                : null;
            events.Add(Event(batchId, events.Count, "TM_CHARGE", projectId,
                runVersions.GetValueOrDefault(l.RunId), l.ServiceDate.ToString("yyyy-MM-dd"),
                l.Amount, l.Currency,
                new { quantity = l.Quantity, rate = l.Rate, hours = source?.ApprovedHours },
                "tm_charge_lines", l.Id,
                new Dictionary<string, object?>
                {
                    ["chargeLineId"] = l.Id,
                    ["sourceId"] = l.SourceId,
                    ["rateCardId"] = l.RateCardId,
                    ["sourceFxRateRef"] = expense?.FxRateRef,
                }));
        }

        // unapproved billable time in the window is reason-coded out of the export (017 AC3)
        if (request.PeriodStart is { } from && request.PeriodEnd is { } to)
        {
            var unapprovedIds = TimeEntries.Where(e => e.ProjectId == projectId && e.Billable
                    && e.WorkDate >= from && e.WorkDate <= to
                    && (e.ApprovedHours == null || e.ApprovedHours == 0m))
                .OrderBy(e => e.WorkDate).Select(e => e.Id).ToList();
            foreach (var entryId in unapprovedIds)
                excluded.Add(new { sourceType = "project_time_entries", sourceId = entryId,
                    reason = "TIME_NOT_APPROVED" });
        }

        var batch = new RevrecBatch(batchId, ec.TenantId, ec.EntityId, projectId,
            request.BatchKey, request.ContractVersion, request.PeriodStart, request.PeriodEnd,
            JsonSerializer.Serialize(events, Idem.JsonOptions),
            JsonSerializer.Serialize(excluded, Idem.JsonOptions),
            user.Id, DateTimeOffset.UtcNow);
        db.Add(batch);
        audit.Log(user, "create", "revrec_batch", batch.Id,
            $"Revrec export batch '{request.BatchKey}' with {events.Count} acknowledged event(s), " +
            $"{excluded.Count} reason-coded exclusion(s) — interface payload only, no journal (017).");
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // fix M-1: a concurrent request inserted the same batchKey first — replay
            // semantics: return the winner's stored batch (its filters must match this
            // request, else the collision is honest)
            db.ChangeTracker.Clear();
            var winner = Batches.FirstOrDefault(b => b.ProjectId == projectId
                && b.BatchKey == request.BatchKey);
            if (winner is null || !SameFilter(winner, request))
                return (null, "REVREC_BATCH_CONFLICT",
                    "The batch key collided with a concurrent export whose filters do not match this request.", false);
            return (BatchView(winner), null, null, true);
        }
        return (BatchView(batch), null, null, false);
    }

    // fix M-4 — the persisted filter columns are the replay fingerprint
    private static bool SameFilter(RevrecBatch stored, CreateRevrecExportRequest request) =>
        stored.ContractVersion == request.ContractVersion
        && stored.PeriodStart == request.PeriodStart
        && stored.PeriodEnd == request.PeriodEnd;

    // the acknowledged event id is minted once, rides the stored batch, and replays unchanged
    private static Dictionary<string, object?> Event(string batchId, int index, string eventType,
        string projectId, string? contractVersion, string eventDate, decimal amount, string currency,
        object measureInputs, string sourceType, string sourceId, object lineage) => new()
    {
        ["eventId"] = $"{batchId}-E{index + 1}",
        ["eventType"] = eventType,
        ["projectId"] = projectId,
        ["contractVersion"] = contractVersion,
        ["eventDate"] = eventDate,
        ["amount"] = amount,
        ["currency"] = currency,
        ["measureInputs"] = measureInputs,
        ["sourceType"] = sourceType,
        ["sourceId"] = sourceId,
        ["lineage"] = lineage,
    };

    private static object BatchView(RevrecBatch batch) => new
    {
        batch.Id, batch.BatchKey, batch.ProjectId, batch.ContractVersion,
        batch.PeriodStart, batch.PeriodEnd,
        events = JsonSerializer.Deserialize<List<JsonElement>>(batch.EventsJson, Idem.JsonOptions),
        excluded = JsonSerializer.Deserialize<List<JsonElement>>(batch.ExcludedJson, Idem.JsonOptions),
        batch.CreatedAt,
    };

    // ---- 020: currency basis -----------------------------------------------------------------

    public object ListConversions(string projectId) =>
        Conversions.Where(c => c.ProjectId == projectId).OrderBy(c => c.ConversionDate).ToList();

    public (object? data, string? code, string? message) CreateConversion(CurrentUser user, string projectId,
        CreateCurrencyConversionRequest request)
    {
        var err = (request.ConversionDate == default ? "ConversionDate is required." : null)
            ?? (request.Amount <= 0 ? "Amount must be greater than 0." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var (project, code, message) = FindProject(projectId);
        if (project is null) return (null, code!, message!);
        var source = request.SourceCurrency.Trim().ToUpperInvariant();
        var target = request.TargetCurrency.Trim().ToUpperInvariant();

        var (row, convCode, convMessage) = BuildConversion(user, projectId, request.ConversionDate,
            request.Amount, source, target, ConversionReason.Initial, null);
        if (row is null) return (null, convCode!, convMessage!);
        db.Add(row);
        audit.Log(user, "create", "project_currency_conversion", row.Id,
            $"Conversion {request.Amount:0.00} {source} → {row.TargetAmount:0.00} {target} " +
            $"(rate {row.RateRef ?? "n/a"} @ {row.RateDate?.ToString("yyyy-MM-dd") ?? "n/a"}).");
        db.SaveChanges();
        return (row, null, null);
    }

    // shared build path for initial conversions and revaluations — the resolver is the only
    // rate source (exactly-one-or-block), the same consumption pattern as the P4 expense path
    private (ProjectCurrencyConversion? row, string? code, string? message) BuildConversion(
        CurrentUser user, string projectId, DateOnly date, decimal amount, string source, string target,
        ConversionReason reason, string? revaluationOfId)
    {
        // fix M-5: BOTH codes validate against the currency master regardless of the
        // same/different branch — an unknown code is a request error even at 1:1
        if (!db.Currencies.Any(c => c.Code == source && c.Active
                && c.TenantId == ec.TenantId && c.LegalEntityId == ec.EntityId)
            || !db.Currencies.Any(c => c.Code == target && c.Active
                && c.TenantId == ec.TenantId && c.LegalEntityId == ec.EntityId))
            return (null, "VALIDATION_ERROR",
                $"Currencies {source}/{target} must exist and be active in the currency master.");
        if (source == target)
            return (new ProjectCurrencyConversion(numbers.Next("pcc"), ec.TenantId, ec.EntityId, projectId,
                date, amount, source, Round2(amount), target, null, null, reason, revaluationOfId,
                user.Id, DateTimeOffset.UtcNow), null, null);

        var (rate, fxCode, fxMessage) = fx.Resolve(source, target, date, FxRateType.Spot);
        if (rate is null) return (null, fxCode!, fxMessage!);
        return (new ProjectCurrencyConversion(numbers.Next("pcc"), ec.TenantId, ec.EntityId, projectId,
            date, amount, source, Round2(amount * rate.Rate), target, rate.Id, rate.RateDate,
            reason, revaluationOfId, user.Id, DateTimeOffset.UtcNow), null, null);
    }

    public (object? data, string? code, string? message) RevalueConversion(CurrentUser user, string projectId,
        string conversionId, RevalueCurrencyConversionRequest request)
    {
        var err = request.ConversionDate == default ? "ConversionDate is required." : null;
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var original = Conversions.FirstOrDefault(c => c.Id == conversionId && c.ProjectId == projectId);
        if (original is null) return (null, "CONVERSION_NOT_FOUND", "Conversion not found.");
        var reason = request.Reason is { } r && r.Equals("Restatement", StringComparison.OrdinalIgnoreCase)
            ? ConversionReason.Restatement
            : ConversionReason.Revaluation;

        // 020 AC2/edge: revaluation or a rate correction writes a NEW linked record — the
        // originally booked conversion is never overwritten
        var (row, code, message) = BuildConversion(user, projectId, request.ConversionDate,
            original.SourceAmount, original.SourceCurrency, original.TargetCurrency, reason, original.Id);
        if (row is null) return (null, code!, message!);
        db.Add(row);
        audit.Log(user, reason.ToString().ToLowerInvariant(), "project_currency_conversion", row.Id,
            $"{reason} of {original.Id}: {original.SourceAmount:0.00} {original.SourceCurrency} → " +
            $"{row.TargetAmount:0.00} {row.TargetCurrency} at {row.RateDate:yyyy-MM-dd} " +
            $"(rate {row.RateRef ?? "n/a"}) — the original booked conversion is preserved.");
        db.SaveChanges();
        return (row, null, null);
    }

    // 020 AC3: the basis report reconciles every converted amount (conversions + expenses)
    // against its stored rate reference for the selected target-currency basis
    public object BasisReport(string projectId, string basis)
    {
        var selected = basis.Trim().ToUpperInvariant();
        var conversionRows = Conversions.Where(c => c.ProjectId == projectId && c.TargetCurrency == selected)
            .OrderBy(c => c.ConversionDate).ToList();
        var expenseRows = Expenses.Where(e => e.ProjectId == projectId && e.FunctionalCurrency == selected)
            .OrderBy(e => e.ExpenseDate).ToList();

        var rateRefs = conversionRows.Select(c => c.RateRef)
            .Concat(expenseRows.Select(e => e.FxRateRef)).Where(r => r is not null).Distinct().ToList();
        var rates = db.FxRates.Where(r => rateRefs.Contains(r.Id)
                && r.TenantId == ec.TenantId && r.LegalEntityId == ec.EntityId)
            .ToDictionary(r => r.Id);

        bool reconciled = true;
        var rows = new List<object>();
        foreach (var c in conversionRows)
            rows.Add(ReconcileRow(rows.Count, "project_currency_conversions", c.Id, c.ConversionDate,
                c.SourceAmount, c.SourceCurrency, c.TargetAmount, c.TargetCurrency,
                c.RateRef, c.RateDate, rates, ref reconciled));
        foreach (var e in expenseRows)
            rows.Add(ReconcileRow(rows.Count, "project_expenses", e.Id, e.ExpenseDate,
                e.OriginalAmount, e.Currency, e.FunctionalAmount, e.FunctionalCurrency,
                e.FxRateRef, e.FxRateDate, rates, ref reconciled));

        var targetTotal = Round2(rows.Sum(r => (decimal)((IDictionary<string, object?>)r)["targetAmount"]!));
        return new
        {
            basis = selected,
            reconciled,
            targetTotal,
            rows,
        };
    }

    private object ReconcileRow(int index, string sourceType, string sourceId, DateOnly date,
        decimal sourceAmount, string sourceCurrency, decimal targetAmount, string targetCurrency,
        string? rateRef, DateOnly? rateDate, Dictionary<string, FxRate> rates, ref bool reconciled)
    {
        if (rateRef is null)
        {
            // same-currency amounts reconcile when the target equals the source
            if (Math.Abs(targetAmount - sourceAmount) > 0.01m) reconciled = false;
        }
        else if (!rates.TryGetValue(rateRef, out var rate)
            || Math.Abs(targetAmount - Round2(sourceAmount * rate.Rate)) > 0.01m)
        {
            reconciled = false;
        }
        return new Dictionary<string, object?>
        {
            ["rowId"] = $"ROW-{index + 1}",
            ["sourceType"] = sourceType,
            ["sourceId"] = sourceId,
            ["conversionDate"] = date.ToString("yyyy-MM-dd"),
            ["sourceAmount"] = sourceAmount,
            ["sourceCurrency"] = sourceCurrency,
            ["targetAmount"] = targetAmount,
            ["targetCurrency"] = targetCurrency,
            ["rateRef"] = rateRef,
            ["rateDate"] = rateDate?.ToString("yyyy-MM-dd"),
        };
    }
}
