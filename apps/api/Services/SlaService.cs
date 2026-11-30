using System.Text.Json;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;

namespace Erp.Api.Services;

// ASSETS-deep P6 — SLA calendars + due instants (026), pause/resume (027), ruleset routing
// (028), escalations (037). Business-time math lives in SlaMath below; the landed flat
// priority→hours SlaWindow stays the fallback for cases without a calendar instance.
public sealed class SlaService(
    IServiceBackboneRepository repo, IAssetsRepository cases, INumberSeries numbers,
    IAuditRepository audit, EntityContext ec) : ISlaService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly IReadOnlySet<string> PauseStates = new HashSet<string> { "Waiting" };

    // --- 026 calendars + instances ---------------------------------------------------

    public (object? data, string? code, string? message) CreateCalendar(CurrentUser user, CreateSlaCalendarRequest request)
    {
        var err = Guards.Check(request.Code, "Code") ?? Guards.Check(request.Name, "Name")
            ?? Guards.Check(request.TimeZone, "TimeZone")
            ?? (request.Intervals.Count == 0 ? "At least one working interval is required." : null)
            ?? request.Intervals.Select(i => ValidateInterval(i)).FirstOrDefault(e => e is not null)
            ?? ValidateTimeZone(request.TimeZone)
            ?? (request.Targets.Count == 0 ? "At least one priority target is required." : null);
        if (err is not null) return (null, "CALENDAR_VALIDATION", err); // landed 400 code (FINANCE-deep P1)

        // version stamps the target-rule inputs every instance computed with (026 AC2)
        var prior = FindCalendarVersions(request.Code);
        var calendar = new SlaCalendar(numbers.Next("SLC"), ec.TenantId, ec.EntityId,
            request.Code, request.Name, request.TimeZone,
            JsonSerializer.Serialize(request.Intervals.Select(i => new SlaInterval(i.Days, i.Start, i.End)).ToList(), Json),
            JsonSerializer.Serialize(request.Holidays ?? [], Json),
            JsonSerializer.Serialize(request.Targets, Json),
            prior + 1, user.Id, DateTimeOffset.UtcNow);
        repo.AddCalendar(calendar);
        audit.Log(user, "create", "sla_calendar", calendar.Id,
            $"Calendar {request.Code} v{calendar.Version} ({request.TimeZone}, {request.Intervals.Count} intervals) — controlled, audited target-rule change");
        repo.Save();
        return (ProjCalendar(calendar), null, null);
    }

    private string? ValidateInterval(SlaIntervalDto i) =>
        i.Days.Length == 0 ? "Each interval needs at least one weekday (0=Sunday)." :
        i.Days.Any(d => d is < 0 or > 6) ? "Interval days must be 0-6." :
        !TimeSpan.TryParse(i.Start, out _) || !TimeSpan.TryParse(i.End, out _) ? "Interval start/end must be HH:MM." :
        i.Start == i.End ? "Interval start and end must differ (end < start means overnight)." : null;

    private static string? ValidateTimeZone(string tz)
    {
        try { TimeZoneInfo.FindSystemTimeZoneById(tz); return null; }
        catch (TimeZoneNotFoundException) { return $"Unknown time zone '{tz}'."; }
        catch (InvalidTimeZoneException) { return $"Invalid time zone '{tz}'."; }
    }

    private int FindCalendarVersions(string code) =>
        repo.AllCalendars().Count(c => c.Code == code);

    public (object? data, string? code, string? message) CreateInstance(CurrentUser user, string calendarId, CreateSlaInstanceRequest request)
    {
        var calendar = repo.FindCalendar(calendarId);
        if (calendar is null) return (null, "CALENDAR_NOT_FOUND", "SLA calendar not found.");
        if (cases.FindCase(request.CaseId) is null) return (null, "CASE_NOT_FOUND", "Service case not found.");
        var targets = DeserializeDict(calendar.TargetsJson);
        var priority = char.ToUpperInvariant(request.Priority[0]) + request.Priority[1..].ToLowerInvariant();
        if (!targets.TryGetValue(priority.ToLowerInvariant(), out var targetHoursRaw) || !decimal.TryParse(targetHoursRaw?.ToString(), out var targetHours))
            return (null, "VALIDATION_ERROR", $"Calendar {calendar.Code} v{calendar.Version} has no target for priority '{priority}'.");
        var targetMinutes = (long)(targetHours * 60m);
        // Npgsql timestamptz binds UTC offsets only — normalize client-supplied instants
        var startAt = request.StartAt.ToUniversalTime();
        var due = SlaMath.AddBusinessMinutes(calendar, startAt, targetMinutes);
        var inputs = new Dictionary<string, object?>
        {
            ["caseId"] = request.CaseId, ["clock"] = request.Clock, ["priority"] = priority,
            ["targetMinutes"] = targetMinutes, ["timeZone"] = calendar.TimeZone,
            ["targetRuleVersion"] = calendar.Version, ["startAt"] = startAt,
        };
        var instance = new SlaCalendarInstance(numbers.Next("SLC"), ec.TenantId, ec.EntityId,
            request.CaseId, request.Clock, calendar.Id, calendar.Version,
            JsonSerializer.Serialize(inputs, Json), startAt, due, user.Id, DateTimeOffset.UtcNow);
        repo.AddInstance(instance);
        audit.Log(user, "create", "sla_instance", instance.Id,
            $"Resolution clock on {request.CaseId}: target {targetMinutes}m from calendar {calendar.Code} v{calendar.Version} → due {due:u}");
        repo.Save();
        return (ProjInstance(instance, inputs), null, null);
    }

    // --- 027 pauses/resumes ----------------------------------------------------------

    public (object? data, string? code, string? message) Pause(CurrentUser user, string caseId, CasePauseRequest request)
    {
        var serviceCase = cases.FindCase(caseId);
        if (serviceCase is null) return (null, "CASE_NOT_FOUND", "Service case not found.");
        if (Guards.Check(request.Reason, "Reason") is { } missing) return (null, "VALIDATION_ERROR", missing);
        var clock = request.Clock ?? "Resolution";
        // AC2: only configured states/reasons pause a target clock
        if (!PauseStates.Contains(serviceCase.Status.ToString()))
            return (null, "SLA_PAUSE_STATE",
                $"Only {string.Join("/", PauseStates)} cases pause the {clock} clock; case {caseId} is {serviceCase.Status}.");
        // AC1: bounded, non-overlapping — one open interval per case+clock
        if (repo.FindOpenPause(caseId, clock) is not null)
            return (null, "SLA_PAUSE_ALREADY_OPEN", $"The {clock} clock on case {caseId} is already paused.");
        var pause = new SlaPause(numbers.Next("SLC"), ec.TenantId, ec.EntityId, caseId, clock,
            request.Reason, (request.StartedAt ?? DateTimeOffset.UtcNow).ToUniversalTime(), null, user.Id, null,
            user.Id, DateTimeOffset.UtcNow);
        repo.AddPause(pause);
        audit.Log(user, "pause", "service_case", caseId,
            $"{clock} clock paused at {pause.StartedAt:u} ({request.Reason}) by {user.Email}");
        repo.Save();
        return (ProjPause(pause), null, null);
    }

    public (object? data, string? code, string? message) Resume(CurrentUser user, string caseId, CaseResumeRequest request)
    {
        var serviceCase = cases.FindCase(caseId);
        if (serviceCase is null) return (null, "CASE_NOT_FOUND", "Service case not found.");
        var clock = "Resolution";
        var pause = repo.FindOpenPause(caseId, clock);
        if (pause is null)
            return (null, "SLA_PAUSE_NOT_OPEN", $"The {clock} clock on case {caseId} is not paused.");
        var resumedAt = (request.ResumedAt ?? DateTimeOffset.UtcNow).ToUniversalTime();
        if (resumedAt < pause.StartedAt)
            return (null, "VALIDATION_ERROR", "ResumedAt cannot precede the pause start.");

        var instance = repo.FindInstanceForCase(caseId, clock);
        long startToResume = 0, pausedMinutes;
        if (instance is not null)
        {
            var calendar = repo.FindCalendar(instance.CalendarId);
            if (calendar is not null)
            {
                // AC3: elapsed business time reconciles to the recorded intervals
                startToResume = SlaMath.BusinessMinutes(calendar, instance.StartedAt, resumedAt);
                // subtract ALL recorded intervals for (case,clock) — earlier resumes already
                // excluded their own interval, so only the still-open one counts up to resumedAt
                pausedMinutes = repo.PausesFor(caseId, clock)
                    .Sum(p => SlaMath.BusinessMinutes(calendar, p.StartedAt, p.ResumedAt ?? resumedAt));
                var inputs = DeserializeDict(instance.InputsJson);
                var remaining = ToLong(inputs.GetValueOrDefault("targetMinutes")) - (startToResume - pausedMinutes);
                var due = remaining <= 0 ? resumedAt : SlaMath.AddBusinessMinutes(calendar, resumedAt, remaining);
                repo.SetInstanceDue(instance, due);
            }
            else pausedMinutes = 0;
        }
        else pausedMinutes = 0;

        repo.SetPauseResumed(pause, resumedAt, user.Id);
        audit.Log(user, "resume", "service_case", caseId,
            $"{clock} clock resumed at {resumedAt:u}; interval {pausedMinutes} business minutes reconciled (027 AC3)");
        repo.Save();
        var recon = new
        {
            startToResumeBusinessMinutes = startToResume,
            pausedBusinessMinutes = pausedMinutes,
            // within the one-minute storage precision the interval must sit inside the elapsed window
            reconciled = pausedMinutes <= startToResume,
        };
        return (new { pause = ProjPause(pause), slaInstance = instance is null ? null : ProjInstance(instance, DeserializeDict(instance.InputsJson)), reconciliation = recon }, null, null);
    }

    // --- 028 routing -----------------------------------------------------------------

    public (object? data, string? code, string? message) Route(CurrentUser user, CreateServiceRouteRequest request)
    {
        var serviceCase = cases.FindCase(request.CaseId);
        if (serviceCase is null) return (null, "CASE_NOT_FOUND", "Service case not found.");
        if (request.Ruleset.Rules.Count == 0)
            return (null, "VALIDATION_ERROR", "The ruleset needs at least one rule.");
        var dims = new Dictionary<string, string?>
        {
            ["channel"] = serviceCase.Channel,
            ["category"] = request.Dimensions?.Category,
            ["region"] = request.Dimensions?.Region,
            ["skill"] = request.Dimensions?.Skill,
        };
        var matched = request.Ruleset.Rules.FirstOrDefault(r => RuleMatches(r.When, dims));
        var (queue, ruleId, missing) = matched is not null
            ? (matched.QueueId, matched.RuleId, (string?)null)
            // AC2: no eligible queue → configured exception queue naming the missing dimension
            : (request.ExceptionQueueId, null, MissingDimension(request.Ruleset, dims));
        var route = new ServiceRoute(numbers.Next("SRT"), ec.TenantId, ec.EntityId, request.CaseId,
            request.Ruleset.Id, JsonSerializer.Serialize(request.Ruleset, Json), queue, ruleId, missing,
            user.Id, DateTimeOffset.UtcNow, null, null, null, null);
        repo.AddRoute(route);
        audit.Log(user, "route", "service_route", route.Id,
            matched is not null
                ? $"Case {request.CaseId} → {queue} via rule {ruleId} (ruleset {request.Ruleset.Id})"
                : $"Case {request.CaseId} → exception queue {queue}: no eligible rule; missing dimension '{missing}' (028 AC2)");
        repo.Save();
        return (ProjRoute(route), null, null);
    }

    private static bool RuleMatches(RuleWhenDto? when, Dictionary<string, string?> dims) => when is null || (
        (when.Channel is null || when.Channel == dims["channel"])
        && (when.Category is null || when.Category == dims["category"])
        && (when.Region is null || when.Region == dims["region"])
        && (when.Skill is null || when.Skill == dims["skill"]));

    private static string MissingDimension(RulesetDto ruleset, Dictionary<string, string?> dims)
    {
        // name the first rule-tested dimension where the case's value matched no rule (028 AC2:
        // the flag explains WHY nothing was eligible); otherwise rules existed but none matched
        foreach (var key in new[] { "channel", "category", "region", "skill" })
        {
            var testers = ruleset.Rules.Where(r => r.When != null && HasDimension(r.When!, key)).ToList();
            if (testers.Count > 0 && testers.All(r => !DimMatches(r.When!, key, dims[key])))
                return key;
        }
        return "eligible_queue";
    }

    private static bool DimMatches(RuleWhenDto when, string key, string? value) => key switch
    {
        "channel" => when.Channel == value, "category" => when.Category == value,
        "region" => when.Region == value, _ => when.Skill == value,
    };

    private static bool HasDimension(RuleWhenDto when, string key) => key switch
    {
        "channel" => when.Channel is not null, "category" => when.Category is not null,
        "region" => when.Region is not null, _ => when.Skill is not null,
    };

    public (object? data, string? code, string? message) Reassign(CurrentUser user, string routeId, RouteReassignmentRequest request)
    {
        var route = repo.FindRoute(routeId);
        if (route is null) return (null, "ROUTE_NOT_FOUND", "Service route not found.");
        // AC3: manual reassignment preserves origin — queue/rule/actor/time stay, new fields stamp
        repo.SetRouteReassignment(route, request.QueueId, user.Id, DateTimeOffset.UtcNow, request.Reason);
        audit.Log(user, "reassign", "service_route", routeId,
            $"Origin {route.QueueId}/{route.RuleId ?? "-"} preserved; reassigned to {request.QueueId} ({request.Reason})");
        repo.Save();
        return (ProjRoute(route), null, null);
    }

    // --- 037 escalations -------------------------------------------------------------

    public (object? data, string? code, string? message) Escalate(CurrentUser approver, string caseId, int ruleVersion, IReadOnlyList<EscalationStepRequest> steps)
    {
        var serviceCase = cases.FindCase(caseId);
        if (serviceCase is null) return (null, "CASE_NOT_FOUND", "Service case not found.");
        var closed = serviceCase.Status is CaseStatus.Closed;
        // PG timestamptz stores microseconds — truncate so the firedAt read back byte-matches
        var now = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / 10 * 10, TimeSpan.Zero);
        var ageHours = (decimal)(now - serviceCase.CreatedAt).TotalHours;
        var projected = new List<object>();
        foreach (var step in steps)
        {
            var existing = repo.FindEscalation(caseId, step.StepId);
            var crossed = ageHours >= step.ThresholdHours;
            // AC1: only a FIRED row is terminal — NotCrossed/RetainedClosedCase rows RE-EVALUATE,
            // so a step that crosses its threshold AFTER the first evaluation still fires exactly once
            if (existing is not null && existing.Fired)
            {
                projected.Add(ProjStep(existing));
                continue;
            }
            ServiceEscalation row;
            if (closed)
            {
                // edge: closed case → retain the evaluation, never reopen silently
                row = existing ?? NewEscalation(caseId, step, ruleVersion, fired: false, "RetainedClosedCase", approver.Id, now);
                if (existing is null) repo.AddEscalation(row);
            }
            else if (crossed)
            {
                if (existing is null)
                {
                    row = NewEscalation(caseId, step, ruleVersion, fired: true, "Fired", approver.Id, now);
                    repo.AddEscalation(row);
                }
                else
                {
                    // fresh crossing flips the SAME row — the row update serializes concurrent
                    // evaluations and the unique (case,step) index caps one event per step
                    row = existing;
                    repo.SetEscalationFired(row, now, approver.Id);
                }
                // AC3: the notification rides the outbox as the durable queue; outcome recorded
                audit.Emit(approver, "assets.case.escalation", new
                {
                    caseId, stepId = step.StepId, ruleVersion, firedAt = row.FiredAt, outcome = "Fired",
                });
            }
            else
            {
                row = existing ?? NewEscalation(caseId, step, ruleVersion, fired: false, "NotCrossed", approver.Id, now);
                if (existing is null) repo.AddEscalation(row);
            }
            projected.Add(ProjStep(row));
        }
        audit.Log(approver, "escalate", "service_case", caseId,
            $"Escalation evaluation v{ruleVersion}: {steps.Count} step(s), case {serviceCase.Status}");
        repo.Save();
        return (new { caseId, ruleVersion, caseStatus = serviceCase.Status.ToString(), steps = projected }, null, null);
    }

    private ServiceEscalation NewEscalation(string caseId, EscalationStepRequest step, int ruleVersion,
        bool fired, string outcome, string by, DateTimeOffset now) => new(
        numbers.Next("SEC"), ec.TenantId, ec.EntityId, caseId, step.StepId, ruleVersion,
        step.ThresholdHours, fired, outcome, fired ? now : null, fired ? by : null,
        fired ? 1 : 0, by, now);

    private static object ProjStep(ServiceEscalation e) => new
    {
        e.StepId, e.RuleVersion, e.ThresholdHours, fired = e.Fired,
        outcome = e.Outcome, firedAt = e.FiredAt, notificationAttempts = e.NotificationAttempts,
        e.CreatedAt,
    };

    private static object ProjCalendar(SlaCalendar c) => new
    {
        c.Id, c.Code, c.Name, c.TimeZone, c.Version, c.CreatedBy, c.CreatedAt,
    };

    private static object ProjInstance(SlaCalendarInstance i, Dictionary<string, object?> inputs) => new
    {
        i.Id, i.CaseId, i.Clock, i.CalendarId, i.TargetRuleVersion, inputs, i.StartedAt, i.DueAt,
        i.CreatedBy, i.CreatedAt,
    };

    private static object ProjPause(SlaPause p) => new
    {
        p.Id, p.CaseId, p.Clock, p.Reason, p.StartedAt, p.ResumedAt, p.PausedBy, p.ResumedBy,
    };

    private static object ProjRoute(ServiceRoute r) => new
    {
        r.Id, r.CaseId, r.RulesetId,
        // current queue = the reassignment once one exists; origin is preserved separately (028 AC3)
        queueId = r.ReassignedToQueue ?? r.QueueId, ruleId = r.ReassignedToQueue is null ? r.RuleId : null,
        missingDimension = r.MissingDimension, r.RoutedBy, r.RoutedAt,
        originQueueId = r.QueueId, originRuleId = r.RuleId,
        reassignedToQueue = r.ReassignedToQueue, reassignedBy = r.ReassignedBy,
        reassignedAt = r.ReassignedAt, reason = r.ReassignReason,
    };

    private static Dictionary<string, object?> DeserializeDict(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, object?>>(json, Json) ?? [];
    private static long ToLong(object? v) => long.TryParse(v?.ToString(), out var n) ? n : 0;
}

