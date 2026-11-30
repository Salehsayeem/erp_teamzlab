using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

// ASSETS-deep P6 — service backbone (ERP-ASSETS-021/022/025/026-ext/027/028/029/030/033/037-ext):
// versioned service offerings with precedence-resolved coverage, installed-base records,
// entitlement determinations (ambiguity NEVER silently picked), business-calendar SLA due
// instants (overnight/holiday/DST) with pause/resume intervals reconciling elapsed business
// time, ruleset routing with an exception queue, case-linked work orders with gated
// completions, technician dispatch, diagnosis/resolution taxonomy, exactly-once escalations.
// Roles: U-005 assets_officer (R-ASSETS — write + cases:approve + swo:write/swo:approve),
// U-001 admin (*), U-016 assets checker (R-ASSETS2 — maker only, NO cases:approve/swo:approve).
// House TDD: every test below was witnessed RED (404s on the new routes / missing 400s on the
// landed resolve path) before the slice landed.

namespace Erp.Api.Tests;

public class AssetsDeepP6Tests : IClassFixture<TestApiFactory>
{
    private readonly TestApiFactory _factory;
    public AssetsDeepP6Tests(TestApiFactory factory) => _factory = factory;

    private const string Writer = "U-005";  // assets_officer — write + approve classes
    private const string Checker = "U-001"; // tenant admin — *
    private const string Maker2 = "U-016";  // R-ASSETS2 — cases/swo WRITE only, NO approves

    private readonly string _run = Guid.NewGuid().ToString("N")[..6];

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

    private static string S(JsonElement e, string prop) => e.GetProperty(prop).GetString()!;

