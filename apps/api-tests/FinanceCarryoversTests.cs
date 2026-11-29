using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Erp.Api.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

// FINANCE carryovers wave (briefs/carry-api-brief.md): the release-gate remediation — proposal
// build/scan/amend/revalidate adopt the SAME re-derivation formula Release uses, so a payable
// with an approved adjustment flows to release at the adjusted amount while a stale un-revalidated
// batch still 409s — plus the carryover minors: posting-date guard pin on the settlement path,
// line-currency stamping on AP 2100 legs (O-7/M16'), rounding the adjustment control leg to the
// recon expectation (O-8), concurrency backstops (M7: identical-capture race + adjustment
// over-apply race), the P1 waive-close race (409, never 500), duplicate period-name 23505 → 409,
// owned-line shadow tenancy (M2), persisted proposal AsOf (M5), already-proposed exclusions on
// create (M4), and direct pins for the unsupported-subledger 400 (M13') and the P2
// publications/return-mapping List endpoints.
// ORDER-INDEPENDENCE: fixtures use far-future periods (+130..) and class-unique ids; the only
// shared surface is the current period — every close of it reopens in a finally.

namespace Erp.Api.Tests;

public class FinanceCarryoversTests : IClassFixture<TestApiFactory>
{
    private readonly TestApiFactory _factory;
    public FinanceCarryoversTests(TestApiFactory factory) => _factory = factory;

