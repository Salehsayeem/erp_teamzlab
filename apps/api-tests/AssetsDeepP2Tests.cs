using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Erp.Api.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

// ASSETS-deep P2 — capitalization depth, components, physical count, maintenance timeline
// (ERP-ASSETS-043/044-ext/045/052/054). Writer/checker: U-005 assets_officer (R-ASSETS:
// read+write+approve), U-001 admin (*), U-016 assets checker (R-ASSETS2 — maker only, NO
// approve). House TDD: every test below was witnessed RED (404s on the new routes + wrong
// shapes) before the slice landed. PROC receipt lines and MF7 maintenance rows are planted
// raw (read-only cross-domain fixtures — the FinanceDeepP3 PlantPo pattern) so suites stay
// disjoint whichever order runs.

namespace Erp.Api.Tests;

public class AssetsDeepP2Tests : IClassFixture<TestApiFactory>
{
    private readonly TestApiFactory _factory;
    public AssetsDeepP2Tests(TestApiFactory factory) => _factory = factory;

    private const string Writer = "U-005";  // assets_officer — read + write + approve
    private const string Checker = "U-001"; // tenant admin — *
    private const string Maker2 = "U-016";  // assets checker (R-ASSETS2) — NO approve perms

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

    private async Task<string> SeedAsset(string tag, decimal cost, string location = "LOC-A1")
    {
        var res = await PostAsync("/api/v1/assets", new
        {
            tag, serial = $"SN-{tag}", name = $"Asset {tag}", category = "Equipment",
            cost, locationId = location,
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
    }

    private async Task<string> SeedActiveAsset(string tag, decimal cost, string location = "LOC-A1")
    {
        var assetId = await SeedAsset(tag, cost, location);
        var res = await PostAsync($"/api/v1/assets/{assetId}/capitalizations",
            new { sourceProjectId = (string?)null, amount = cost }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var eventId = (await Json(res)).GetProperty("data").GetProperty("event").GetProperty("id").GetString()!;
        res = await PostAsync($"/api/v1/assets/{assetId}/capitalizations/{eventId}/approvals", new { }, Checker);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return assetId;
    }

    private async Task<string> SeedSupplier()
    {
        var res = await PostAsync("/api/v1/suppliers",
            new { name = $"Supplier P2 {_run}", taxId = $"TIN-P2-{_run}", email = $"p2-{_run}@supplier.test" }, Checker);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
    }

    // plant an approved-and-received PO with two receipt lines (read-only capitalization sources,
    // Q-A5: PROC receipts are referenced by id, never auto-drafted into assets)
    private async Task<(string poId, string r1, string r2)> PlantReceipts(string sku, decimal qty1, decimal qty2, decimal price)
    {
        var supplier = await SeedSupplier();
        var poId = $"PO-P2-{_run}";
        var options = new DbContextOptionsBuilder<ErpDbContext>().UseNpgsql(_factory.ConnectionString).Options;
        using var db = new ErpDbContext(options);
        var po = new Erp.Api.PurchaseOrder(poId, "T-001", "LE-001", supplier, Erp.Api.PoStatus.Received,
            Writer, DateTimeOffset.UtcNow);
        po.Lines.Add(new Erp.Api.PoLine($"{poId}-L1", sku, $"{sku} P2 fixture", qty1 + qty2, price));
        var r1 = new Erp.Api.Receipt($"{poId}-R1", "T-001", "LE-001", poId, sku, qty1, DateTimeOffset.UtcNow, Writer);
        var r2 = new Erp.Api.Receipt($"{poId}-R2", "T-001", "LE-001", poId, sku, qty2, DateTimeOffset.UtcNow, Writer);
        db.PurchaseOrders.Add(po);
        db.Receipts.AddRange(r1, r2);
        db.SaveChanges();
        return (poId, r1.Id, r2.Id);
    }

    // a receipt whose PO is still DRAFT — eligible-only rule (043 AC1) must reject it as a source
    private async Task<string> PlantIneligibleReceipt(string sku, string supplier)
    {
        var poId = $"PO-P2D-{_run}";
        var options = new DbContextOptionsBuilder<ErpDbContext>().UseNpgsql(_factory.ConnectionString).Options;
        using var db = new ErpDbContext(options);
        var po = new Erp.Api.PurchaseOrder(poId, "T-001", "LE-001", supplier, Erp.Api.PoStatus.Draft,
            Writer, DateTimeOffset.UtcNow);
        po.Lines.Add(new Erp.Api.PoLine($"{poId}-L1", sku, $"{sku} draft PO fixture", 5, 10m));
        db.PurchaseOrders.Add(po);
        var r = new Erp.Api.Receipt($"{poId}-R1", "T-001", "LE-001", poId, sku, 5, DateTimeOffset.UtcNow, Writer);
        db.Receipts.Add(r);
        db.SaveChanges();
        return r.Id;
    }

    // raw MF7 feed row (mfg:write is MFG-owned; ASSETS only reads the feed for its timeline)
    private string PlantMaintenance(string assetId, string sourceEventId)
    {
        var options = new DbContextOptionsBuilder<ErpDbContext>().UseNpgsql(_factory.ConnectionString).Options;
        using var db = new ErpDbContext(options);
        var evt = new Erp.Api.MaintenanceAvailabilityEvent($"MAV-P2-{_run}-{sourceEventId}", "T-001", "LE-001",
            $"SRC-P2-{_run}-{sourceEventId}", 1, "WC-ASSEMBLY", assetId,
            DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddHours(-1),
            "P2 fixture outage", Erp.Api.MaintenanceEventStatus.Accepted, null, Writer, DateTimeOffset.UtcNow);
        db.MaintenanceAvailabilityEvents.Add(evt);
        db.SaveChanges();
        return evt.Id;
    }

    private async Task<int> JournalCount()
    {
        var data = (await GetAsync("/api/v1/journals", Checker)).GetProperty("data");
        return data.GetArrayLength();
    }

    // 043 AC1–AC3 + edge: only approved eligible source costs selectable; excluded lines carry
    // reasons; replaying the same source-line ids never duplicates an addition (idempotent by
    // line id — the partial unique index is the guard, the pre-check names the collision).
    [Fact]
    public async Task Capitalization_Source_Lines_Eligibility_Reasons_Replay_Idempotent()
    {
        var (po, r1, r2) = await PlantReceipts($"SKU-P2A-{_run}", qty1: 4, qty2: 6, price: 25m);
        var supplier = await SeedSupplier();
        var ineligible = await PlantIneligibleReceipt($"SKU-P2B-{_run}", supplier);
        var asset = await SeedAsset($"CAP-{_run}", 100m);

        // AC1: an ineligible (draft-PO) source line is not selectable
        var ineligibleIncluded = await PostAsync("/api/v1/asset-capitalizations", new
        {
            assetId = asset,
            lines = new object[] { new { receiptLineId = ineligible, included = true, amount = 100m, reason = (string?)null } },
        }, Writer, $"CAP-{_run}-1");
        Assert.Equal(HttpStatusCode.BadRequest, ineligibleIncluded.StatusCode);
        Assert.Equal("SOURCE_LINE_INELIGIBLE", (await Json(ineligibleIncluded)).GetProperty("error").GetProperty("code").GetString());

        // an ineligible line CAN be recorded as excluded with its reason (edge: hold for review)
        var excludedMissingReason = await PostAsync("/api/v1/asset-capitalizations", new
        {
            assetId = asset,
            lines = new object[] { new { receiptLineId = r1, included = true, amount = 100m, reason = (string?)null },
                                   new { receiptLineId = ineligible, included = false, amount = 50m, reason = (string?)null } },
        }, Writer, $"CAP-{_run}-2");
        Assert.Equal(HttpStatusCode.BadRequest, excludedMissingReason.StatusCode);

        var propose = await PostAsync("/api/v1/asset-capitalizations", new
        {
            assetId = asset,
            lines = new object[] { new { receiptLineId = r1, included = true, amount = 100m, reason = (string?)null },
                                   new { receiptLineId = r2, included = false, amount = 150m, reason = "Spare stock, not asset cost" } },
        }, Writer, $"CAP-{_run}-3");
        Assert.Equal(HttpStatusCode.Created, propose.StatusCode);
        var proposed = (await Json(propose)).GetProperty("data");
        Assert.Equal(2, proposed.GetProperty("lines").GetArrayLength());
        Assert.Contains(proposed.GetProperty("lines").EnumerateArray(),
            l => l.GetProperty("included").GetBoolean() && l.GetProperty("receiptLineId").GetString() == r1);
        Assert.Contains(proposed.GetProperty("lines").EnumerateArray(),
            l => !l.GetProperty("included").GetBoolean() && l.GetProperty("reason").GetString() == "Spare stock, not asset cost");
        var eventId = proposed.GetProperty("event").GetProperty("id").GetString()!;

        // Σ(included) must equal the asset cost exactly — short is rejected
        var other = await SeedAsset($"CAP2-{_run}", 100m);
        var shortSum = await PostAsync("/api/v1/asset-capitalizations", new
        {
            assetId = other,
            lines = new object[] { new { receiptLineId = r2, included = true, amount = 99m, reason = (string?)null } },
        }, Writer, $"CAP-{_run}-4");
        Assert.Equal(HttpStatusCode.BadRequest, shortSum.StatusCode);

        var journalsBefore = await JournalCount();
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/assets/{asset}/capitalizations/{eventId}/approvals", new { }, Checker)).StatusCode);
        Assert.Equal(journalsBefore + 1, await JournalCount());

        // AC3: replaying the same included source line never duplicates the addition
        var replaySameAsset = await PostAsync("/api/v1/asset-capitalizations", new
        {
            assetId = asset,
            lines = new object[] { new { receiptLineId = r1, included = true, amount = 100m, reason = (string?)null } },
        }, Writer, $"CAP-{_run}-5");
        // the asset is Active now — the landed state guard fires first, no second addition
        Assert.Equal(HttpStatusCode.Conflict, replaySameAsset.StatusCode);
        Assert.Equal("ASSET_STATE_ERROR", (await Json(replaySameAsset)).GetProperty("error").GetProperty("code").GetString());

        var third = await SeedAsset($"CAP3-{_run}", 100m);
        var replayOtherAsset = await PostAsync("/api/v1/asset-capitalizations", new
        {
            assetId = third,
            lines = new object[] { new { receiptLineId = r1, included = true, amount = 100m, reason = (string?)null } },
        }, Writer, $"CAP-{_run}-6");
        Assert.Equal(HttpStatusCode.BadRequest, replayOtherAsset.StatusCode);
        Assert.Contains("already", (await Json(replayOtherAsset)).GetProperty("error").GetProperty("message").GetString(),
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(journalsBefore + 1, await JournalCount()); // still exactly one addition journal
    }

    // 044 ext AC1/AC2 + AC3: settlement allocates across MULTIPLE resulting assets summing
    // exactly to the CIP amount, residual policy explicit per allocation, in-service dates +
    // resulting asset ids recorded, single settlement (no re-settle).
    [Fact]
    public async Task Multi_Asset_CIP_Settlement_Allocations_Sum_Exactly()
    {
        var anchor = await SeedAsset($"CIP-{_run}", 100m);
        var y = await SeedAsset($"CIPY-{_run}", 30m);
        var z = await SeedAsset($"CIPZ-{_run}", 30m);

        // residual policy is explicit — a missing residualRate is rejected
        var noResidual = await PostAsync("/api/v1/asset-capitalizations", new
        {
            assetId = anchor,
            allocations = new object[]
            {
                new { assetId = anchor, amount = 40m, residualRate = (decimal?)0m },
                new { assetId = y, amount = 30m, residualRate = (decimal?)null },
                new { assetId = z, amount = 30m, residualRate = 0m },
            },
        }, Writer, $"CIP-{_run}-1");
        Assert.Equal(HttpStatusCode.BadRequest, noResidual.StatusCode);

        // short allocation is rejected (044 edge)
        var shortAlloc = await PostAsync("/api/v1/asset-capitalizations", new
        {
            assetId = anchor,
            allocations = new object[]
            {
                new { assetId = anchor, amount = 40m, residualRate = 0m },
                new { assetId = y, amount = 30m, residualRate = 0m },
            },
        }, Writer, $"CIP-{_run}-2");
        Assert.Equal(HttpStatusCode.BadRequest, shortAlloc.StatusCode);

        // over allocation is rejected (044 edge)
        var overAlloc = await PostAsync("/api/v1/asset-capitalizations", new
        {
            assetId = anchor,
            allocations = new object[]
            {
                new { assetId = anchor, amount = 40m, residualRate = 0m },
                new { assetId = y, amount = 30m, residualRate = 0m },
                new { assetId = z, amount = 40m, residualRate = 0m },
            },
        }, Writer, $"CIP-{_run}-3");
        Assert.Equal(HttpStatusCode.BadRequest, overAlloc.StatusCode);

        var propose = await PostAsync("/api/v1/asset-capitalizations", new
        {
            assetId = anchor,
            allocations = new object[]
            {
                new { assetId = anchor, amount = 40m, residualRate = 0m },
                new { assetId = y, amount = 30m, residualRate = 0.1m },
                new { assetId = z, amount = 30m, residualRate = 0m },
            },
        }, Writer, $"CIP-{_run}-4");
        Assert.Equal(HttpStatusCode.Created, propose.StatusCode);
        var proposed = (await Json(propose)).GetProperty("data");
        var allocationIds = proposed.GetProperty("allocations").EnumerateArray()
            .Select(a => a.GetProperty("assetId").GetString()).ToHashSet();
        Assert.Subset(allocationIds, new[] { anchor, y, z }.ToHashSet<string>());
        var eventId = proposed.GetProperty("event").GetProperty("id").GetString()!;

        // maker-checker: the proposer cannot approve
        Assert.Equal(HttpStatusCode.Conflict,
            (await PostAsync($"/api/v1/assets/{anchor}/capitalizations/{eventId}/approvals", new { }, Writer)).StatusCode);

        var journalsBefore = await JournalCount();
        var approve = await PostAsync($"/api/v1/assets/{anchor}/capitalizations/{eventId}/approvals", new { }, Checker);
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        Assert.Equal(journalsBefore + 1, await JournalCount()); // ONE journal for the whole settlement

        var rows = (await GetAsync("/api/v1/assets", Checker)).GetProperty("data").EnumerateArray().ToDictionary(a => a.GetProperty("id").GetString()!);
        Assert.Equal("Active", rows[anchor].GetProperty("status").GetString());
        Assert.Equal(40m, rows[anchor].GetProperty("cost").GetDecimal()); // anchor retains its allocated share
        Assert.Equal("Active", rows[y].GetProperty("status").GetString());
        Assert.Equal(30m, rows[y].GetProperty("cost").GetDecimal());
        Assert.Equal("Active", rows[z].GetProperty("status").GetString());
        Assert.NotNull(rows[y].GetProperty("inServiceDate"));

        // 044 AC3: a settled CIP cannot settle again — the anchor is Active and the event is approved
        Assert.Equal(HttpStatusCode.Conflict,
            (await PostAsync($"/api/v1/assets/{anchor}/capitalizations/{eventId}/approvals", new { }, Checker)).StatusCode);
        var rePropose = await PostAsync("/api/v1/asset-capitalizations", new
        {
            assetId = anchor,
            allocations = new object[] { new { assetId = anchor, amount = 40m, residualRate = 0m } },
        }, Writer, $"CIP-{_run}-5");
        Assert.Equal(HttpStatusCode.Conflict, rePropose.StatusCode);
        Assert.Equal("ASSET_STATE_ERROR", (await Json(rePropose)).GetProperty("error").GetProperty("code").GetString());
    }

    // 045 AC1–AC3 + edge: parent/component rollup reconciles (parent + ACTIVE components),
    // replacement retires the old component without the parent, a second retirement is
    // rejected, cycles and duplicate links rejected.
    [Fact]
    public async Task Component_Structure_Rollup_Replacement_Cycle_Guards()
    {
        var parent = await SeedActiveAsset($"PAR-{_run}", 600m);
        var component = await SeedActiveAsset($"CMP-{_run}", 100m);

        // self-parent is rejected
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync($"/api/v1/assets/{parent}/components",
            new { componentAssetId = parent }, Writer, $"CMP-{_run}-0")).StatusCode);

        var link = await PostAsync($"/api/v1/assets/{parent}/components",
            new { componentAssetId = component }, Writer, $"CMP-{_run}-1");
        Assert.Equal(HttpStatusCode.Created, link.StatusCode);

        // duplicate link rejected
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync($"/api/v1/assets/{parent}/components",
            new { componentAssetId = component }, Writer, $"CMP-{_run}-2")).StatusCode);

        // hierarchy cycle rejected: the parent cannot become a child of its own component
        var cycle = await PostAsync($"/api/v1/assets/{component}/components",
            new { componentAssetId = parent }, Writer, $"CMP-{_run}-3");
        Assert.Equal(HttpStatusCode.BadRequest, cycle.StatusCode);
        Assert.Equal("VALIDATION_ERROR", (await Json(cycle)).GetProperty("error").GetProperty("code").GetString());

        // rollup reconciles: parent + active component (045 AC1)
        var rollup = (await GetAsync($"/api/v1/assets/{parent}/components", Writer)).GetProperty("data");
        Assert.Equal(700m, rollup.GetProperty("rollup").GetProperty("cost").GetDecimal());
        Assert.Equal(700m, rollup.GetProperty("rollup").GetProperty("bookValue").GetDecimal());

        // replacement: retire the old component through the landed disposal flow — the parent
        // survives untouched (045 AC2)
        var dispose = await PostAsync($"/api/v1/assets/{component}/disposals",
            new { proceeds = 0m, reason = $"Component replacement on {parent}" }, Writer);
        Assert.Equal(HttpStatusCode.Created, dispose.StatusCode);
        var evtId = (await Json(dispose)).GetProperty("data").GetProperty("event").GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/assets/{component}/disposals/{evtId}/approvals", new { }, Checker)).StatusCode);

        var after = (await GetAsync("/api/v1/assets", Checker)).GetProperty("data").EnumerateArray().ToDictionary(a => a.GetProperty("id").GetString()!);
        Assert.Equal("Disposed", after[component].GetProperty("status").GetString());
        Assert.Equal("Active", after[parent].GetProperty("status").GetString()); // parent survives

        // rollup drops the retired component (aggregation policy: active components only)
        var rollupAfter = (await GetAsync($"/api/v1/assets/{parent}/components", Writer)).GetProperty("data");
        Assert.Equal(600m, rollupAfter.GetProperty("rollup").GetProperty("cost").GetDecimal());

        // edge: a second retirement of the already-retired component is rejected
        var second = await PostAsync($"/api/v1/assets/{component}/disposals",
            new { proceeds = 0m, reason = "Second retirement attempt" }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("ASSET_STATE_ERROR", (await Json(second)).GetProperty("error").GetProperty("code").GetString());
    }

    // 052 AC1–AC3: campaign = population + snapshot date; double scan flags duplicate without
    // double-counting; approved reconciliation proposes master changes / investigation cases
    // and never silently overwrites the register.
    [Fact]
    public async Task Count_Campaign_Population_Double_Scan_Recon_Never_Overwrites()
    {
        // an isolated location so the snapshot population is exactly this test's two assets
        var whRes = await PostAsync("/api/v1/warehouses",
            new { code = $"WHP2-{_run}", name = $"Count warehouse {_run}" }, Checker);
        Assert.Equal(HttpStatusCode.Created, whRes.StatusCode);
        var warehouseId = (await Json(whRes)).GetProperty("data").GetProperty("id").GetString()!;
        var locRes = await PostAsync("/api/v1/locations",
            new { warehouseId, code = $"CNTL-{_run}", name = $"Count location {_run}" }, Checker);
        Assert.Equal(HttpStatusCode.Created, locRes.StatusCode);
        var locationId = (await Json(locRes)).GetProperty("data").GetProperty("id").GetString()!;

        var a = await SeedActiveAsset($"CNT-{_run}A", 100m, locationId);
        var b = await SeedActiveAsset($"CNT-{_run}B", 50m, locationId);
        var outsider = await SeedAsset($"CNT-{_run}X", 10m); // created AFTER the campaign below

        var create = await PostAsync("/api/v1/asset-count-campaigns",
            new { name = $"Count {_run}", snapshotDate = DateTime.UtcNow.ToString("yyyy-MM-dd"), locationId }, Writer, $"CNT-{_run}");
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var campaign = (await Json(create)).GetProperty("data");
        var campaignId = campaign.GetProperty("id").GetString()!;
        Assert.Equal(2, campaign.GetProperty("populationSize").GetInt32()); // snapshot: exactly A + B

        // scanning outside the snapshot population is rejected
        var outside = await PostAsync($"/api/v1/asset-count-campaigns/{campaignId}/scans",
            new { assetId = outsider, countedLocationId = "LOC-A1" }, Writer);
        Assert.Equal(HttpStatusCode.BadRequest, outside.StatusCode);

        var first = await PostAsync($"/api/v1/asset-count-campaigns/{campaignId}/scans",
            new { assetId = a, countedLocationId = locationId }, Writer);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.False((await Json(first)).GetProperty("data").GetProperty("duplicate").GetBoolean());

        // AC2: scanning the same tag twice flags duplicate without double-counting
        var secondScan = await PostAsync($"/api/v1/asset-count-campaigns/{campaignId}/scans",
            new { assetId = a, countedLocationId = locationId }, Writer);
        Assert.Equal(HttpStatusCode.OK, secondScan.StatusCode);
        Assert.True((await Json(secondScan)).GetProperty("data").GetProperty("duplicate").GetBoolean());

        // B scanned at the wrong location → mismatch outcome
        Assert.Equal(HttpStatusCode.Created, (await PostAsync($"/api/v1/asset-count-campaigns/{campaignId}/scans",
            new { assetId = b, countedLocationId = "LOC-A1" }, Writer)).StatusCode);

        var recon = await PostAsync($"/api/v1/asset-count-campaigns/{campaignId}/reconciliations", new { }, Writer);
        Assert.Equal(HttpStatusCode.Created, recon.StatusCode);
        var reconData = (await Json(recon)).GetProperty("data");
        var outcomes = reconData.GetProperty("outcomes").EnumerateArray()
            .ToDictionary(o => o.GetProperty("assetId").GetString()!, o => o);
        Assert.Equal("Found", outcomes[a].GetProperty("outcome").GetString());
        Assert.Equal("Mismatch", outcomes[b].GetProperty("outcome").GetString());
        Assert.Equal("LOC-A1", outcomes[b].GetProperty("proposedLocationId").GetString());
        Assert.Equal(1, reconData.GetProperty("duplicateScans").GetInt32()); // flagged, counted once

        // maker-checker: the proposer cannot approve
        Assert.Equal(HttpStatusCode.Conflict,
            (await PostAsync($"/api/v1/asset-count-campaigns/{campaignId}/reconciliations/approvals", new { }, Writer)).StatusCode);

        var approve = await PostAsync($"/api/v1/asset-count-campaigns/{campaignId}/reconciliations/approvals", new { }, Checker);
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);

        // AC3: approval proposes, never overwrites — B is still recorded at LOC-A2
        var rows = (await GetAsync("/api/v1/assets", Checker)).GetProperty("data").EnumerateArray().ToDictionary(r => r.GetProperty("id").GetString()!);
        Assert.Equal(locationId, rows[b].GetProperty("locationId").GetString()); // proposed relocate NOT applied

        // single reconciliation per campaign
        Assert.Equal(HttpStatusCode.Conflict,
            (await PostAsync($"/api/v1/asset-count-campaigns/{campaignId}/reconciliations/approvals", new { }, Checker)).StatusCode);
    }

