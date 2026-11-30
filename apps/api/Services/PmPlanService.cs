using System.Text.Json;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;

namespace Erp.Api.Services;

// ASSETS-deep P7 — preventive maintenance (040). Plans link installed assets; generations are
// the exactly-once unit: each DUE CYCLE produces one generation + one work order + one MF7
// availability event (emitted through the FROZEN MFG contract — ASSETS only produces events).
// The due chain runs off the last GENERATED row (flagged review rows never consume a cycle);
// a plan revision changes only FUTURE dues and never rewrites created work orders (AC3).
// Meter rollover/reset generates only under the explicit AtRollover policy; absent/stale/
// regressive readings flag for review instead of extrapolating.
public sealed class PmPlanService(
    IFieldOpsRepository repo, IServiceBackboneRepository backbone, IMaintenanceService maintenance,
    IMfgDeferredRepository mfg, INumberSeries numbers, IAuditRepository audit, EntityContext ec)
    : IPmPlanService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public (object? data, string? code, string? message) Create(CurrentUser user, CreatePmPlanRequest request)
    {
        var err = Guards.Check(request.ResourceCode, "ResourceCode") ?? Guards.Check(request.Title, "Title")
            ?? (request.Kind == PmPlanKind.Calendar && request.IntervalDays <= 0
                ? "Calendar plans need IntervalDays > 0." : null)
            ?? (request.Kind == PmPlanKind.Meter && request.MeterThreshold <= 0
                ? "Meter plans need MeterThreshold > 0." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        if (request.InstalledBaseAssetId is not null && backbone.FindInstalledBase(request.InstalledBaseAssetId) is null)
            return (null, "INSTALLED_BASE_NOT_FOUND", "Installed-base asset not found.");

        var plan = new PmPlan(numbers.Next("PMP"), ec.TenantId, ec.EntityId, request.InstalledBaseAssetId,
            request.ResourceCode, request.Kind, request.Title,
            request.Kind == PmPlanKind.Calendar ? request.IntervalDays : 0,
            request.Kind == PmPlanKind.Meter ? request.MeterThreshold : 0m,
            request.RolloverPolicy, request.EstimatedHours ?? 4, request.EffectiveFrom.ToUniversalTime(),
            1, user.Id, DateTimeOffset.UtcNow);
        repo.AddPlan(plan);
        audit.Log(user, "create", "pm_plan", plan.Id,
            $"{request.Kind} plan '{request.Title}' for {request.ResourceCode}"
            + (request.Kind == PmPlanKind.Calendar ? $" every {request.IntervalDays}d" : $" every {request.MeterThreshold} units"));
        repo.Save();
        return (ProjPlan(plan), null, null);
    }

    public object List() => repo.AllPlans().Select(ProjPlan).ToList();

    // AC3: the revision bumps the plan version; created work orders are separate rows and are
    // never touched — generations snapshot the version that produced them
    public (object? data, string? code, string? message) Revise(CurrentUser user, string planId, RevisePmPlanRequest request)
    {
        var plan = repo.FindPlan(planId);
        if (plan is null) return (null, "PM_PLAN_NOT_FOUND", "PM plan not found.");
        var err = request.Reason is null || request.Reason.Trim().Length == 0
            ? "A revision reason is required." : null;
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        if (request.IntervalDays <= 0) return (null, "VALIDATION_ERROR", "IntervalDays must be greater than 0.");
        repo.SetPlanRevision(plan, request.IntervalDays, plan.Version + 1);
        audit.Log(user, "revise", "pm_plan", planId,
            $"v{plan.Version} → v{plan.Version + 1}: interval {request.IntervalDays}d — {request.Reason} (created work orders untouched)");
        repo.Save();
        return (ProjPlan(plan), null, null);
    }

    public (object? data, bool existing, string? code, string? message) Generate(CurrentUser user, string planId, GeneratePmRequest request)
    {
        var plan = repo.FindPlan(planId);
        if (plan is null) return (null, false, "PM_PLAN_NOT_FOUND", "PM plan not found.");

        var prior = LastGenerated(planId);
        var cycle = (prior?.Cycle ?? 0) + 1;

        if (plan.Kind == PmPlanKind.Meter)
            return GenerateMeter(user, plan, cycle, request);

        var dueAt = prior is null
            ? plan.EffectiveFrom.AddDays(plan.IntervalDays)
            : prior.DueAt.AddDays(plan.IntervalDays); // revision applies FORWARD from the last due
        var (data, _, code, message) = Emit(user, plan, cycle, dueAt, null);
        return (data, false, code, message);
    }

    private (object? data, bool existing, string? code, string? message) GenerateMeter(
        CurrentUser user, PmPlan plan, int cycle, GeneratePmRequest request)
    {
        // edge: absent reading → flag for review, never extrapolate silently (040 edge);
        // flagged rows are NOT a new generation — existing=true so the endpoint answers 200
        if (request.MeterReading is null || request.ReadingAt is null)
            return (FlagForReview(user, plan, cycle, "METER_READING_MISSING",
                "No meter reading supplied — due calculation flagged for review."), true, null, null);

        var (lastReading, lastAt) = LastGenerated(plan.Id)?.MeterNote is { } note
            ? DeserializeReading(note) : (null, null);

        if (lastReading is not null && request.ReadingAt!.Value.ToUniversalTime() < lastAt)
            return (FlagForReview(user, plan, cycle, "METER_STALE",
                $"Reading instant {request.ReadingAt:u} predates the last accepted reading {lastAt:u} — flagged for review."), true, null, null);

        if (lastReading is not null && request.MeterReading!.Value < lastReading)
        {
            // AC2: rollover/reset generates ONLY under the explicit configured policy
            if (plan.RolloverPolicy != PmRolloverPolicy.AtRollover)
                return (FlagForReview(user, plan, cycle, "METER_REGRESSIVE",
                    $"Reading {request.MeterReading} is below the last accepted {lastReading} with no rollover policy — flagged for review."), true, null, null);
        }

        return Emit(user, plan, cycle, DateTimeOffset.UtcNow, SerializeReading(request));
    }

    // the single emission path: one generation row + one work order + one MF7 event, once.
    // PM work orders live under the synthetic case "PM" (no intake case exists) — the
    // work-order list filters on it and no real case id is ever claimed.
    private (object? data, bool existing, string? code, string? message) Emit(
        CurrentUser user, PmPlan plan, int cycle, DateTimeOffset dueAt, string? meterNote)
    {
        var sourceId = $"pm:{plan.Id}:{cycle}";
        var sourceLink = sourceId;
        var windowEnd = dueAt.AddHours(plan.EstimatedHours);
        var workOrder = new WorkOrder(numbers.Next("SWO"), ec.TenantId, ec.EntityId, "PM",
            sourceLink, $"PM: {plan.Title} (cycle {cycle})", null, null,
            RequiresLabor: false, RequiresParts: false, RequiresInspection: false, RequiresEvidence: false,
            WorkOrderStatus.Open, null, null, null, null, user.Id, DateTimeOffset.UtcNow);
        backbone.AddWorkOrder(workOrder);

        // the FROZEN MF7 contract — MFG-owned; ASSETS only produces events (Q-MF2/brief §5).
        // MAINTENANCE_REPLAY means the event already exists for this source id — same outcome,
        // never a duplicate emission.
        var (mf7Data, _, mf7Error) = maintenance.Ingest(user, new MaintenanceEventRequest(
            sourceId, 1, plan.ResourceCode, plan.InstalledBaseAssetId,
            dueAt, windowEnd, $"PM plan {plan.Id} cycle {cycle} — {plan.Title}"));
        if (mf7Error is not null && mf7Error != "MAINTENANCE_REPLAY")
            return (null, false, mf7Error, $"PM generation failed emitting the maintenance event: {mf7Error}");
        var eventId = mfg.FindMaintenanceEventBySource(sourceId)?.Id;

        var generation = new PmGeneration(numbers.Next("PMG"), ec.TenantId, ec.EntityId, plan.Id,
            plan.Version, cycle, dueAt, PmGenerationStatus.Generated, null,
            workOrder.Id, eventId, meterNote, user.Id, DateTimeOffset.UtcNow);
        repo.AddGeneration(generation);
        audit.Log(user, "generate", "pm_generation", generation.Id,
            $"Cycle {cycle} due {dueAt:u} → work order {workOrder.Id} + MF7 event {eventId} (plan v{plan.Version})");
        audit.Emit(user, "assets.pm.generated", new
        {
            planId = plan.Id, generationId = generation.Id, cycle, dueAt,
            workOrderId = workOrder.Id, maintenanceEventId = eventId, planVersion = plan.Version,
        });
        repo.Save();
        return (ProjGeneration(generation), false, null, null);
    }

    private object FlagForReview(CurrentUser user, PmPlan plan, int cycle, string flagReason, string note)
    {
        var generation = new PmGeneration(numbers.Next("PMG"), ec.TenantId, ec.EntityId, plan.Id,
            plan.Version, cycle, DateTimeOffset.UtcNow, PmGenerationStatus.FlaggedReview, flagReason,
            null, null, note, user.Id, DateTimeOffset.UtcNow);
        repo.AddGeneration(generation);
        audit.Log(user, "flag", "pm_generation", generation.Id,
            $"{flagReason} on plan {plan.Id} cycle {cycle}: {note}");
        repo.Save();
        return ProjGeneration(generation);
    }

    // the due chain runs off the last GENERATED row — flagged-review rows never consume a cycle
    private PmGeneration? LastGenerated(string planId) =>
        repo.GenerationsFor(planId).Where(g => g.Status == PmGenerationStatus.Generated)
            .OrderByDescending(g => g.Cycle).FirstOrDefault();

    private string? SerializeReading(GeneratePmRequest request) =>
        JsonSerializer.Serialize(new { reading = request.MeterReading, at = request.ReadingAt }, Json);

    private (decimal? reading, DateTimeOffset? at) DeserializeReading(string note)
    {
        try
        {
            var doc = JsonSerializer.Deserialize<JsonElement>(note, Json);
            return (doc.GetProperty("reading").GetDecimal(),
                doc.GetProperty("at").GetDateTimeOffset());
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static object ProjPlan(PmPlan p) => new
    {
        p.Id, p.InstalledBaseAssetId, p.ResourceCode, kind = p.Kind.ToString(), p.Title,
        p.IntervalDays, p.MeterThreshold, rolloverPolicy = p.RolloverPolicy.ToString(),
        p.EstimatedHours, p.EffectiveFrom, p.Version, p.CreatedBy, p.CreatedAt,
    };

    private static object ProjGeneration(PmGeneration g) => new
    {
        g.Id, g.PlanId, g.PlanVersion, g.Cycle, g.DueAt, status = g.Status.ToString(),
        g.FlagReason, g.WorkOrderId, g.MaintenanceEventId, g.MeterNote, g.CreatedBy, g.CreatedAt,
    };
}