    private const string Admin = "U-001";
    private const string Fin = "U-003";
    private const string FinMaker = "U-015";

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);
    private static DateOnly MonthStart(DateOnly d) => new(d.Year, d.Month, 1);

    private DbContextOptions<ErpDbContext> DbOptions =>
        new DbContextOptionsBuilder<ErpDbContext>().UseNpgsql(_factory.ConnectionString).Options;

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

    private void PlantSetting(string key, string value)
    {
        using var db = new ErpDbContext(DbOptions);
        var existing = db.FinanceSettings
            .Where(s => s.TenantId == "T-001" && s.LegalEntityId == "LE-001" && s.Key == key).ToList();
        db.RemoveRange(existing);
        db.FinanceSettings.Add(new Erp.Api.FinanceSetting($"FS-CO-{key}", "T-001", "LE-001", key, value,
            null, Admin, DateTimeOffset.UtcNow));
        db.SaveChanges();
    }

    private async Task<(string periodId, DateOnly inside)> CreatePeriod(int monthsAhead, string tag)
    {
        var start = MonthStart(Today).AddMonths(monthsAhead);
        var res = await PostAsync("/api/v1/fiscal-periods",
            new { name = $"{start:yyyy-MM}-co{tag}", startDate = start, endDate = start.AddMonths(1).AddDays(-1) }, Admin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return ((await Json(res)).GetProperty("data").GetProperty("id").GetString()!, start.AddDays(14));
    }

    // the seed-materialized period covering TODAY (adjustment journals always post here)
    private async Task<string> CurrentPeriodId()
    {
        var periods = await GetAsync("/api/v1/fiscal-periods", Fin);
        return periods.GetProperty("data").EnumerateArray()
            .Single(p => p.GetProperty("status").GetString() == "Open"
                && DateOnly.Parse(p.GetProperty("startDate").GetString()!) <= Today
                && DateOnly.Parse(p.GetProperty("endDate").GetString()!) >= Today)
            .GetProperty("id").GetString()!;
    }

    private async Task<string> CreateSupplier(string tag)
    {
        var res = await PostAsync("/api/v1/suppliers",
            new { name = $"Supplier CO {tag}", taxId = $"TIN-CO-{tag}", email = $"co-{tag}@supplier.test" }, Admin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
    }

    private static object InvLine(string sku, decimal qty, decimal price, string account = "5100") =>
        new { itemSku = sku, description = $"{sku} description", qty, unitPrice = price, accountCode = account };

    private async Task<JsonElement> Capture(string supplierId, string documentNo, DateOnly invoiceDate,
        object[] lines, string currency = "BDT", DateOnly? dueDate = null, string? poId = null)
    {
        var res = await PostAsync("/api/v1/supplier-invoices",
            new { supplierId, supplierDocumentNo = documentNo, invoiceDate, currency, lines,
                poId, taxCountry = (string?)null, taxFacts = (Dictionary<string, string>?)null,
                reverseCharge = false, dueDate = dueDate ?? invoiceDate.AddDays(30),
                discountDays = 0, discountPct = 0m }, Fin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await Json(res)).GetProperty("data");
    }

    private async Task<string> CreateApprovedPayable(string supplierId, string documentNo, DateOnly date,
        decimal net, string currency = "BDT", DateOnly? dueDate = null)
    {
        var inv = await Capture(supplierId, documentNo, date, new[] { InvLine("SKU-CO", 1m, net) }, currency, dueDate);
        var invoiceId = inv.GetProperty("id").GetString()!;
        var approved = await PostAsync($"/api/v1/supplier-invoices/{invoiceId}/approvals", new { }, Admin);
        if (approved.StatusCode != HttpStatusCode.OK)
            Assert.Fail($"approve {(int)approved.StatusCode}: {await approved.Content.ReadAsStringAsync()}");
        return invoiceId;
    }

    private async Task<string> CreateCreditAdjustment(string invoiceId, decimal amount, string reason)
    {
        var res = await PostAsync("/api/v1/supplier-adjustments",
            new { invoiceId, kind = "Credit", amount, reason, taxTreatmentOverride = (string?)null }, Fin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
    }

    private async Task<string> ApproveAdjustment(string adjustmentId)
    {
        var res = await PostAsync($"/api/v1/supplier-adjustments/{adjustmentId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
    }

    private async Task<string> CreateProposal(DateOnly asOf)
    {
        var res = await PostAsync("/api/v1/payment-proposals", new { bankAccount = "BANK-CO", asOf }, Fin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
    }

    // trim a swept batch down to one payable through the documented amend → revalidate flow
    private async Task TrimBatchTo(string proposalId, string keepInvoiceId)
    {
        var detail = await GetAsync($"/api/v1/payment-proposals/{proposalId}", Fin);
        var staleIds = detail.GetProperty("data").GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("invoiceId").GetString())
            .Where(id => id != keepInvoiceId).ToList();
        foreach (var stale in staleIds)
            Assert.Equal(HttpStatusCode.OK, (await PostAsync($"/api/v1/payment-proposals/{proposalId}/amendments",
                new { removeInvoiceId = stale }, Fin)).StatusCode);
        if (staleIds.Count > 0)
            Assert.Equal(HttpStatusCode.OK,
                (await PostAsync($"/api/v1/payment-proposals/{proposalId}/revalidations", new { }, Fin)).StatusCode);
    }

    // ---------------------------------------------------------------- item 1: release gate

    // The release-gate remediation (final-review ruling): build/scan pricing adopts the release
    // re-derivation, so a payable with an approved credit adjustment is proposed, approved and
    // RELEASED at the adjusted amount through the normal flow — no fail-safe dead-end.
    [Fact]
    public async Task Adjusted_Payable_Flows_From_Build_To_Release_At_The_Adjusted_Amount()
    {
        var (periodId, date) = await CreatePeriod(130, "rel");
        PlantSetting("finance.payment_approval_limit", "100000");
        var supplier = await CreateSupplier("rel");
        var invId = await CreateApprovedPayable(supplier, "DOC-CO-REL-1", date, 100m);

        // approved adjustment BEFORE the build: the payable is now 60
        var creditId = await CreateCreditAdjustment(invId, 40m, "price correction before proposal");
        await ApproveAdjustment(creditId);

        var proposalId = await CreateProposal(date.AddDays(31));
        await TrimBatchTo(proposalId, invId);
        var detail = await GetAsync($"/api/v1/payment-proposals/{proposalId}", Fin);
        var item = detail.GetProperty("data").GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("invoiceId").GetString() == invId);
        Assert.Equal(60m, item.GetProperty("amount").GetDecimal()); // build prices the ADJUSTED payable

        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/payment-proposals/{proposalId}/approvals", new { }, Admin)).StatusCode);
        var release = await PostAsync($"/api/v1/payment-proposals/{proposalId}/releases",
            new { providerOutcome = "Settled" }, Admin);
        Assert.Equal(HttpStatusCode.OK, release.StatusCode); // RED: 409 dead-end before the fix
        var body = (await Json(release)).GetProperty("data");
        Assert.Equal(60m, body.GetProperty("instructions").EnumerateArray()
            .Single(i => i.GetProperty("invoiceId").GetString() == invId).GetProperty("amount").GetDecimal());
        var stored = await GetAsync($"/api/v1/supplier-invoices/{invId}", Fin);
        Assert.Equal("Settled", stored.GetProperty("data").GetProperty("status").GetString());
    }

    // the backstop is untouched: a batch approved BEFORE a further adjustment must still refuse
    // to pay a different amount than approved — release stays the re-derivation gate.
    [Fact]
    public async Task Release_Against_Un_Revalidated_Proposal_Still_409s()
    {
        var (periodId, date) = await CreatePeriod(131, "stale");
        PlantSetting("finance.payment_approval_limit", "100000");
        var supplier = await CreateSupplier("stale");
        var invId = await CreateApprovedPayable(supplier, "DOC-CO-STL-1", date, 100m);
        var first = await CreateCreditAdjustment(invId, 30m, "pre-build credit");
        await ApproveAdjustment(first);

        var proposalId = await CreateProposal(date.AddDays(31));
        await TrimBatchTo(proposalId, invId);
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/payment-proposals/{proposalId}/approvals", new { }, Admin)).StatusCode);

        // a SECOND credit lands after approval; nobody revalidates
        var second = await CreateCreditAdjustment(invId, 20m, "post-approval credit");
        await ApproveAdjustment(second);

        var release = await PostAsync($"/api/v1/payment-proposals/{proposalId}/releases",
            new { providerOutcome = "Settled" }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, release.StatusCode);
        var body = await Json(release);
        Assert.Equal("PAYMENT_PROPOSAL_STATE_ERROR", body.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains(invId, body.GetProperty("error").GetProperty("message").GetString());
        // nothing settled, nothing written
        var stored = await GetAsync($"/api/v1/supplier-invoices/{invId}", Fin);
        Assert.Equal("Approved", stored.GetProperty("data").GetProperty("status").GetString());
    }

    // ---------------------------------------------------------------- item 2: M15' pin

    // Fix round 1 already points the settlement guard at the posting date — this pin keeps it
    // there: a receipt valued inside an open far-future month cannot land its settlement leg in
    // a closed current month.
    [Fact]
    public async Task Settlement_Approval_Guards_The_Posting_Period_Not_The_Value_Date()
    {
        var (periodId, date) = await CreatePeriod(132, "sgd");
        var invoiceId = await PlantPostedInvoice("INV-CO-SGD-1", "C-CO-SGD", 400m, date);
        await PlantReceipt("RCP-CO-SGD-1", "C-CO-SGD", 400m, "BDT", date);
        var allocation = await PostAsync("/api/v1/receipt-candidates/RCP-CO-SGD-1/allocations",
            new { invoiceId, reason = "full settlement" }, Fin);
        Assert.Equal(HttpStatusCode.Created, allocation.StatusCode);
        var allocationId = (await Json(allocation)).GetProperty("data").GetProperty("id").GetString()!;

        var currentId = await CurrentPeriodId();
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/fiscal-periods/{currentId}/close",
                new { waiveBlockers = true, reason = "settlement guard probe" }, Admin)).StatusCode);
        try
        {
            var denied = await PostAsync(
                $"/api/v1/receipt-candidates/RCP-CO-SGD-1/allocations/{allocationId}/approvals", new { }, Admin);
            Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
            Assert.Equal("PERIOD_LOCKED", (await Json(denied)).GetProperty("error").GetProperty("code").GetString());
            var ledger = await GetAsync("/api/v1/receipt-candidates/RCP-CO-SGD-1/allocations", Fin);
            Assert.Equal("Pending", ledger.GetProperty("data").EnumerateArray()
                .Single(a => a.GetProperty("id").GetString() == allocationId).GetProperty("status").GetString());
        }
        finally
        {
            Assert.Equal(HttpStatusCode.OK,
                (await PostAsync($"/api/v1/fiscal-periods/{currentId}/reopen",
                    new { reason = "restore after settlement guard probe" }, Admin)).StatusCode);
        }
    }

    // ---------------------------------------------------------------- item 3: O-7/M16'

    // 2100 legs stamped with the parent invoice's currency: a non-BDT payable and its adjustment
    // reconcile clean against the control account (exceptionCount 0, USD buckets match) — the
    // BDT fallback keeps legacy rows honest but never mislabels a stamped line.
    [Fact]
    public async Task Non_Bdt_Payable_And_Adjustment_Reconcile_Clean_On_The_Control_Account()
    {
        var currentId = await CurrentPeriodId();
        var supplier = await CreateSupplier("fx");
        var invId = await CreateApprovedPayable(supplier, "DOC-CO-FX-1", Today, 100m, currency: "USD");
        var creditId = await CreateCreditAdjustment(invId, 20m, "usd credit note-down");
        await ApproveAdjustment(creditId);

        var batch = await PostAsync("/api/v1/gl-reconciliations",
            new { subledger = "AP", controlAccount = "2100", periodId = currentId }, Fin);
        Assert.Equal(HttpStatusCode.Created, batch.StatusCode);
        var body = (await Json(batch)).GetProperty("data");
        Assert.Equal(0, body.GetProperty("exceptionCount").GetInt32()); // RED: currency mismatch before stamping
        Assert.Equal(20m, UsdTotal(body.GetProperty("glTotals"), "debit"));  // stamped legs, not the BDT fallback
        Assert.Equal(100m, UsdTotal(body.GetProperty("glTotals"), "credit"));
        Assert.Equal(20m, UsdTotal(body.GetProperty("subledgerTotals"), "debit"));
        Assert.Equal(100m, UsdTotal(body.GetProperty("subledgerTotals"), "credit"));
    }

    private static decimal UsdTotal(JsonElement totals, string side) => totals.EnumerateArray()
        .Where(t => t.GetProperty("currency").GetString() == "USD")
        .Select(t => t.GetProperty(side).GetDecimal()).SingleOrDefault();

    // ---------------------------------------------------------------- item 4: O-8 rounding

    // The adjustment control leg must round to the recon expectation (Round(applied,2)+tax,
    // AwayFromZero per ERP-FINANCE-010) — a sub-cent applied amount used to post unrounded and
    // mislabel its own control line as an amount_mismatch exception.
    [Fact]
    public async Task Sub_Cent_Adjustment_Posts_The_Rounded_Control_Leg()
    {
        var currentId = await CurrentPeriodId();
        var supplier = await CreateSupplier("rnd");
        var invId = await CreateApprovedPayable(supplier, "DOC-CO-RND-1", Today, 100m);
        var creditId = await CreateCreditAdjustment(invId, 10.005m, "sub-cent correction");
        var approved = await PostAsync($"/api/v1/supplier-adjustments/{creditId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal(10.01m, (await Json(approved)).GetProperty("data").GetProperty("appliedAmount").GetDecimal());

        var batch = await PostAsync("/api/v1/gl-reconciliations",
            new { subledger = "AP", controlAccount = "2100", periodId = currentId }, Fin);
        Assert.Equal(HttpStatusCode.Created, batch.StatusCode);
        var body = (await Json(batch)).GetProperty("data");
        Assert.Equal(0, body.GetProperty("exceptionCount").GetInt32()); // RED: 0.005 mismatch before the fix
    }

    // ---------------------------------------------------------------- item 5a: capture race

    // Concurrent identical captures resolve like the sequential duplicate flow: exactly ONE
    // unflagged invoice row behind the 022 key and every loser answered 409 with the prior
    // link — never N unflagged duplicate payables.
    [Fact]
    public async Task Concurrent_Identical_Captures_Produce_One_Unflagged_Invoice()
    {
        var supplier = await CreateSupplier("cap");
        var date = Today;
        var body = new
        {
            supplierId = supplier,
            supplierDocumentNo = "DOC-CO-CAP-RACE",
            invoiceDate = date,
            currency = "BDT",
            lines = new[] { InvLine("SKU-CO-CAP", 1m, 70m) },
            poId = (string?)null,
            taxCountry = (string?)null,
            taxFacts = (Dictionary<string, string>?)null,
            reverseCharge = false,
            dueDate = date.AddDays(30),
            discountDays = 0,
            discountPct = 0m,
        };
        var tasks = Enumerable.Range(0, 10).Select(async _ =>
        {
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Add("Authorization", $"Bearer {Fin}");
            var res = await client.PostAsJsonAsync("/api/v1/supplier-invoices", body);
            return (Status: (int)res.StatusCode, Text: await res.Content.ReadAsStringAsync());
        });
        var results = (await Task.WhenAll(tasks)).ToList();

        Assert.All(results, r => Assert.True(r.Status is 201 or 409, $"got {r.Status}: {r.Text[..Math.Min(120, r.Text.Length)]}"));
        Assert.Equal(1, results.Count(r => r.Status == 201));
        Assert.All(results.Where(r => r.Status == 409),
            r => Assert.Contains("DUPLICATE_SUPPLIER_INVOICE", r.Text));

        // exactly ONE unflagged row behind the key — every other row is flagged to the prior
        await using var conn = new NpgsqlConnection(_factory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT count(*) FROM supplier_invoices WHERE supplier_id = $1 AND supplier_document_no = $2", conn);
        cmd.Parameters.AddWithValue(supplier);
        cmd.Parameters.AddWithValue("DOC-CO-CAP-RACE");
        Assert.Equal(10L, (long)(await cmd.ExecuteScalarAsync())!);
        await using var unflagged = new NpgsqlCommand(
            "SELECT count(*) FROM supplier_invoices WHERE supplier_id = $1 AND supplier_document_no = $2 AND duplicate_of_id IS NULL", conn);
        unflagged.Parameters.AddWithValue(supplier);
        unflagged.Parameters.AddWithValue("DOC-CO-CAP-RACE");
        Assert.Equal(1L, (long)(await unflagged.ExecuteScalarAsync())!);
    }

    // ---------------------------------------------------------------- item 5b: approval race

    // Concurrent approvals of two drafted credits cannot jointly over-apply the remaining
    // balance: serialized per invoice, the loser clamps to the reduced remainder (or 409s) —
    // applied + unapplied never exceeds the invoice total.
    [Fact]
    public async Task Concurrent_Adjustment_Approvals_Cannot_OverApply_The_Remaining_Balance()
    {
        var (periodId, date) = await CreatePeriod(133, "adj");
        var supplier = await CreateSupplier("adj");
        var invId = await CreateApprovedPayable(supplier, "DOC-CO-ADJ-1", date, 100m);
        var a = await CreateCreditAdjustment(invId, 80m, "first credit");
        var b = await CreateCreditAdjustment(invId, 80m, "second credit");

        var tasks = new[] { a, b }.Select(id => Task.Run(async () =>
        {
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Add("Authorization", $"Bearer {Admin}");
            var res = await client.PostAsJsonAsync($"/api/v1/supplier-adjustments/{id}/approvals", new { });
            return (Status: (int)res.StatusCode, Text: await res.Content.ReadAsStringAsync());
        }));
        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.True(r.Status is 200 or 409, $"got {r.Status}: {r.Text[..Math.Min(120, r.Text.Length)]}"));
        var ledger = await GetAsync("/api/v1/supplier-adjustments", Fin);
        var applied = ledger.GetProperty("data").EnumerateArray()
            .Where(x => x.GetProperty("invoiceId").GetString() == invId && x.GetProperty("status").GetString() == "Approved")
            .Sum(x => x.GetProperty("appliedAmount").GetDecimal());
        Assert.True(applied <= 100m, $"applied {applied} exceeds the invoice total — over-application"); // RED: 160
    }

    // ---------------------------------------------------------------- item 6: P1 waive race

    // The waive-close race loses loudly: N concurrent waive-closes of one period race on the
    // mandatory-task token — the losers answer 409 (CLOSE_TASK_STATE_ERROR / PERIOD_STATUS),
    // never a 500, close evidence stays retained and the period still closes exactly once.
    [Fact]
    public async Task Concurrent_Waive_Closes_Lose_As_409_Never_500()
    {
        var (periodId, date) = await CreatePeriod(134, "wcr");
        var checklist = await PostAsync("/api/v1/close-checklists",
            new { periodId, tasks = new[] { new { title = "CO race recon", mandatory = true } } }, Fin);
        Assert.Equal(HttpStatusCode.Created, checklist.StatusCode);

        var tasks = Enumerable.Range(0, 10).Select(_ => Task.Run(async () =>
        {
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Add("Authorization", $"Bearer {Admin}");
            var res = await client.PostAsJsonAsync($"/api/v1/fiscal-periods/{periodId}/close",
                new { waiveBlockers = true, reason = "race probe" });
            return (Status: (int)res.StatusCode, Text: await res.Content.ReadAsStringAsync());
        }));
        var results = (await Task.WhenAll(tasks)).ToList();

        Assert.All(results, r => Assert.True(r.Status is 200 or 409, $"got {r.Status}: {r.Text[..Math.Min(160, r.Text.Length)]}")); // RED: 9x500 before the catch
        // two closes can interleave benignly (one reads tasks after the other's waive committed,
        // skips it and flips the same Closed state) — the invariant is at-least-one success,
        // no 500s, evidence retained
        Assert.Contains(results, r => r.Status == 200);
        var periods = await GetAsync("/api/v1/fiscal-periods", Fin);
        Assert.Equal("Closed", periods.GetProperty("data").EnumerateArray()
            .Single(p => p.GetProperty("id").GetString() == periodId).GetProperty("status").GetString());
        var tasksAfter = await GetAsync("/api/v1/close-checklists", Fin);
        Assert.All(tasksAfter.GetProperty("data").EnumerateArray()
            .Where(t => t.GetProperty("periodId").GetString() == periodId),
            t => Assert.Equal("Waived", t.GetProperty("status").GetString())); // evidence retained, never overwritten
    }

    // ---------------------------------------------------------------- item 7: duplicate name

    // Concurrent same-name period creates: the unique (tenant, entity, name) index resolves the
    // race — one 201, the losers 409 PERIOD_OVERLAP, never a raw 23505 500.
    [Fact]
    public async Task Concurrent_Same_Name_Period_Creates_Resolve_To_409_Period_Overlap()
    {
        var start = MonthStart(Today).AddMonths(135);
        var name = $"{start:yyyy-MM}-co-duprace";
        var body = new { name, startDate = start, endDate = start.AddMonths(1).AddDays(-1) };
        var tasks = Enumerable.Range(0, 10).Select(_ => Task.Run(async () =>
        {
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Add("Authorization", $"Bearer {Admin}");
            var res = await client.PostAsJsonAsync("/api/v1/fiscal-periods", body);
            var text = await res.Content.ReadAsStringAsync();
            return (Status: (int)res.StatusCode, Text: text);
        }));
        var results = (await Task.WhenAll(tasks)).ToList();

        Assert.All(results, r => Assert.True(r.Status is 201 or 409, $"got {r.Status}: {r.Text[..Math.Min(160, r.Text.Length)]}")); // RED: 500 on 23505
        Assert.Equal(1, results.Count(r => r.Status == 201));
        Assert.All(results.Where(r => r.Status == 409),
            r => Assert.Contains("PERIOD_OVERLAP", r.Text));
    }

    // ---------------------------------------------------------------- item 13: M2 shadow tenancy

    // The owned-line tables advertise TenantId/LegalEntityId shadow columns — new rows are
    // stamped at insert instead of leaving dead NULL columns.
    [Fact]
    public async Task Owned_Lines_Stamp_Tenant_And_Entity_Shadow_Columns_At_Insert()
    {
        var (periodId, date) = await CreatePeriod(136, "m2");
        var supplier = await CreateSupplier("m2");
        var invId = await CreateApprovedPayable(supplier, "DOC-CO-M2-1", date, 60m);
        var proposalId = await CreateProposal(date.AddDays(31));
        await TrimBatchTo(proposalId, invId);

        await using var conn = new NpgsqlConnection(_factory.ConnectionString);
        await conn.OpenAsync();
        await using var lines = new NpgsqlCommand(
            "SELECT count(*) FROM supplier_invoice_lines WHERE invoice_id = $1 AND (tenant_id IS NULL OR legal_entity_id IS NULL)", conn);
        lines.Parameters.AddWithValue(invId);
        Assert.Equal(0L, (long)(await lines.ExecuteScalarAsync())!); // RED: NULL shadow columns before the fix
        await using var items = new NpgsqlCommand(
            "SELECT count(*) FROM payment_proposal_items i JOIN payment_proposals p ON i.proposal_id = p.id " +
            "WHERE p.id = $1 AND (i.tenant_id IS NULL OR i.legal_entity_id IS NULL)", conn);
        items.Parameters.AddWithValue(proposalId);
        Assert.Equal(0L, (long)(await items.ExecuteScalarAsync())!);
    }

    // ---------------------------------------------------------------- item 12: M5 AsOf

    // The proposal persists its AsOf and the exclusion scan evaluates against the STORED as-of —
    // a payable due after creation but inside the as-of window is an item, not a "due after"
    // exclusion that reappears on every read.
    [Fact]
    public async Task Exclusions_Evaluate_Against_The_Stored_AsOf()
    {
        var (periodId, date) = await CreatePeriod(137, "asof");
        var supplier = await CreateSupplier("asof");
        // due Today+45: inside the requested as-of window, after the creation date
        var invId = await CreateApprovedPayable(supplier, "DOC-CO-ASOF-1", Today, 55m, dueDate: Today.AddDays(45));
        var proposalId = await CreateProposal(Today.AddDays(50));
        await TrimBatchTo(proposalId, invId);

        var detail = await GetAsync($"/api/v1/payment-proposals/{proposalId}", Fin);
        Assert.Equal(1, detail.GetProperty("data").GetProperty("items").EnumerateArray()
            .Count(i => i.GetProperty("invoiceId").GetString() == invId));
        Assert.DoesNotContain(detail.GetProperty("data").GetProperty("exclusions").EnumerateArray(),
            e => e.GetProperty("invoiceId").GetString() == invId); // RED: CreatedAt-anchored scan re-excludes it
    }

    // ---------------------------------------------------------------- item 11: M4 exclusions truth

    // Proposal create does not silently skip already-proposed members — they return in the
    // exclusion list with their reason, so the board explains every considered payable.
    [Fact]
    public async Task Create_Returns_Already_Proposed_Members_As_Exclusions()
    {
        var (periodId, date) = await CreatePeriod(138, "m4");
        var supplier = await CreateSupplier("m4");
        var invA = await CreateApprovedPayable(supplier, "DOC-CO-M4-A", date, 40m);
        var invB = await CreateApprovedPayable(supplier, "DOC-CO-M4-B", date, 50m);

        var first = await CreateProposal(date.AddDays(31));
        await TrimBatchTo(first, invA);

        var second = await PostAsync("/api/v1/payment-proposals",
            new { bankAccount = "BANK-CO-M4", asOf = date.AddDays(31) }, Fin);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var body = (await Json(second)).GetProperty("data");
        Assert.Equal(1, body.GetProperty("items").EnumerateArray()
            .Count(i => i.GetProperty("invoiceId").GetString() == invB));
        var exclusion = body.GetProperty("exclusions").EnumerateArray()
            .SingleOrDefault(e => e.GetProperty("invoiceId").GetString() == invA); // RED: silently skipped before
        Assert.False(exclusion.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null,
            "already-proposed payable vanished from the create exclusions");
        Assert.Contains("already in another open proposal", exclusion.GetProperty("reason").GetString());
    }

    // ---------------------------------------------------------------- item 16: pins

    // M13' post-AP-support: AP is a supported subledger family (pinned by the post tests) —
    // what remains of the old rejection path is the unsupported family, which stays a 400.
    [Fact]
    public async Task Gl_Recon_Unsupported_Subledger_Stays_A_400_Validation_Error()
    {
        var (periodId, date) = await CreatePeriod(139, "m13");
        var res = await PostAsync("/api/v1/gl-reconciliations",
            new { subledger = "FA", controlAccount = "2100", periodId }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await Json(res);
        Assert.False(body.GetProperty("success").GetBoolean());
        Assert.Equal("VALIDATION_ERROR", body.GetProperty("error").GetProperty("code").GetString());
    }

    // ---------------------------------------------------------------- round 2 (F1/M1/O-1/seed)

    // F1 review finding: revalidate RE-PRICES items (record clones → delete+insert), so its new
    // item rows must also carry the TenantId/LegalEntityId shadow columns — a revalidated batch
    // used to land NULL-tenancy rows the create/amend paths no longer produce.
    [Fact]
    public async Task Revalidate_Stamp_Item_Tenancy_On_Repriced_Rows()
    {
        var (periodId, date) = await CreatePeriod(140, "f1");
        var supplier = await CreateSupplier("f1");
        var invId = await CreateApprovedPayable(supplier, "DOC-CO-F1-1", date, 60m);
        var proposalId = await CreateProposal(date.AddDays(31));
        await TrimBatchTo(proposalId, invId);

        // revalidate re-derives and rewrites the item rows
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/payment-proposals/{proposalId}/revalidations", new { }, Fin)).StatusCode);

        await using var conn = new NpgsqlConnection(_factory.ConnectionString);
        await conn.OpenAsync();
        await using var items = new NpgsqlCommand(
            "SELECT count(*) FROM payment_proposal_items i JOIN payment_proposals p ON i.proposal_id = p.id " +
            "WHERE p.id = $1 AND (i.tenant_id IS NULL OR i.legal_entity_id IS NULL)", conn);
        items.Parameters.AddWithValue(proposalId);
        Assert.Equal(0L, (long)(await items.ExecuteScalarAsync())!); // RED: revalidated rows NULL-tenanted
    }

    // M1 (ruled): the adjustment journal splits the applied amount across the invoice's line
    // accounts proportional to each line's share of the invoice net — a multi-line correction
    // used to land whole on Lines[0]'s account.
    [Fact]
    public async Task Adjustment_Journal_Splits_Applied_Across_Line_Accounts_Proportionally()
    {
        var (periodId, date) = await CreatePeriod(141, "m1");
        var supplier = await CreateSupplier("m1");
        var inv = await Capture(supplier, "DOC-CO-M1-1", date,
            new[] { InvLine("SKU-CO-M1A", 1m, 300m, "5100"), InvLine("SKU-CO-M1B", 1m, 100m, "6100") });
        var invId = inv.GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/supplier-invoices/{invId}/approvals", new { }, Admin)).StatusCode);

        var creditId = await CreateCreditAdjustment(invId, 100m, "multi-line correction");
        var approved = await PostAsync($"/api/v1/supplier-adjustments/{creditId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var approvedBody = (await Json(approved)).GetProperty("data");
        Assert.Equal(100m, approvedBody.GetProperty("appliedAmount").GetDecimal());
        var journalId = approvedBody.GetProperty("journalId").GetString()!;

        var journals = await GetAsync("/api/v1/journals", Admin);
        var lines = journals.GetProperty("data").EnumerateArray()
            .Single(j => j.GetProperty("id").GetString() == journalId)
            .GetProperty("lines").EnumerateArray().ToList();

        // proportional shares: 300/400 → 75 on 5100, 100/400 → 25 on 6100; they sum to applied
        Assert.Equal(75m, lines.Where(l => l.GetProperty("accountCode").GetString() == "5100")
            .Sum(l => l.GetProperty("credit").GetDecimal()));
        Assert.Equal(25m, lines.Where(l => l.GetProperty("accountCode").GetString() == "6100")
            .Sum(l => l.GetProperty("credit").GetDecimal()));
        var appliedCredits = lines
            .Where(l => l.GetProperty("accountCode").GetString() is "5100" or "6100")
            .Sum(l => l.GetProperty("credit").GetDecimal());
        Assert.Equal(100m, appliedCredits);
        Assert.Equal(100m, lines.Where(l => l.GetProperty("accountCode").GetString() == "2100")
            .Sum(l => l.GetProperty("debit").GetDecimal()));
    }

    // O-1 (ruled): the zero-receipt hold gets its re-match path — receipts landing after capture
    // are picked up by POST rematches, clearing the hold and refreshing the stored match.
    [Fact]
    public async Task Rematch_Clears_A_Hold_After_Goods_Arrive()
    {
        var (periodId, date) = await CreatePeriod(142, "o1");
        var supplier = await CreateSupplier("o1");
        PlantPo("PO-CO-O1-1", supplier, "SKU-CO-O1", 10m, 5m, withReceipt: false);
        var inv = await Capture(supplier, "DOC-CO-O1-1", date,
            new[] { InvLine("SKU-CO-O1", 10m, 5m) }, poId: "PO-CO-O1-1");
        var invId = inv.GetProperty("id").GetString()!;

        // initial match: nothing received yet → the zero-receipt hold
        var matched = await PostAsync($"/api/v1/supplier-invoices/{invId}/matches", new { }, Fin);
        Assert.Equal(HttpStatusCode.Created, matched.StatusCode);
        var stored = await GetAsync($"/api/v1/supplier-invoices/{invId}", Fin);
        Assert.Equal("OnHold", stored.GetProperty("data").GetProperty("status").GetString());

        // goods arrive after capture; the re-match picks them up
        PlantPoReceipt("PO-CO-O1-1-R2", "PO-CO-O1-1", "SKU-CO-O1", 10m);
        var rematch = await PostAsync($"/api/v1/supplier-invoices/{invId}/rematches", new { }, Fin);
        Assert.Equal(HttpStatusCode.OK, rematch.StatusCode); // RED: endpoint does not exist (404)
        var rematchBody = await Json(rematch);
        Assert.Equal("Matched", rematchBody.GetProperty("data").GetProperty("result").GetString());
        stored = await GetAsync($"/api/v1/supplier-invoices/{invId}", Fin);
        Assert.Equal("Matched", stored.GetProperty("data").GetProperty("status").GetString());
        Assert.Null(stored.GetProperty("data").GetProperty("holdReason").GetString());

        // the re-match is audited and idempotent: a second re-match recomputes the same state
        var again = await PostAsync($"/api/v1/supplier-invoices/{invId}/rematches", new { }, Fin);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal("Matched", (await Json(again)).GetProperty("data").GetProperty("result").GetString());
    }

    // O-1 guard: an invoice already itemized in an open payment proposal cannot re-match —
    // 409 with the existing invoice-state code, never a silent amount change under a batch.
    [Fact]
    public async Task Rematch_Refuses_An_Invoice_Already_In_A_Proposal()
    {
        var (periodId, date) = await CreatePeriod(143, "o1p");
        PlantSetting("finance.payment_approval_limit", "100000");
        var supplier = await CreateSupplier("o1p");
        var invId = await CreateApprovedPayable(supplier, "DOC-CO-O1P-1", date, 50m);
        await CreateProposal(date.AddDays(31)); // sweeps the payable into an open batch

        var rematch = await PostAsync($"/api/v1/supplier-invoices/{invId}/rematches", new { }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, rematch.StatusCode); // RED: endpoint does not exist (404)
        Assert.Equal("AP_INVOICE_STATE_ERROR", (await Json(rematch)).GetProperty("error").GetProperty("code").GetString());
    }

    // Q-F6 maker shape (controller-directed): the finance checker can open the journals list —
    // R-FIN2 currently lacks journals:read entirely.
    [Fact]
    public async Task Fin_Checker_Can_Read_The_Journal_List()
    {
        var list = await GetRawAsync("/api/v1/journals", FinMaker);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode); // RED: 403 before the permission grant
        var body = await Json(list);
        Assert.True(body.GetProperty("success").GetBoolean());
        Assert.Equal(JsonValueKind.Array, body.GetProperty("data").ValueKind);
    }

    // ---------------------------------------------------------------- round 2 fixtures

    // plant a RECEIVED purchase order (+ optional receipt) raw — the PO approval flow is PROC-owned
    private void PlantPo(string poId, string supplierId, string sku, decimal qty, decimal price,
        bool withReceipt = true, string currency = "BDT")
    {
        using var db = new ErpDbContext(DbOptions);
        var po = new Erp.Api.PurchaseOrder(poId, "T-001", "LE-001", supplierId, Erp.Api.PoStatus.Received,
            Fin, DateTimeOffset.UtcNow, Currency: currency);
        po.Lines.Add(new Erp.Api.PoLine($"{poId}-L1", sku, $"{sku} probe item", qty, price));
        db.PurchaseOrders.Add(po);
        if (withReceipt)
            db.Receipts.Add(new Erp.Api.Receipt($"{poId}-R1", "T-001", "LE-001", poId, sku, qty,
                DateTimeOffset.UtcNow, Fin));
        db.SaveChanges();
    }

    // a follow-up receipt landing after capture (the O-1 re-match trigger)
    private void PlantPoReceipt(string receiptId, string poId, string sku, decimal qty)
    {
        using var db = new ErpDbContext(DbOptions);
        db.Receipts.Add(new Erp.Api.Receipt(receiptId, "T-001", "LE-001", poId, sku, qty,
            DateTimeOffset.UtcNow, Fin));
        db.SaveChanges();
    }

    // P2 carryover: the publications List endpoint answers directly — the family's publication
    // history for a real code, 404 for a ghost code.
    [Fact]
    public async Task Publications_List_Answers_Directly()
    {
        var codeId = await CreateTaxCode("VAT-CO-PUB", 10m, "2026-01-01");
        var list = await GetRawAsync($"/api/v1/tax-codes/{codeId}/publications", Fin);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var body = await Json(list);
        Assert.True(body.GetProperty("success").GetBoolean());
        Assert.Equal(JsonValueKind.Array, body.GetProperty("data").ValueKind);

        var ghost = await GetRawAsync("/api/v1/tax-codes/TC-CO-GHOST/publications", Fin);
        Assert.Equal(HttpStatusCode.NotFound, ghost.StatusCode);
        Assert.Equal("TAX_CODE_NOT_FOUND", (await Json(ghost)).GetProperty("error").GetProperty("code").GetString());
    }

    // P2 carryover: the return-mapping List endpoint answers directly — unfiltered and filtered
    // by jurisdiction, with the created mapping visible through both reads.
    [Fact]
    public async Task Return_Mapping_List_Answers_Directly()
    {
        await CreateJurisdiction("CO-PUB-BD", "BD");
        var codeId = await CreateTaxCode("VAT-CO-MAP", 7.5m, "2026-01-01");
        var created = await PostAsync("/api/v1/tax-return-mappings",
            new { jurisdictionCode = "CO-PUB-BD", boxes = new[] { new { box = "9.1", taxCodeCode = "VAT-CO-MAP", direction = "output" } } }, Fin);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var mappingId = (await Json(created)).GetProperty("data").GetProperty("id").GetString()!;

        var all = await GetAsync("/api/v1/tax-return-mappings", Fin);
        Assert.Contains(all.GetProperty("data").EnumerateArray(),
            m => m.GetProperty("id").GetString() == mappingId);
        var filtered = await GetAsync("/api/v1/tax-return-mappings?jurisdictionCode=CO-PUB-BD", Fin);
        var rows = filtered.GetProperty("data").EnumerateArray().ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, m => Assert.Equal("CO-PUB-BD", m.GetProperty("jurisdictionCode").GetString()));
    }

    private async Task<string> CreateTaxCode(string code, decimal rate, string effectiveFrom)
    {
        var res = await PostAsync("/api/v1/tax-codes",
            new { code, ratePct = rate, basis = "Standard", recoverable = true,
                effectiveFrom = DateOnly.Parse(effectiveFrom), effectiveTo = (DateOnly?)null,
                reason = "carryovers pin" }, Fin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
    }

    private async Task CreateJurisdiction(string code, string country)
    {
        var res = await PostAsync("/api/v1/tax-jurisdictions",
            new { code, name = $"{code} revenue authority", country, roundingMethod = "HalfUp",
                requiredFacts = Array.Empty<string>(), allowProvisionalEvidence = false }, Fin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
    }

    // ---------------------------------------------------------------- item 2 fixtures (P4 shape)

    private async Task EnsureCustomer(string customerId, DateOnly date)
    {
        await using var db = new ErpDbContext(DbOptions);
        if (await db.Customers.AnyAsync(c => c.Id == customerId)) return;
        db.Customers.Add(new Erp.Api.Customer(customerId, "T-001", "LE-001", $"CO customer {customerId}",
            $"TIN-{customerId}", $"{customerId.ToLowerInvariant()}@co.test",
            new DateTimeOffset(date.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero), Fin));
        db.SaveChanges();
    }

    private async Task<string> PlantPostedInvoice(string invoiceId, string customerId, decimal total, DateOnly date)
    {
        await EnsureCustomer(customerId, date);
        await using var db = new ErpDbContext(DbOptions);
        var at = new DateTimeOffset(date.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero);
        db.SalesOrders.Add(new Erp.Api.SalesOrder($"SO-{invoiceId}", "T-001", "LE-001", customerId,
            Erp.Api.SoStatus.Invoiced, Fin, at));
        db.Journals.Add(new Erp.Api.Journal($"J-CO-{invoiceId}", "T-001", "LE-001", Erp.Api.JournalStatus.Posted,
            $"CO AR invoice fixture {invoiceId}",
            new List<Erp.Api.JournalLine>
            {
                new("1200", "Accounts Receivable", total, 0),
                new("4000", "Sales Revenue", 0, total),
            }, at, Fin, accountingDate: date));
        db.Invoices.Add(new Erp.Api.Invoice(invoiceId, "T-001", "LE-001", customerId, $"SO-{invoiceId}",
            $"EV-{invoiceId}", Erp.Api.InvoiceStatus.Posted, "BDT", date, date.AddDays(30), "NET30",
            total, 0m, total, $"J-CO-{invoiceId}", Fin, at, Fin, at));
        db.SaveChanges();
        return invoiceId;
    }

    private async Task PlantReceipt(string receiptId, string customerId, decimal amount, string currency,
        DateOnly valueDate)
    {
        await EnsureCustomer(customerId, valueDate);
        await using var db = new ErpDbContext(DbOptions);
        db.ReceiptCandidates.Add(new Erp.Api.ReceiptCandidate(receiptId, "T-001", "LE-001", customerId,
            $"BANK-{receiptId}", amount, currency, valueDate, "bank-transfer",
            Erp.Api.ReceiptCandidateStatus.Unapplied, null, Fin,
            new DateTimeOffset(valueDate.ToDateTime(new TimeOnly(10, 0)), TimeSpan.Zero)));
        db.SaveChanges();
    }
}
