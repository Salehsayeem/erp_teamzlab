using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

// ASSETS-deep P5 — project billing & revenue handoff (ERP-ASSETS-015/016/017/020). Q-A3
// (ratified): ASSETS prepares charge candidates / billing requests / revrec exports ONLY —
// the invoice DOCUMENT stays FINANCE/SALES-owned, so nothing here posts a journal and no
// FinanceGuards period lock runs (preparation rows, not postings).
//
// Gates pinned (brief §2 P5): 015 milestone invoice-eligibility needs acceptance evidence +
// approval with maker-checker; billing request at most once per milestone × contract version;
// contract percentage totals validated. 016 rate resolution by contract/role/service date with
// missing rate blocking fail-closed; caps applied over the contract period with the balance
// reported; every charge line links source time/expense + rate version; ambiguous rate cards
// reject. 017 export carries contract/project keys, event dates, measure inputs, currency and
// lineage; replay is idempotent (same acknowledged ids); unapproved / missing-evidence events
// are excluded with machine-readable reason codes; a percentage-only milestone with no
// measurable amount is unprocessable (MEASURE_INPUT_MISSING). 020 converted amounts carry
// source/target currency + rate ref/date; revaluation writes a NEW conversion record (never
// overwrites the source); the basis report reconciles per selected basis over the landed
// FINANCE fx resolver (exactly-one-or-block, same consumption pattern as P4 expenses).
//
// Writer/checker pairing mirrors P4: U-005 assets_officer (R-ASSETS: projects:read/write/
// approve + pmb:write) prepares, U-001 admin (*) checks, U-016 assets maker (R-ASSETS2 — no
// pmb:write, no projects:approve) sweeps the 403 gates. House TDD: the RED suite commit
// precedes all implementation (order verified; the failing-run output itself was not
// captured in the commit body — corrected per review M-6), and every fix-round test was
// witnessed RED before its fix landed.

namespace Erp.Api.Tests;

public class AssetsDeepP5Tests : IClassFixture<TestApiFactory>
{
    private readonly TestApiFactory _factory;
    public AssetsDeepP5Tests(TestApiFactory factory) => _factory = factory;

    private const string Writer = "U-005";  // assets_officer — projects:read/write/approve + pmb:write
    private const string Checker = "U-001"; // tenant admin — *
    private const string Maker2 = "U-016";  // assets maker (R-ASSETS2) — no pmb:write
    private const string Fin = "U-003";     // R-FIN — fx:write for rate fixtures