    private async Task<string> SeedCase(string channel = "Web")
    {
        var res = await PostAsync("/api/v1/service-cases", new
        {
            title = $"P6 case {_run}", channel, requesterId = Checker,
            priority = "High",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return S((await Json(res)).GetProperty("data"), "id");
    }

    private async Task Transition(string caseId, string status)
    {
        var res = await PostAsync($"/api/v1/service-cases/{caseId}/transitions", new { status, reason = (string?)"P6 fixture" }, Writer);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    private async Task<string> SeedCalendar(string code, string timeZone, object[] intervals,
        string[]? holidays = null, decimal highTarget = 8m)
    {
        var res = await PostAsync("/api/v1/sla-calendars", new
        {
            code, name = $"Calendar {code}", timeZone, intervals,
            holidays = holidays ?? Array.Empty<string>(),
            targets = new { high = highTarget, medium = highTarget * 2, low = highTarget * 3 },
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return S((await Json(res)).GetProperty("data"), "id");
    }

    // ---- 021: offering versions — active resolution, retired history-only, invalid combos ----
    [Fact]
    public async Task Offering_Resolve_Active_Version_Retired_HistoryOnly_InvalidCombo()
    {
        var create = await PostAsync("/api/v1/service-offerings", new
        {
            code = $"OFF-P6-{_run}", name = "Field Repair", version = 1, category = "Repair",
            channels = new[] { "Web", "Phone" }, defaultPriority = "Medium",
            effectiveFrom = "2026-01-01T00:00:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var v1Id = S((await Json(create)).GetProperty("data"), "id");

        var v2 = await PostAsync("/api/v1/service-offerings", new
        {
            code = $"OFF-P6-{_run}", name = "Field Repair v2", version = 2, category = "Repair",
            channels = new[] { "Web", "Phone" }, defaultPriority = "High",
            effectiveFrom = "2026-01-01T00:00:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, v2.StatusCode);
        var v2Id = S((await Json(v2)).GetProperty("data"), "id");

        // AC1: requests resolve the ACTIVE version — the highest active version wins
        var resolve = await GetRawAsync($"/api/v1/service-offerings/resolve?channel=Web&category=Repair&code=OFF-P6-{_run}", Writer);
        Assert.Equal(HttpStatusCode.OK, resolve.StatusCode);
        Assert.Equal(2, (await Json(resolve)).GetProperty("data").GetProperty("version").GetInt32());

        // AC3: invalid channel/category combinations are rejected by configured validation
        // (active offerings exist for the category but none carries the channel)
        var invalidCombo = await GetRawAsync($"/api/v1/service-offerings/resolve?channel=Fax&category=Repair&code=OFF-P6-{_run}", Writer);
        Assert.Equal(HttpStatusCode.BadRequest, invalidCombo.StatusCode);
        Assert.Equal("OFFERING_CHANNEL_INVALID", S((await Json(invalidCombo)).GetProperty("error"), "code"));

        // AC2: retired offerings cannot be selected for new requests…
        Assert.Equal(HttpStatusCode.OK, (await PostAsync($"/api/v1/service-offerings/{v2Id}/retirements", new { }, Writer)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync($"/api/v1/service-offerings/{v1Id}/retirements", new { }, Writer)).StatusCode);
        var afterRetire = await GetRawAsync($"/api/v1/service-offerings/resolve?channel=Web&category=Repair&code=OFF-P6-{_run}", Writer);
        Assert.Equal(HttpStatusCode.Conflict, afterRetire.StatusCode);
        Assert.Equal("OFFERING_NOT_ACTIVE", S((await Json(afterRetire)).GetProperty("error"), "code"));
        // …but stay visible on the catalog read (history)
        var list = await GetAsync("/api/v1/service-offerings", Writer);
        Assert.True(list.GetProperty("data").EnumerateArray()
            .Any(o => S(o, "id") == v2Id && S(o, "status") == "Retired"));
    }

    // ---- 022: installed base — serial uniqueness, manufacturer serial preserved, history ----
    [Fact]
    public async Task InstalledBase_SerialUniqueness_ManufacturerSerialPreserved_AccountAccess_History()
    {
        var account = await PostAsync("/api/v1/customers", new
        {
            name = $"IBA Cust {_run}", taxId = $"TIN-P6-{_run}", email = $"p6-{_run}@cust.test",
        }, Checker);
        Assert.Equal(HttpStatusCode.Created, account.StatusCode);
        var accountId = S((await Json(account)).GetProperty("data"), "id");

        // AC1: the external manufacturer serial is preserved AS ENTERED (casing/spacing intact)
        const string manufacturerSerial = "sn-EMB-Ø01 ";
        var create = await PostAsync("/api/v1/installed-base-assets", new
        {
            accountId, serial = manufacturerSerial, tag = $"IBA-P6-{_run}",
            model = "EMB-500", locationId = "LOC-A1", status = "Installed",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = (await Json(create)).GetProperty("data");
        Assert.Equal(manufacturerSerial, S(created, "serial"));
        var ibaId = S(created, "id");

        // AC1: configurable serial-uniqueness scope — default entity scope rejects a duplicate
        var duplicate = await PostAsync("/api/v1/installed-base-assets", new
        {
            accountId, serial = manufacturerSerial, tag = $"IBA-P6B-{_run}",
            model = "EMB-500", locationId = "LOC-A1", status = "Installed",
        }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("SERIAL_DUPLICATE", S((await Json(duplicate)).GetProperty("error"), "code"));

        // AC2: a link to an account the caller cannot access (no such account in scope) is rejected
        var inaccessible = await PostAsync("/api/v1/installed-base-assets", new
        {
            accountId = "CUST-OTHER-ENTITY", serial = "sn-other", tag = $"IBA-P6C-{_run}",
            model = "EMB-500", locationId = "LOC-A1", status = "Installed",
        }, Writer);
        Assert.Equal(HttpStatusCode.BadRequest, inaccessible.StatusCode);
        Assert.Equal("ACCOUNT_NOT_ACCESSIBLE", S((await Json(inaccessible)).GetProperty("error"), "code"));

        // AC3: status/location changes record effective-dated history with PRIOR values
        var change = await PostAsync($"/api/v1/installed-base-assets/{ibaId}/status-changes", new
        {
            status = "InRepair", locationId = "LOC-B2", effectiveAt = "2027-03-10T09:00:00+00:00",
        }, Writer);
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        var detail = await GetRawAsync($"/api/v1/installed-base-assets/{ibaId}", Writer);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        var data = (await Json(detail)).GetProperty("data");
        Assert.Equal("InRepair", S(data, "status"));
        var history = data.GetProperty("history");
        Assert.Equal(1, history.GetArrayLength());
        var entry = history[0];
        Assert.Equal("Installed", S(entry, "priorStatus"));
        Assert.Equal("LOC-A1", S(entry, "priorLocationId"));
        Assert.Equal("2027-03-10T09:00:00+00:00", S(entry, "at"));
    }

    // ---- 022 I3 pin: account-scope duplicate serializes to a 409 SERIAL_DUPLICATE (the
    // unconditional entity-scope unique index backs the app-side account-scope check) ----
    [Fact]
    public async Task InstalledBase_AccountScope_CrossAccountDuplicate_Returns409()
    {
        async Task<string> Customer(string name) => S((await Json(await PostAsync("/api/v1/customers", new
        {
            name, taxId = $"TIN-P6D-{_run}-{name}", email = $"{name}-{_run}@cust.test",
        }, Checker))).GetProperty("data"), "id");
        var acc1 = await Customer("A1");
        var acc2 = await Customer("A2");

        var first = await PostAsync("/api/v1/installed-base-assets", new
        {
            accountId = acc1, serial = $"SN-ACC-{_run}", tag = $"IBA-P6D1-{_run}",
            model = "EMB-500", status = "Installed", serialScope = "account",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        // same serial, second account, account scope — must be a 409 SERIAL_DUPLICATE, never a 500
        var second = await PostAsync("/api/v1/installed-base-assets", new
        {
            accountId = acc2, serial = $"SN-ACC-{_run}", tag = $"IBA-P6D2-{_run}",
            model = "EMB-500", status = "Installed", serialScope = "account",
        }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("SERIAL_DUPLICATE", S((await Json(second)).GetProperty("error"), "code"));
    }

    // ---- 025: entitlement precedence REPORTED, ambiguity is an exception, out-of-coverage flagged ----
    [Fact]
    public async Task Entitlement_PrecedenceReported_Ambiguous_Exception_OutOfCoverage_Flagged()
    {
        var accountId = $"ACC-P6-{_run}";
        var strong = await PostAsync("/api/v1/entitlement-rules", new
        {
            contractId = $"CTR-P6A-{_run}", contractVersion = 2, accountId,
            precedence = 1, effectiveFrom = "2027-01-01T00:00:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, strong.StatusCode);
        var weak = await PostAsync("/api/v1/entitlement-rules", new
        {
            contractId = $"CTR-P6B-{_run}", contractVersion = 1, accountId,
            precedence = 5, effectiveFrom = "2027-01-01T00:00:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, weak.StatusCode);

        // AC1: overlapping eligible contracts resolve by configured precedence (lowest wins)
        // AND the selection is REPORTED with the matched inputs + reason (AC3)
        var determined = await PostAsync("/api/v1/entitlement-determinations", new
        {
            accountId, assetTag = "IBA-P6-A", at = "2027-03-10T10:00:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.OK, determined.StatusCode);
        var covered = (await Json(determined)).GetProperty("data");
        Assert.Equal("Covered", S(covered, "coverage"));
        Assert.Equal($"CTR-P6A-{_run}", S(covered, "selectedContractId"));
        Assert.Equal(2, covered.GetProperty("selectedContractVersion").GetInt32());
        Assert.Equal("PRECEDENCE_SELECTED", S(covered, "reasonCode"));
        Assert.False(covered.GetProperty("excludedFromCoveredBilling").GetBoolean());
        Assert.Equal("IBA-P6-A", S(covered.GetProperty("inputs"), "assetTag"));

        // edge: EQUAL configured precedence among active matches → ambiguous-coverage exception,
        // never a silent pick
        var tieB = await PostAsync("/api/v1/entitlement-rules", new
        {
            contractId = $"CTR-P6C-{_run}", contractVersion = 1, accountId,
            precedence = 1, effectiveFrom = "2027-01-01T00:00:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, tieB.StatusCode);
        var ambiguous = await PostAsync("/api/v1/entitlement-determinations", new
        {
            accountId, assetTag = "IBA-P6-A", at = "2027-03-10T10:00:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, ambiguous.StatusCode);
        Assert.Equal("AMBIGUOUS_COVERAGE", S((await Json(ambiguous)).GetProperty("error"), "code"));

        // AC2: out-of-coverage stays serviceable but is flagged and excluded from covered billing
        var uncovered = await PostAsync("/api/v1/entitlement-determinations", new
        {
            accountId = $"ACC-P6-OTHER-{_run}", at = "2027-03-10T10:00:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.OK, uncovered.StatusCode);
        var outOfCoverage = (await Json(uncovered)).GetProperty("data");
        Assert.Equal("OutOfCoverage", S(outOfCoverage, "coverage"));
        Assert.True(outOfCoverage.GetProperty("excludedFromCoveredBilling").GetBoolean());
        Assert.Equal("NO_MATCHING_CONTRACT", S(outOfCoverage, "reasonCode"));
    }

    // ---- 026 ext: calendar-based due instants (overnight/holiday/DST) with versioned inputs ----
    [Fact]
    public async Task SlaCalendar_Due_Instants_Overnight_Holiday_Dst_VersionedInputs()
    {
        var invalid = await PostAsync("/api/v1/sla-calendars", new
        {
            code = $"SLC-BAD-{_run}", name = "Bad", timeZone = "UTC",
            intervals = new object[] { new { days = new[] { 1 }, start = "09:00", end = "09:00" } },
            holidays = Array.Empty<string>(),
            targets = new { high = 8m, medium = 16m, low = 24m },
        }, Writer);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("CALENDAR_VALIDATION", S((await Json(invalid)).GetProperty("error"), "code"));

        var calendarId = await SeedCalendar($"SLC-P6A-{_run}", "UTC",
            new object[] { new { days = new[] { 0, 1, 2, 3, 4, 5, 6 }, start = "09:00", end = "17:00" } },
            holidays: new[] { "2027-03-13", "2027-03-14" }); // Sat+Sun blocked

        // AC1: business hours only — Fri 16:00Z start, 8h target: Fri 60m + Mon 420m (weekend
        // holidays skipped) → due Mon 2027-03-15 16:00Z
        var business = await PostAsync($"/api/v1/sla-calendars/{calendarId}/instances", new
        {
            caseId = await SeedCase(), clock = "Resolution", priority = "High",
            startAt = "2027-03-12T16:00:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, business.StatusCode);
        var bi = (await Json(business)).GetProperty("data");
        Assert.Equal("2027-03-15T16:00:00+00:00", S(bi, "dueAt"));

        // AC2: the target rule version + calculation inputs persist per SLA instance
        Assert.Equal(1, bi.GetProperty("targetRuleVersion").GetInt32());
        Assert.Equal("High", S(bi.GetProperty("inputs"), "priority"));
        Assert.Equal(480, bi.GetProperty("inputs").GetProperty("targetMinutes").GetInt32());
        Assert.Equal("UTC", S(bi.GetProperty("inputs"), "timeZone"));

        // overnight windows: Tue 23:00Z start, 8h target — Tue night has only 7h left (420m),
        // so the remainder rolls into the next night: due Wed 23:00Z
        var overnightId = await SeedCalendar($"SLC-P6B-{_run}", "UTC",
            new object[] { new { days = new[] { 0, 1, 2, 3, 4, 5, 6 }, start = "22:00", end = "06:00" } });
        var overnight = await PostAsync($"/api/v1/sla-calendars/{overnightId}/instances", new
        {
            caseId = await SeedCase(), clock = "Resolution", priority = "High",
            startAt = "2027-03-09T23:00:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, overnight.StatusCode);
        Assert.Equal("2027-03-10T23:00:00+00:00", S((await Json(overnight)).GetProperty("data"), "dueAt"));

        // DST: America/New_York 00:00-08:00 windows, 17h target from Fri 07:00 EST (12:00Z).
        // Fri holds 60m, Sat a full 480m, but Sunday's window spans the 02:00→03:00 spring-forward
        // and holds only 7 REAL hours (05:00Z→12:00Z) — so the last 60m roll into Monday, whose
        // 00:00 is already EDT: due Mon 05:00Z. A DST-blind local-time sum would fit Sunday as 8h
        // and land Sun 13:00Z instead
        var dstId = await SeedCalendar($"SLC-P6C-{_run}", "America/New_York",
            new object[] { new { days = new[] { 0, 1, 2, 3, 4, 5, 6 }, start = "00:00", end = "08:00" } },
            highTarget: 17m);
        var dst = await PostAsync($"/api/v1/sla-calendars/{dstId}/instances", new
        {
            caseId = await SeedCase(), clock = "Resolution", priority = "High",
            startAt = "2027-03-12T07:00:00-05:00",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, dst.StatusCode);
        Assert.Equal("2027-03-15T05:00:00+00:00", S((await Json(dst)).GetProperty("data"), "dueAt"));
    }

    // ---- 027: pause/resume — bounded non-overlapping intervals reconciling elapsed business time ----
    [Fact]
    public async Task PauseResume_BoundedNonOverlapping_Reconciles_ElapsedBusinessTime()
    {
        var calendarId = await SeedCalendar($"SLC-P6D-{_run}", "UTC",
            new object[] { new { days = new[] { 0, 1, 2, 3, 4, 5, 6 }, start = "09:00", end = "17:00" } },
            highTarget: 4m);
        var caseId = await SeedCase();
        var instance = await PostAsync($"/api/v1/sla-calendars/{calendarId}/instances", new
        {
            caseId, clock = "Resolution", priority = "High", startAt = "2027-03-11T10:00:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, instance.StatusCode);
        var dueBefore = S((await Json(instance)).GetProperty("data"), "dueAt");
        Assert.Equal("2027-03-11T14:00:00+00:00", dueBefore); // 240 business minutes from 10:00Z

        // AC2: only configured states/reasons pause — an Open case cannot pause its clock
        var wrongState = await PostAsync($"/api/v1/service-cases/{caseId}/pauses", new
        {
            reason = "customer-data", clock = "Resolution", startedAt = "2027-03-11T11:00:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, wrongState.StatusCode);
        Assert.Equal("SLA_PAUSE_STATE", S((await Json(wrongState)).GetProperty("error"), "code"));

        await Transition(caseId, "InProgress");
        await Transition(caseId, "Waiting");

        var pause = await PostAsync($"/api/v1/service-cases/{caseId}/pauses", new
        {
            reason = "customer-data", clock = "Resolution", startedAt = "2027-03-11T11:00:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, pause.StatusCode);

        // AC1: no two ACTIVE intervals overlap for the same clock
        var secondPause = await PostAsync($"/api/v1/service-cases/{caseId}/pauses", new
        {
            reason = "customer-data", clock = "Resolution", startedAt = "2027-03-11T11:30:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, secondPause.StatusCode);
        Assert.Equal("SLA_PAUSE_ALREADY_OPEN", S((await Json(secondPause)).GetProperty("error"), "code"));

        var resume = await PostAsync($"/api/v1/service-cases/{caseId}/resumes", new
        {
            reason = "customer-replied", resumedAt = "2027-03-11T12:00:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.OK, resume.StatusCode);
        var rd = (await Json(resume)).GetProperty("data");
        // AC3: elapsed business time reconciles to recorded intervals — start→resume is 120
        // business minutes, the pause interval is exactly 60 of them
        var recon = rd.GetProperty("reconciliation");
        Assert.Equal(120, recon.GetProperty("startToResumeBusinessMinutes").GetInt32());
        Assert.Equal(60, recon.GetProperty("pausedBusinessMinutes").GetInt32());
        Assert.True(recon.GetProperty("reconciled").GetBoolean());
        // remaining budget resumes at resume point: 240m target − 60m effective = 180m from 12:00Z
        Assert.Equal("2027-03-11T15:00:00+00:00", S(rd.GetProperty("slaInstance"), "dueAt"));

        var doubleResume = await PostAsync($"/api/v1/service-cases/{caseId}/resumes", new
        {
            reason = "customer-replied", resumedAt = "2027-03-11T12:30:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, doubleResume.StatusCode);
        Assert.Equal("SLA_PAUSE_NOT_OPEN", S((await Json(doubleResume)).GetProperty("error"), "code"));
    }

    // ---- 027 I1 pin: resume reconciles against the SUM of all recorded pause intervals —
    // with two intervals only 120 of the 240 elapsed business minutes are effective ----
    [Fact]
    public async Task PauseResume_TwoIntervals_Reconciles_AllPausedMinutes()
    {
        var calendarId = await SeedCalendar($"SLC-P6E-{_run}", "UTC",
            new object[] { new { days = new[] { 0, 1, 2, 3, 4, 5, 6 }, start = "09:00", end = "17:00" } },
            highTarget: 4m);
        var caseId = await SeedCase();
        var instance = await PostAsync($"/api/v1/sla-calendars/{calendarId}/instances", new
        {
            caseId, clock = "Resolution", priority = "High", startAt = "2027-03-11T10:00:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, instance.StatusCode);

        await Transition(caseId, "InProgress");
        await Transition(caseId, "Waiting");

        await PostAsync($"/api/v1/service-cases/{caseId}/pauses", new
        {
            reason = "customer-data", clock = "Resolution", startedAt = "2027-03-11T11:00:00Z",
        }, Writer);
        var resume1 = await PostAsync($"/api/v1/service-cases/{caseId}/resumes", new
        {
            reason = "customer-replied", resumedAt = "2027-03-11T12:00:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.OK, resume1.StatusCode);
        Assert.Equal("2027-03-11T15:00:00+00:00",
            S((await Json(resume1)).GetProperty("data").GetProperty("slaInstance"), "dueAt"));

        await PostAsync($"/api/v1/service-cases/{caseId}/pauses", new
        {
            reason = "vendor-escalation", clock = "Resolution", startedAt = "2027-03-11T13:00:00Z",
        }, Writer);
        var resume2 = await PostAsync($"/api/v1/service-cases/{caseId}/resumes", new
        {
            reason = "vendor-confirmed", resumedAt = "2027-03-11T14:00:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.OK, resume2.StatusCode);
        var rd = (await Json(resume2)).GetProperty("data");
        // start→resume2 spans 240 business minutes but BOTH pauses (60+60) subtract — a due
        // computed from the current interval alone double-counts pause1 and lands 15:00Z
        var recon = rd.GetProperty("reconciliation");
        Assert.Equal(240, recon.GetProperty("startToResumeBusinessMinutes").GetInt32());
        Assert.Equal(120, recon.GetProperty("pausedBusinessMinutes").GetInt32());
        Assert.Equal("2027-03-11T16:00:00+00:00", S(rd.GetProperty("slaInstance"), "dueAt"));
    }

    // ---- 028: ruleset routing — expected queue+rule, exception queue naming the dimension, origin preserved ----
    [Fact]
    public async Task Routing_Ruleset_QueueAndRule_ExceptionQueueNamesDimension_ReassignmentPreservesOrigin()
    {
        var webCase = await SeedCase("Web");
        var ruleset = new
        {
            id = $"RS-P6-{_run}",
            rules = new object[]
            {
                new { ruleId = "R-WEB", queueId = "Q-FIELD", @when = new { channel = "Web" } },
                new { ruleId = "R-VOICE", queueId = "Q-VOICE", @when = new { channel = "Phone" } },
            },
        };

        // AC1: fixed ruleset + case fixture → expected queue AND routing rule id
        var routed = await PostAsync("/api/v1/service-routes", new
        {
            caseId = webCase, ruleset, exceptionQueueId = "Q-EXCEPTION",
            dimensions = new { },
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, routed.StatusCode);
        var route = (await Json(routed)).GetProperty("data");
        Assert.Equal("Q-FIELD", S(route, "queueId"));
        Assert.Equal("R-WEB", S(route, "ruleId"));
        Assert.True(route.GetProperty("missingDimension").ValueKind == JsonValueKind.Null);
        var routeId = S(route, "id");

        // AC2: no eligible queue → configured exception queue + the missing dimension flagged
        var emailCase = await SeedCase("Email");
        var fallback = await PostAsync("/api/v1/service-routes", new
        {
            caseId = emailCase, ruleset, exceptionQueueId = "Q-EXCEPTION",
            dimensions = new { },
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, fallback.StatusCode);
        var fb = (await Json(fallback)).GetProperty("data");
        Assert.Equal("Q-EXCEPTION", S(fb, "queueId"));
        Assert.Equal("channel", S(fb, "missingDimension"));

        // AC3: manual reassignment preserves origin (queue, rule, actor, time, reason)
        var reassign = await PostAsync($"/api/v1/service-routes/{routeId}/reassignments", new
        {
            queueId = "Q-ESCALATION", reason = "needs senior tech",
        }, Writer);
        Assert.Equal(HttpStatusCode.OK, reassign.StatusCode);
        var ra = (await Json(reassign)).GetProperty("data");
        Assert.Equal("Q-ESCALATION", S(ra, "queueId"));
        Assert.Equal("Q-FIELD", S(ra, "originQueueId"));
        Assert.Equal("R-WEB", S(ra, "originRuleId"));
        Assert.Equal("needs senior tech", S(ra, "reason"));
    }

    // ---- 029: work orders — unique source links, gated completion, summary propagation, retry ----
    [Fact]
    public async Task WorkOrder_ConversionRetry_CompletionGated_SummaryPropagates()
    {
        var caseId = await SeedCase();
        var create = new
        {
            caseId, sourceLink = $"SRC-P6-{_run}-W1", title = "Replace drive belt",
            requestedWork = "Belt replacement", locationId = "LOC-A1",
            requiresLabor = true, requiresParts = false, requiresInspection = false,
            requiresEvidence = true,
        };
        var first = await PostAsync("/api/v1/work-orders", create, Writer);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var wo = (await Json(first)).GetProperty("data");
        Assert.Equal("Open", S(wo, "status"));
        var woId = S(wo, "id");

        // edge: conversion retry returns the EXISTING work order — never a second one
        var retry = await PostAsync("/api/v1/work-orders", create, Writer);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var retried = (await Json(retry)).GetProperty("data");
        Assert.Equal(woId, S(retried, "id"));
        Assert.True(retried.GetProperty("existing").GetBoolean());

        // AC2: completion is blocked while mandatory labor/parts/inspection/evidence is missing
        // — the block names every gap
        var blocked = await PostAsync($"/api/v1/work-orders/{woId}/completions", new
        {
            laborHours = 0m, partsCount = 0, inspectionResult = (string?)null, evidenceRef = (string?)null,
        }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        var blockedBody = await Json(blocked);
        Assert.Equal("WO_COMPLETION_BLOCKED", S(blockedBody.GetProperty("error"), "code"));
        var blockedMsg = S(blockedBody.GetProperty("error"), "message");
        Assert.Contains("labor", blockedMsg, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("evidence", blockedMsg, StringComparison.OrdinalIgnoreCase);

        // security: creation and closure rights are separately granted — swo:write-only (U-016)
        // cannot complete a work order
        var makerBlocked = await PostAsync($"/api/v1/work-orders/{woId}/completions", new
        {
            laborHours = 2m, evidenceRef = "EV-P6-1",
        }, Maker2);
        Assert.Equal(HttpStatusCode.Forbidden, makerBlocked.StatusCode);

        // P7 acceptance gate: closure evidence must reference a real acceptance-evidence row —
        // capture the signature checksum first, then complete by the created row's id
        // (free-text refs are refused with WO_COMPLETION_BLOCKED since the P7 fix round)
        var checksum = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData("p6 drive-belt sign-off"u8.ToArray())).ToLowerInvariant();
        var evidence = await PostAsync($"/api/v1/work-orders/{woId}/acceptance-evidence", new
        {
            method = "Signature", signerName = "Line Technician", checksum,
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, evidence.StatusCode);
        var evidenceId = S((await Json(evidence)).GetProperty("data"), "id");

        var complete = await PostAsync($"/api/v1/work-orders/{woId}/completions", new
        {
            laborHours = 2m, evidenceRef = evidenceId,
        }, Writer);
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        Assert.Equal("Completed", S((await Json(complete)).GetProperty("data"), "status"));

        // AC1: multiple work orders per case are allowed (unique source link each)
        var second = await PostAsync("/api/v1/work-orders", new
        {
            caseId, sourceLink = $"SRC-P6-{_run}-W2", title = "Follow-up alignment",
            requiresLabor = false, requiresParts = false, requiresInspection = false,
            requiresEvidence = false,
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);

        // AC3: WO status changes propagate a summary to the linked case WITHOUT overwriting
        // its history (status/resolution untouched)
        var caseDetail = await GetRawAsync($"/api/v1/service-cases/{caseId}", Writer);
        Assert.Equal(HttpStatusCode.OK, caseDetail.StatusCode);
        var cd = (await Json(caseDetail)).GetProperty("data");
        var summary = cd.GetProperty("woSummary");
        Assert.Equal(2, summary.GetProperty("total").GetInt32());
        Assert.Equal(1, summary.GetProperty("completed").GetInt32());
        Assert.Equal(1, summary.GetProperty("open").GetInt32());
        Assert.Equal("Open", S(cd, "status"));
        Assert.True(cd.GetProperty("resolutionCode").ValueKind == JsonValueKind.Null);
    }

    // ---- 030: dispatch — skill/unavailability/overlap rejects, reschedule records old+new window ----
    [Fact]
    public async Task Dispatch_Skill_Unavailability_Overlap_Reschedule_OldNewWindow()
    {
        var caseId = await SeedCase();
        var woId = S((await Json(await PostAsync("/api/v1/work-orders", new
        {
            caseId, sourceLink = $"SRC-P6-{_run}-D1", title = "Dispatch fixture",
            requiresLabor = false, requiresParts = false, requiresInspection = false,
            requiresEvidence = false,
        }, Writer))).GetProperty("data"), "id");

        var profile = await PostAsync("/api/v1/technician-profiles", new
        {
            technicianId = $"TECH-P6-{_run}", skills = new[] { "Electrical" }, maxConcurrent = 1,
            unavailable = new object[] { new { start = "2027-03-15T08:00:00Z", end = "2027-03-15T10:00:00Z" } },
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, profile.StatusCode);

        var assignment = new
        {
            workOrderId = woId, technicianId = $"TECH-P6-{_run}",
            requiredSkills = new[] { "Electrical" },
            windowStart = "2027-03-15T12:00:00Z", windowEnd = "2027-03-15T14:00:00Z",
        };
        var booked = await PostAsync("/api/v1/technician-assignments", assignment, Maker2); // swo:write is enough
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        var appointmentId = S((await Json(booked)).GetProperty("data"), "id");

        // AC1: mandatory skill missing → reject
        var skill = await PostAsync("/api/v1/technician-assignments", new
        {
            workOrderId = woId, technicianId = $"TECH-P6-{_run}",
            requiredSkills = new[] { "Plumbing" },
            windowStart = "2027-03-15T15:00:00Z", windowEnd = "2027-03-15T16:00:00+00:00",
        }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, skill.StatusCode);
        Assert.Equal("TECHNICIAN_SKILL_MISSING", S((await Json(skill)).GetProperty("error"), "code"));

        // AC1: unavailable in the scheduled interval → reject
        var unavailable = await PostAsync("/api/v1/technician-assignments", new
        {
            workOrderId = woId, technicianId = $"TECH-P6-{_run}",
            requiredSkills = new[] { "Electrical" },
            windowStart = "2027-03-15T08:30:00Z", windowEnd = "2027-03-15T09:30:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, unavailable.StatusCode);
        Assert.Equal("TECHNICIAN_UNAVAILABLE", S((await Json(unavailable)).GetProperty("error"), "code"));

        // AC2: overlapping assignment beyond the concurrency cap → reject
        var overlap = await PostAsync("/api/v1/technician-assignments", new
        {
            workOrderId = woId, technicianId = $"TECH-P6-{_run}",
            requiredSkills = new[] { "Electrical" },
            windowStart = "2027-03-15T12:30:00Z", windowEnd = "2027-03-15T13:30:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, overlap.StatusCode);
        Assert.Equal("APPOINTMENT_OVERLAP", S((await Json(overlap)).GetProperty("error"), "code"));

        // AC3: appointment changes record the OLD and NEW window
        var reschedule = await PostAsync($"/api/v1/technician-assignments/{appointmentId}/reschedules", new
        {
            windowStart = "2027-03-15T14:00:00Z", windowEnd = "2027-03-15T16:00:00+00:00",
        }, Writer);
        Assert.Equal(HttpStatusCode.OK, reschedule.StatusCode);
        var rs = (await Json(reschedule)).GetProperty("data");
        Assert.Equal("2027-03-15T12:00:00+00:00", S(rs.GetProperty("previousWindow"), "start"));
        Assert.Equal("2027-03-15T14:00:00+00:00", S(rs, "windowStart"));
    }

    // ---- 030 I2 pin: reschedule runs Assign's capacity checks against the NEW window ----
    [Fact]
    public async Task Dispatch_Reschedule_OntoOccupiedOrUnavailableSlot_Rejected()
    {
        var profile = await PostAsync("/api/v1/technician-profiles", new
        {
            technicianId = $"TECH-P6R-{_run}", skills = new[] { "Electrical" }, maxConcurrent = 1,
            unavailable = new object[] { new { start = "2027-03-16T08:00:00Z", end = "2027-03-16T10:00:00Z" } },
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, profile.StatusCode);
        async Task<string> Wo(string link) => S((await Json(await PostAsync("/api/v1/work-orders", new
        {
            caseId = await SeedCase(), sourceLink = link, title = "Reschedule fixture",
            requiresLabor = false, requiresParts = false, requiresInspection = false, requiresEvidence = false,
        }, Writer))).GetProperty("data"), "id");
        var woA = await Wo($"SRC-P6-{_run}-RA");
        var woB = await Wo($"SRC-P6-{_run}-RB");

        var bookedA = await PostAsync("/api/v1/technician-assignments", new
        {
            workOrderId = woA, technicianId = $"TECH-P6R-{_run}", requiredSkills = new[] { "Electrical" },
            windowStart = "2027-03-16T12:00:00Z", windowEnd = "2027-03-16T14:00:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, bookedA.StatusCode);
        var bId = S((await Json(await PostAsync("/api/v1/technician-assignments", new
        {
            workOrderId = woB, technicianId = $"TECH-P6R-{_run}", requiredSkills = new[] { "Electrical" },
            windowStart = "2027-03-16T15:00:00Z", windowEnd = "2027-03-16T16:00:00Z",
        }, Writer))).GetProperty("data"), "id");

        // AC2 via reschedule: moving B onto A's occupied slot hits the same APPOINTMENT_OVERLAP
        var overlap = await PostAsync($"/api/v1/technician-assignments/{bId}/reschedules", new
        {
            windowStart = "2027-03-16T13:00:00Z", windowEnd = "2027-03-16T14:30:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, overlap.StatusCode);
        Assert.Equal("APPOINTMENT_OVERLAP", S((await Json(overlap)).GetProperty("error"), "code"));

        // and dropping B into a configured unavailability window is TECHNICIAN_UNAVAILABLE
        var unavailable = await PostAsync($"/api/v1/technician-assignments/{bId}/reschedules", new
        {
            windowStart = "2027-03-16T08:30:00Z", windowEnd = "2027-03-16T09:30:00Z",
        }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, unavailable.StatusCode);
        Assert.Equal("TECHNICIAN_UNAVAILABLE", S((await Json(unavailable)).GetProperty("error"), "code"));
    }

    // ---- 037 ext: escalation steps fire exactly once; closed case retains without reopening ----
    [Fact]
    public async Task Escalation_Steps_FireExactlyOnce_ClosedCase_RetainedWithoutReopen()
    {
        var caseId = await SeedCase();
        var steps = new
        {
            ruleVersion = 3,
            steps = new object[]
            {
                new { stepId = "S1", thresholdHours = 0m },     // crossed immediately
                new { stepId = "S2", thresholdHours = 10000m }, // never crossed in-test
            },
        };
        var fired = await PostAsync($"/api/v1/service-cases/{caseId}/escalations", steps, Writer);
        Assert.Equal(HttpStatusCode.OK, fired.StatusCode);
        var fd = (await Json(fired)).GetProperty("data");
        var s1 = fd.GetProperty("steps").EnumerateArray().First(s => S(s, "stepId") == "S1");
        var s2 = fd.GetProperty("steps").EnumerateArray().First(s => S(s, "stepId") == "S2");
        Assert.True(s1.GetProperty("fired").GetBoolean());
        Assert.Equal("Fired", S(s1, "outcome"));
        Assert.False(s2.GetProperty("fired").GetBoolean());
        var firstFiredAt = S(s1, "firedAt");

        // AC2/AC1: re-evaluation preserves prior events — S1 does NOT fire a second time
        // (same firedAt, exactly one escalation event, one queued notification attempt)
        var again = await PostAsync($"/api/v1/service-cases/{caseId}/escalations", steps, Writer);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var s1again = (await Json(again)).GetProperty("data").GetProperty("steps")
            .EnumerateArray().First(s => S(s, "stepId") == "S1");
        Assert.Equal(firstFiredAt, S(s1again, "firedAt"));
        Assert.Equal(1, s1again.GetProperty("notificationAttempts").GetInt32());

        // security: only cases:approve holders may fire escalations (R-ASSETS2 is write-less here)
        var maker = await PostAsync($"/api/v1/service-cases/{caseId}/escalations", steps, Maker2);
        Assert.Equal(HttpStatusCode.Forbidden, maker.StatusCode);

        // edge: closed case → evaluation retained, no silent reopen
        await Transition(caseId, "InProgress");
        await PostAsync($"/api/v1/service-cases/{caseId}/resolution", new { resolutionCode = "RES-CUSTOM-FREE" }, Writer);
        await Transition(caseId, "Closed");
        var closed = await PostAsync($"/api/v1/service-cases/{caseId}/escalations", new
        {
            ruleVersion = 3,
            steps = new object[] { new { stepId = "S3", thresholdHours = 0m } },
        }, Writer);
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        var cd = (await Json(closed)).GetProperty("data");
        Assert.Equal("RetainedClosedCase", S(cd.GetProperty("steps")[0], "outcome"));
        Assert.False(cd.GetProperty("steps")[0].GetProperty("fired").GetBoolean());
        var caseAfter = await GetAsync($"/api/v1/service-cases/{caseId}", Writer);
        Assert.Equal("Closed", S(caseAfter.GetProperty("data"), "status"));
    }

    // ---- 037 C1 pin: a step that crosses its threshold AFTER the first evaluation still
    // fires exactly once — NotCrossed rows re-evaluate, Fired rows are terminal ----
    [Fact]
    public async Task Escalation_LateCrossing_FiresExactlyOnce_OnReevaluation()
    {
        var caseId = await SeedCase();
        await Task.Delay(700); // case age ~0.8s — below the 1.8s (0.0005h) threshold
        var steps = new
        {
            ruleVersion = 1,
            steps = new object[] { new { stepId = "S-LATE", thresholdHours = 0.0005m } },
        };
        var first = await PostAsync($"/api/v1/service-cases/{caseId}/escalations", steps, Writer);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var before = (await Json(first)).GetProperty("data").GetProperty("steps")[0];
        Assert.False(before.GetProperty("fired").GetBoolean());
        Assert.Equal("NotCrossed", S(before, "outcome"));

        await Task.Delay(2500); // case age ~3.3s — the threshold has now been crossed
        var second = await PostAsync($"/api/v1/service-cases/{caseId}/escalations", steps, Writer);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var fired = (await Json(second)).GetProperty("data").GetProperty("steps")[0];
        Assert.True(fired.GetProperty("fired").GetBoolean());
        Assert.Equal("Fired", S(fired, "outcome"));
        Assert.Equal(1, fired.GetProperty("notificationAttempts").GetInt32());

        // exactly-once: the third evaluation retains the fired event untouched
        var third = await PostAsync($"/api/v1/service-cases/{caseId}/escalations", steps, Writer);
        Assert.Equal(HttpStatusCode.OK, third.StatusCode);
        var retained = (await Json(third)).GetProperty("data").GetProperty("steps")[0];
        Assert.Equal(S(fired, "firedAt"), S(retained, "firedAt"));
        Assert.Equal(1, retained.GetProperty("notificationAttempts").GetInt32());
    }

    // ---- 033: taxonomy — mandatory-code transitions, inactive codes historical-only ----
    [Fact]
    public async Task Taxonomy_MandatoryTransitions_InactiveHistoricalOnly()
    {
        var code = await PostAsync("/api/v1/service-taxonomy-codes", new
        {
            code = $"RES-PART-{_run}", kind = "Resolution", description = "Part replaced",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, code.StatusCode);
        var codeData = (await Json(code)).GetProperty("data");
        var codeId = S(codeData, "id");
        Assert.True(codeData.GetProperty("active").GetBoolean());

        var duplicate = await PostAsync("/api/v1/service-taxonomy-codes", new
        {
            code = $"RES-PART-{_run}", kind = "Resolution", description = "dup",
        }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("TAXONOMY_CODE_DUPLICATE", S((await Json(duplicate)).GetProperty("error"), "code"));

        var retire = await PostAsync($"/api/v1/service-taxonomy-codes/{codeId}/retirements", new { }, Writer);
        Assert.Equal(HttpStatusCode.OK, retire.StatusCode);
        Assert.False((await Json(retire)).GetProperty("data").GetProperty("active").GetBoolean());

        // AC1/AC2: a configured transition rejects an INACTIVE code on new selections
        var caseBad = await SeedCase();
        var rejected = await PostAsync($"/api/v1/service-cases/{caseBad}/resolution", new
        {
            resolutionCode = $"RES-PART-{_run}",
        }, Writer);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal("TAXONOMY_CODE_INVALID", S((await Json(rejected)).GetProperty("error"), "code"));

        // AC2: inactive codes remain on HISTORICAL records — resolve while active, retire after
        var active = await PostAsync("/api/v1/service-taxonomy-codes", new
        {
            code = $"RES-OK-{_run}", kind = "Resolution", description = "Adjusted",
        }, Writer);
        var activeId = S((await Json(active)).GetProperty("data"), "id");
        var caseHist = await SeedCase();
        await Transition(caseHist, "InProgress");
        var resolved = await PostAsync($"/api/v1/service-cases/{caseHist}/resolution", new
        {
            resolutionCode = $"RES-OK-{_run}",
        }, Writer);
        Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
        await PostAsync($"/api/v1/service-taxonomy-codes/{activeId}/retirements", new { }, Writer);
        var histDetail = await GetAsync($"/api/v1/service-cases/{caseHist}", Writer);
        Assert.Equal($"RES-OK-{_run}", S(histDetail.GetProperty("data"), "resolutionCode"));

        // unconfigured codes stay free-form (only codes the taxonomy KNOWS are enforced)
        var caseFree = await SeedCase();
        await Transition(caseFree, "InProgress");
        var free = await PostAsync($"/api/v1/service-cases/{caseFree}/resolution", new
        {
            resolutionCode = "RES-CUSTOM-FREE",
        }, Writer);
        Assert.Equal(HttpStatusCode.OK, free.StatusCode);
    }
}
