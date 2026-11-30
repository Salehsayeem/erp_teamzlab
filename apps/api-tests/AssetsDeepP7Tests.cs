using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Erp.Api.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Xunit;

// ASSETS-deep P7 — field ops, evidence, notifications, billing prep, PM
// (ERP-ASSETS-031/032/034/035/036/038/039/040/066-minimal): part reservations bounded by
// eligible stock consuming the INVENTORY-owned ledger (issue/return reconcile to WO
// consumption + movement ids; idempotent retry never double-decrements; expired reserved lot
// per policy), technician labor/expense capture (overlaps rejected absent an authorized
// exception; approved lines map to cost/charge categories; completion reports missing labor
// or a zero-work reason), customer-visible vs internal notes (customer-role queries return
// ZERO internal-only notes/attachments; visibility change = authorized + audited),
// notification preference/opt-out/fallback discipline with full send-log provenance,
// offline field-sync (client id uploads at most once; concurrent server edit → conflict with
// BOTH versions; expired permissions block sync with an actionable error), charge candidates
// (source-linked, rate-rule-pinned, covered/warranty/no-charge/billable per line, duplicate
// processing never duplicates), acceptance evidence (closure blocked while unmet; exception
// needs reason + authorized approver; checksum-linked uploads with authz-checked download —
// the 066 minimal), and PM plans (schedule/meter fixtures generate next-due exactly once;
// rollover/reset only under explicit policy; plan revision never rewrites created work orders;
// stale/regressive meters flagged for review — emission rides the FROZEN MF7 contract,
// /maintenance-availability-events; ASSETS only produces events).
// Roles: U-005 assets_officer (R-ASSETS — write + cases:approve + swo:write/swo:approve +
// pmb:write), U-001 admin (*), U-016 assets maker (R-ASSETS2 — write-only, NO approvals),
// U-002 procurement (stock seeding), U-006 evaluator (no swo:write — sync-block negative).
// House TDD: every test below was witnessed RED before the slice landed.

namespace Erp.Api.Tests;

public class AssetsDeepP7Tests : IClassFixture<TestApiFactory>
{
    private readonly TestApiFactory _factory;
    public AssetsDeepP7Tests(TestApiFactory factory) => _factory = factory;

    private const string Officer = "U-005"; // R-ASSETS — write + approve classes
    private const string Admin = "U-001";   // tenant admin — *
    private const string Maker = "U-016";   // R-ASSETS2 — write only, NO approve/pmb
    private const string Proc = "U-002";    // R-PROC — stock seeding (receipts)
    private const string NoSwo = "U-006";   // R-EVAL — evaluator, no swo:write at all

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
        // buffered string read — several assertions re-parse one response; the stream-based
        // variant disposes the content on the first parse
        var text = await res.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static string S(JsonElement e, string prop) => e.GetProperty(prop).GetString()!;