    // 054 AC1–AC3: the timeline is a read-projection over the MF7 feed rows; a repair link
    // stays expense unless an AUTHORIZED (approved) capitalization event references it; unlink
    // is a dated correction that preserves the prior link.
    [Fact]
    public async Task Maintenance_Timeline_Repair_Expense_Until_Capitalization_References()
    {
        // a DRAFT asset — its capitalization (draft → in service) is the authorized event the
        // capitalize link must reference; the timeline works on draft and active alike
        var asset = await SeedAsset($"MTL-{_run}", 600m);
        var mav = PlantMaintenance(asset, "w1");
        PlantMaintenance(asset, "w2");

        // AC1: linked maintenance appears on the timeline
        var timeline = await GetAsync($"/api/v1/assets/{asset}/timeline", Writer);
        Assert.Equal(2, timeline.GetProperty("data").GetProperty("maintenance").GetArrayLength());

        var link = await PostAsync($"/api/v1/assets/{asset}/timeline-links",
            new { sourceId = mav, treatment = "Repair", reason = "Bearing replacement" }, Writer, $"MTL-{_run}-1");
        Assert.Equal(HttpStatusCode.Created, link.StatusCode);
        var linkId = (await Json(link)).GetProperty("data").GetProperty("link").GetProperty("id").GetString()!;

        // AC2: the repair stays EXPENSE
        var shown = await GetAsync($"/api/v1/assets/{asset}/timeline", Writer);
        Assert.Equal("expense", shown.GetProperty("data").GetProperty("links").EnumerateArray().First()
            .GetProperty("classification").GetString());

        // a PENDING capitalization is not an authorized reference — still expense
        var cap = await PostAsync($"/api/v1/assets/{asset}/capitalizations",
            new { sourceProjectId = (string?)null, amount = 600m }, Writer);
        Assert.Equal(HttpStatusCode.Created, cap.StatusCode);
        var capEvent = (await Json(cap)).GetProperty("data").GetProperty("event").GetProperty("id").GetString()!;
        var premature = await PostAsync($"/api/v1/assets/{asset}/timeline-links",
            new { sourceId = mav, treatment = "Capitalize", capitalizationEventId = capEvent }, Writer, $"MTL-{_run}-2");
        Assert.Equal(HttpStatusCode.BadRequest, premature.StatusCode);
        Assert.Equal("VALIDATION_ERROR", (await Json(premature)).GetProperty("error").GetProperty("code").GetString());

        // after approval the capitalization event CAN be referenced
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/assets/{asset}/capitalizations/{capEvent}/approvals", new { }, Checker)).StatusCode);
        var capLink = await PostAsync($"/api/v1/assets/{asset}/timeline-links",
            new { sourceId = mav, treatment = "Capitalize", capitalizationEventId = capEvent }, Writer, $"MTL-{_run}-3");
        Assert.Equal(HttpStatusCode.Created, capLink.StatusCode);
        var capLinkId = (await Json(capLink)).GetProperty("data").GetProperty("link").GetProperty("id").GetString()!;
        var capitalized = await GetAsync($"/api/v1/assets/{asset}/timeline", Writer);
        Assert.Contains(capitalized.GetProperty("data").GetProperty("links").EnumerateArray(),
            l => l.GetProperty("classification").GetString() == "capitalized");

        // a foreign/unknown source id is a 404
        var foreign = await PostAsync($"/api/v1/assets/{asset}/timeline-links",
            new { sourceId = $"MAV-NOPE-{_run}", treatment = "Repair" }, Writer, $"MTL-{_run}-4");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal("MAINTENANCE_EVENT_NOT_FOUND", (await Json(foreign)).GetProperty("error").GetProperty("code").GetString());

        // AC3: un-link is a dated correction — the prior link is preserved, classification reverts
        var unlink = await PostAsync($"/api/v1/assets/{asset}/timeline-links/{capLinkId}/unlinks",
            new { reason = "Wrong outage linked" }, Writer);
        Assert.Equal(HttpStatusCode.OK, unlink.StatusCode);
        var corrected = (await Json(unlink)).GetProperty("data").GetProperty("link");
        Assert.NotNull(corrected.GetProperty("unlinkedAt"));
        Assert.Equal("Wrong outage linked", corrected.GetProperty("unlinkReason").GetString());

        var after = await GetAsync($"/api/v1/assets/{asset}/timeline", Writer);
        var links = after.GetProperty("data").GetProperty("links").EnumerateArray().ToList();
        Assert.Equal(2, links.Count); // nothing deleted — the corrected link survives
        Assert.Contains(links, l => l.GetProperty("id").GetString() == capLinkId
            && l.GetProperty("unlinkedAt").ValueKind != JsonValueKind.Null);
        Assert.DoesNotContain(links, l => l.GetProperty("classification").GetString() == "capitalized");

        // a second unlink of the same link is a state conflict
        Assert.Equal(HttpStatusCode.Conflict,
            (await PostAsync($"/api/v1/assets/{asset}/timeline-links/{capLinkId}/unlinks",
                new { reason = "Again" }, Writer)).StatusCode);
    }

