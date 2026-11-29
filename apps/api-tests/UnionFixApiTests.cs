using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Erp.Api.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Erp.Api.Tests;

// Union-fix round: two Criticals proven on this tree.
//
// CRITICAL-1: POST /api/v1/supplier-invoices WITH an Idempotency-Key 500s — Idem.Wrap opens the
// request transaction and ApInvoiceService.Capture begins a SECOND one on the same connection
// ("connection already in a transaction"). Every UI capture sends a key, so the capture screen
// is dead end-to-end (the smoke script sends no key, which is why live smoke missed it). The
// keyed capture must compose into ONE transaction (house shape: ReceiptService.Receive's
// ownsTx join — the M7 advisory lock stays inside that one transaction) and stay idempotent:
// created exactly once, replay verbatim on the same key.
public class UnionFixApiTests : IClassFixture<TestApiFactory>
{
    private readonly TestApiFactory _factory;
    public UnionFixApiTests(TestApiFactory factory) => _factory = factory;

    private const string Admin = "U-001";
    private const string Fin = "U-003";
    private const string Writer = "U-005"; // assets_officer — assets:write + assets:approve

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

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

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        await using var stream = await res.Content.ReadAsStreamAsync();
        using var doc = await JsonDocument.ParseAsync(stream);
        return doc.RootElement.Clone();
    }

    private async Task<string> CreateSupplier(string tag)
    {
        var res = await PostAsync("/api/v1/suppliers",
            new { name = $"Supplier UFX {tag}", taxId = $"TIN-UFX-{tag}", email = $"ufx-{tag}@supplier.test" }, Admin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
    }

    private static object InvLine(string sku, decimal qty, decimal price) =>
        new { itemSku = sku, description = $"{sku} description", qty, unitPrice = price, accountCode = "5100" };

    private async Task<string> SeedActiveAsset(string tag, decimal cost)
    {
        var res = await PostAsync("/api/v1/assets", new
        {
            tag, serial = $"SN-{tag}", name = $"Asset {tag}", category = "Equipment", cost, locationId = "LOC-A1",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var assetId = (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
        res = await PostAsync($"/api/v1/assets/{assetId}/capitalizations", new { sourceProjectId = (string?)null, amount = cost }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var capEventId = (await Json(res)).GetProperty("data").GetProperty("event").GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await PostAsync($"/api/v1/assets/{assetId}/capitalizations/{capEventId}/approvals", new { }, Admin)).StatusCode);
        return assetId;
    }

    // ---- CRITICAL-1: keyed AP capture composes with Idem.Wrap into ONE transaction ---------

    [Fact]
    public async Task Keyed_supplier_invoice_capture_creates_once_and_replays_the_stored_response()
    {
        var supplierId = await CreateSupplier("keyed");
        var documentNo = $"KEYED-{Guid.NewGuid():N}";
        var body = new
        {
            supplierId, supplierDocumentNo = documentNo, invoiceDate = Today, currency = "BDT",
            lines = new[] { InvLine("SKU-UFX", 2m, 15.00m) }, poId = (string?)null,
        };
        var key = $"ap-capture-{Guid.NewGuid():N}";

        var first = await PostAsync("/api/v1/supplier-invoices", body, Fin, idempotencyKey: key);
        var firstText = await first.Content.ReadAsStringAsync();
        Assert.True((int)first.StatusCode is >= 200 and < 300,
            $"keyed capture failed: {(int)first.StatusCode} {firstText}");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        // replay: same key + same payload → the stored response verbatim, no second write
        var replay = await PostAsync("/api/v1/supplier-invoices", body, Fin, idempotencyKey: key);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(firstText, await replay.Content.ReadAsStringAsync());

        // exactly one invoice row carries the document number — the capture ran once
        var list = await Json(await GetRawAsync("/api/v1/supplier-invoices", Fin));
        Assert.Single(list.GetProperty("data").EnumerateArray()
            .Where(i => i.GetProperty("supplierDocumentNo").GetString() == documentNo));
    }

    // ---- CRITICAL-2: lazy schedule generation race answers the winner's plan --------------

    // The detail page double-fetches /assets/{id}/schedules; both requests can enter the
    // generate-on-drift path and the loser hits the unique schedule index — an uncaught 23505,
    // i.e. an intermittent 500 on a plain GET. Deterministic race pin (JournalRaceHardeningTests
    // barrier form): hold the exact schedule row the lazy generator will insert uncommitted, so
    // both GETs read the drifting plan, generate, and PARK inside SaveChanges on the unique-key
    // wait; rolling the barrier back lets the first insert win and the loser collide on 23505
    // every run. Both callers must then answer 200 with the SAME (winner's) schedule plan.
    [Fact]
    public async Task Concurrent_schedule_reads_on_a_drifting_asset_both_answer_the_generated_plan()
    {
        var assetId = await SeedActiveAsset($"UFX-SCH-{Guid.NewGuid():N}".ToUpperInvariant()[..^8], 1200m);
        var periodId = $"{Today:yyyy-MM}"; // first generated line anchors on MonthStart(InServiceDate = today)

        var options = new DbContextOptionsBuilder<ErpDbContext>().UseNpgsql(_factory.ConnectionString).Options;
        await using var dbB = new ErpDbContext(options);
        await using var txB = await dbB.Database.BeginTransactionAsync();
        dbB.DepreciationSchedules.Add(new Erp.Api.DepreciationSchedule(
            $"drs-barrier-{Guid.NewGuid():N}", "T-001", "LE-001", assetId, "ABK-0001",
            periodId, Today, 1200m, "barrier", 1m, null, DateTimeOffset.UtcNow));
        dbB.SaveChanges(); // the key is held only until rollback — nothing persists

        var r1 = GetRawAsync($"/api/v1/assets/{assetId}/schedules", Admin);
        var r2 = GetRawAsync($"/api/v1/assets/{assetId}/schedules", Admin);
        await Task.Delay(3000); // both racers are parked by construction — the barrier blocks SaveChanges
        await txB.RollbackAsync();
        await Task.WhenAll(r1, r2);

        var bodies = new[] { await (await r1).Content.ReadAsStringAsync(), await (await r2).Content.ReadAsStringAsync() };
        Assert.All(new[] { (await r1).StatusCode, (await r2).StatusCode }, s =>
            Assert.True((int)s is >= 200 and < 300, $"schedules read failed: {s} — {bodies[0]} | {bodies[1]}"));

        // both callers see the winner's plan: same lines, same periods, same amounts
        var linesOf = (string body) => JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("lines")
            .EnumerateArray().Select(l => (
                period: l.GetProperty("periodId").GetString(),
                amount: l.GetProperty("amount").GetDecimal(),
                basis: l.GetProperty("basis").GetDecimal())).ToList();
        var (a, b) = (linesOf(bodies[0]), linesOf(bodies[1]));
        Assert.NotEmpty(a);
        Assert.Equal(a.Count, b.Count);
        Assert.Equal(a.Select(l => l.period), b.Select(l => l.period));
        Assert.Equal(a.Select(l => (l.amount, l.basis)), b.Select(l => (l.amount, l.basis)));

        // exactly one generation persisted — the loser's copy never landed
        await using var conn = new NpgsqlConnection(_factory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT count(*) FROM depreciation_schedules WHERE asset_id = $1 AND book_id = 'ABK-0001'", conn);
        cmd.Parameters.AddWithValue(assetId);
        Assert.Equal(a.Count, (long)(await cmd.ExecuteScalarAsync())!);
    }
}
