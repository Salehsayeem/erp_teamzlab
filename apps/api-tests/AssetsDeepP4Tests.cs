using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Erp.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Xunit;

// ASSETS-deep P4 — project cost control (ERP-ASSETS-002ext/003ext/005/006/007/008/009/010/011/
// 012/013/014/019ext). Writer/checker pairing mirrors the landed P1/P2 suites: U-005 assets_officer
// (R-ASSETS: read+write+approve) proposes, U-001 admin (*) checks, U-016 assets maker (R-ASSETS2:
// read+write, NO approve) sweeps the gates. House TDD: every test below was witnessed RED (404s on
// the new routes) before the slice landed. All fixtures ride landed routes (projects, tasks,
// fiscal-periods, workers, fx-rates) so the suites stay disjoint.
//
// The budget identity is the money core (013 AC1): available = budget − actuals − included
// commitments, enforced atomically on a concurrency token so a concurrent pair cannot double-spend
// (AC3, the depreciation per-period UNIQUE precedent). Missing budget line is NO_BUDGET_LINE —
// never implicit unlimited. House codes: missing permission → 403 FORBIDDEN; maker==checker →
// 409 APPROVAL_MAKER_CHECKER (StatusFor default).

namespace Erp.Api.Tests;

public class AssetsDeepP4Tests : IClassFixture<TestApiFactory>
{
    private readonly TestApiFactory _factory;
    public AssetsDeepP4Tests(TestApiFactory factory) => _factory = factory;

    private const string Writer = "U-005";  // assets_officer — projects:read/write + projects:approve
    private const string Checker = "U-001"; // tenant admin — *
    private const string Maker2 = "U-016";  // assets maker (R-ASSETS2) — NO approve perms
    private const string Fin = "U-003";     // R-FIN — fx:write for rate fixtures