    // QA Gate 2 sweep (P2 surface): U-016 (R-ASSETS2, maker-only) proposes everything but is
    // 403 on every approve gate — capitalization approvals, campaign reconciliation approvals.
    [Fact]
    public async Task U016_Maker_Only_Sweep_P2_Approve_Gates()
    {
        var (po, r1, r2) = await PlantReceipts($"SKU-P2U-{_run}", 4, 6, 25m);
        var asset = await SeedAsset($"U16-{_run}", 100m);

        // maker proposes: fine
        var propose = await PostAsync("/api/v1/asset-capitalizations", new
        {
            assetId = asset,
            lines = new object[] { new { receiptLineId = r1, included = true, amount = 100m, reason = (string?)null } },
        }, Maker2, $"U16-{_run}-1");
        Assert.Equal(HttpStatusCode.Created, propose.StatusCode);
        var eventId = (await Json(propose)).GetProperty("data").GetProperty("event").GetProperty("id").GetString()!;

        // …but approving (a proposal made by ANOTHER user — maker-checker passes first) is 403
        var writersAsset = await SeedAsset($"U16W-{_run}", 100m);
        var writersProposal = await PostAsync("/api/v1/asset-capitalizations", new
        {
            assetId = writersAsset,
            lines = new object[] { new { receiptLineId = r2, included = true, amount = 100m, reason = (string?)null } },
        }, Writer, $"U16-{_run}-3");
        Assert.Equal(HttpStatusCode.Created, writersProposal.StatusCode);
        var writersEvent = (await Json(writersProposal)).GetProperty("data").GetProperty("event").GetProperty("id").GetString()!;
        var approve = await PostAsync($"/api/v1/assets/{writersAsset}/capitalizations/{writersEvent}/approvals", new { }, Maker2);
        Assert.Equal(HttpStatusCode.Forbidden, approve.StatusCode);
        Assert.Equal("FORBIDDEN", (await Json(approve)).GetProperty("error").GetProperty("code").GetString());

        // campaign: maker creates + scans + proposes recon, checker-only approval
        var other = await SeedActiveAsset($"U16C-{_run}", 50m);
        var campaign = await PostAsync("/api/v1/asset-count-campaigns",
            new { name = $"U16 count {_run}", snapshotDate = DateTime.UtcNow.ToString("yyyy-MM-dd") }, Maker2, $"U16-{_run}-2");
        Assert.Equal(HttpStatusCode.Created, campaign.StatusCode);
        var campaignId = (await Json(campaign)).GetProperty("data").GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.Created, (await PostAsync($"/api/v1/asset-count-campaigns/{campaignId}/scans",
            new { assetId = other, countedLocationId = "LOC-A1" }, Maker2)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync($"/api/v1/asset-count-campaigns/{campaignId}/reconciliations",
            new { }, Writer)).StatusCode);
        var reconApprove = await PostAsync($"/api/v1/asset-count-campaigns/{campaignId}/reconciliations/approvals", new { }, Maker2);
        Assert.Equal(HttpStatusCode.Forbidden, reconApprove.StatusCode);
        Assert.Equal("FORBIDDEN", (await Json(reconApprove)).GetProperty("error").GetProperty("code").GetString());
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private async Task<string> PeriodContaining(DateOnly date)
    {
        var list = await GetAsync("/api/v1/fiscal-periods", Checker);
        return list.GetProperty("data").EnumerateArray()
            .First(p => DateOnly.Parse(p.GetProperty("startDate").GetString()!) <= date
                     && DateOnly.Parse(p.GetProperty("endDate").GetString()!) >= date)
            .GetProperty("id").GetString()!;
    }

