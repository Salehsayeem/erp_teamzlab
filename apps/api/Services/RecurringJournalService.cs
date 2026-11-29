using System.Text.Json;
using Erp.Api.Data;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

// FINANCE-deep P4 — recurring journal templates (012). An APPROVED template (maker-checked,
// journals:approve) generates UNPOSTED draft journals: exactly one per (template, period key)
// — the generation-row id IS the once-per-period guarantee — each recording the template
// revision it was generated from. A schedule key resolving to a closed, soft-closed or
// unconfigured period is HELD with its scheduled date intact (never silently shifted). Invalid
// accounts/dimensions never block the draft: the landed approval path re-checks everything at
// commit time, so a stale draft refuses to post (012 AC2) — generation never bypasses posting
// controls because all it creates is Pending journals.
public sealed class RecurringJournalService(ErpDbContext db, EntityContext ec, INumberSeries numbers,
    IAuditRepository audit) : IRecurringJournalService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private IQueryable<RecurringJournalTemplate> Templates => db.RecurringJournalTemplates
        .Where(t => t.TenantId == ec.TenantId && t.LegalEntityId == ec.EntityId);
    private IQueryable<RecurringJournalGeneration> GenerationRows => db.RecurringJournalGenerations
        .Where(g => g.TenantId == ec.TenantId && g.LegalEntityId == ec.EntityId);

    public object List() => Templates.OrderBy(t => t.Id).Select(TemplateView).ToList();

    public object Generations(string templateId) => GenerationRows
        .Where(g => g.TemplateId == templateId).OrderBy(g => g.PeriodKey).ToList().Select(GenerationView).ToList();

    private static object TemplateView(RecurringJournalTemplate t) => new
    {
        t.Id, t.Name, t.Memo, t.LinesJson, t.StartPeriod, t.Version, t.Status,
        t.CreatedBy, t.CreatedAt, t.ApprovedBy, t.ApprovedAt,
    };

    private static object GenerationView(RecurringJournalGeneration g) => new
    {
        g.Id, g.TemplateId, g.TemplateVersion, g.PeriodKey, g.ScheduledDate, g.Status,
        g.JournalId, g.Note, g.GeneratedBy, g.CreatedAt,
    };

    public (RecurringJournalTemplate?, string?, string?) Create(CurrentUser user, CreateRecurringTemplateRequest request)
    {
        if (!user.Has("journals:write")) return (null, "FORBIDDEN", "journals:write permission required.");
        var name = request.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name)) return (null, "VALIDATION_ERROR", "A template requires a name.");
        if (Guards.Check(request.Memo, "Memo", 300) is { } memoError) return (null, "VALIDATION_ERROR", memoError);
        var lines = request.Lines;
        if (lines is null || lines.Count == 0)
            return (null, "VALIDATION_ERROR", "A template requires at least one journal line.");
        foreach (var line in lines)
        {
            if (Guards.Check(line.AccountCode, "AccountCode", 20) is { } accountError)
                return (null, "VALIDATION_ERROR", accountError);
            if (line.Debit < 0 || line.Credit < 0 || (line.Debit > 0 && line.Credit > 0))
                return (null, "VALIDATION_ERROR", $"Line {line.AccountCode}: exactly one of debit/credit must carry a non-negative amount.");
        }
        if (lines.Sum(l => l.Debit) != lines.Sum(l => l.Credit))
            return (null, "VALIDATION_ERROR",
                $"Template lines must balance: debits {lines.Sum(l => l.Debit):0.00}, credits {lines.Sum(l => l.Credit):0.00}.");
        if (request.StartPeriod is null || !MonthKey(request.StartPeriod, out _))
            return (null, "VALIDATION_ERROR", "startPeriod must be a yyyy-MM month key.");
        // account/dimension validity is NOT re-derived here: generation creates drafts and the
        // landed approval path re-checks every line at commit (012 AC2 — generated drafts fail
        // validation and stay unposted, never silently post)

        var template = new RecurringJournalTemplate(numbers.Next("RJT"), ec.TenantId, ec.EntityId,
            name, request.Memo!.Trim(), JsonSerializer.Serialize(lines, JsonOpts), request.StartPeriod,
            1, RecurringTemplateStatus.Draft, user.Id, DateTimeOffset.UtcNow);
        db.RecurringJournalTemplates.Add(template);
        audit.Log(user, "create", "recurring_journal_template", template.Id,
            $"Recurring template {template.Id} drafted ({template.LinesJson.Length} chars of line definitions, from {template.StartPeriod}) V{template.Version}");
        db.SaveChanges();
        return (template, null, null);
    }

    public (RecurringJournalTemplate?, string?, string?) Approve(CurrentUser approver, string templateId)
    {
        if (!approver.Has("journals:approve")) return (null, "FORBIDDEN", "journals:approve permission required.");
        var template = Templates.FirstOrDefault(t => t.Id == templateId);
        if (template is null) return (null, "TEMPLATE_NOT_FOUND", "Recurring template not found.");
        if (template.Status == RecurringTemplateStatus.Approved)
            return (null, "TEMPLATE_STATE_ERROR", $"Template {templateId} is already approved.");
        if (template.CreatedBy == approver.Id)
            return (null, "TEMPLATE_STATE_ERROR", "Maker-checker: the preparer cannot approve their own template.");
        var approved = template with { Status = RecurringTemplateStatus.Approved,
            ApprovedBy = approver.Id, ApprovedAt = DateTimeOffset.UtcNow };
        db.RecurringJournalTemplates.Entry(template).CurrentValues.SetValues(approved);
        audit.Log(approver, "approve", "recurring_journal_template", template.Id,
            $"Recurring template {template.Id} approved by {approver.Email} (V{template.Version} is now the generation revision)");
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateConcurrencyException)
        {
            return (null, "TEMPLATE_STATE_ERROR",
                $"Template {templateId} was already approved; the retry carried a stale snapshot and wrote nothing.");
        }
        return (approved, null, null);
    }

    public (object?, string?, string?) Generate(CurrentUser user, string templateId, GenerateRecurringRequest request)
    {
        if (!user.Has("journals:write")) return (null, "FORBIDDEN", "journals:write permission required.");
        var template = Templates.FirstOrDefault(t => t.Id == templateId);
        if (template is null) return (null, "TEMPLATE_NOT_FOUND", "Recurring template not found.");
        if (template.Status != RecurringTemplateStatus.Approved)
            return (null, "TEMPLATE_STATE_ERROR", $"Only approved templates generate schedules (current: {template.Status}).");
        if (request.Periods is null || request.Periods.Count == 0)
            return (null, "VALIDATION_ERROR", "Supply at least one yyyy-MM period key to generate.");
        foreach (var key in request.Periods)
            if (!MonthKey(key, out _))
                return (null, "VALIDATION_ERROR", $"Period key '{key}' is not a yyyy-MM month key.");

        var lines = JsonSerializer.Deserialize<List<RecurringLineInput>>(template.LinesJson, JsonOpts) ?? [];
        var created = new List<RecurringJournalGeneration>();
        var seenKeys = new HashSet<string>();
        var held = 0;
        var skipped = 0;
        foreach (var key in request.Periods)
        {
            if (!MonthKey(key, out var monthStart)) continue;
            var generationId = $"{template.Id}:{key}";
            if (!seenKeys.Add(generationId) || GenerationRows.Any(g => g.Id == generationId))
            {
                skipped++; // 012 AC1: exactly one draft per period — regeneration never duplicates
                continue;
            }
            var scheduledDate = monthStart.AddMonths(1).AddDays(-1); // month-end accrual convention
            var period = db.FiscalPeriods.FirstOrDefault(p =>
                p.TenantId == ec.TenantId && p.LegalEntityId == ec.EntityId
                && p.StartDate <= scheduledDate && p.EndDate >= scheduledDate);
            if (period is null || period.Status is not PeriodStatus.Open)
            {
                // 012 edge: held with the schedule intact — never silently shifted
                held++;
                created.Add(new RecurringJournalGeneration(generationId, ec.TenantId, ec.EntityId,
                    template.Id, template.Version, key, scheduledDate, GenerationStatus.Held, null,
                    period is null
                        ? $"No fiscal period covers {scheduledDate:yyyy-MM-dd}; the draft is held until a period is configured."
                        : $"Fiscal period {period.Name} is {period.Status}; the draft is held — reassign or reopen, it is not shifted.",
                    user.Id, DateTimeOffset.UtcNow));
                continue;
            }
            var journal = new Journal(numbers.Next("J"), ec.TenantId, ec.EntityId, JournalStatus.Pending,
                $"Recurring {template.Id} (V{template.Version}) for {key}: {template.Memo}",
                lines.Select(l => new JournalLine(l.AccountCode, l.AccountName, l.Debit, l.Credit,
                    null, 0, null, null, l.Dimensions)).ToList(),
                DateTimeOffset.UtcNow, user.Id, accountingDate: scheduledDate);
            db.Journals.Add(journal);
            created.Add(new RecurringJournalGeneration(generationId, ec.TenantId, ec.EntityId,
                template.Id, template.Version, key, scheduledDate, GenerationStatus.Generated,
                journal.Id, null, user.Id, DateTimeOffset.UtcNow));
        }
        db.RecurringJournalGenerations.AddRange(created);
        if (created.Count > 0)
            audit.Log(user, "generate", "recurring_journal_template", template.Id,
                $"Recurring template {template.Id} (V{template.Version}) generated {created.Count - held} draft(s), held {held}, skipped {skipped}");
        db.SaveChanges();
        return (new
        {
            templateId, templateVersion = template.Version,
            createdDrafts = created.Count(g => g.Status == GenerationStatus.Generated),
            held,
            skipped,
            generations = created.Select(GenerationView).ToList(),
        }, null, null);
    }

    private static bool MonthKey(string key, out DateOnly monthStart)
    {
        monthStart = default;
        if (key.Length != 7 || key[4] != '-' || !DateOnly.TryParseExact(key, "yyyy-MM", out var parsed))
            return false;
        monthStart = parsed;
        return true;
    }
}