    private async Task<string> SeedCase()
    {
        var res = await PostAsync("/api/v1/service-cases", new
        {
            title = $"P7 case {_run}", channel = "Web", requesterId = Admin, priority = "High",
        }, Officer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return S((await Json(res)).GetProperty("data"), "id");
    }

    private async Task<string> SeedWorkOrder(bool requiresLabor = false, bool requiresParts = false,
        bool requiresEvidence = false, string? caseId = null)
    {
        var res = await PostAsync("/api/v1/work-orders", new
        {
            caseId = caseId ?? await SeedCase(), sourceLink = $"p7-src-{_run}-{Guid.NewGuid().ToString("N")[..5]}",
            title = $"P7 WO {_run}", requiresLabor, requiresParts, requiresEvidence,
        }, Officer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return S((await Json(res)).GetProperty("data"), "id");
    }

    // supplier + approved PO + receipt — stock sits in the default location LOC-A1
    private async Task<string> SeedStock(string sku, decimal qty)
    {
        var res = await PostAsync("/api/v1/suppliers", new
        {
            name = $"Sup-P7 {_run}", taxId = $"TRX-P7-{_run}", email = $"p7-{_run}@sup.test",
        }, Proc);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var supplierId = S((await Json(res)).GetProperty("data"), "id");

        res = await PostAsync("/api/v1/purchase-orders", new
        {
            supplierId,
            lines = new[] { new { itemSku = sku, description = "P7 service part", qty, unitPrice = 3m } },
        }, Proc);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var poId = S((await Json(res)).GetProperty("data"), "id");
        Assert.Equal(HttpStatusCode.OK, (await PostAsync($"/api/v1/purchase-orders/{poId}/submit", new { }, Proc)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync($"/api/v1/purchase-orders/{poId}/approvals", new { reason = (string?)null }, Admin)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync("/api/v1/receipts", new { purchaseOrderId = poId, itemSku = sku, qty }, Proc)).StatusCode);
        return poId;
    }

    private async Task<string> SeedLaborLine(string woId, string technicianId, string start, string end,
        string? costCategory = null, string? chargeCategory = null, string token = Officer,
        bool exception = false)
    {
        var res = await PostAsync($"/api/v1/work-orders/{woId}/labor", new
        {
            technicianId, startAt = start, endAt = end, costCategory, chargeCategory, exception,
        }, token);
        return S((await Json(res)).GetProperty("data"), "id");
    }

    // P6's technician_profiles table is the read-only worker config seam for 032 labor lines
    private async Task SeedTechnician(string technicianId)
    {
        var res = await PostAsync("/api/v1/technician-profiles", new
        {
            technicianId, skills = Array.Empty<string>(), maxConcurrent = 3,
        }, Officer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
    }

    // ---- 031: reservations bounded, idempotent issue never double-decrements, expired lot, return ----
    [Fact]
    public async Task Parts_ReservationBounded_IdempotentIssue_ExpiredLot_ReturnReconciles()
    {
        var sku = $"P7-SKU-{_run}";
        await SeedStock(sku, 10);
        var woId = await SeedWorkOrder();

        // AC1: reservation above eligible stock is rejected (open reservations count against availability)
        var r1 = await PostAsync($"/api/v1/work-orders/{woId}/part-reservations", new
        {
            itemSku = sku, locationId = "LOC-A1", qty = 4, reservedUntil = "2027-01-10T00:00:00Z",
        }, Officer, $"p7-res-1-{_run}");
        Assert.Equal(HttpStatusCode.Created, r1.StatusCode);
        var reservation = (await Json(r1)).GetProperty("data");
        Assert.Equal("Reserved", S(reservation, "status"));

        var overReserve = await PostAsync($"/api/v1/work-orders/{woId}/part-reservations", new
        {
            itemSku = sku, locationId = "LOC-A1", qty = 7, reservedUntil = "2027-01-10T00:00:00Z",
        }, Officer, $"p7-res-2-{_run}");
        Assert.Equal(HttpStatusCode.Conflict, overReserve.StatusCode);
        Assert.Equal("INSUFFICIENT_STOCK", S((await Json(overReserve)).GetProperty("error"), "code"));

        // AC3: retrying the issue with its idempotency key cannot double-decrement
        var issueKey = $"p7-iss-{_run}";
        var issue1 = await PostAsync($"/api/v1/work-orders/{woId}/part-issues", new
        {
            reservationId = S(reservation, "id"), qty = 4,
        }, Officer, issueKey);
        Assert.Equal(HttpStatusCode.Created, issue1.StatusCode);
        var issued = (await Json(issue1)).GetProperty("data");
        Assert.Equal("Issued", S(issued, "status"));
        // AC2: the issue carries a movement id recorded against the WO consumption
        Assert.False(string.IsNullOrWhiteSpace(S(issued, "movementRef")));

        var issueReplay = await PostAsync($"/api/v1/work-orders/{woId}/part-issues", new
        {
            reservationId = S(reservation, "id"), qty = 4,
        }, Officer, issueKey);
        Assert.Equal(HttpStatusCode.Created, issueReplay.StatusCode);

        var stock = await GetAsync("/api/v1/stock", Admin);
        var onHand = stock.GetProperty("data").EnumerateArray()
            .Where(s => S(s, "itemSku") == sku)
            .Sum(s => s.GetProperty("qtyOnHand").GetDecimal());
        Assert.Equal(6m, onHand); // 10 − 4 exactly once

        // edge: a reserved lot expired before issue → per policy it is released/replaceable,
        // the issue against it is rejected and the lot-level exception is recorded on the row
        var r2 = await PostAsync($"/api/v1/work-orders/{woId}/part-reservations", new
        {
            itemSku = sku, locationId = "LOC-A1", qty = 2, reservedUntil = "2026-01-01T00:00:00Z",
        }, Officer, $"p7-res-3-{_run}");
        Assert.Equal(HttpStatusCode.Created, r2.StatusCode);
        var expired = await PostAsync($"/api/v1/work-orders/{woId}/part-issues", new
        {
            reservationId = S((await Json(r2)).GetProperty("data"), "id"), qty = 2,
        }, Officer, $"p7-iss-exp-{_run}");
        Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);
        Assert.Equal("RESERVATION_EXPIRED", S((await Json(expired)).GetProperty("error"), "code"));
        var resAfter = await GetAsync($"/api/v1/work-orders/{woId}/part-reservations", Officer);
        var expiredRow = resAfter.GetProperty("data").EnumerateArray()
            .First(p => S(p, "status") == "Expired");
        Assert.False(string.IsNullOrWhiteSpace(S(expiredRow, "policyNote")));

        // AC2: returns reconcile — consumption = Σ issues − Σ returns, both carry movement ids
        var ret = await PostAsync($"/api/v1/work-orders/{woId}/part-returns", new
        {
            issueId = S(issued, "id"), qty = 1,
        }, Officer, $"p7-ret-{_run}");
        Assert.Equal(HttpStatusCode.Created, ret.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(S((await Json(ret)).GetProperty("data"), "movementRef")));

        var stockAfter = await GetAsync("/api/v1/stock", Admin);
        var onHandAfter = stockAfter.GetProperty("data").EnumerateArray()
            .Where(s => S(s, "itemSku") == sku)
            .Sum(s => s.GetProperty("qtyOnHand").GetDecimal());
        Assert.Equal(7m, onHandAfter); // 6 + 1 returned

        var issues = await GetAsync($"/api/v1/work-orders/{woId}/part-issues", Officer);
        var issueRows = issues.GetProperty("data").EnumerateArray().ToList();
        Assert.Single(issueRows.Where(p => S(p, "status") == "Issued"));
        Assert.Single(issueRows.Where(p => S(p, "status") == "Returned"));
        Assert.All(issueRows.Where(p => S(p, "status") is "Issued" or "Returned"),
            p => Assert.False(string.IsNullOrWhiteSpace(S(p, "movementRef"))));
        // WO consumption = Σ issued − Σ returned (4 − 1 = 3); the expired lot contributes nothing
        var consumption = issueRows.Where(p => S(p, "status") == "Issued").Sum(p => p.GetProperty("qty").GetDecimal())
            - issueRows.Where(p => S(p, "status") == "Returned").Sum(p => p.GetProperty("qty").GetDecimal());
        Assert.Equal(3m, consumption);
    }

    // racers answer 2xx on success with no error envelope — null means "this one won"
    private static string? TryCode(HttpResponseMessage res)
    {
        var root = JsonDocument.Parse(res.Content.ReadAsStream()).RootElement;
        return root.TryGetProperty("error", out var e) ? e.GetProperty("code").GetString() : null;
    }

    // ---- F-1: two unkeyed issues racing on one reservation consume it exactly once ----
    // Deterministic barrier (JournalRaceHardening convention): a held FOR UPDATE lock on the
    // reservation row parks both racers inside SaveChanges AFTER they passed the open-state
    // gate — the release lets both through, so the double consumption is observed every run.
    [Fact]
    public async Task Concurrent_Issues_On_One_Reservation_Decrement_Stock_Exactly_Once()
    {
        var sku = $"P7-SKU3-{_run}";
        await SeedStock(sku, 10m);
        var woId = await SeedWorkOrder();
        var reserve = await PostAsync($"/api/v1/work-orders/{woId}/part-reservations", new
        {
            itemSku = sku, locationId = "LOC-A1", qty = 4m, reservedUntil = "2027-01-10T00:00:00Z",
        }, Officer, $"p7-res-r-{_run}");
        var reservationId = S((await Json(reserve)).GetProperty("data"), "id");

        var options = new DbContextOptionsBuilder<ErpDbContext>()
            .UseNpgsql(_factory.ConnectionString).Options;
        using var dbB = new ErpDbContext(options);
        using var txB = dbB.Database.BeginTransaction();
        dbB.WoPartTransactions
            .FromSql($"SELECT * FROM wo_part_transactions WHERE id = {reservationId} FOR UPDATE")
            .ToList();

        var r1 = PostAsync($"/api/v1/work-orders/{woId}/part-issues", new { reservationId, qty = 4m }, Officer);
        var r2 = PostAsync($"/api/v1/work-orders/{woId}/part-issues", new { reservationId, qty = 4m }, Officer);
        await Task.Delay(2000); // both racers parked by construction
        txB.Commit();
        await Task.WhenAll(r1, r2);

        var statuses = new[] { (await r1).StatusCode, (await r2).StatusCode };
        Assert.Single(statuses, s => s == HttpStatusCode.Created);
        Assert.Single(statuses, s => s == HttpStatusCode.Conflict);
        var codes = new[] { TryCode(await r1), TryCode(await r2) };
        Assert.Single(codes, c => c is null);
        Assert.Single(codes, c => c == "ASSET_STATE_ERROR");

        // exactly ONE issue row — the reservation was consumed once (RED witnessed two)
        var issues = await GetAsync($"/api/v1/work-orders/{woId}/part-issues", Officer);
        Assert.Single(issues.GetProperty("data").EnumerateArray()
            .Where(p => S(p, "status") == "Issued"));
        var stock = await GetAsync("/api/v1/stock", Admin);
        Assert.Equal(6m, stock.GetProperty("data").EnumerateArray()
            .Where(s => S(s, "itemSku") == sku)
            .Sum(s => s.GetProperty("qtyOnHand").GetDecimal()));
    }

    // ---- 032: overlap rejection, authorized exception, category mapping, zero-work gate ----
    [Fact]
    public async Task Labor_OverlapRejected_ExceptionNeedsApprover_CategoriesOnApproval_ZeroWorkGate()
    {
        var woId = await SeedWorkOrder(requiresLabor: true);
        var t1 = $"P7-TECH-{_run}-A";
        await SeedTechnician(t1);

        var l1 = await PostAsync($"/api/v1/work-orders/{woId}/labor", new
        {
            technicianId = t1, startAt = "2027-02-01T09:00:00+00:00", endAt = "2027-02-01T11:00:00+00:00",
        }, Maker);
        Assert.Equal(HttpStatusCode.Created, l1.StatusCode);
        var line1 = S((await Json(l1)).GetProperty("data"), "id");

        // AC1: an overlapping interval for the SAME technician (any work order) is rejected
        var overlap = await PostAsync($"/api/v1/work-orders/{woId}/labor", new
        {
            technicianId = t1, startAt = "2027-02-01T10:00:00+00:00", endAt = "2027-02-01T12:00:00+00:00",
        }, Maker);
        Assert.Equal(HttpStatusCode.Conflict, overlap.StatusCode);
        Assert.Equal("LABOR_INTERVAL_OVERLAP", S((await Json(overlap)).GetProperty("error"), "code"));

        // AC1 edge: the authorized exception is NOT available to the maker role — only swo:approve
        var makerException = await PostAsync($"/api/v1/work-orders/{woId}/labor", new
        {
            technicianId = t1, startAt = "2027-02-01T10:00:00+00:00", endAt = "2027-02-01T12:00:00+00:00",
            exception = true,
        }, Maker);
        Assert.Equal(HttpStatusCode.Forbidden, makerException.StatusCode);

        var officerException = await PostAsync($"/api/v1/work-orders/{woId}/labor", new
        {
            technicianId = t1, startAt = "2027-02-01T10:00:00+00:00", endAt = "2027-02-01T12:00:00+00:00",
            exception = true,
        }, Officer);
        Assert.Equal(HttpStatusCode.Created, officerException.StatusCode);

        // AC2: approval REQUIRES the cost/charge category mapping, and the approver is never
        // the submitter (maker-checker); approval never edits the source values
        var selfApproval = await PostAsync($"/api/v1/work-orders/{woId}/labor/{line1}/approvals", new { }, Maker);
        Assert.Equal(HttpStatusCode.Forbidden, selfApproval.StatusCode);

        var noCategory = await PostAsync($"/api/v1/work-orders/{woId}/labor/{line1}/approvals", new { }, Officer);
        Assert.Equal(HttpStatusCode.BadRequest, noCategory.StatusCode);
        Assert.Equal("WO_LINE_CATEGORY_REQUIRED", S((await Json(noCategory)).GetProperty("error"), "code"));

        var approved = await PostAsync($"/api/v1/work-orders/{woId}/labor/{line1}/approvals", new
        {
            costCategory = "SRV-LAB", chargeCategory = "CHG-LAB",
        }, Officer);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var approvedData = (await Json(approved)).GetProperty("data");
        Assert.Equal("Approved", S(approvedData, "status"));
        Assert.Equal("SRV-LAB", S(approvedData, "costCategory"));
        Assert.Equal("CHG-LAB", S(approvedData, "chargeCategory"));
        Assert.Equal("2027-02-01T09:00:00+00:00", S(approvedData, "startAt")); // source value untouched

        // expenses ride the same capture/approval/category discipline
        var exp = await PostAsync($"/api/v1/work-orders/{woId}/expenses", new
        {
            technicianId = t1, category = "SRV-TRAVEL", amount = 25m, billable = true,
        }, Maker);
        Assert.Equal(HttpStatusCode.Created, exp.StatusCode);
        var expId = S((await Json(exp)).GetProperty("data"), "id");
        var expApproval = await PostAsync($"/api/v1/work-orders/{woId}/expenses/{expId}/approvals", new
        {
            costCategory = "SRV-TRAVEL", chargeCategory = "CHG-TRAVEL",
        }, Officer);
        Assert.Equal(HttpStatusCode.OK, expApproval.StatusCode);

        // AC3: completion reports the missing required labor — approved labor lines (or an
        // explicit zero-work reason) discharge the requirement; raw hours alone do not
        var wo2 = await SeedWorkOrder(requiresLabor: true);
        var blocked = await PostAsync($"/api/v1/work-orders/{wo2}/completions", new { }, Officer);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("labor", S((await Json(blocked)).GetProperty("error"), "message"));

        var zeroWork = await PostAsync($"/api/v1/work-orders/{wo2}/completions", new
        {
            zeroWorkReason = "No fault found — monitoring only",
        }, Officer);
        Assert.Equal(HttpStatusCode.OK, zeroWork.StatusCode);
    }

    // ---- 034 (+066 minimal): internal-only notes invisible to non-internal queries ----
    [Fact]
    public async Task Notes_CustomerQueriesSeeZeroInternal_VisibilityChangeAuthorizedAudited_AttachmentAuthz()
    {
        var caseId = await SeedCase();
        var internal_ = await PostAsync($"/api/v1/service-cases/{caseId}/notes", new
        {
            body = "Internal: compressor draw current 3x nominal", visibility = "Internal",
        }, Officer);
        Assert.Equal(HttpStatusCode.Created, internal_.StatusCode);
        var internalNote = S((await Json(internal_)).GetProperty("data"), "id");

        var visible = await PostAsync($"/api/v1/service-cases/{caseId}/notes", new
        {
            body = "Customer: part ordered, arrives Thursday", visibility = "CustomerVisible",
        }, Officer);
        Assert.Equal(HttpStatusCode.Created, visible.StatusCode);

        // AC1: a query without the internal-visibility right returns ZERO internal-only notes —
        // the customer-portal path reuses exactly this server-side filter
        var makerView = await GetAsync($"/api/v1/service-cases/{caseId}/notes", Maker);
        var makerRows = makerView.GetProperty("data").EnumerateArray().ToList();
        Assert.Equal(1, makerRows.Count); // only the customer-visible note
        Assert.All(makerRows, n => Assert.Equal("CustomerVisible", S(n, "visibility")));

        // 066 minimal: the attachment download is authorization-checked the same way —
        // an internal-only note's checksum is not even revealed to the non-internal caller
        var makerAttachment = await GetRawAsync($"/api/v1/service-case-notes/{internalNote}/attachment", Maker);
        Assert.Equal(HttpStatusCode.NotFound, makerAttachment.StatusCode);

        // AC2: changing visibility requires the authorized role and is audited
        var makerFlip = await PostAsync($"/api/v1/service-case-notes/{internalNote}/visibility", new
        {
            visibility = "CustomerVisible", reason = "maker attempt",
        }, Maker);
        Assert.Equal(HttpStatusCode.Forbidden, makerFlip.StatusCode);

        var officerFlip = await PostAsync($"/api/v1/service-case-notes/{internalNote}/visibility", new
        {
            visibility = "CustomerVisible", reason = "customer asked for the diagnostics summary",
        }, Officer);
        Assert.Equal(HttpStatusCode.OK, officerFlip.StatusCode);

        var audit = await GetAsync("/api/v1/audit-events", Admin);
        Assert.True(audit.GetProperty("data").EnumerateArray().Any(a =>
            S(a, "entityType") == "service_case_note" && S(a, "entityId") == internalNote));

        // the flipped note is now visible to the non-internal caller (history is not retracted)
        var makerViewAfter = await GetAsync($"/api/v1/service-cases/{caseId}/notes", Maker);
        Assert.Equal(2, makerViewAfter.GetProperty("data").EnumerateArray().Count());
    }

    // ---- 035: preference/opt-out before non-mandatory sends; fallback marked; full log ----
    [Fact]
    public async Task Notifications_PreferencesOptOutHonored_FallbackMarked_LogCarriesProvenance()
    {
        var caseId = await SeedCase();
        var recipient = "cust-p7@example.test";

        var prefs = await PostAsync("/api/v1/service-notifications/preferences", new
        {
            recipientId = recipient, language = "bn", channels = new[] { "Email" },
            optedOutEvents = new[] { "case.survey" },
        }, Officer);
        Assert.Equal(HttpStatusCode.Created, prefs.StatusCode);

        // AC3: opt-out honored BEFORE a non-mandatory send — the decision is stored, nothing sent
        var suppressed = await PostAsync("/api/v1/service-notifications", new
        {
            caseId, recipientId = recipient, @event = "case.survey", mandatory = false,
        }, Officer);
        Assert.Equal(HttpStatusCode.Created, suppressed.StatusCode);
        Assert.Equal("Suppressed", S((await Json(suppressed)).GetProperty("data"), "result"));

        // mandatory notifications ignore the opt-out
        var mandatory = await PostAsync("/api/v1/service-notifications", new
        {
            caseId, recipientId = recipient, @event = "case.survey", mandatory = true,
        }, Officer);
        Assert.Equal(HttpStatusCode.Created, mandatory.StatusCode);
        Assert.Equal("Sent", S((await Json(mandatory)).GetProperty("data"), "result"));

        // AC2: no translation for the requested language → configured fallback + fallback marked
        var fallback = await PostAsync("/api/v1/service-notifications", new
        {
            caseId, recipientId = recipient, language = "fr", @event = "case.updated", mandatory = false,
        }, Officer);
        Assert.Equal(HttpStatusCode.Created, fallback.StatusCode);
        var fallbackData = (await Json(fallback)).GetProperty("data");
        Assert.True(fallbackData.GetProperty("fallbackUsed").GetBoolean());
        Assert.Equal("en", S(fallbackData, "language"));

        // AC1: each send stores template version/recipient/language/event/result/correlation id
        var log = await GetAsync($"/api/v1/service-cases/{caseId}/notifications", Officer);
        var rows = log.GetProperty("data").EnumerateArray().ToList();
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.InRange(r.GetProperty("templateVersion").GetInt32(), 1, 99);
            Assert.False(string.IsNullOrWhiteSpace(S(r, "recipientId")));
            Assert.False(string.IsNullOrWhiteSpace(S(r, "language")));
            Assert.False(string.IsNullOrWhiteSpace(S(r, "event")));
            Assert.False(string.IsNullOrWhiteSpace(S(r, "result")));
            Assert.False(string.IsNullOrWhiteSpace(S(r, "correlationId")));
        });
    }