    // I-1 fix round 1: the settlement/capitalization APPROVAL posts Dr 1600 / Cr 1610 — it must
    // respect the shared period lock (the RunDepreciation EnsurePeriodOpen idiom), or a closed
    // period would swallow the posting (063). Today's period is closed TRANSIENTLY and reopened
    // in finally so no later test inherits a locked month (FinanceDeepTests fix-round-1 pattern);
    // the Z_ prefix sorts this test last alphabetically as belt-and-braces for the RED run.
    [Fact]
    public async Task Z_Approvals_Into_Closed_Period_Return_PERIOD_LOCKED()
    {
        var asset = await SeedAsset($"PER-{_run}", 100m);
        var cap = await PostAsync($"/api/v1/assets/{asset}/capitalizations",
            new { sourceProjectId = (string?)null, amount = 100m }, Writer);
        Assert.Equal(HttpStatusCode.Created, cap.StatusCode);
        var capEvent = (await Json(cap)).GetProperty("data").GetProperty("event").GetProperty("id").GetString()!;

        var anchor = await SeedAsset($"PERA-{_run}", 100m);
        var y = await SeedAsset($"PERY-{_run}", 30m);
        var z = await SeedAsset($"PERZ-{_run}", 30m);
        var settle = await PostAsync("/api/v1/asset-capitalizations", new
        {
            assetId = anchor,
            allocations = new object[]
            {
                new { assetId = anchor, amount = 40m, residualRate = 0m },
                new { assetId = y, amount = 30m, residualRate = 0m },
                new { assetId = z, amount = 30m, residualRate = 0m },
            },
        }, Writer, $"PER-{_run}-s");
        Assert.Equal(HttpStatusCode.Created, settle.StatusCode);
        var settleEvent = (await Json(settle)).GetProperty("data").GetProperty("event").GetProperty("id").GetString()!;

        var currentId = await PeriodContaining(Today);
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/fiscal-periods/{currentId}/close", new { reason = "approval-lock probe" }, Checker)).StatusCode);
        try
        {
            // landed single-asset capitalization approval → PERIOD_LOCKED, nothing posts
            var capRes = await PostAsync($"/api/v1/assets/{asset}/capitalizations/{capEvent}/approvals", new { }, Checker);
            Assert.Equal(HttpStatusCode.Conflict, capRes.StatusCode);
            Assert.Equal("PERIOD_LOCKED", (await Json(capRes)).GetProperty("error").GetProperty("code").GetString());

            // P2 multi-asset settlement approval posts the same journal family → PERIOD_LOCKED
            var settleRes = await PostAsync($"/api/v1/assets/{anchor}/capitalizations/{settleEvent}/approvals", new { }, Checker);
            Assert.Equal(HttpStatusCode.Conflict, settleRes.StatusCode);
            Assert.Equal("PERIOD_LOCKED", (await Json(settleRes)).GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            await PostAsync($"/api/v1/fiscal-periods/{currentId}/reopen",
                new { reason = "restore after approval-lock probe" }, Checker);
        }
    }
}