    private readonly string _run = Guid.NewGuid().ToString("N")[..6];
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime);

    private async Task<HttpResponseMessage> PostAsync(string path, object? body, string? token,
        string? idempotencyKey = null)
    {
        var client = _factory.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Add("Authorization", $"Bearer {token}");
        if (idempotencyKey is not null) client.DefaultRequestHeaders.Add("Idempotency-Key", idempotencyKey);
        return await client.PostAsJsonAsync(path, body ?? new { });
    }

    private async Task<HttpResponseMessage> GetRawAsync(string path, string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", $"Bearer {token}");
        return await client.GetAsync(path);
    }

    private async Task<JsonElement> GetAsync(string path, string token)
    {
        var res = await GetRawAsync(path, token);
        await using var stream = await res.Content.ReadAsStreamAsync();
        using var doc = await JsonDocument.ParseAsync(stream);
        return doc.RootElement.Clone();
    }

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        await using var stream = await res.Content.ReadAsStreamAsync();
        using var doc = await JsonDocument.ParseAsync(stream);
        return doc.RootElement.Clone();
    }

    private static string ErrCode(JsonElement body) => body.GetProperty("error").GetProperty("code").GetString()!;
    private static string Data(JsonElement body, string field) => body.GetProperty("data").GetProperty(field).GetString()!;
    private static JsonElement DataArr(JsonElement body, string field = "data") =>
        body.GetProperty(field).ValueKind == JsonValueKind.Array
            ? body.GetProperty(field)
            : body.GetProperty(field).GetProperty("data");

    // ---- shared flow seeds -----------------------------------------------------------

    private async Task<string> SeedActiveProject(decimal budget = 100000m)
    {
        var res = await PostAsync("/api/v1/projects",
            new { name = $"P5 Project {_run}-{Guid.NewGuid().ToString("N")[..4]}", budget, managerId = Checker }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var projectId = Data(await Json(res), "id");
        res = await PostAsync($"/api/v1/projects/{projectId}/status", new { to = "Active" }, Writer);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return projectId;
    }

    private async Task<string> SeedWorker()
    {
        var tag = $"W5{_run}{Guid.NewGuid():N}".ToUpperInvariant()[..12];
        var res = await PostAsync("/api/v1/workers", new
        {
            fullName = $"Worker {tag}",
            nationalId = $"NID-{tag}",
            email = $"{tag.ToLowerInvariant()}@worker.test",
            categoryCode = "STAFF",
            hireDate = Today.AddMonths(-1),
            weeklyPlannedHours = 40m,
        }, Checker);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return Data(await Json(res), "id");
    }

    private async Task SeedPeriodCovering(DateOnly date)
    {
        var list = await GetAsync("/api/v1/fiscal-periods", Checker);
        var existing = list.GetProperty("data").EnumerateArray().FirstOrDefault(p =>
            DateOnly.Parse(p.GetProperty("startDate").GetString()!) <= date
            && DateOnly.Parse(p.GetProperty("endDate").GetString()!) >= date);
        if (existing.ValueKind == JsonValueKind.Object) return;
        var start = new DateOnly(date.Year, date.Month, 1);
        var res = await PostAsync("/api/v1/fiscal-periods", new
        {
            name = $"{start:yyyy-MM}-P5{_run}",
            startDate = start,
            endDate = start.AddMonths(1).AddDays(-1),
        }, Checker);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
    }

    // approved billable time entry on an open period (the 016 billing source)
    private async Task<string> SeedApprovedBillableTime(string projectId, string workerId,
        decimal hours, DateOnly workDate)
    {
        await SeedPeriodCovering(workDate);
        var res = await PostAsync($"/api/v1/projects/{projectId}/time-entries",
            new { workerId, workDate, hours, billable = true }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var entryId = Data(await Json(res), "id");
        res = await PostAsync($"/api/v1/projects/{projectId}/timesheets",
            new { workerId, periodStart = new DateOnly(workDate.Year, workDate.Month, 1),
                  periodEnd = new DateOnly(workDate.Year, workDate.Month, 1).AddMonths(1).AddDays(-1) }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var sheetId = Data(await Json(res), "id");
        res = await PostAsync($"/api/v1/projects/{projectId}/timesheets/{sheetId}/submissions",
            new { entryIds = new[] { entryId } }, Writer);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        res = await PostAsync($"/api/v1/projects/{projectId}/timesheets/{sheetId}/approvals", new { }, Checker);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return entryId;
    }

    // billable time that never rode an approved sheet (016/017 exclusion source)
    private async Task<string> SeedUnapprovedBillableTime(string projectId, string workerId,
        decimal hours, DateOnly workDate)
    {
        await SeedPeriodCovering(workDate);
        var res = await PostAsync($"/api/v1/projects/{projectId}/time-entries",
            new { workerId, workDate, hours, billable = true }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return Data(await Json(res), "id");
    }

    private async Task<string> SeedBillableExpense(string projectId, decimal amount, DateOnly expenseDate)
    {
        var res = await PostAsync($"/api/v1/projects/{projectId}/expenses",
            new { category = "Travel", expenseDate, amount, currency = "BDT", billable = true }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return Data(await Json(res), "id");
    }

    private async Task<string> SeedRateCard(string projectId, string contractVersion, string role,
        decimal rate, DateOnly from, DateOnly? to = null, int? precedence = null)
    {
        var res = await PostAsync($"/api/v1/projects/{projectId}/rate-cards",
            new { contractVersion, role, rate, currency = "BDT", effectiveFrom = from, effectiveTo = to,
                  precedence }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return Data(await Json(res), "id");
    }

    // milestone moved all the way to invoice-eligible (evidence + maker-checked approval)
    private async Task<string> SeedEligibleMilestone(string projectId, string contractVersion,
        decimal? amount, decimal? percentage, string name = "Delivery phase")
    {
        var res = await PostAsync($"/api/v1/projects/{projectId}/milestones",
            new { contractVersion, name, amount, percentage, dueRule = "OnAcceptance" }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var milestoneId = Data(await Json(res), "id");
        res = await PostAsync($"/api/v1/projects/{projectId}/milestones/{milestoneId}/evidence",
            new { evidenceType = "AcceptanceCertificate", evidenceRef = $"ACC-{Guid.NewGuid():N}"[..20],
                  evidencedAt = Today }, Writer);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        res = await PostAsync($"/api/v1/projects/{projectId}/milestones/{milestoneId}/approvals", new { }, Checker);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return milestoneId;
    }

    private async Task SeedUsdAndRate(decimal rate, DateOnly onDate)
    {
        var currencies = await GetAsync("/api/v1/currencies", Checker);
        var hasUsd = currencies.GetProperty("data").EnumerateArray()
            .Any(c => c.GetProperty("code").GetString() == "USD");
        if (!hasUsd)
        {
            var cur = await PostAsync("/api/v1/currencies",
                new { code = "USD", name = "US Dollar", decimalScale = 2 }, Checker);
            Assert.True(cur.StatusCode is HttpStatusCode.Created or HttpStatusCode.Conflict);
        }
        var res = await PostAsync("/api/v1/fx-rates", new
        {
            baseCurrency = "USD", quoteCurrency = "BDT", rateDate = onDate,
            rateType = "Spot", rate, source = "P5 test fixture",
        }, Fin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var approval = await PostAsync($"/api/v1/fx-rates/{Data(await Json(res), "id")}/approvals", new { }, Checker);
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
    }

    // ---- 015 AC1/AC2: evidence + approval gate eligibility; request at most once -------

    [Fact]
    public async Task Milestone_Billing_Needs_Evidence_And_Approval_Once_Per_Contract_Version()
    {
        var projectId = await SeedActiveProject();
        var res = await PostAsync($"/api/v1/projects/{projectId}/milestones",
            new { contractVersion = "V1", name = "Phase 1", amount = 5000m, dueRule = "OnAcceptance" }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var milestoneId = Data(await Json(res), "id");

        // no evidence, no approval → not invoice-eligible → the billing request is refused
        res = await PostAsync($"/api/v1/projects/{projectId}/milestones/{milestoneId}/billing-requests", new { }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("MILESTONE_NOT_INVOICE_ELIGIBLE", ErrCode(await Json(res)));

        // evidence alone is not enough — approval is still missing
        res = await PostAsync($"/api/v1/projects/{projectId}/milestones/{milestoneId}/evidence",
            new { evidenceType = "AcceptanceCertificate", evidenceRef = $"ACC-{Guid.NewGuid():N}"[..20],
                  evidencedAt = Today }, Writer);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        res = await PostAsync($"/api/v1/projects/{projectId}/milestones/{milestoneId}/billing-requests", new { }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("MILESTONE_NOT_INVOICE_ELIGIBLE", ErrCode(await Json(res)));

        // maker-checker: the creator cannot approve their own milestone
        res = await PostAsync($"/api/v1/projects/{projectId}/milestones/{milestoneId}/approvals", new { }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("APPROVAL_MAKER_CHECKER", ErrCode(await Json(res)));

        res = await PostAsync($"/api/v1/projects/{projectId}/milestones/{milestoneId}/approvals", new { }, Checker);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("InvoiceEligible", Data(await Json(res), "status"));

        // eligible → the billing request issues once
        res = await PostAsync($"/api/v1/projects/{projectId}/milestones/{milestoneId}/billing-requests", new { }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var issued = await Json(res);
        var requestId = Data(issued, "id");
        Assert.Equal("V1", issued.GetProperty("data").GetProperty("contractVersion").GetString());

        // at most one request per milestone × contract version (015 AC2)
        res = await PostAsync($"/api/v1/projects/{projectId}/milestones/{milestoneId}/billing-requests", new { }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("BILLING_REQUEST_EXISTS", ErrCode(await Json(res)));

        // the issued request survives a later evidence revocation — correction, never deletion
        res = await PostAsync($"/api/v1/projects/{projectId}/milestones/{milestoneId}/evidence/revocations",
            new { reason = "Customer withdrew acceptance" }, Checker);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var list = await GetAsync($"/api/v1/projects/{projectId}/milestones", Writer);
        var milestone = list.GetProperty("data").EnumerateArray()
            .Single(m => m.GetProperty("id").GetString() == milestoneId);
        Assert.True(milestone.TryGetProperty("billingRequests", out var requests)
            && requests.EnumerateArray().Any(r => r.GetProperty("id").GetString() == requestId),
            "the released billing request must be retained after evidence revocation");
    }

    // ---- 015 AC3: contract percentage totals validated ---------------------------------

    [Fact]
    public async Task Milestone_Percentage_Totals_Are_Validated()
    {
        var projectId = await SeedActiveProject();
        var res = await PostAsync($"/api/v1/projects/{projectId}/milestones",
            new { contractVersion = "V1", name = "Kickoff", percentage = 60m, dueRule = "OnAcceptance" }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        // 60 + 50 > 100 → the contract percentage total rejects
        res = await PostAsync($"/api/v1/projects/{projectId}/milestones",
            new { contractVersion = "V1", name = "Overcommit", percentage = 50m, dueRule = "OnAcceptance" }, Writer);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("MILESTONE_PERCENTAGE_TOTAL_INVALID", ErrCode(await Json(res)));

        // 60 + 40 = 100 → fits the agreement rule
        res = await PostAsync($"/api/v1/projects/{projectId}/milestones",
            new { contractVersion = "V1", name = "Closure", percentage = 40m, dueRule = "OnAcceptance" }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        // a different contract version has its own percentage budget
        res = await PostAsync($"/api/v1/projects/{projectId}/milestones",
            new { contractVersion = "V2", name = "Amended", percentage = 100m, dueRule = "OnAcceptance" }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
    }

    // ---- 016 AC1: rate resolution by contract/role/service date, missing rate blocks ----

    [Fact]
    public async Task Tm_Run_Missing_Rate_Blocks_Fail_Closed()
    {
        var projectId = await SeedActiveProject();
        var workerId = await SeedWorker();
        await SeedApprovedBillableTime(projectId, workerId, 3m, Today);
        // a rate card for a DIFFERENT role — the STAFF worker has no effective rate
        await SeedRateCard(projectId, "V1", "INTERN", 10m, Today.AddDays(-1));

        var res = await PostAsync($"/api/v1/projects/{projectId}/tm-billing-runs",
            new { contractVersion = "V1", periodStart = Today.AddDays(-7), periodEnd = Today.AddDays(7) }, Writer);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal("RATE_MISSING", ErrCode(await Json(res)));

        // fail-closed: nothing was charged
        var list = await GetAsync($"/api/v1/projects/{projectId}/tm-billing-runs", Writer);
        Assert.Empty(list.GetProperty("data").EnumerateArray()
            .Where(r => r.GetProperty("lines").EnumerateArray().Any()));
    }

    // ---- 016 AC2/AC3: cap applied with balance; charge lines link source + rate version -

    [Fact]
    public async Task Tm_Run_Applies_Cap_Reports_Balance_And_Links_Source_Rate()
    {
        var projectId = await SeedActiveProject();
        var workerId = await SeedWorker();
        var entryId = await SeedApprovedBillableTime(projectId, workerId, 6m, Today);
        await SeedRateCard(projectId, "V1", "STAFF", 20m, Today.AddDays(-1));

        var res = await PostAsync($"/api/v1/projects/{projectId}/tm-billing-runs",
            new { contractVersion = "V1", periodStart = Today.AddDays(-7), periodEnd = Today.AddDays(7),
                  capAmount = 100m }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var run = (await Json(res)).GetProperty("data");
        Assert.Equal(100m, run.GetProperty("appliedAmount").GetDecimal());
        Assert.Equal(0m, run.GetProperty("capBalance").GetDecimal());

        // 6h at 20 → 120 candidate, cap 100 → 5h charged (100), 1h excluded with a reason
        var line = run.GetProperty("lines").EnumerateArray().Single();
        Assert.Equal("Time", line.GetProperty("sourceType").GetString());
        Assert.Equal(entryId, line.GetProperty("sourceId").GetString());
        Assert.Equal(5m, line.GetProperty("quantity").GetDecimal());
        Assert.Equal(100m, line.GetProperty("amount").GetDecimal());
        Assert.False(string.IsNullOrWhiteSpace(line.GetProperty("rateCardId").GetString()),
            "every charge line must link its rate version (016 AC3)");
        Assert.Contains(run.GetProperty("excluded").EnumerateArray(),
            e => e.GetProperty("reason").GetString() == "CAP_EXHAUSTED");

        // the run reads back with the same shape
        var list = await GetAsync($"/api/v1/projects/{projectId}/tm-billing-runs", Writer);
        var stored = list.GetProperty("data").EnumerateArray().Single();
        Assert.Equal(100m, stored.GetProperty("appliedAmount").GetDecimal());
    }

    // ---- fix F-1: the cap accumulates over the CONTRACT period, not per run ------------

    [Fact]
    public async Task Contract_Cap_Consumption_Accumulates_Across_Runs()
    {
        var projectId = await SeedActiveProject();
        var w1 = await SeedWorker();
        var w2 = await SeedWorker();
        await SeedApprovedBillableTime(projectId, w1, 6m, Today);
        await SeedApprovedBillableTime(projectId, w2, 6m, Today);
        await SeedRateCard(projectId, "V1", "STAFF", 20m, Today.AddDays(-1));

        var first = await PostAsync($"/api/v1/projects/{projectId}/tm-billing-runs",
            new { contractVersion = "V1", periodStart = Today.AddDays(-7), periodEnd = Today.AddDays(7),
                  capAmount = 100m }, Writer);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var run1 = (await Json(first)).GetProperty("data");
        Assert.Equal(100m, run1.GetProperty("appliedAmount").GetDecimal());
        Assert.Equal(0m, run1.GetProperty("capBalance").GetDecimal());

        // the same contract cap is already exhausted by run 1 — run 2 charges nothing
        var second = await PostAsync($"/api/v1/projects/{projectId}/tm-billing-runs",
            new { contractVersion = "V1", periodStart = Today.AddDays(-7), periodEnd = Today.AddDays(7),
                  capAmount = 100m }, Writer);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var run2 = (await Json(second)).GetProperty("data");
        Assert.Empty(run2.GetProperty("lines").EnumerateArray());
        Assert.Equal(0m, run2.GetProperty("appliedAmount").GetDecimal());
        Assert.Equal(0m, run2.GetProperty("capBalance").GetDecimal());
        Assert.Contains(run2.GetProperty("excluded").EnumerateArray(),
            e => e.GetProperty("reason").GetString() == "CAP_EXHAUSTED");
    }

    // ---- 016 AC3 integrity: a source line is charged at most once ----------------------

    [Fact]
    public async Task Tm_Run_Charges_A_Source_Line_At_Most_Once()
    {
        var projectId = await SeedActiveProject();
        var workerId = await SeedWorker();
        var entryId = await SeedApprovedBillableTime(projectId, workerId, 6m, Today);
        var expenseId = await SeedBillableExpense(projectId, 500m, Today);
        await SeedRateCard(projectId, "V1", "STAFF", 20m, Today.AddDays(-1));

        var window = new { contractVersion = "V1", periodStart = Today.AddDays(-7), periodEnd = Today.AddDays(7) };
        var first = await PostAsync($"/api/v1/projects/{projectId}/tm-billing-runs", window, Writer);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var run1 = (await Json(first)).GetProperty("data");
        // the time line rides the rate card; the expense line bills at its functional amount
        Assert.Equal(2, run1.GetProperty("lines").GetArrayLength());

        var second = await PostAsync($"/api/v1/projects/{projectId}/tm-billing-runs", window, Writer);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var run2 = (await Json(second)).GetProperty("data");
        Assert.Empty(run2.GetProperty("lines").EnumerateArray());
        Assert.Contains(run2.GetProperty("excluded").EnumerateArray(),
            e => e.GetProperty("reason").GetString() == "ALREADY_CHARGED"
                && e.GetProperty("sourceId").GetString() == entryId);
    }

    // ---- 016 edge: ambiguous rate cards reject resolution ------------------------------

    [Fact]
    public async Task Ambiguous_Rate_Cards_Reject_Resolution()
    {
        var projectId = await SeedActiveProject();
        var workerId = await SeedWorker();
        await SeedApprovedBillableTime(projectId, workerId, 2m, Today);
        await SeedRateCard(projectId, "V1", "STAFF", 20m, Today.AddDays(-1));
        await SeedRateCard(projectId, "V1", "STAFF", 25m, Today.AddDays(-1));

        var res = await PostAsync($"/api/v1/projects/{projectId}/tm-billing-runs",
            new { contractVersion = "V1", periodStart = Today.AddDays(-7), periodEnd = Today.AddDays(7) }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("RATE_AMBIGUOUS", ErrCode(await Json(res)));
    }

    // ---- 017 AC1/AC2/AC3 + edge: export shape, exclusions, idempotent replay -----------

    [Fact]
    public async Task Revrec_Export_Carries_Lineage_Excludes_With_Reasons_And_Replays_Idempotently()
    {
        var projectId = await SeedActiveProject();
        var workerId = await SeedWorker();
        var milestoneId = await SeedEligibleMilestone(projectId, "V1", 5000m, null, "Phase 1");
        // a pending milestone (no evidence yet) → excluded with a machine-readable reason
        var pending = await PostAsync($"/api/v1/projects/{projectId}/milestones",
            new { contractVersion = "V1", name = "Phase 2", amount = 2000m, dueRule = "OnAcceptance" }, Writer);
        Assert.Equal(HttpStatusCode.Created, pending.StatusCode);
        var entryId = await SeedApprovedBillableTime(projectId, workerId, 4m, Today);
        var unapprovedId = await SeedUnapprovedBillableTime(projectId, workerId, 9m, Today);
        await SeedRateCard(projectId, "V1", "STAFF", 20m, Today.AddDays(-1));
        var run = await PostAsync($"/api/v1/projects/{projectId}/tm-billing-runs",
            new { contractVersion = "V1", periodStart = Today.AddDays(-7), periodEnd = Today.AddDays(7) }, Writer);
        Assert.Equal(HttpStatusCode.Created, run.StatusCode);
        var chargeLineId = (await Json(run)).GetProperty("data").GetProperty("lines")
            .EnumerateArray().First().GetProperty("id").GetString()!;

        var batchKey = $"B-{_run}-{Guid.NewGuid():N}"[..16];
        var export = await PostAsync($"/api/v1/projects/{projectId}/revrec-exports",
            new { batchKey, contractVersion = "V1", periodStart = Today.AddDays(-7), periodEnd = Today.AddDays(7) },
            Writer);
        Assert.Equal(HttpStatusCode.Created, export.StatusCode);
        var batch = (await Json(export)).GetProperty("data");
        Assert.Equal(projectId, batch.GetProperty("projectId").GetString());
        Assert.Equal("V1", batch.GetProperty("contractVersion").GetString());

        var events = batch.GetProperty("events");
        // AC1: keys, event dates, measure inputs, currency and lineage on every event
        var milestoneEvent = events.EnumerateArray().Single(e =>
            e.GetProperty("eventType").GetString() == "MILESTONE_BILLING");
        Assert.Equal(projectId, milestoneEvent.GetProperty("projectId").GetString());
        Assert.Equal(milestoneId, milestoneEvent.GetProperty("lineage").GetProperty("milestoneId").GetString());
        Assert.Equal(5000m, milestoneEvent.GetProperty("amount").GetDecimal());
        Assert.Equal("BDT", milestoneEvent.GetProperty("currency").GetString());
        Assert.False(string.IsNullOrWhiteSpace(milestoneEvent.GetProperty("eventDate").GetString()));
        var chargeEvent = events.EnumerateArray().Single(e =>
            e.GetProperty("eventType").GetString() == "TM_CHARGE");
        Assert.Equal(chargeLineId, chargeEvent.GetProperty("sourceId").GetString());
        Assert.Equal(entryId, chargeEvent.GetProperty("lineage").GetProperty("sourceId").GetString());

        // AC3: unapproved / missing-evidence events are excluded with reason codes
        var excluded = batch.GetProperty("excluded");
        Assert.Contains(excluded.EnumerateArray(),
            e => e.GetProperty("reason").GetString() == "EVIDENCE_MISSING");
        Assert.Contains(excluded.EnumerateArray(),
            e => e.GetProperty("reason").GetString() == "TIME_NOT_APPROVED"
                && e.GetProperty("sourceId").GetString() == unapprovedId);
        Assert.DoesNotContain(events.EnumerateArray(),
            e => e.GetProperty("sourceId").GetString() == unapprovedId);

        // AC2: replaying the batch is idempotent — the SAME acknowledged event ids
        var replay = await PostAsync($"/api/v1/projects/{projectId}/revrec-exports",
            new { batchKey, contractVersion = "V1", periodStart = Today.AddDays(-7), periodEnd = Today.AddDays(7) },
            Writer, $"idem-{batchKey}");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var replayed = (await Json(replay)).GetProperty("data");
        Assert.Equal(batch.GetProperty("id").GetString(), replayed.GetProperty("id").GetString());
        Assert.Equal(
            events.EnumerateArray().Select(e => e.GetProperty("eventId").GetString()).OrderBy(x => x).ToList(),
            replayed.GetProperty("events").EnumerateArray()
                .Select(e => e.GetProperty("eventId").GetString()).OrderBy(x => x).ToList());
    }

    // ---- 017 edge: a percentage-only milestone with no measurable amount is unprocessable

    [Fact]
    public async Task Percentage_Milestone_Without_Measure_Input_Is_Unprocessable()
    {
        var projectId = await SeedActiveProject(budget: 0m);
        var milestoneId = await SeedEligibleMilestone(projectId, "V1", null, 50m, "Percent phase");
        var res = await PostAsync($"/api/v1/projects/{projectId}/milestones/{milestoneId}/billing-requests",
            new { }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        var export = await PostAsync($"/api/v1/projects/{projectId}/revrec-exports",
            new { batchKey = $"B-{_run}-{Guid.NewGuid():N}"[..16], contractVersion = "V1" }, Writer);
        Assert.Equal(HttpStatusCode.Created, export.StatusCode);
        var batch = (await Json(export)).GetProperty("data");
        // percentage × zero contract value yields no measurable amount — the event is
        // returned unprocessable with a reason, never derived into an accounting conclusion
        Assert.DoesNotContain(batch.GetProperty("events").EnumerateArray(),
            e => e.GetProperty("lineage").GetProperty("milestoneId").GetString() == milestoneId);
        Assert.Contains(batch.GetProperty("excluded").EnumerateArray(),
            e => e.GetProperty("reason").GetString() == "MEASURE_INPUT_MISSING");
    }

    // ---- fix M-3: a supplied period filters charge events; milestones keep own dates ---

    [Fact]
    public async Task Revrec_Period_Filters_Charge_Events_But_Milestones_Keep_Own_Dates()
    {
        var projectId = await SeedActiveProject();
        var workerId = await SeedWorker();
        var milestoneId = await SeedEligibleMilestone(projectId, "V1", 5000m, null);
        await SeedApprovedBillableTime(projectId, workerId, 4m, Today);
        await SeedRateCard(projectId, "V1", "STAFF", 20m, Today.AddDays(-1));
        var run = await PostAsync($"/api/v1/projects/{projectId}/tm-billing-runs",
            new { contractVersion = "V1", periodStart = Today.AddDays(-7), periodEnd = Today.AddDays(7) }, Writer);
        Assert.Equal(HttpStatusCode.Created, run.StatusCode);

        var export = await PostAsync($"/api/v1/projects/{projectId}/revrec-exports",
            new { batchKey = $"B-{_run}-{Guid.NewGuid():N}"[..16], contractVersion = "V1",
                  periodStart = Today.AddMonths(2), periodEnd = Today.AddMonths(3) }, Writer);
        Assert.Equal(HttpStatusCode.Created, export.StatusCode);
        var events = (await Json(export)).GetProperty("data").GetProperty("events");
        // charge lines sit outside the requested window → excluded from the events
        Assert.DoesNotContain(events.EnumerateArray(),
            e => e.GetProperty("eventType").GetString() == "TM_CHARGE");
        // milestone events are contract-version-scoped and dated at approval — they are
        // never period-filtered (their own date semantics)
        Assert.Contains(events.EnumerateArray(), e =>
            e.GetProperty("eventType").GetString() == "MILESTONE_BILLING"
            && e.GetProperty("lineage").GetProperty("milestoneId").GetString() == milestoneId);
    }

    // ---- fix M-4: batchKey replay with DIFFERING filters conflicts ----------------------

    [Fact]
    public async Task Batch_Key_Replay_With_Different_Filter_Conflicts()
    {
        var projectId = await SeedActiveProject();
        await SeedEligibleMilestone(projectId, "V1", 1000m, null);
        var batchKey = $"B-{_run}-{Guid.NewGuid():N}"[..16];
        var first = await PostAsync($"/api/v1/projects/{projectId}/revrec-exports",
            new { batchKey, contractVersion = "V1" }, Writer);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var replay = await PostAsync($"/api/v1/projects/{projectId}/revrec-exports",
            new { batchKey, contractVersion = "V2" }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
        Assert.Equal("BATCH_FILTER_CONFLICT", ErrCode(await Json(replay)));
    }

    // ---- fix M-5: the currency master is validated on the same-currency branch too -----

    [Fact]
    public async Task Same_Currency_Conversion_Still_Validates_The_Master()
    {
        var projectId = await SeedActiveProject();
        var bad = await PostAsync($"/api/v1/projects/{projectId}/currency-conversions",
            new { conversionDate = Today, amount = 50m, sourceCurrency = "XXYZ", targetCurrency = "XXYZ" }, Writer);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("VALIDATION_ERROR", ErrCode(await Json(bad)));

        var good = await PostAsync($"/api/v1/projects/{projectId}/currency-conversions",
            new { conversionDate = Today, amount = 50m, sourceCurrency = "BDT", targetCurrency = "BDT" }, Writer);
        Assert.Equal(HttpStatusCode.Created, good.StatusCode);
        var row = (await Json(good)).GetProperty("data");
        Assert.Equal(50m, row.GetProperty("targetAmount").GetDecimal());
    }

    // ---- 020 AC1/AC2: conversion metadata; revaluation writes a NEW record -------------

    [Fact]
    public async Task Conversions_Carry_Rate_Metadata_And_Revaluation_Writes_New_Record()
    {
        var projectId = await SeedActiveProject();
        // unique fixture dates — the resolver is exactly-one-or-block, so tests never share a
        // (pair, date) slot with each other
        var d1 = Today.AddDays(10);
        var d2 = d1.AddDays(1);
        await SeedUsdAndRate(110m, d1);
        var res = await PostAsync($"/api/v1/projects/{projectId}/currency-conversions",
            new { conversionDate = d1, amount = 100m, sourceCurrency = "USD", targetCurrency = "BDT" }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var original = (await Json(res)).GetProperty("data");
        var originalId = original.GetProperty("id").GetString()!;
        Assert.Equal(100m, original.GetProperty("sourceAmount").GetDecimal());
        Assert.Equal("USD", original.GetProperty("sourceCurrency").GetString());
        Assert.Equal(11000m, original.GetProperty("targetAmount").GetDecimal());
        Assert.Equal("BDT", original.GetProperty("targetCurrency").GetString());
        Assert.False(string.IsNullOrWhiteSpace(original.GetProperty("rateRef").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(original.GetProperty("rateDate").GetString()));

        // the rate moves — revaluation resolves the NEW rate and writes a NEW record
        await SeedUsdAndRate(120m, d2);
        res = await PostAsync($"/api/v1/projects/{projectId}/currency-conversions/{originalId}/revaluations",
            new { conversionDate = d2 }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var revalued = (await Json(res)).GetProperty("data");
        Assert.Equal(12000m, revalued.GetProperty("targetAmount").GetDecimal());
        Assert.Equal(originalId, revalued.GetProperty("revaluationOfId").GetString());
        Assert.NotEqual(originalId, revalued.GetProperty("id").GetString());

        // the original booked conversion is preserved untouched (020 AC2/edge)
        var list = await GetAsync($"/api/v1/projects/{projectId}/currency-conversions", Writer);
        var rows = list.GetProperty("data").EnumerateArray().ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(11000m, rows.Single(r => r.GetProperty("id").GetString() == originalId)
            .GetProperty("targetAmount").GetDecimal());
    }

    // ---- 020 AC3: the basis report reconciles per selected basis -----------------------

    [Fact]
    public async Task Currency_Basis_Report_Reconciles_Per_Selected_Basis()
    {
        var projectId = await SeedActiveProject();
        await SeedUsdAndRate(110m, Today);
        await PostAsync($"/api/v1/projects/{projectId}/currency-conversions",
            new { conversionDate = Today, amount = 100m, sourceCurrency = "USD", targetCurrency = "BDT" }, Writer);
        await SeedBillableExpense(projectId, 250m, Today); // BDT expense — functional = project currency

        var res = await GetRawAsync($"/api/v1/projects/{projectId}/currency-basis-report?basis=BDT", Writer);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var report = (await Json(res)).GetProperty("data");
        Assert.Equal("BDT", report.GetProperty("basis").GetString());
        Assert.True(report.GetProperty("reconciled").GetBoolean(), "every row must reconcile to its rate");
        var rows = report.GetProperty("rows");
        Assert.True(rows.GetArrayLength() >= 2, "conversion + expense rows both carry rate metadata");
        Assert.All(rows.EnumerateArray(), r =>
        {
            Assert.Equal("BDT", r.GetProperty("targetCurrency").GetString());
            Assert.False(string.IsNullOrWhiteSpace(r.GetProperty("sourceCurrency").GetString()));
        });
        var total = rows.EnumerateArray().Sum(r => r.GetProperty("targetAmount").GetDecimal());
        Assert.Equal(11000m + 250m, report.GetProperty("targetTotal").GetDecimal());
        Assert.Equal(total, report.GetProperty("targetTotal").GetDecimal());
    }

    // ---- permission sweep: pmb:write gates billing prep; approvals need projects:approve

    [Fact]
    public async Task Billing_Gates_On_Pmb_Write_Approve_Permissions_And_Maker_Role_Is_403()
    {
        var projectId = await SeedActiveProject();
        var workerId = await SeedWorker();

        var attempts = new (string path, object body)[]
        {
            ($"/api/v1/projects/{projectId}/milestones",
                new { contractVersion = "V1", name = "Gate", amount = 1m, dueRule = "OnAcceptance" }),
            ($"/api/v1/projects/{projectId}/rate-cards",
                new { contractVersion = "V1", role = "STAFF", rate = 20m, currency = "BDT",
                      effectiveFrom = Today }),
            ($"/api/v1/projects/{projectId}/tm-billing-runs",
                new { contractVersion = "V1", periodStart = Today.AddDays(-7), periodEnd = Today.AddDays(7) }),
            ($"/api/v1/projects/{projectId}/revrec-exports",
                new { batchKey = $"B-{_run}-{Guid.NewGuid():N}"[..16] }),
            ($"/api/v1/projects/{projectId}/currency-conversions",
                new { conversionDate = Today, amount = 1m, sourceCurrency = "BDT", targetCurrency = "BDT" }),
            // fix M-7: approve-class endpoints gate on projects:approve — R-ASSETS2 has none
            ($"/api/v1/projects/{projectId}/milestones/{Guid.NewGuid():N}/approvals", new { }),
            ($"/api/v1/projects/{projectId}/milestones/{Guid.NewGuid():N}/evidence/revocations",
                new { reason = "Maker cannot revoke evidence" }),
        };
        foreach (var (path, body) in attempts)
        {
            var res = await PostAsync(path, body, Maker2);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
            Assert.Equal("FORBIDDEN", ErrCode(await Json(res)));
        }

        // reads stay open to the maker (projects:read) — only preparation is gated
        var list = await GetRawAsync($"/api/v1/projects/{projectId}/milestones", Maker2);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
    }
}