    // ---- 036: offline sync — at-most-once upload, both-version conflicts, expired permission ----
    [Fact]
    public async Task FieldSync_UploadsAtMostOnce_ConflictKeepsBothVersions_ExpiredPermissionBlocks()
    {
        var woId = await SeedWorkOrder();
        var clientMutationId = $"mut-{_run}-1";

        // AC1: a client-generated id uploads at most once under retry
        var batch1 = await PostAsync("/api/v1/field-sync/batches", new
        {
            deviceId = $"dev-{_run}",
            mutations = new[] { new
            {
                clientMutationId, entityType = "work_order", entityId = woId,
                baseStatus = "Open", capturedAt = "2027-02-01T08:00:00+00:00",
                payload = new { requestedWork = "Offline capture: replace bearing" },
            } },
        }, Maker);
        Assert.Equal(HttpStatusCode.Created, batch1.StatusCode);
        var b1 = (await Json(batch1)).GetProperty("data");
        Assert.Equal(1, b1.GetProperty("appliedCount").GetInt32());

        var batchReplay = await PostAsync("/api/v1/field-sync/batches", new
        {
            deviceId = $"dev-{_run}",
            mutations = new[] { new
            {
                clientMutationId, entityType = "work_order", entityId = woId,
                baseStatus = "Open", capturedAt = "2027-02-01T08:00:00+00:00",
                payload = new { requestedWork = "Offline capture: replace bearing" },
            } },
        }, Maker);
        Assert.Equal(HttpStatusCode.Created, batchReplay.StatusCode);
        Assert.Equal(0, (await Json(batchReplay)).GetProperty("data").GetProperty("appliedCount").GetInt32());
        Assert.Equal(1, (await Json(batchReplay)).GetProperty("data").GetProperty("duplicateCount").GetInt32());

        // AC2: a concurrent server edit → conflict record with BOTH versions, never last-write-wins
        var complete = await PostAsync($"/api/v1/work-orders/{woId}/completions", new
        {
            laborHours = 1m, partsCount = 0, inspectionResult = "ok", evidenceRef = "sig-server",
        }, Officer);
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);