    private readonly string _run = Guid.NewGuid().ToString("N")[..6];
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime);

    private async Task<HttpResponseMessage> PostAsync(string path, object? body, string? token,
        string? idempotencyKey = null)
    {
        var client = _factory.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Add("Authorization", $"Bearer {token}");
        if (idempotencyKey is not null) client.DefaultRequestHeaders.Add("Idempotency-Key", idempotencyKey);
        return await client.PostAsJsonAsync(path, body);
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
    private static string? MaybeErrCode(JsonElement body) =>
        body.TryGetProperty("error", out var e) ? e.GetProperty("code").GetString() : null;
    private static string Data(JsonElement body, string field) => body.GetProperty("data").GetProperty(field).GetString()!;

    // ---- shared flow seeds -----------------------------------------------------------

    private async Task<string> SeedProject(decimal budget = 100000m)
    {
        var res = await PostAsync("/api/v1/projects",
            new { name = $"P4 Project {_run}-{Guid.NewGuid().ToString("N")[..4]}", budget, managerId = Checker }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return Data(await Json(res), "id");
    }

    private async Task Activate(string projectId)
    {
        var res = await PostAsync($"/api/v1/projects/{projectId}/status", new { to = "Active" }, Writer);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    private async Task<string> SeedActiveProject(decimal budget = 100000m)
    {
        var projectId = await SeedProject(budget);
        await Activate(projectId);
        return projectId;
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
            name = $"{start:yyyy-MM}-P4{_run}",
            startDate = start,
            endDate = start.AddMonths(1).AddDays(-1),
        }, Checker);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
    }

    private async Task SeedClosedPeriod(DateOnly date)
    {
        await SeedPeriodCovering(date); // fail-closed calendars refuse to close a missing period
        var list = await GetAsync("/api/v1/fiscal-periods", Checker);
        var period = list.GetProperty("data").EnumerateArray().First(p =>
            DateOnly.Parse(p.GetProperty("startDate").GetString()!) <= date
            && DateOnly.Parse(p.GetProperty("endDate").GetString()!) >= date);
        var res = await PostAsync($"/api/v1/fiscal-periods/{period.GetProperty("id").GetString()}/close",
            new { reason = "P4 closed-period fixture", waiveBlockers = true }, Checker);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    private async Task<string> SeedWorker()
    {
        var tag = $"W4{_run}{Guid.NewGuid():N}".ToUpperInvariant()[..12];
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

    private async Task SeedUsdAndRate(decimal rate, DateOnly onDate)
    {
        // currency master must know USD before any expense can carry it (010 AC1)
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
            rateType = "Spot", rate, source = "P4 test fixture",
        }, Fin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var approval = await PostAsync($"/api/v1/fx-rates/{Data(await Json(res), "id")}/approvals", new { }, Checker);
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
    }

    private async Task<(string projectId, string lineId)> SeedBudgetLine(
        string category, decimal amount, string overLimitPolicy = "Block", DateOnly? inMonth = null)
    {
        var projectId = await SeedActiveProject();
        var date = inMonth ?? Today;
        var start = new DateOnly(date.Year, date.Month, 1);
        var res = await PostAsync($"/api/v1/projects/{projectId}/budget-lines", new
        {
            category, periodId = $"{date:yyyy-MM}", periodStart = start, periodEnd = start.AddMonths(1).AddDays(-1),
            amount, overLimitPolicy,
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (projectId, Data(await Json(res), "id"));
    }

    private static decimal LineField(JsonElement budgetLines, string category, string field) =>
        budgetLines.GetProperty("data").EnumerateArray()
            .Single(l => l.GetProperty("category").GetString() == category).GetProperty(field).GetDecimal();

    // ---- 003ext / sketch 19: WBS rollup identity --------------------------------------

    [Fact]
    public async Task Wbs_Rollup_Parent_Equals_Sum_Of_Children_And_Reclassification_Is_Authorized()
    {
        var projectId = await SeedProject();
        var res = await PostAsync($"/api/v1/projects/{projectId}/wbs-groups",
            new { code = "CIVIL", name = "Civil works", budgetAmount = 50000m }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var groupA = Data(await Json(res), "id");
        res = await PostAsync($"/api/v1/projects/{projectId}/wbs-groups",
            new { code = "MECH", name = "Mechanical", budgetAmount = 25000m }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        // two child tasks classified into group A via the authorized reclassification event
        foreach (var hours in new[] { 10m, 5m })
        {
            res = await PostAsync($"/api/v1/projects/{projectId}/tasks",
                new { name = $"Task {hours}h {Guid.NewGuid().ToString("N")[..4]}", hoursEstimate = hours }, Writer);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            var reclass = await PostAsync($"/api/v1/projects/{projectId}/wbs-groups/{groupA}/reclassifications",
                new { taskId = Data(await Json(res), "id"), reason = "initial classification" }, Checker);
            Assert.Equal(HttpStatusCode.OK, reclass.StatusCode);
        }

        // rollup identity (003 AC3): group A total = Σ its children, group B stays zero
        var list = await GetAsync($"/api/v1/projects/{projectId}/wbs-groups", Writer);
        var groups = list.GetProperty("data").EnumerateArray().ToList();
        var a = groups.Single(g => g.GetProperty("code").GetString() == "CIVIL");
        var b = groups.Single(g => g.GetProperty("code").GetString() == "MECH");
        var childSum = a.GetProperty("tasks").EnumerateArray()
            .Sum(t => t.GetProperty("hoursEstimate").GetDecimal());
        Assert.Equal(15m, childSum);
        Assert.Equal(childSum, a.GetProperty("rollupHoursEstimate").GetDecimal());
        Assert.Equal(0m, b.GetProperty("rollupHoursEstimate").GetDecimal());

        // posted work moves between groups only through the authorized event (projects:approve)
        var moved = await PostAsync($"/api/v1/projects/{projectId}/wbs-groups/{groupA}/reclassifications",
            new { taskId = a.GetProperty("tasks").EnumerateArray().First().GetProperty("id").GetString(),
                  reason = "rework split" }, Maker2);
        Assert.Equal(HttpStatusCode.Forbidden, moved.StatusCode);
        Assert.Equal("FORBIDDEN", ErrCode(await Json(moved)));
    }

    // ---- 005 / sketch 20: baselines, variance, unbaselined label ----------------------

    [Fact]
    public async Task Baseline_Variance_Snapshot_Untouched_And_Unbaselined_Label()
    {
        var projectId = await SeedProject(1000m);

        // no approved baseline yet → "unbaselined", never zero variance
        var variance = await GetAsync($"/api/v1/projects/{projectId}/baselines/variance", Writer);
        Assert.Equal("unbaselined", variance.GetProperty("data").GetProperty("basis").GetString());

        var first = await PostAsync($"/api/v1/projects/{projectId}/baselines",
            new { effectiveDate = Today, budgetAmount = 1000m }, Writer);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var baselineId = Data(await Json(first), "id");

        // maker-checker: the proposer cannot approve their own baseline (409 house code)
        var self = await PostAsync($"/api/v1/projects/{projectId}/baselines/{baselineId}/approvals", new { }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Equal("APPROVAL_MAKER_CHECKER", ErrCode(await Json(self)));

        var approved = await PostAsync($"/api/v1/projects/{projectId}/baselines/{baselineId}/approvals", new { }, Checker);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal(1, (await Json(approved)).GetProperty("data").GetProperty("version").GetInt32());

        // post-baseline change via an approved change request (014): budget 1000 → 1250
        var cr = await PostAsync($"/api/v1/projects/{projectId}/change-requests",
            new { title = "Scope addendum", budgetImpact = 250m }, Writer);
        Assert.Equal(HttpStatusCode.Created, cr.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(
            $"/api/v1/projects/{projectId}/change-requests/{Data(await Json(cr), "id")}/approvals", new { }, Checker)).StatusCode);

        // variance now shows the delta; the v1 snapshot rows are untouched
        variance = await GetAsync($"/api/v1/projects/{projectId}/baselines/variance", Writer);
        var v = variance.GetProperty("data");
        Assert.Equal("baselined", v.GetProperty("basis").GetString());
        Assert.Equal(1000m, v.GetProperty("snapshot").GetProperty("budgetAmount").GetDecimal());
        Assert.Equal(1250m, v.GetProperty("current").GetProperty("budgetAmount").GetDecimal());
        Assert.Equal(250m, v.GetProperty("variance").GetProperty("budget").GetDecimal());

        // re-baselining without the reason rejects (005 AC3)
        var rebaseline = await PostAsync($"/api/v1/projects/{projectId}/baselines",
            new { effectiveDate = Today, budgetAmount = 1250m }, Writer);
        Assert.Equal(HttpStatusCode.BadRequest, rebaseline.StatusCode);
        Assert.Equal("BASELINE_REASON_REQUIRED", ErrCode(await Json(rebaseline)));

        var rebaselined = await PostAsync($"/api/v1/projects/{projectId}/baselines",
            new { effectiveDate = Today, budgetAmount = 1250m, reason = "ratified addendum" }, Writer);
        Assert.Equal(HttpStatusCode.Created, rebaselined.StatusCode);
        var rb = (await Json(rebaselined)).GetProperty("data");
        Assert.Equal(2, rb.GetProperty("version").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(
            $"/api/v1/projects/{projectId}/baselines/{rb.GetProperty("id").GetString()}/approvals", new { }, Checker)).StatusCode);

        // snapshot history intact: v1 still carries its original numbers
        var list = await GetAsync($"/api/v1/projects/{projectId}/baselines", Writer);
        var versions = list.GetProperty("data").EnumerateArray().ToList();
        Assert.Equal(2, versions.Count);
        Assert.Contains(versions, b => b.GetProperty("version").GetInt32() == 1
            && b.GetProperty("budgetAmount").GetDecimal() == 1000m);
    }

    // ---- 007: assignments — overlap/capacity, role demand, report ----------------------

    [Fact]
    public async Task Assignments_Overlap_Capacity_And_Role_Demand()
    {
        var projectId = await SeedActiveProject();
        var worker = await SeedWorker();
        var from = new DateOnly(Today.Year, Today.Month, 1);
        var to = from.AddMonths(1).AddDays(-1);

        var first = await PostAsync($"/api/v1/projects/{projectId}/assignments",
            new { workerId = worker, capacityPercent = 60m, fromDate = from, toDate = to }, Writer);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        // 007 AC1: overlapping named assignments beyond the capacity ceiling reject
        var overlap = await PostAsync($"/api/v1/projects/{projectId}/assignments",
            new { workerId = worker, capacityPercent = 60m, fromDate = from, toDate = to }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, overlap.StatusCode);
        Assert.Equal("ASSIGNMENT_OVER_CAPACITY", ErrCode(await Json(overlap)));

        // 007 AC2: skill/role demand stands before a named person exists (unfilled)
        var demand = await PostAsync($"/api/v1/projects/{projectId}/assignments",
            new { roleDemand = "Senior Engineer", capacityPercent = 100m, fromDate = from, toDate = to }, Writer);
        Assert.Equal(HttpStatusCode.Created, demand.StatusCode);
        var demandId = Data(await Json(demand), "id");

        // non-overlapping interval fits inside the same worker's capacity
        var later = await PostAsync($"/api/v1/projects/{projectId}/assignments",
            new { workerId = worker, capacityPercent = 60m, fromDate = to.AddDays(1), toDate = to.AddDays(15) }, Writer);
        Assert.Equal(HttpStatusCode.Created, later.StatusCode);

        // 007 AC3: the report flags unfilled demand and never invents a filled assignment
        var report = await GetAsync($"/api/v1/projects/{projectId}/assignments", Writer);
        var rows = report.GetProperty("data").EnumerateArray().ToList();
        Assert.Contains(rows, r => r.GetProperty("id").GetString() == demandId
            && r.GetProperty("unfilled").GetBoolean());

        // named assignments need a real worker
        var missing = await PostAsync($"/api/v1/projects/{projectId}/assignments",
            new { workerId = "WKR-DOES-NOT-EXIST", capacityPercent = 10m, fromDate = from, toDate = to }, Writer);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("WORKER_NOT_FOUND", ErrCode(await Json(missing)));
    }

    // ---- 006/013 / sketch 21: budget identity, over-limit config, concurrent double-spend

    [Fact]
    public async Task Budget_Identity_OverLimit_Config_And_Concurrent_No_Double_Spend()
    {
        var (projectId, blockLine) = await SeedBudgetLine("Materials", 1000m, "Block");

        // 011 rides the same identity: a commitment consumes
        var commitment = await PostAsync($"/api/v1/projects/{projectId}/commitments", new
        {
            sourceSystemId = $"PO-P4-{_run}", sourceVersion = 1, sourceType = "PurchaseOrder",
            category = "Materials", periodId = $"{Today:yyyy-MM}", amount = 100m,
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, commitment.StatusCode);

        // duplicate dimension/period line is a conflict, never a silent second control line
        var duplicate = await PostAsync($"/api/v1/projects/{projectId}/budget-lines", new
        {
            category = "Materials", periodId = $"{Today:yyyy-MM}",
            periodStart = new DateOnly(Today.Year, Today.Month, 1),
            periodEnd = new DateOnly(Today.Year, Today.Month, 1).AddMonths(1).AddDays(-1),
            amount = 500m, overLimitPolicy = "Block",
        }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("BUDGET_LINE_EXISTS", ErrCode(await Json(duplicate)));

        // 013 AC1 identity: available = budget − actuals − included commitments
        var actual = await PostAsync($"/api/v1/projects/{projectId}/actuals", new
        {
            sourceKey = $"ACT-{_run}-1", category = "Materials", periodId = $"{Today:yyyy-MM}",
            accountingDate = Today, amount = 200m,
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, actual.StatusCode);
        var actualId = Data(await Json(actual), "id");

        var lines = await GetAsync($"/api/v1/projects/{projectId}/budget-lines", Writer);
        Assert.Equal(1000m, LineField(lines, "Materials", "amount"));
        Assert.Equal(200m, LineField(lines, "Materials", "consumedActuals"));
        Assert.Equal(100m, LineField(lines, "Materials", "consumedCommitments"));
        Assert.Equal(700m, LineField(lines, "Materials", "available"));

        // 013 AC2 block policy: over-limit posting is refused
        var blocked = await PostAsync($"/api/v1/projects/{projectId}/actuals", new
        {
            sourceKey = $"ACT-{_run}-2", category = "Materials", periodId = $"{Today:yyyy-MM}",
            accountingDate = Today, amount = 800m,
        }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("BUDGET_EXCEEDED", ErrCode(await Json(blocked)));

        // 012 correction discipline (fix round F-1): a free-standing NEGATIVE actual would
        // release budget with no reversal linkage and no approval — refused; credits ride
        // the linked-reversal path only
        var negative = await PostAsync($"/api/v1/projects/{projectId}/actuals", new
        {
            sourceKey = $"ACT-{_run}-NEG", category = "Materials", periodId = $"{Today:yyyy-MM}",
            accountingDate = Today, amount = -200m,
        }, Writer);
        Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);
        Assert.Equal("VALIDATION_ERROR", ErrCode(await Json(negative)));
        Assert.Equal(700m, LineField(await GetAsync($"/api/v1/projects/{projectId}/budget-lines", Writer),
            "Materials", "available"));
        _ = actualId; // referenced by the reversal suite below

        // warn policy: posts through, reports the overshoot, and RETAINS the negative available
        var (warnProject, _) = await SeedBudgetLine("Services", 100m, "Warn");
        var warned = await PostAsync($"/api/v1/projects/{warnProject}/actuals", new
        {
            sourceKey = $"ACT-{_run}-W", category = "Services", periodId = $"{Today:yyyy-MM}",
            accountingDate = Today, amount = 150m,
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, warned.StatusCode);
        Assert.True((await Json(warned)).GetProperty("data").TryGetProperty("warning", out var warning)
            && warning.ValueKind == JsonValueKind.String && warning.GetString()!.Length > 0);
        Assert.Equal(-50m, LineField(await GetAsync($"/api/v1/projects/{warnProject}/budget-lines", Writer),
            "Services", "available"));

        // approve policy: over-limit posts PENDING and consumes nothing until the checker approves
        var (approveProject, _) = await SeedBudgetLine("Travel", 100m, "Approve");
        var pending = await PostAsync($"/api/v1/projects/{approveProject}/actuals", new
        {
            sourceKey = $"ACT-{_run}-A", category = "Travel", periodId = $"{Today:yyyy-MM}",
            accountingDate = Today, amount = 150m,
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, pending.StatusCode);
        var pendingBody = await Json(pending);
        Assert.Equal("Pending", pendingBody.GetProperty("data").GetProperty("status").GetString());
        Assert.Equal(100m, LineField(await GetAsync($"/api/v1/projects/{approveProject}/budget-lines", Writer),
            "Travel", "available"));
        var pendingId = pendingBody.GetProperty("data").GetProperty("id").GetString()!;
        // maker-checker: the proposer cannot approve the override
        var selfApproval = await PostAsync($"/api/v1/projects/{approveProject}/actuals/{pendingId}/approvals", new { }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, selfApproval.StatusCode);
        Assert.Equal("APPROVAL_MAKER_CHECKER", ErrCode(await Json(selfApproval)));
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/projects/{approveProject}/actuals/{pendingId}/approvals", new { }, Checker)).StatusCode);
        Assert.Equal(-50m, LineField(await GetAsync($"/api/v1/projects/{approveProject}/budget-lines", Writer),
            "Travel", "available"));

        // missing budget line is the no-budget policy — never implicit unlimited
        var noBudget = await PostAsync($"/api/v1/projects/{projectId}/actuals", new
        {
            sourceKey = $"ACT-{_run}-NB", category = "Unknown", periodId = $"{Today:yyyy-MM}",
            accountingDate = Today, amount = 1m,
        }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, noBudget.StatusCode);
        Assert.Equal("NO_BUDGET_LINE", ErrCode(await Json(noBudget)));

        // 013 AC3: a concurrent pair cannot both consume the same remaining limit
        var (raceProject, _) = await SeedBudgetLine("Race", 1000m, "Block");
        var race1 = PostAsync($"/api/v1/projects/{raceProject}/actuals", new
        {
            sourceKey = $"ACT-{_run}-R1", category = "Race", periodId = $"{Today:yyyy-MM}",
            accountingDate = Today, amount = 600m,
        }, Writer);
        var race2 = PostAsync($"/api/v1/projects/{raceProject}/actuals", new
        {
            sourceKey = $"ACT-{_run}-R2", category = "Race", periodId = $"{Today:yyyy-MM}",
            accountingDate = Today, amount = 600m,
        }, Writer);
        var r1 = await race1;
        var r2 = await race2;
        var codes = new[] { MaybeErrCode(await Json(r1)), MaybeErrCode(await Json(r2)) };
        Assert.Equal(1, codes.Count(c => c is null)); // exactly one posted
        Assert.Contains(codes, c => c is "BUDGET_CONCURRENCY" or "BUDGET_EXCEEDED"); // the loser refused
        Assert.Equal(600m, LineField(await GetAsync($"/api/v1/projects/{raceProject}/budget-lines", Writer),
            "Race", "consumedActuals")); // never 1200
        _ = blockLine;
    }

    // ---- 011 / sketch 22: commitment once-per-source-version, amendments, release -------

    [Fact]
    public async Task Commitment_Once_Per_Source_Version_Amendment_History_Release()
    {
        var (projectId, _) = await SeedBudgetLine("Materials", 5000m, "Block");
        var payload = new
        {
            sourceSystemId = $"PO-P4C-{_run}", sourceVersion = 1, sourceType = "PurchaseOrder",
            category = "Materials", periodId = $"{Today:yyyy-MM}", amount = 500m,
        };
        var first = await PostAsync($"/api/v1/projects/{projectId}/commitments", payload, Writer);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var commitmentId = Data(await Json(first), "id");

        // 011 AC1: the same source id+version never posts a second commitment
        var replay = await PostAsync($"/api/v1/projects/{projectId}/commitments", payload, Writer);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(commitmentId, (await Json(replay)).GetProperty("data").GetProperty("id").GetString());
        Assert.Equal(1, (await GetAsync($"/api/v1/projects/{projectId}/commitments", Writer))
            .GetProperty("data").EnumerateArray().Count());

        // same id+version with a different amount is a conflict, not a silent amendment
        var conflicting = await PostAsync($"/api/v1/projects/{projectId}/commitments", new
        {
            sourceSystemId = $"PO-P4C-{_run}", sourceVersion = 1, sourceType = "PurchaseOrder",
            category = "Materials", periodId = $"{Today:yyyy-MM}", amount = 999m,
        }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, conflicting.StatusCode);
        Assert.Equal("COMMITMENT_SOURCE_CONFLICT", ErrCode(await Json(conflicting)));

        // 011 AC2: amendment updates the open value and retains the former value
        var amendment = await PostAsync($"/api/v1/projects/{projectId}/commitments/{commitmentId}/amendments",
            new { newVersion = 2, amount = 650m, reason = "PO amendment #2" }, Writer);
        Assert.Equal(HttpStatusCode.OK, amendment.StatusCode);
        var amended = (await Json(amendment)).GetProperty("data");
        Assert.Equal(650m, amended.GetProperty("openAmount").GetDecimal());
        Assert.Equal(500m, amended.GetProperty("priorAmount").GetDecimal());
        Assert.Equal(1, amended.GetProperty("priorVersion").GetInt32());
        var replayAmendment = await PostAsync($"/api/v1/projects/{projectId}/commitments/{commitmentId}/amendments",
            new { newVersion = 2, amount = 700m, reason = "duplicate version" }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, replayAmendment.StatusCode);
        Assert.Equal("COMMITMENT_SOURCE_CONFLICT", ErrCode(await Json(replayAmendment)));

        // 011 AC3: release cannot exceed the open commitment
        var overRelease = await PostAsync($"/api/v1/projects/{projectId}/commitments/{commitmentId}/releases",
            new { amount = 1000m, reason = "cancellation overshoot" }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, overRelease.StatusCode);
        Assert.Equal("COMMITMENT_STATE_ERROR", ErrCode(await Json(overRelease)));

        var release = await PostAsync($"/api/v1/projects/{projectId}/commitments/{commitmentId}/releases",
            new { amount = 650m, reason = "PO cancelled after receipt" }, Writer);
        Assert.Equal(HttpStatusCode.OK, release.StatusCode);
        Assert.Equal("Released", (await Json(release)).GetProperty("data").GetProperty("status").GetString());

        // the released commitment consumes nothing: available back to full budget
        Assert.Equal(5000m, LineField(await GetAsync($"/api/v1/projects/{projectId}/budget-lines", Writer),
            "Materials", "available"));
    }

    // ---- 012 / sketch 23: actual idempotency, immutability, linked reversal -------------

    [Fact]
    public async Task Actual_Idempotent_Immutable_Reversal_And_Closed_Period_Routes_Current()
    {
        var pastMonth = Today.AddMonths(-2);
        var (projectId, _) = await SeedBudgetLine("Materials", 5000m, "Block", pastMonth);
        var pastPeriod = $"{pastMonth:yyyy-MM}";
        var pastDate = new DateOnly(pastMonth.Year, pastMonth.Month, 15);
        await SeedPeriodCovering(pastMonth); // the first posting lands while the month is OPEN
        await SeedPeriodCovering(Today);

        // 012 AC1: posting the same source event twice produces ONE actual
        var payload = new
        {
            sourceKey = $"SRC-{_run}-ACT", category = "Materials", periodId = pastPeriod,
            accountingDate = pastDate, amount = 300m,
        };
        var first = await PostAsync($"/api/v1/projects/{projectId}/actuals", payload, Writer);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var actualId = Data(await Json(first), "id");
        var replay = await PostAsync($"/api/v1/projects/{projectId}/actuals", payload, Writer);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(actualId, (await Json(replay)).GetProperty("data").GetProperty("id").GetString());
        Assert.Equal(1, (await GetAsync($"/api/v1/projects/{projectId}/actuals", Writer))
            .GetProperty("data").EnumerateArray().Count());

        // a NEW actual dated after the month closes is refused at the door (FinanceGuards)
        await SeedClosedPeriod(pastMonth);
        var lateActual = await PostAsync($"/api/v1/projects/{projectId}/actuals", new
        {
            sourceKey = $"SRC-{_run}-LATE", category = "Materials", periodId = pastPeriod,
            accountingDate = pastDate, amount = 120m,
        }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, lateActual.StatusCode);
        Assert.Equal("PERIOD_LOCKED", ErrCode(await Json(lateActual)));

        // 012 AC2 + edge: the posted actual never mutates — its correction is a NEW linked
        // reversal, and once its own period has closed the reversal routes to TODAY's open
        // period (the current-period adjustment) instead of backdating
        var reversal = await PostAsync($"/api/v1/projects/{projectId}/actuals/{actualId}/reversals",
            new { reason = "double-keyed supplier invoice" }, Writer);
        Assert.Equal(HttpStatusCode.Created, reversal.StatusCode);
        var reversed = (await Json(reversal)).GetProperty("data");
        Assert.Equal(actualId, reversed.GetProperty("reversalOfId").GetString());
        Assert.Equal(-300m, reversed.GetProperty("amount").GetDecimal());
        Assert.Equal(Today, DateOnly.Parse(reversed.GetProperty("accountingDate").GetString()!));

        var secondReversal = await PostAsync($"/api/v1/projects/{projectId}/actuals/{actualId}/reversals",
            new { reason = "reverse the reverse" }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, secondReversal.StatusCode);
        Assert.Equal("ACTUAL_STATE_ERROR", ErrCode(await Json(secondReversal)));

        // an open-period actual reverses dated in that same period
        var monthStart = new DateOnly(Today.Year, Today.Month, 1);
        var currentLine = await PostAsync($"/api/v1/projects/{projectId}/budget-lines", new
        {
            category = "Materials", periodId = $"{Today:yyyy-MM}",
            periodStart = monthStart, periodEnd = monthStart.AddMonths(1).AddDays(-1),
            amount = 2000m, overLimitPolicy = "Block",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, currentLine.StatusCode);
        var current = await PostAsync($"/api/v1/projects/{projectId}/actuals", new
        {
            sourceKey = $"SRC-{_run}-CUR", category = "Materials", periodId = $"{Today:yyyy-MM}",
            accountingDate = Today, amount = 80m,
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, current.StatusCode);
        var currentReversal = await PostAsync(
            $"/api/v1/projects/{projectId}/actuals/{Data(await Json(current), "id")}/reversals",
            new { reason = "same-period correction" }, Writer);
        Assert.Equal(HttpStatusCode.Created, currentReversal.StatusCode);
        Assert.Equal(Today, DateOnly.Parse((await Json(currentReversal)).GetProperty("data")
            .GetProperty("accountingDate").GetString()!));
    }

    // ---- 008: time entry guards + precision ---------------------------------------------

    [Fact]
    public async Task Time_Entry_Guards_Precision_And_Adjustment()
    {
        var projectId = await SeedActiveProject();
        var worker = await SeedWorker();
        await SeedClosedPeriod(Today.AddMonths(-1));
        await SeedPeriodCovering(Today);

        // 008 AC1: zero/negative duration reject
        var zero = await PostAsync($"/api/v1/projects/{projectId}/time-entries",
            new { workerId = worker, workDate = Today, hours = 0m }, Writer);
        Assert.Equal(HttpStatusCode.BadRequest, zero.StatusCode);
        var negative = await PostAsync($"/api/v1/projects/{projectId}/time-entries",
            new { workerId = worker, workDate = Today, hours = -2m }, Writer);
        Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);

        // 008 AC1: closed period and disallowed task codes reject
        var closed = await PostAsync($"/api/v1/projects/{projectId}/time-entries",
            new { workerId = worker, workDate = Today.AddMonths(-1), hours = 2m }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);
        Assert.Equal("PERIOD_LOCKED", ErrCode(await Json(closed)));
        var foreignTask = await PostAsync($"/api/v1/projects/{projectId}/time-entries",
            new { workerId = worker, workDate = Today, hours = 2m, taskId = "TSK-NOT-THIS-PROJECT" }, Writer);
        Assert.Equal(HttpStatusCode.NotFound, foreignTask.StatusCode);
        Assert.Equal("TASK_NOT_FOUND", ErrCode(await Json(foreignTask)));

        // 008 AC2: precision rule applied and exposed; not yet approved
        var imprecise = await PostAsync($"/api/v1/projects/{projectId}/time-entries",
            new { workerId = worker, workDate = Today, hours = 0.3m }, Writer);
        Assert.Equal(HttpStatusCode.Created, imprecise.StatusCode);
        var precise = (await Json(imprecise)).GetProperty("data");
        Assert.True(precise.TryGetProperty("appliedRule", out var rule) && rule.ValueKind == JsonValueKind.String);
        Assert.Equal(JsonValueKind.Null, precise.GetProperty("approvedHours").ValueKind);

        // pre-submission adjustment updates the entered duration (008 AC3 split lives in the sheet)
        var entryId = precise.GetProperty("id").GetString()!;
        var adjust = await PostAsync($"/api/v1/projects/{projectId}/time-entries/{entryId}/adjustments",
            new { hours = 1.5m }, Writer);
        Assert.Equal(HttpStatusCode.OK, adjust.StatusCode);
        Assert.Equal(1.5m, (await Json(adjust)).GetProperty("data").GetProperty("enteredHours").GetDecimal());
    }

    // ---- 009 / sketch 24: timesheet submission freeze, approval, return -----------------

    [Fact]
    public async Task Timesheet_Submission_Freezes_Lines_Approval_Records_And_Self_Approval_Blocked()
    {
        var projectId = await SeedActiveProject();
        var worker = await SeedWorker();
        await SeedPeriodCovering(Today);
        var monthStart = new DateOnly(Today.Year, Today.Month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);

        async Task<string> NewEntry(decimal hours, DateOnly? onDate = null)
        {
            var res = await PostAsync($"/api/v1/projects/{projectId}/time-entries",
                new { workerId = worker, workDate = onDate ?? Today, hours }, Writer);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            return Data(await Json(res), "id");
        }

        var sheet = await PostAsync($"/api/v1/projects/{projectId}/timesheets",
            new { workerId = worker, periodStart = monthStart, periodEnd = monthEnd }, Writer);
        Assert.Equal(HttpStatusCode.Created, sheet.StatusCode);
        var sheetBody = await Json(sheet);
        var sheetId = sheetBody.GetProperty("data").GetProperty("id").GetString()!;
        Assert.Equal("Draft", sheetBody.GetProperty("data").GetProperty("status").GetString());

        // one sheet per worker+period — a duplicate sheet is a conflict
        var dupSheet = await PostAsync($"/api/v1/projects/{projectId}/timesheets",
            new { workerId = worker, periodStart = monthStart, periodEnd = monthEnd }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, dupSheet.StatusCode);
        Assert.Equal("TIMESHEET_EXISTS", ErrCode(await Json(dupSheet)));

        var e1 = await NewEntry(2m);
        var e2 = await NewEntry(3m);

        // submission freezes the submitted set (009 AC1)
        var submit = await PostAsync($"/api/v1/projects/{projectId}/timesheets/{sheetId}/submissions",
            new { entryIds = new[] { e1, e2 } }, Writer);
        Assert.Equal(HttpStatusCode.OK, submit.StatusCode);
        var submitBody = await Json(submit);
        Assert.Equal("Submitted", submitBody.GetProperty("data").GetProperty("status").GetString());
        Assert.Equal(e1, submitBody.GetProperty("data").GetProperty("lineIds")[0].GetString());

        var frozen = await PostAsync($"/api/v1/projects/{projectId}/time-entries/{e1}/adjustments",
            new { hours = 9m }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, frozen.StatusCode);
        Assert.Equal("TIMESHEET_FROZEN", ErrCode(await Json(frozen)));

        // 009 AC3: the creator cannot approve their own sheet (409 maker-checker)
        var self = await PostAsync($"/api/v1/projects/{projectId}/timesheets/{sheetId}/approvals",
            new { adjustments = new[] { new { entryId = e1, approvedHours = 1.5m } } }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Equal("APPROVAL_MAKER_CHECKER", ErrCode(await Json(self)));

        // 009 AC2 + 008 AC3: approval records approver + included line ids, entered vs approved
        var approval = await PostAsync($"/api/v1/projects/{projectId}/timesheets/{sheetId}/approvals",
            new { adjustments = new[] { new { entryId = e1, approvedHours = 1.5m } } }, Checker);
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
        var approvedSheet = (await Json(approval)).GetProperty("data");
        Assert.Equal("Approved", approvedSheet.GetProperty("status").GetString());
        Assert.Equal(Checker, approvedSheet.GetProperty("approvedBy").GetString());
        var lines = approvedSheet.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => Assert.Contains(l.GetProperty("entryId").GetString(), new[] { e1, e2 }));
        Assert.Equal(1.5m, lines.Single(l => l.GetProperty("entryId").GetString() == e1)
            .GetProperty("approvedHours").GetDecimal());
        Assert.Equal(2m, lines.Single(l => l.GetProperty("entryId").GetString() == e1)
            .GetProperty("enteredHours").GetDecimal());
        Assert.Equal(3m, lines.Single(l => l.GetProperty("entryId").GetString() == e2)
            .GetProperty("approvedHours").GetDecimal());

        var reapprove = await PostAsync($"/api/v1/projects/{projectId}/timesheets/{sheetId}/approvals", new { }, Checker);
        Assert.Equal(HttpStatusCode.Conflict, reapprove.StatusCode);
        Assert.Equal("TIMESHEET_STATE_ERROR", ErrCode(await Json(reapprove)));

        // return path: a returned sheet releases the lines for correction and keeps history
        var nextStart = monthStart.AddMonths(1);
        var nextEnd = nextStart.AddMonths(1).AddDays(-1);
        await SeedPeriodCovering(nextStart);
        var sheet2 = await PostAsync($"/api/v1/projects/{projectId}/timesheets",
            new { workerId = worker, periodStart = nextStart, periodEnd = nextEnd }, Writer);
        Assert.Equal(HttpStatusCode.Created, sheet2.StatusCode);
        var sheet2Id = Data(await Json(sheet2), "id");
        var e3 = await NewEntry(4m, nextStart.AddDays(2));
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/projects/{projectId}/timesheets/{sheet2Id}/submissions",
                new { entryIds = new[] { e3 } }, Writer)).StatusCode);
        var noReason = await PostAsync($"/api/v1/projects/{projectId}/timesheets/{sheet2Id}/returns", new { }, Checker);
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        var returned = await PostAsync($"/api/v1/projects/{projectId}/timesheets/{sheet2Id}/returns",
            new { reason = "missing break deduction" }, Checker);
        Assert.Equal(HttpStatusCode.OK, returned.StatusCode);
        var returnedBody = (await Json(returned)).GetProperty("data");
        Assert.Equal("Returned", returnedBody.GetProperty("status").GetString());
        Assert.Equal("missing break deduction", returnedBody.GetProperty("returnReason").GetString());
        var unfrozen = await PostAsync($"/api/v1/projects/{projectId}/time-entries/{e3}/adjustments",
            new { hours = 3.5m }, Writer);
        Assert.Equal(HttpStatusCode.OK, unfrozen.StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/projects/{projectId}/timesheets/{sheet2Id}/submissions",
                new { entryIds = new[] { e3 } }, Writer)).StatusCode);
    }

    // ---- 010 / sketch 25: expense evidence threshold + fx resolution ---------------------

    [Fact]
    public async Task Expense_Evidence_Threshold_And_Fx_Resolution()
    {
        var projectId = await SeedActiveProject();
        await SeedUsdAndRate(110m, Today);

        // 010 AC2: above the evidence threshold without attachment or waiver refuses
        var noEvidence = await PostAsync($"/api/v1/projects/{projectId}/expenses", new
        {
            category = "Travel", expenseDate = Today, amount = 5000m, currency = "BDT",
        }, Writer);
        Assert.Equal(HttpStatusCode.BadRequest, noEvidence.StatusCode);
        Assert.Equal("EXPENSE_EVIDENCE_REQUIRED", ErrCode(await Json(noEvidence)));

        // below the threshold posts freely
        var small = await PostAsync($"/api/v1/projects/{projectId}/expenses", new
        {
            category = "Travel", expenseDate = Today, amount = 100m, currency = "BDT",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, small.StatusCode);

        // with an attachment reference it posts
        var attached = await PostAsync($"/api/v1/projects/{projectId}/expenses", new
        {
            category = "Travel", expenseDate = Today, amount = 5000m, currency = "BDT",
            attachmentRef = $"RCPT-{_run}",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, attached.StatusCode);

        // a waiver substitutes for the attachment but needs the authorized role (projects:approve)
        var waived = await PostAsync($"/api/v1/projects/{projectId}/expenses", new
        {
            category = "Travel", expenseDate = Today, amount = 6000m, currency = "BDT",
            waiverReason = "client-site hospitality, receipt lost",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, waived.StatusCode);
        Assert.Equal(Writer, (await Json(waived)).GetProperty("data").GetProperty("waivedBy").GetString());

        // the maker-only role cannot waive its own over-threshold expense
        var makerWaive = await PostAsync($"/api/v1/projects/{projectId}/expenses", new
        {
            category = "Travel", expenseDate = Today, amount = 7000m, currency = "BDT",
            waiverReason = "maker waiver attempt",
        }, Maker2);
        Assert.Equal(HttpStatusCode.BadRequest, makerWaive.StatusCode);
        Assert.Equal("EXPENSE_EVIDENCE_REQUIRED", ErrCode(await Json(makerWaive)));

        // 010 AC3 + edge: receipt currency retained; functional amount carries rate ref/date
        var fx = await PostAsync($"/api/v1/projects/{projectId}/expenses", new
        {
            category = "Travel", expenseDate = Today, amount = 50m, currency = "USD",
            attachmentRef = $"RCPT-USD-{_run}",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, fx.StatusCode);
        var fxB = (await Json(fx)).GetProperty("data");
        Assert.Equal(50m, fxB.GetProperty("originalAmount").GetDecimal());
        Assert.Equal("USD", fxB.GetProperty("currency").GetString());
        Assert.Equal(5500m, fxB.GetProperty("functionalAmount").GetDecimal());
        Assert.Equal("BDT", fxB.GetProperty("functionalCurrency").GetString());
        Assert.True(fxB.TryGetProperty("fxRateRef", out var rateRef) && rateRef.ValueKind == JsonValueKind.String);
        Assert.Equal(Today, DateOnly.Parse(fxB.GetProperty("fxRateDate").GetString()!));

        // unrateable pair blocks with the landed resolver's exact error (no silent fallback)
        var unrateable = await PostAsync($"/api/v1/projects/{projectId}/expenses", new
        {
            category = "Travel", expenseDate = Today.AddYears(-3), amount = 5m, currency = "USD",
        }, Writer);
        Assert.Equal(HttpStatusCode.NotFound, unrateable.StatusCode);
        Assert.Equal("FX_RATE_MISSING", ErrCode(await Json(unrateable)));

        // invalid currency (unknown to the master) rejects
        var badCurrency = await PostAsync($"/api/v1/projects/{projectId}/expenses", new
        {
            category = "Travel", expenseDate = Today, amount = 5m, currency = "XYZ",
        }, Writer);
        Assert.Equal(HttpStatusCode.BadRequest, badCurrency.StatusCode);
    }

    // ---- 014 / sketch 26: change request governance ---------------------------------------

    [Fact]
    public async Task Change_Request_Non_Effective_Until_Decided_And_Rejection_Keeps_Rationale()
    {
        var projectId = await SeedProject(1000m);

        var cr = await PostAsync($"/api/v1/projects/{projectId}/change-requests",
            new { title = "Add lift shaft", budgetImpact = 400m, requestedEffectiveDate = Today }, Writer);
        Assert.Equal(HttpStatusCode.Created, cr.StatusCode);
        var crBody = await Json(cr);
        var crId = crBody.GetProperty("data").GetProperty("id").GetString()!;
        Assert.Equal("Pending", crBody.GetProperty("data").GetProperty("status").GetString());

        // 014 AC1: pending requests are non-effective — plan values untouched
        var stillPending = (await GetAsync("/api/v1/projects", Writer)).GetProperty("data")
            .EnumerateArray().Single(p => p.GetProperty("id").GetString() == projectId);
        Assert.Equal(1000m, stillPending.GetProperty("budget").GetDecimal());

        // separation: the proposer cannot approve (409 maker-checker)
        var self = await PostAsync($"/api/v1/projects/{projectId}/change-requests/{crId}/approvals", new { }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Equal("APPROVAL_MAKER_CHECKER", ErrCode(await Json(self)));

        // rejection requires the reviewer rationale (house code DECISION_REASON_REQUIRED)
        var rejection = await PostAsync($"/api/v1/projects/{projectId}/change-requests/{crId}/rejections", new { }, Checker);
        Assert.Equal(HttpStatusCode.BadRequest, rejection.StatusCode);
        Assert.Equal("DECISION_REASON_REQUIRED", ErrCode(await Json(rejection)));

        var rejected = await PostAsync($"/api/v1/projects/{projectId}/change-requests/{crId}/rejections",
            new { rationale = "funding not released for FY26" }, Checker);
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        var rejectedBody = (await Json(rejected)).GetProperty("data");
        Assert.Equal("Rejected", rejectedBody.GetProperty("status").GetString());
        Assert.Equal("funding not released for FY26", rejectedBody.GetProperty("rejectionRationale").GetString());

        // 014 AC3: rejection preserves plan values
        var after = (await GetAsync("/api/v1/projects", Writer)).GetProperty("data")
            .EnumerateArray().Single(p => p.GetProperty("id").GetString() == projectId);
        Assert.Equal(1000m, after.GetProperty("budget").GetDecimal());

        var decideRejected = await PostAsync($"/api/v1/projects/{projectId}/change-requests/{crId}/approvals", new { }, Checker);
        Assert.Equal(HttpStatusCode.Conflict, decideRejected.StatusCode);
        Assert.Equal("CHANGE_REQUEST_STATE_ERROR", ErrCode(await Json(decideRejected)));

        // approval path writes the effective revision (014 AC2)
        var cr2 = await PostAsync($"/api/v1/projects/{projectId}/change-requests",
            new { title = "Approved addendum", budgetImpact = 250m, requestedEffectiveDate = Today }, Writer);
        Assert.Equal(HttpStatusCode.Created, cr2.StatusCode);
        var cr2Id = Data(await Json(cr2), "id");
        var approval = await PostAsync($"/api/v1/projects/{projectId}/change-requests/{cr2Id}/approvals", new { }, Checker);
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
        var approvedCr = (await Json(approval)).GetProperty("data");
        Assert.Equal("Approved", approvedCr.GetProperty("status").GetString());
        Assert.Equal(250m, approvedCr.GetProperty("appliedBudgetImpact").GetDecimal());
        Assert.Equal(Checker, approvedCr.GetProperty("approvedBy").GetString());
        Assert.Equal(Today, DateOnly.Parse(approvedCr.GetProperty("effectiveDate").GetString()!));
        var final = (await GetAsync("/api/v1/projects", Writer)).GetProperty("data")
            .EnumerateArray().Single(p => p.GetProperty("id").GetString() == projectId);
        Assert.Equal(1250m, final.GetProperty("budget").GetDecimal());
    }

    // F-2: concurrent approvals of DIFFERENT CRs both mutate Project.Budget by delta — the
    // EF concurrency token must refuse the loser instead of last-writer-wins silently
    // dropping one +250 increment (final budget 1500, never 1250). Deterministic via the
    // house race barrier (JournalRaceHardeningTests): hold the projects row, both racers
    // park inside SaveChanges, then release.
    [Fact]
    public async Task Concurrent_CR_Approvals_Keep_Both_Budget_Increments()
    {
        var projectId = await SeedProject(1000m);
        async Task<string> Propose(string title)
        {
            var res = await PostAsync($"/api/v1/projects/{projectId}/change-requests",
                new { title, budgetImpact = 250m, requestedEffectiveDate = Today }, Writer);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            return Data(await Json(res), "id");
        }
        var crA = await Propose($"Scope addendum A {_run}");
        var crB = await Propose($"Scope addendum B {_run}");

        // barrier on the projects row: both checkers pass their guards, read budget 1000,
        // and park inside SaveChanges on the budget UPDATE; the release lets BOTH through
        var (dbB, txB) = OpenBarrier();
        dbB.Projects.FromSql($"SELECT * FROM projects WHERE id = {projectId} FOR UPDATE").ToList();

        var a = PostAsync($"/api/v1/projects/{projectId}/change-requests/{crA}/approvals", new { }, Checker);
        var b = PostAsync($"/api/v1/projects/{projectId}/change-requests/{crB}/approvals", new { }, Checker);
        await ParkRacersBarrier(txB);
        var firstRound = new[] { await a, await b };
        Assert.Contains(firstRound, r => r.StatusCode == HttpStatusCode.OK);

        // the token-refused writer rolls back whole (its CR is still Pending) — a sequential
        // retry must then land its increment too; the loser surfaces as 500/409 until the
        // ledgered M-2 narrow-catch lands, so the retry is status-agnostic
        var losers = firstRound.Select((res, i) => (res, crId: i == 0 ? crA : crB))
            .Where(pair => !pair.res.IsSuccessStatusCode);
        foreach (var (_, crId) in losers)
        {
            var retry = await PostAsync($"/api/v1/projects/{projectId}/change-requests/{crId}/approvals", new { }, Checker);
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        }

        // the money invariant: 1000 + 250 + 250 — both increments survive
        var final = (await GetAsync("/api/v1/projects", Writer)).GetProperty("data")
            .EnumerateArray().Single(p => p.GetProperty("id").GetString() == projectId);
        Assert.Equal(1500m, final.GetProperty("budget").GetDecimal());
        var decisions = (await GetAsync($"/api/v1/projects/{projectId}/change-requests", Writer))
            .GetProperty("data").EnumerateArray().ToList();
        Assert.Equal(2, decisions.Count);
        Assert.All(decisions, cr => Assert.Equal("Approved", cr.GetProperty("status").GetString()));
    }

    // deterministic race barrier (JournalRaceHardeningTests shape): a separate transaction
    // holds the row the racing writers UPDATE, so both park inside SaveChanges and the
    // double-write is observed every run
    private (ErpDbContext Db, IDbContextTransaction Tx) OpenBarrier()
    {
        var options = new DbContextOptionsBuilder<ErpDbContext>().UseNpgsql(_factory.ConnectionString).Options;
        var db = new ErpDbContext(options);
        var tx = db.Database.BeginTransaction();
        return (db, tx);
    }

    private async Task ParkRacersBarrier(IDbContextTransaction txB)
    {
        await Task.Delay(2000); // both racers are parked by construction — the barrier blocks SaveChanges
        txB.Commit();
    }

    // ---- 002ext: lifecycle machine with guard codes ----------------------------------------

    [Fact]
    public async Task Lifecycle_Transitions_Return_Guard_Codes_And_Completed_Rejects_Postings()
    {
        var projectId = await SeedProject();
        var worker = await SeedWorker();
        await SeedPeriodCovering(Today);

        // 002 AC2: a guard-unmet transition names the allowed targets
        var illegal = await PostAsync($"/api/v1/projects/{projectId}/status", new { to = "Closed" }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, illegal.StatusCode);
        var illegalBody = await Json(illegal);
        Assert.Equal("PROJECT_TRANSITION_INVALID", illegalBody.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains("Active", illegalBody.GetProperty("error").GetProperty("message").GetString()!);

        // planned projects take no cost capture (inactive-project reject, 008 AC1)
        var plannedTime = await PostAsync($"/api/v1/projects/{projectId}/time-entries",
            new { workerId = worker, workDate = Today, hours = 1m }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, plannedTime.StatusCode);
        Assert.Equal("PROJECT_STATE_ERROR", ErrCode(await Json(plannedTime)));

        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/projects/{projectId}/status", new { to = "Active" }, Writer)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/projects/{projectId}/status", new { to = "OnHold" }, Writer)).StatusCode);
        var onHoldTime = await PostAsync($"/api/v1/projects/{projectId}/time-entries",
            new { workerId = worker, workDate = Today, hours = 1m }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, onHoldTime.StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/projects/{projectId}/status", new { to = "Active" }, Writer)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/projects/{projectId}/status", new { to = "Completed" }, Writer)).StatusCode);

        // Completed is not an executing state: cost capture stops
        var completedTime = await PostAsync($"/api/v1/projects/{projectId}/time-entries",
            new { workerId = worker, workDate = Today, hours = 1m }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, completedTime.StatusCode);
        Assert.Equal("PROJECT_STATE_ERROR", ErrCode(await Json(completedTime)));

        // Completed moves only to Closed (the landed gated closure), never backwards
        var reopenFromCompleted = await PostAsync($"/api/v1/projects/{projectId}/status", new { to = "Active" }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, reopenFromCompleted.StatusCode);
        Assert.Equal("PROJECT_TRANSITION_INVALID", ErrCode(await Json(reopenFromCompleted)));

        var closed = await PostAsync($"/api/v1/projects/{projectId}/closure", new { }, Checker);
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        Assert.Equal("Closed", (await Json(closed)).GetProperty("data").GetProperty("status").GetString());
    }

    // ---- 019ext / sketch 27: closure waiver, expiry rerun, distinct reopen ------------------
    // The project row carries the CURRENT waiver (full history in audit): a newer grant replaces
    // the older one, so the expiry-rerun edge is proven on its own project.

    [Fact]
    public async Task Closure_Waiver_Expiry_Reruns_Gate_And_Reopen_Is_Distinct_Audited()
    {
        var projectId = await SeedProject();
        await PostAsync($"/api/v1/projects/{projectId}/tasks",
            new { name = $"Open task {_run}", hoursEstimate = 5m }, Writer);

        // the landed gate still blocks with open tasks
        var gated = await PostAsync($"/api/v1/projects/{projectId}/closure", new { }, Checker);
        Assert.Equal(HttpStatusCode.Conflict, gated.StatusCode);
        Assert.Equal("PROJECT_CLOSE_ERROR", ErrCode(await Json(gated)));

        // waiver needs the authorized role, a reason and an expiry (019 AC2)
        var noReason = await PostAsync($"/api/v1/projects/{projectId}/closure-waivers",
            new { expiresAt = DateTimeOffset.UtcNow.AddDays(1) }, Checker);
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        var unauthorized = await PostAsync($"/api/v1/projects/{projectId}/closure-waivers",
            new { reason = "client deadline", expiresAt = DateTimeOffset.UtcNow.AddDays(1) }, Maker2);
        Assert.Equal(HttpStatusCode.Forbidden, unauthorized.StatusCode);

        var waiver = await PostAsync($"/api/v1/projects/{projectId}/closure-waivers",
            new { reason = "client contract deadline", expiresAt = DateTimeOffset.UtcNow.AddDays(1) }, Checker);
        Assert.Equal(HttpStatusCode.Created, waiver.StatusCode);
        var waiverBody = (await Json(waiver)).GetProperty("data");
        Assert.Equal(Checker, waiverBody.GetProperty("grantedBy").GetString());

        // an unexpired waiver authorizes closing across the gate
        var closed = await PostAsync($"/api/v1/projects/{projectId}/closure", new { }, Checker);
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        Assert.Equal("Closed", (await Json(closed)).GetProperty("data").GetProperty("status").GetString());

        // 019 AC3: reopening is a distinct authorized transition that erases nothing
        var asMaker = await PostAsync($"/api/v1/projects/{projectId}/reopen", new { reason = "scope re-opened" }, Maker2);
        Assert.Equal(HttpStatusCode.Forbidden, asMaker.StatusCode);
        var noReasonReopen = await PostAsync($"/api/v1/projects/{projectId}/reopen", new { }, Checker);
        Assert.Equal(HttpStatusCode.BadRequest, noReasonReopen.StatusCode);
        var reopened = await PostAsync($"/api/v1/projects/{projectId}/reopen",
            new { reason = "client reactivated the scope" }, Checker);
        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        var reopenedBody = (await Json(reopened)).GetProperty("data");
        Assert.Equal("Active", reopenedBody.GetProperty("status").GetString());
        Assert.Equal("client reactivated the scope", reopenedBody.GetProperty("reopenReason").GetString());
        Assert.Equal(Checker, reopenedBody.GetProperty("reopenedBy").GetString());
        // closure data survives the reopen
        Assert.True(reopenedBody.TryGetProperty("closedBy", out var closedBy) && closedBy.ValueKind == JsonValueKind.String);
        Assert.True(reopenedBody.TryGetProperty("closedAt", out _));

        // 019 edge on a second project: an expired waiver reruns the gate at commit — closure
        // then still demands current authorization (the gate list returns with the expiry note)
        var expiredProject = await SeedProject();
        await PostAsync($"/api/v1/projects/{expiredProject}/tasks",
            new { name = $"Stale task {_run}", hoursEstimate = 5m }, Writer);
        var expired = await PostAsync($"/api/v1/projects/{expiredProject}/closure-waivers",
            new { reason = "stale grant", expiresAt = DateTimeOffset.UtcNow.AddSeconds(-5) }, Checker);
        Assert.Equal(HttpStatusCode.Created, expired.StatusCode);
        var expiredClose = await PostAsync($"/api/v1/projects/{expiredProject}/closure", new { }, Checker);
        Assert.Equal(HttpStatusCode.Conflict, expiredClose.StatusCode);
        var expiredBody = await Json(expiredClose);
        Assert.Equal("PROJECT_CLOSE_ERROR", expiredBody.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains("expired", expiredBody.GetProperty("error").GetProperty("message").GetString());
    }

    // ---- 42 (P4 subset): maker-only authz sweep ---------------------------------------------

    [Fact]
    public async Task Authz_Sweep_Maker_Only_Role_On_Approve_Waiver_And_Read_Gates()
    {
        var projectId = await SeedActiveProject();
        var worker = await SeedWorker();
        await SeedPeriodCovering(Today);

        // reads and writes are open to the maker role
        Assert.Equal(HttpStatusCode.OK, (await GetRawAsync($"/api/v1/projects/{projectId}/wbs-groups", Maker2)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetRawAsync($"/api/v1/projects/{projectId}/budget-lines", Maker2)).StatusCode);
        var group = await PostAsync($"/api/v1/projects/{projectId}/wbs-groups",
            new { code = "SWEEP", name = "Sweep group", budgetAmount = 1m }, Maker2);
        Assert.Equal(HttpStatusCode.Created, group.StatusCode);

        // every approval/waiver/authorization gate refuses the maker-only role
        var baseline = await PostAsync($"/api/v1/projects/{projectId}/baselines",
            new { effectiveDate = Today, budgetAmount = 100000m }, Maker2);
        Assert.Equal(HttpStatusCode.Created, baseline.StatusCode);
        var baselineId = Data(await Json(baseline), "id");
        var sweep = new Func<Task<HttpResponseMessage>>[]
        {
            () => PostAsync($"/api/v1/projects/{projectId}/baselines/{baselineId}/approvals", new { }, Maker2),
            () => PostAsync($"/api/v1/projects/{projectId}/closure-waivers",
                new { reason = "sweep", expiresAt = DateTimeOffset.UtcNow.AddDays(1) }, Maker2),
            () => PostAsync($"/api/v1/projects/{projectId}/reopen", new { reason = "sweep" }, Maker2),
        };
        foreach (var gate in sweep)
        {
            var res = await gate();
            Assert.True(res.StatusCode == HttpStatusCode.Forbidden, "authorization gates must refuse the maker-only role");
            Assert.Equal("FORBIDDEN", ErrCode(await Json(res)));
        }

        // timesheet approval also refuses the maker
        var monthStart = new DateOnly(Today.Year, Today.Month, 1);
        var sheet = await PostAsync($"/api/v1/projects/{projectId}/timesheets",
            new { workerId = worker, periodStart = monthStart, periodEnd = monthStart.AddMonths(1).AddDays(-1) }, Maker2);
        Assert.Equal(HttpStatusCode.Created, sheet.StatusCode);
        var sheetId = Data(await Json(sheet), "id");
        var entry = await PostAsync($"/api/v1/projects/{projectId}/time-entries",
            new { workerId = worker, workDate = Today, hours = 1m }, Maker2);
        Assert.Equal(HttpStatusCode.Created, entry.StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/projects/{projectId}/timesheets/{sheetId}/submissions",
                new { entryIds = new[] { Data(await Json(entry), "id") } }, Maker2)).StatusCode);
        var makerApproval = await PostAsync($"/api/v1/projects/{projectId}/timesheets/{sheetId}/approvals", new { }, Maker2);
        Assert.Equal(HttpStatusCode.Forbidden, makerApproval.StatusCode);
    }
}