// Business-calendar arithmetic over SlaCalendar rows. Intervals are local wall-clock windows in
// the calendar's named time zone (end <= start = overnight, spilling into the next day); days
// are 0=Sunday..6=Saturday; holiday dates (local) drop the whole window. All math happens on
// UTC instants after TimeZoneInfo conversion, so DST transitions are honored — a spring-forward
// night genuinely holds fewer real minutes. Disambiguation rule (026 edge): ambiguous local
// times resolve with the STANDARD offset (TimeZoneInfo default); the offset is always explicit
// in persisted inputs.
public static class SlaMath
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static long BusinessMinutes(SlaCalendar calendar, DateTimeOffset from, DateTimeOffset to)
    {
        if (to <= from) return 0;
        long total = 0;
        foreach (var (start, end) in Windows(calendar, from, to))
        {
            var s = start < from ? from : start;
            var e = end > to ? to : end;
            if (e > s) total += (long)(e - s).TotalMinutes;
        }
        return total;
    }

    public static DateTimeOffset AddBusinessMinutes(SlaCalendar calendar, DateTimeOffset start, long minutes)
    {
        var remaining = minutes;
        foreach (var (wStart, wEnd) in Windows(calendar, start, DateTimeOffset.MaxValue))
        {
            var cursor = wStart < start ? start : wStart;
            var available = (long)(wEnd - cursor).TotalMinutes;
            if (available <= 0) continue;
            if (remaining <= available) return cursor.AddMinutes(remaining);
            remaining -= available;
        }
        throw new InvalidOperationException("Calendar exhausted before the target could be reached.");
    }

    private static IEnumerable<(DateTimeOffset Start, DateTimeOffset End)> Windows(
        SlaCalendar calendar, DateTimeOffset from, DateTimeOffset to)
    {
        var tz = TimeZoneInfo.FindSystemTimeZoneById(calendar.TimeZone);
        var intervals = JsonSerializer.Deserialize<List<SlaInterval>>(calendar.IntervalsJson, Json) ?? [];
        var holidays = JsonSerializer.Deserialize<List<string>>(calendar.HolidaysJson, Json) ?? [];
        var day = TimeZoneInfo.ConvertTime(from, tz).Date;
        var lastDay = to == DateTimeOffset.MaxValue ? TimeZoneInfo.ConvertTime(from, tz).Date.AddDays(400) : TimeZoneInfo.ConvertTime(to, tz).Date;
        while (day <= lastDay)
        {
            if (!holidays.Contains(day.ToString("yyyy-MM-dd")))
                foreach (var interval in intervals.Where(i => i.Days.Contains((int)day.DayOfWeek)))
                {
                    if (!TimeSpan.TryParse(interval.Start, out var startsAt)) continue;
                    if (!TimeSpan.TryParse(interval.End, out var endsAt)) continue;
                    var localStart = day + startsAt;
                    var localEnd = endsAt > startsAt ? day + endsAt : day.AddDays(1) + endsAt; // overnight
                    var wStart = ToUtc(tz, localStart);
                    var wEnd = ToUtc(tz, localEnd);
                    if (wEnd > from && wStart < to) yield return (wStart, wEnd);
                }
            day = day.AddDays(1);
        }
    }

    // 026 edge: ambiguous local times (DST fall-back) resolve with the STANDARD offset (the
    // configured disambiguation rule); nonexistent spring-forward times keep the pre-transition
    // offset (ConvertTimeToUtc never throws for gaps). The local wall time is INTERPRETED IN the
    // calendar's zone — ConvertTime would wrongly treat Unspecified as machine-local.
    private static DateTimeOffset ToUtc(TimeZoneInfo tz, DateTime local)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        try { return TimeZoneInfo.ConvertTimeToUtc(unspecified, tz); }
        catch (ArgumentException) // ambiguous (fall-back): standard-offset disambiguation
        {
            return new DateTimeOffset(local - tz.BaseUtcOffset, TimeSpan.Zero);
        }
    }
}