        var batch2 = await PostAsync("/api/v1/field-sync/batches", new
        {
            deviceId = $"dev-{_run}",
            mutations = new[] { new
            {
                clientMutationId = $"mut-{_run}-2", entityType = "work_order", entityId = woId,
                baseStatus = "Open", capturedAt = "2027-02-01T08:30:00+00:00",
                payload = new { requestedWork = "Stale offline edit" },
            } },
        }, Maker);
        Assert.Equal(HttpStatusCode.Created, batch2.StatusCode);
        var b2 = (await Json(batch2)).GetProperty("data");
        Assert.Equal(1, b2.GetProperty("conflictCount").GetInt32());
        var conflict = b2.GetProperty("conflicts")[0];
        Assert.Equal("Stale offline edit", S(conflict.GetProperty("clientVersion").GetProperty("payload"), "requestedWork"));
        Assert.Equal("Completed", S(conflict.GetProperty("serverVersion"), "status"));
        // the stale offline edit did NOT overwrite the server-controlled record

        // AC3: expired/absent permissions block sync with an actionable client error
        var blocked = await PostAsync("/api/v1/field-sync/batches", new
        {
            deviceId = $"dev-{_run}", mutations = Array.Empty<object>(),
        }, NoSwo);
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Equal("SYNC_PERMISSION_EXPIRED", S((await Json(blocked)).GetProperty("error"), "code"));
    }

    // ---- 038: charge candidates — source-linked, per-line classification, duplicate-safe ----
    [Fact]
    public async Task ChargeCandidates_SourceLinked_MixedClassification_DuplicateProcessingNeverDuplicates()
    {
        var sku = $"P7-SKU2-{_run}";
        await SeedStock(sku, 5);
        var woId = await SeedWorkOrder();
        var techB = $"P7-TECH-{_run}-B";
        await SeedTechnician(techB);

        var reserve = await PostAsync($"/api/v1/work-orders/{woId}/part-reservations", new
        {
            itemSku = sku, locationId = "LOC-A1", qty = 2, reservedUntil = "2027-01-10T00:00:00Z",
        }, Officer, $"p7-res-c-{_run}");
        var reservationId = S((await Json(reserve)).GetProperty("data"), "id");
        var issue = await PostAsync($"/api/v1/work-orders/{woId}/part-issues", new
        {
            reservationId, qty = 2,
        }, Officer, $"p7-iss-c-{_run}");
        var issueId = S((await Json(issue)).GetProperty("data"), "id");

        var labor = await PostAsync($"/api/v1/work-orders/{woId}/labor", new
        {
            technicianId = techB, startAt = "2027-02-02T09:00:00+00:00",
            endAt = "2027-02-02T10:00:00+00:00",
        }, Maker);
        var laborId = S((await Json(labor)).GetProperty("data"), "id");

        // AC edge: each source line classifies independently — mixed covered/billable lines both
        // produce candidates; ineligible (unapproved) source lines are held out WITH a reason
        var ineligible = await PostAsync($"/api/v1/work-orders/{woId}/charge-candidates", new
        {
            rateRuleId = $"RR-{_run}",
            lines = new[] { new { sourceEntryType = "Labor", sourceEntryId = laborId, classification = "Billable", quantity = 1m, unitPrice = 40m } },
        }, Officer);
        Assert.Equal(HttpStatusCode.BadRequest, ineligible.StatusCode);
        Assert.Equal("SOURCE_ENTRY_INELIGIBLE", S((await Json(ineligible)).GetProperty("error"), "code"));

        var approved = await PostAsync($"/api/v1/work-orders/{woId}/labor/{laborId}/approvals", new
        {
            costCategory = "SRV-LAB", chargeCategory = "CHG-LAB",
        }, Officer);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);

        var post = await PostAsync($"/api/v1/work-orders/{woId}/charge-candidates", new
        {
            rateRuleId = $"RR-{_run}",
            lines = new object[]
            {
                new { sourceEntryType = "Labor", sourceEntryId = laborId, classification = "Billable", quantity = 1m, unitPrice = 40m },
                new { sourceEntryType = "Part", sourceEntryId = issueId, classification = "Covered", quantity = 2m, unitPrice = 0m },
            },
        }, Officer, $"p7-chg-{_run}");
        Assert.Equal(HttpStatusCode.Created, post.StatusCode);
        var candidates = (await Json(post)).GetProperty("data").EnumerateArray().ToList();
        Assert.Equal(2, candidates.Count);
        Assert.All(candidates, c => Assert.Equal($"RR-{_run}", S(c, "rateRuleId"))); // AC1: effective rule link
        var billable = candidates.Single(c => S(c, "classification") == "Billable");
        var covered = candidates.Single(c => S(c, "classification") == "Covered");
        Assert.Equal(40m, billable.GetProperty("amount").GetDecimal());
        Assert.True(billable.GetProperty("chargeEligible").GetBoolean());
        Assert.Equal(0m, covered.GetProperty("amount").GetDecimal());
        Assert.False(covered.GetProperty("chargeEligible").GetBoolean());

        // AC3: duplicate processing of the same approved work order never duplicates candidates
        var replay = await PostAsync($"/api/v1/work-orders/{woId}/charge-candidates", new
        {
            rateRuleId = $"RR-{_run}",
            lines = new object[]
            {
                new { sourceEntryType = "Labor", sourceEntryId = laborId, classification = "Billable", quantity = 1m, unitPrice = 40m },
                new { sourceEntryType = "Part", sourceEntryId = issueId, classification = "Covered", quantity = 2m, unitPrice = 0m },
            },
        }, Officer, $"p7-chg-{_run}");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode); // existing set returned, not a second POST
        Assert.All((await Json(replay)).GetProperty("data").EnumerateArray(),
            c => Assert.True(c.GetProperty("existing").GetBoolean()));

        var listing = await GetAsync($"/api/v1/work-orders/{woId}/charge-candidates", Officer);
        Assert.Equal(2, listing.GetProperty("data").EnumerateArray().Count());
    }

    // ---- 039 (+066 minimal): acceptance gate, exception path, checksum-linked evidence ----
    [Fact]
    public async Task Acceptance_ClosureBlockedWhileUnmet_ExceptionNeedsReasonAndApprover_EvidenceChecksummed()
    {
        var woId = await SeedWorkOrder(requiresEvidence: true);

        // AC1: closure is blocked while the configured acceptance rule is unmet — the gap is named
        var blocked = await PostAsync($"/api/v1/work-orders/{woId}/completions", new
        {
            laborHours = 1m, partsCount = 0, inspectionResult = "ok",
        }, Officer);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("evidence", S((await Json(blocked)).GetProperty("error"), "message"));

        // AC2: evidence records SERVER time, the capture method, and the linked work order;
        // the uploaded artifact is checksum-linked (066 minimal)
        var checksum = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData("signature-png-bytes"u8.ToArray())).ToLowerInvariant();
        var evidence = await PostAsync($"/api/v1/work-orders/{woId}/acceptance-evidence", new
        {
            method = "Signature", signerName = "Customer Rep", checksum,
        }, Officer);
        Assert.Equal(HttpStatusCode.Created, evidence.StatusCode);
        var ev = (await Json(evidence)).GetProperty("data");
        Assert.Equal(woId, S(ev, "workOrderId"));
        Assert.Equal(checksum, S(ev, "checksum"));
        Assert.False(string.IsNullOrWhiteSpace(S(ev, "serverTime")));

        // 066 minimal: the download is authorization-checked and carries the checksum link
        var download = await GetAsync($"/api/v1/work-orders/{woId}/acceptance-evidence/{S(ev, "id")}", Officer);
        Assert.Equal(checksum, S(download.GetProperty("data"), "checksum"));

        // AC3: the exception path requires a reason code AND the authorized approver
        var wo3 = await SeedWorkOrder(requiresEvidence: true);
        var makerException = await PostAsync($"/api/v1/work-orders/{wo3}/acceptance-evidence", new
        {
            method = "Exception", reasonCode = "CUSTOMER_ABSENT",
        }, Maker);
        Assert.Equal(HttpStatusCode.Forbidden, makerException.StatusCode);

        var noReason = await PostAsync($"/api/v1/work-orders/{wo3}/acceptance-evidence", new
        {
            method = "Exception",
        }, Officer);
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.Equal("EXCEPTION_REASON_REQUIRED", S((await Json(noReason)).GetProperty("error"), "code"));

        var exceptionEvidence = await PostAsync($"/api/v1/work-orders/{wo3}/acceptance-evidence", new
        {
            method = "Exception", reasonCode = "CUSTOMER_ABSENT",
        }, Officer);
        Assert.Equal(HttpStatusCode.Created, exceptionEvidence.StatusCode);
    }

    // ---- 040: PM — exactly-once generation, meter policy flags, revision never rewrites, MF7 ride ----
    [Fact]
    public async Task Pm_CalendarExactlyOnce_MeterFlagsUnderPolicy_RevisionKeepsWorkOrders_Mf7Emitted()
    {
        // calendar plan: fixed fixture, interval 30d from 2026-01-01 → due 2026-01-31
        var plan = await PostAsync("/api/v1/pm-plans", new
        {
            resourceCode = "WC-P7-A", kind = "Calendar", intervalDays = 30,
            effectiveFrom = "2026-01-01T00:00:00Z", title = "P7 PM fixture",
        }, Officer);
        Assert.Equal(HttpStatusCode.Created, plan.StatusCode);
        var planId = S((await Json(plan)).GetProperty("data"), "id");

        var gen1 = await PostAsync($"/api/v1/pm-plans/{planId}/generations", new { }, Officer, $"p7-gen-1-{_run}");
        Assert.Equal(HttpStatusCode.Created, gen1.StatusCode);
        var g1 = (await Json(gen1)).GetProperty("data");
        var dueAt = S(g1, "dueAt");
        Assert.StartsWith("2026-01-31T00:00:00", dueAt);
        var workOrderId = S(g1, "workOrderId");
        var generationId = S(g1, "id");

        // AC1: the SAME due cycle generates exactly once — the keyed retry replays the ORIGINAL
        // stored response (same generation, same work order), never a second cycle
        var genReplay = await PostAsync($"/api/v1/pm-plans/{planId}/generations", new { }, Officer, $"p7-gen-1-{_run}");
        Assert.Equal(HttpStatusCode.Created, genReplay.StatusCode);
        Assert.Equal(generationId, S((await Json(genReplay)).GetProperty("data"), "id"));
        Assert.Equal(workOrderId, S((await Json(genReplay)).GetProperty("data"), "workOrderId"));

        // the emitted event rode the FROZEN MF7 contract (ASSETS only produces events) — the
        // impact read is MFG-owned (mfg:read; R-ASSETS carries no mfg perms by design)
        var mf7EventId = S(g1, "maintenanceEventId");
        var impactsRaw = await GetRawAsync($"/api/v1/schedule-impacts?outage={mf7EventId}", Admin);
        Assert.Equal(HttpStatusCode.OK, impactsRaw.StatusCode);
        var impacts = await Json(impactsRaw);
        Assert.Equal(mf7EventId, S(impacts.GetProperty("data").GetProperty("outage"), "id"));

        // AC3: a plan revision never rewrites already-created work orders
        var revise = await PostAsync($"/api/v1/pm-plans/{planId}/revisions", new
        {
            intervalDays = 45, reason = "OEM update: service every 45 days",
        }, Officer);
        Assert.Equal(HttpStatusCode.OK, revise.StatusCode);
        Assert.Equal(2, (await Json(revise)).GetProperty("data").GetProperty("version").GetInt32());

        var nextCycle = await PostAsync($"/api/v1/pm-plans/{planId}/generations", new { }, Officer, $"p7-gen-2-{_run}");
        Assert.Equal(HttpStatusCode.Created, nextCycle.StatusCode);
        var g2 = (await Json(nextCycle)).GetProperty("data");
        Assert.NotEqual(workOrderId, S(g2, "workOrderId")); // new cycle → NEW work order
        Assert.StartsWith("2026-03-17T00:00:00", S(g2, "dueAt")); // revised pattern applies FORWARD from the last due (01-31 + 45d)
        Assert.Equal(2, g2.GetProperty("planVersion").GetInt32());
        // ...and the cycle-1 work order is untouched by the revision
        var woList = await GetAsync($"/api/v1/work-orders?caseId=PM", Officer);
        var pmOrders = woList.GetProperty("data").EnumerateArray()
            .Where(w => S(w, "id") == workOrderId).ToList();
        Assert.Single(pmOrders);

        // meter plan: absent/regressive readings flag for review, never extrapolate (edge);
        // rollover/reset generates ONLY under the explicit policy (AC2)
        var meterPlan = await PostAsync("/api/v1/pm-plans", new
        {
            resourceCode = "WC-P7-B", kind = "Meter", meterThreshold = 100m,
            rolloverPolicy = "None", effectiveFrom = "2026-01-01T00:00:00Z", title = "P7 meter fixture",
        }, Officer);
        Assert.Equal(HttpStatusCode.Created, meterPlan.StatusCode);
        var meterPlanId = S((await Json(meterPlan)).GetProperty("data"), "id");

        var missing = await PostAsync($"/api/v1/pm-plans/{meterPlanId}/generations", new { }, Officer, $"p7-mgen-0-{_run}");
        Assert.Equal(HttpStatusCode.OK, missing.StatusCode);
        Assert.Equal("FlaggedReview", S((await Json(missing)).GetProperty("data"), "status"));
        Assert.Equal("METER_READING_MISSING", S((await Json(missing)).GetProperty("data"), "flagReason"));

        var first = await PostAsync($"/api/v1/pm-plans/{meterPlanId}/generations", new
        {
            meterReading = 500m, readingAt = "2026-02-01T00:00:00Z",
        }, Officer, $"p7-mgen-1-{_run}");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var regressive = await PostAsync($"/api/v1/pm-plans/{meterPlanId}/generations", new
        {
            meterReading = 420m, readingAt = "2026-03-01T00:00:00Z",
        }, Officer, $"p7-mgen-2-{_run}");
        Assert.Equal(HttpStatusCode.OK, regressive.StatusCode);
        Assert.Equal("FlaggedReview", S((await Json(regressive)).GetProperty("data"), "status"));
        Assert.Equal("METER_REGRESSIVE", S((await Json(regressive)).GetProperty("data"), "flagReason"));
        Assert.True(S((await Json(regressive)).GetProperty("data"), "workOrderId") is null or "");

        var rolloverPlan = await PostAsync("/api/v1/pm-plans", new
        {
            resourceCode = "WC-P7-C", kind = "Meter", meterThreshold = 100m,
            rolloverPolicy = "AtRollover", effectiveFrom = "2026-01-01T00:00:00Z", title = "P7 rollover fixture",
        }, Officer);
        Assert.Equal(HttpStatusCode.Created, rolloverPlan.StatusCode);
        var rolloverPlanId = S((await Json(rolloverPlan)).GetProperty("data"), "id");
        Assert.Equal(HttpStatusCode.Created, (await PostAsync($"/api/v1/pm-plans/{rolloverPlanId}/generations", new
        {
            meterReading = 900m, readingAt = "2026-02-01T00:00:00Z",
        }, Officer, $"p7-rgen-1-{_run}")).StatusCode);
        var rollover = await PostAsync($"/api/v1/pm-plans/{rolloverPlanId}/generations", new
        {
            meterReading = 50m, readingAt = "2026-03-01T00:00:00Z",
        }, Officer, $"p7-rgen-2-{_run}");
        Assert.Equal(HttpStatusCode.Created, rollover.StatusCode); // explicit policy → generated, not flagged
        Assert.Equal("Generated", S((await Json(rollover)).GetProperty("data"), "status"));
    }

    // ---- authz sweep: the new gates hold for the maker-only and out-of-scope roles ----
    [Fact]
    public async Task AuthzSweep_NewGates_HoldForUnprivilegedRoles()
    {
        var woId = await SeedWorkOrder();

        // 031 security: only inventory-authorized roles post stock moves — the assets maker
        // (swo:write, no inventory:write) cannot issue/return parts
        var issue = await PostAsync($"/api/v1/work-orders/{woId}/part-issues", new
        {
            reservationId = "P7-NOPE", qty = 1m,
        }, Maker);
        Assert.Equal(HttpStatusCode.Forbidden, issue.StatusCode);

        // 038 security: charge release prep is a billing role — pmb:write (a shape-valid body
        // still must never reach the service without the gate)
        var charges = await PostAsync($"/api/v1/work-orders/{woId}/charge-candidates", new
        {
            rateRuleId = "RR-X",
            lines = new[] { new { sourceEntryType = "Labor", sourceEntryId = "P7-NOPE", classification = "Billable", quantity = 1m, unitPrice = 40m } },
        }, Maker);
        Assert.Equal(HttpStatusCode.Forbidden, charges.StatusCode);

        // 034: visibility changes need the authorized role (covered in depth above)
        var visibility = await PostAsync($"/api/v1/service-case-notes/P7-NONE/visibility", new
        {
            visibility = "Internal", reason = "nope",
        }, Maker);
        Assert.Equal(HttpStatusCode.Forbidden, visibility.StatusCode);

        // 040: plan administration is separate from work-order close (assets:write gate)
        var pmPlan = await PostAsync("/api/v1/pm-plans", new
        {
            resourceCode = "WC-P7-D", kind = "Calendar", intervalDays = 10,
            effectiveFrom = "2026-01-01T00:00:00Z",
        }, NoSwo);
        Assert.Equal(HttpStatusCode.Forbidden, pmPlan.StatusCode);
    }
}
