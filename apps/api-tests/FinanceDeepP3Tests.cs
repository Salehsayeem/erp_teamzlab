using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Erp.Api.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

// FINANCE-deep P3 (ERP-FINANCE-019–026): supplier invoice capture with duplicate control,
// two-way match against procurement balances with named holds, jurisdictional tax resolution
// (P2 resolve consumed supplier-side), payment proposal → independent maker-checker approval →
// idempotent release over the provider-outcome stub, supplier credit/debit adjustments, and
// the 019 supplier tax-registration gate (PROC-owned file, FINANCE subroutes).
// Brief §7 items 14–21 + 28. Seeds exercised: R-FIN (U-003: ap:read/ap:approve/ap:override),
// R-FIN2 (U-015: ap:read + ap:write, NO approve/override), Q-F3 purchase_orders.currency.
// ORDER-INDEPENDENCE: every test creates its own suppliers, jurisdictions, tax code families
// and far-future periods (+100..+110 months — beyond every other suite's coverage), and plants
// its own purchase orders/receipts raw, so fixtures stay disjoint whichever order runs.

namespace Erp.Api.Tests;

public class FinanceDeepP3Tests : IClassFixture<TestApiFactory>
{
    private readonly TestApiFactory _factory;
    public FinanceDeepP3Tests(TestApiFactory factory) => _factory = factory;

    private const string Admin = "U-001";
    private const string Fin = "U-003";
    private const string FinMaker = "U-015"; // R-FIN2: ap:read + ap:write, NO ap:approve/ap:override

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);
    private static DateOnly MonthStart(DateOnly d) => new(d.Year, d.Month, 1);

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

    // a dedicated far-future open period the other suites never touch (P1 materializes only
    // 2029..2033 from its calendars; P2 covers +90..+98) — AP postings need an open period
    private async Task<(string periodId, DateOnly inside)> CreatePeriod(int monthsAhead, string tag)
    {
        var start = MonthStart(Today).AddMonths(monthsAhead);
        var res = await PostAsync("/api/v1/fiscal-periods",
            new { name = $"{start:yyyy-MM}-p3{tag}", startDate = start, endDate = start.AddMonths(1).AddDays(-1) }, Admin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return ((await Json(res)).GetProperty("data").GetProperty("id").GetString()!, start.AddDays(14));
    }

    private async Task<string> CreateSupplier(string tag)
    {
        var res = await PostAsync("/api/v1/suppliers",
            new { name = $"Supplier P3 {tag}", taxId = $"TIN-P3-{tag}", email = $"p3-{tag}@supplier.test" }, Admin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
    }

    private async Task<string> CreateTaxCode(string code, decimal rate, string basis, bool recoverable,
        DateOnly from, DateOnly? to = null, string? reason = null)
    {
        var res = await PostAsync("/api/v1/tax-codes",
            new { code, ratePct = rate, basis, recoverable, effectiveFrom = from, effectiveTo = to, reason }, Fin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
    }

    private async Task<string> CreateJurisdiction(string code, string country, string[]? facts = null)
    {
        var res = await PostAsync("/api/v1/tax-jurisdictions",
            new { code, name = $"{code} revenue authority", country, roundingMethod = "HalfUp",
                requiredFacts = facts ?? Array.Empty<string>(), allowProvisionalEvidence = false }, Fin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
    }

    private async Task CreateProfile(string jurisdictionCode, string taxCodeCode)
    {
        var res = await PostAsync("/api/v1/tax-profiles",
            new { jurisdictionCode, name = $"{jurisdictionCode} standard", treatment = "Standard",
                taxCodeCode, withholdingRatePct = (decimal?)null }, Fin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
    }

    // plant a RECEIVED purchase order with one line + a full receipt so the two-way match has
    // procurement balances to compare against (raw context — the PO approval flow is PROC-owned)
    private void PlantPo(string poId, string supplierId, string sku, decimal qty, decimal price,
        string? currency = null, bool withReceipt = true)
    {
        var options = new DbContextOptionsBuilder<ErpDbContext>().UseNpgsql(_factory.ConnectionString).Options;
        using var db = new ErpDbContext(options);
        var po = currency is null
            ? new Erp.Api.PurchaseOrder(poId, "T-001", "LE-001", supplierId, Erp.Api.PoStatus.Received, Fin, DateTimeOffset.UtcNow)
            : new Erp.Api.PurchaseOrder(poId, "T-001", "LE-001", supplierId, Erp.Api.PoStatus.Received, Fin,
                DateTimeOffset.UtcNow, Currency: currency);
        po.Lines.Add(new Erp.Api.PoLine($"{poId}-L1", sku, $"{sku} probe item", qty, price));
        db.PurchaseOrders.Add(po);
        if (withReceipt)
            db.Receipts.Add(new Erp.Api.Receipt($"{poId}-R1", "T-001", "LE-001", poId, sku, qty,
                DateTimeOffset.UtcNow, Fin));
        db.SaveChanges();
    }

    private static object InvLine(string sku, decimal qty, decimal price, string account = "5100") =>
        new { itemSku = sku, description = $"{sku} description", qty, unitPrice = price, accountCode = account };

    private static object CaptureBody(string supplierId, string documentNo, DateOnly invoiceDate,
        object[] lines, string? poId = null, string? taxCountry = null,
        Dictionary<string, string>? taxFacts = null, bool reverseCharge = false,
        string currency = "BDT", DateOnly? dueDate = null) =>
        new { supplierId, supplierDocumentNo = documentNo, invoiceDate, currency, lines, poId,
            taxCountry, taxFacts, reverseCharge,
            dueDate = dueDate ?? invoiceDate.AddDays(30),
            discountDays = 0, discountPct = 0m };

    private async Task<JsonElement> Capture(string supplierId, string documentNo, DateOnly invoiceDate,
        object[] lines, string? poId = null, string? taxCountry = null,
        Dictionary<string, string>? taxFacts = null, bool reverseCharge = false,
        string token = Fin, string currency = "BDT", DateOnly? dueDate = null)
    {
        var res = await PostAsync("/api/v1/supplier-invoices",
            CaptureBody(supplierId, documentNo, invoiceDate, lines, poId, taxCountry, taxFacts,
                reverseCharge, currency, dueDate), token);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await Json(res)).GetProperty("data");
    }

    // capture + approve (no tax) → a posted payable ready for proposals/adjustments
    private async Task<string> CreateApprovedPayable(string supplierId, string documentNo, DateOnly date,
        decimal net)
    {
        var inv = await Capture(supplierId, documentNo, date, new[] { InvLine("SKU-P3", 1m, net) });
        var approved = await PostAsync($"/api/v1/supplier-invoices/{inv.GetProperty("id").GetString()}/approvals",
            new { }, Admin);
        if (approved.StatusCode != HttpStatusCode.OK)
            Assert.Fail($"approve {(int)approved.StatusCode}: {await approved.Content.ReadAsStringAsync()}");
        return inv.GetProperty("id").GetString()!;
    }

    private async Task<string> CreateApprovedProposal(string tag, string bank, DateOnly asOf, string token = Fin)
    {
        var res = await PostAsync("/api/v1/payment-proposals", new { bankAccount = bank, asOf }, token);
        if (res.StatusCode != HttpStatusCode.Created)
            Assert.Fail($"proposal {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
    }

    // upsert: the per-class database is shared by all tests, so each test pins its own limit
    private void PlantSetting(string key, string value)
    {
        var options = new DbContextOptionsBuilder<ErpDbContext>().UseNpgsql(_factory.ConnectionString).Options;
        using var db = new ErpDbContext(options);
        var existing = db.FinanceSettings
            .Where(s => s.TenantId == "T-001" && s.LegalEntityId == "LE-001" && s.Key == key)
            .ToList();
        db.RemoveRange(existing);
        db.FinanceSettings.Add(new Erp.Api.FinanceSetting($"FS-P3-{key}", "T-001", "LE-001", key, value,
            null, Admin, DateTimeOffset.UtcNow));
        db.SaveChanges();
    }

    // 022 AC1/AC2 — a repeated supplier/document/currency/amount/date key is surfaced BEFORE
    // approval with a link to the prior invoice; the documented override records reason and
    // approver and NEVER deletes the duplicate warning; the duplicate cannot be approved while
    // unresolved; overrides are ap:override-gated; uniqueness is entity-scoped by construction.
    [Fact]
    public async Task Duplicate_Key_Surfaced_PreApproval_Override_Records_And_Keeps_Warning()
    {
        var supplier = await CreateSupplier("dup");
        var date = Today;
        var lines = new[] { InvLine("SKU-P3D", 2m, 50m) };

        var first = await Capture(supplier, "DOC-P3-DUP-1", date, lines);
        var firstId = first.GetProperty("id").GetString()!;

        // identical keys → 409 with the prior invoice linked + the duplicate still captured
        var again = await PostAsync("/api/v1/supplier-invoices",
            CaptureBody(supplier, "DOC-P3-DUP-1", date, lines), Fin);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var dup = await Json(again);
        Assert.Equal("DUPLICATE_SUPPLIER_INVOICE", dup.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(firstId, dup.GetProperty("error").GetProperty("priorInvoiceId").GetString());
        var dupId = dup.GetProperty("error").GetProperty("invoice").GetProperty("id").GetString()!;

        // the duplicate document exists with the warning attached, before any approval (022 AC1)
        var stored = await GetAsync($"/api/v1/supplier-invoices/{dupId}", Fin);
        Assert.True(stored.GetProperty("success").GetBoolean());
        Assert.Equal(firstId, stored.GetProperty("data").GetProperty("duplicateOfId").GetString());

        // different amount → different key → no duplicate
        var other = await Capture(supplier, "DOC-P3-DUP-2", date, new[] { InvLine("SKU-P3D", 3m, 50m) });
        Assert.Null(other.GetProperty("duplicateOfId").GetString());

        // approval blocked while the duplicate is unresolved
        var blocked = await PostAsync($"/api/v1/supplier-invoices/{dupId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("AP_DUPLICATE_UNRESOLVED", (await Json(blocked)).GetProperty("error").GetProperty("code").GetString());

        // override is ap:override-gated and needs a reason
        var maker = await PostAsync($"/api/v1/supplier-invoices/{dupId}/duplicate-overrides",
            new { reason = "confirmed genuine recurring billing" }, FinMaker);
        Assert.Equal(HttpStatusCode.Forbidden, maker.StatusCode);
        var noReason = await PostAsync($"/api/v1/supplier-invoices/{dupId}/duplicate-overrides",
            new { reason = "" }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.Equal("AP_OVERRIDE_REASON_REQUIRED", (await Json(noReason)).GetProperty("error").GetProperty("code").GetString());

        // the override records reason + approver and KEEPS the warning (022 AC2)
        var ok = await PostAsync($"/api/v1/supplier-invoices/{dupId}/duplicate-overrides",
            new { reason = "confirmed genuine recurring billing" }, Fin);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var overridden = (await Json(ok)).GetProperty("data");
        Assert.Equal(firstId, overridden.GetProperty("duplicateOfId").GetString());
        Assert.Equal("confirmed genuine recurring billing", overridden.GetProperty("duplicateOverrideReason").GetString());
        Assert.Equal(Fin, overridden.GetProperty("duplicateOverrideBy").GetString());

        // re-overriding is a state conflict; approval now proceeds
        var twice = await PostAsync($"/api/v1/supplier-invoices/{dupId}/duplicate-overrides",
            new { reason = "second override" }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
        Assert.Equal("AP_OVERRIDE_STATE_ERROR", (await Json(twice)).GetProperty("error").GetProperty("code").GetString());
        var approved = await PostAsync($"/api/v1/supplier-invoices/{dupId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);

        // unknown invoice ids are 404s
        var ghost = await GetRawAsync("/api/v1/supplier-invoices/APV-9999", Fin);
        Assert.Equal(HttpStatusCode.NotFound, ghost.StatusCode);
    }

    // 020 AC1/AC2 (Q-F2 two-way + price tolerance, Q-F3 currency) — an invoice inside the
    // configured qty/price tolerances matches clean and is eligible for approval; outside any
    // tolerance it is held with a NAMED reason and never proceeds as a clean match; the
    // procurement-balances currency gap is closed (Q-F3: purchase_orders.currency, default BDT).
    [Fact]
    public async Task Out_Of_Tolerance_Match_Names_Hold_And_Never_Clean_Matches()
    {
        var supplier = await CreateSupplier("match");
        var date = Today;
        PlantPo("PO-P3M1", supplier, "SKU-P3M", 10m, 10m);

        // Q-F3: the balances endpoint now populates the PO currency (was a documented null)
        var balances = await GetAsync("/api/v1/procurement-balances?orderId=PO-P3M1", Fin);
        Assert.True(balances.GetProperty("success").GetBoolean());
        Assert.Equal("BDT", balances.GetProperty("data").GetProperty("currency").GetString());

        // qty tolerance miss: invoiced 8 vs accepted 10 (20% short, 5% tolerance) → named hold
        var shortInv = await Capture(supplier, "DOC-P3-MQ", date, new[] { InvLine("SKU-P3M", 8m, 10m) }, poId: "PO-P3M1");
        var shortId = shortInv.GetProperty("id").GetString()!;
        var qtyMatch = await PostAsync($"/api/v1/supplier-invoices/{shortId}/matches",
            new { qtyTolerancePct = 5m, priceTolerancePct = 2m }, Fin);
        Assert.Equal(HttpStatusCode.Created, qtyMatch.StatusCode);
        var qtyBody = (await Json(qtyMatch)).GetProperty("data");
        Assert.Equal("OnHold", qtyBody.GetProperty("result").GetString());
        Assert.Contains("qty", qtyBody.GetProperty("holdReason").GetString());
        var held = await GetAsync($"/api/v1/supplier-invoices/{shortId}", Fin);
        Assert.Equal("OnHold", held.GetProperty("data").GetProperty("status").GetString());

        // a held invoice cannot be approved as a clean match (020 AC2)
        var blocked = await PostAsync($"/api/v1/supplier-invoices/{shortId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("AP_INVOICE_ON_HOLD", (await Json(blocked)).GetProperty("error").GetProperty("code").GetString());

        // re-matching the same invoice is a state conflict
        var rematch = await PostAsync($"/api/v1/supplier-invoices/{shortId}/matches",
            new { qtyTolerancePct = 5m, priceTolerancePct = 2m }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, rematch.StatusCode);
        Assert.Equal("AP_MATCH_STATE_ERROR", (await Json(rematch)).GetProperty("error").GetProperty("code").GetString());

        // price tolerance miss: 10.00 → 12.00 on the PO line (20% variance, 2% tolerance)
        var priceInv = await Capture(supplier, "DOC-P3-MP", date, new[] { InvLine("SKU-P3M", 10m, 12m) }, poId: "PO-P3M1");
        var priceId = priceInv.GetProperty("id").GetString()!;
        var priceMatch = await PostAsync($"/api/v1/supplier-invoices/{priceId}/matches",
            new { qtyTolerancePct = 5m, priceTolerancePct = 2m }, Fin);
        var priceBody = (await Json(priceMatch)).GetProperty("data");
        Assert.Equal("OnHold", priceBody.GetProperty("result").GetString());
        Assert.Contains("price", priceBody.GetProperty("holdReason").GetString());

        // inside both tolerances → clean match, eligible for approval (020 AC1)
        var okInv = await Capture(supplier, "DOC-P3-MOK", date, new[] { InvLine("SKU-P3M", 10m, 10.1m) }, poId: "PO-P3M1");
        var okId = okInv.GetProperty("id").GetString()!;
        var okMatch = await PostAsync($"/api/v1/supplier-invoices/{okId}/matches",
            new { qtyTolerancePct = 5m, priceTolerancePct = 2m }, Fin);
        var okBody = (await Json(okMatch)).GetProperty("data");
        Assert.Equal("Matched", okBody.GetProperty("result").GetString());
        Assert.Null(okBody.GetProperty("holdReason").GetString());

        // a PO invoice must be matched before it can be approved
        var unmatched = await Capture(supplier, "DOC-P3-MU", date, new[] { InvLine("SKU-P3M", 10m, 10m) }, poId: "PO-P3M1");
        var unmatchedId = unmatched.GetProperty("id").GetString()!;
        var noMatch = await PostAsync($"/api/v1/supplier-invoices/{unmatchedId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, noMatch.StatusCode);
        Assert.Equal("AP_INVOICE_NOT_MATCHED", (await Json(noMatch)).GetProperty("error").GetProperty("code").GetString());

        // a non-PO invoice carries no match source
        var nonPo = await Capture(supplier, "DOC-P3-MNP", date, new[] { InvLine("SKU-P3M", 1m, 5m) });
        var nonPoId = nonPo.GetProperty("id").GetString()!;
        var noSource = await PostAsync($"/api/v1/supplier-invoices/{nonPoId}/matches", new { }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, noSource.StatusCode);
        Assert.Equal("AP_MATCH_SOURCE_MISSING", (await Json(noSource)).GetProperty("error").GetProperty("code").GetString());

        // a currency mismatch between PO and invoice is a named hold too (Q-F3 closes the blind spot)
        var fx = await CreateSupplier("matchfx");
        PlantPo("PO-P3M2", fx, "SKU-P3X", 5m, 20m, currency: "USD");
        var fxInv = await Capture(fx, "DOC-P3-MFX", date, new[] { InvLine("SKU-P3X", 5m, 20m) }, poId: "PO-P3M2");
        var fxId = fxInv.GetProperty("id").GetString()!;
        var fxMatch = await PostAsync($"/api/v1/supplier-invoices/{fxId}/matches", new { }, Fin);
        var fxBody = (await Json(fxMatch)).GetProperty("data");
        Assert.Equal("OnHold", fxBody.GetProperty("result").GetString());
        Assert.Contains("currency", fxBody.GetProperty("holdReason").GetString());

        // unknown invoice id → 404
        var ghost = await PostAsync("/api/v1/supplier-invoices/APV-9999/matches", new { }, Fin);
        Assert.Equal(HttpStatusCode.NotFound, ghost.StatusCode);
    }

    // house rule (item 16) — approval posts the balanced AP journal (Dr expense + input-VAT
    // control line / Cr AP) behind the FinanceGuards period lock, with the tax component from
    // the effective rule revision (021 AC1), and the whole multi-step write commits in ONE
    // SaveChanges: a period-guard rejection leaves NO journal behind.
    [Fact]
    public async Task Approval_Posts_Balanced_Journal_With_Control_Lines_Behind_Period_Guard()
    {
        var (periodId, date) = await CreatePeriod(101, "apj");
        await CreateTaxCode("VAT-P3A", 10m, "Standard", recoverable: true, Today.AddYears(-1));
        await CreateJurisdiction("JP3A", "QP");
        await CreateProfile("JP3A", "VAT-P3A");
        var supplier = await CreateSupplier("apj");

        var inv = await Capture(supplier, "DOC-P3-J1", date,
            new[] { InvLine("SKU-P3J", 10m, 10m) }, taxCountry: "QP",
            taxFacts: new Dictionary<string, string> { ["place_of_supply"] = "QP" });
        var invId = inv.GetProperty("id").GetString()!;
        // tax resolved from the jurisdictional profile + effective rule version (021 AC1)
        Assert.Equal("Resolved", inv.GetProperty("taxResolution").GetString());
        Assert.Equal("JP3A", inv.GetProperty("taxJurisdictionCode").GetString());
        Assert.Equal("VAT-P3A", inv.GetProperty("taxCodeCode").GetString());

        var approved = await PostAsync($"/api/v1/supplier-invoices/{invId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var body = (await Json(approved)).GetProperty("data");
        Assert.Equal("Approved", body.GetProperty("status").GetString());
        Assert.Equal(10.00m, body.GetProperty("taxAmount").GetDecimal());
        Assert.Equal(110.00m, body.GetProperty("amountTotal").GetDecimal());
        var journalId = body.GetProperty("journalId").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(journalId));

        // balanced: Dr expense 100.00 (+10.00 input-VAT control line) = Cr AP 110.00
        JsonElement journals;
        journals = await GetAsync("/api/v1/journals", Admin);
        var journal = journals.GetProperty("data").EnumerateArray()
            .First(j => j.GetProperty("id").GetString() == journalId);
        Assert.Equal("Posted", journal.GetProperty("status").GetString());
        var lines = journal.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(lines.Sum(l => l.GetProperty("debit").GetDecimal()),
            lines.Sum(l => l.GetProperty("credit").GetDecimal()));
        Assert.Equal(110.00m, lines.Single(l => l.GetProperty("accountCode").GetString() == "2100")
            .GetProperty("credit").GetDecimal());
        Assert.Equal(10.00m, lines.Where(l => l.GetProperty("accountCode").GetString() == "1450")
            .Sum(l => l.GetProperty("debit").GetDecimal()));
        Assert.Equal(100.00m, lines.Where(l => l.GetProperty("accountCode").GetString() == "5100")
            .Sum(l => l.GetProperty("debit").GetDecimal()));

        PlantSetting("finance.payment_approval_limit", "100000");

        // the period lock is part of the same atomic write: an approval dated outside every
        // fiscal period names the guard error and leaves NO journal behind
        var stranded = await Capture(supplier, "DOC-P3-J2", Today.AddYears(-2),
            new[] { InvLine("SKU-P3J", 1m, 10m) });
        var strandedId = stranded.GetProperty("id").GetString()!;
        var locked = await PostAsync($"/api/v1/supplier-invoices/{strandedId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, locked.StatusCode);
        Assert.Equal("PERIOD_NOT_CONFIGURED", (await Json(locked)).GetProperty("error").GetProperty("code").GetString());
        journals = await GetAsync("/api/v1/journals", Admin);
        Assert.DoesNotContain(journals.GetProperty("data").EnumerateArray(),
            j => j.GetProperty("memo").GetString()!.Contains(strandedId, StringComparison.Ordinal));

        // approving twice is a state conflict
        var twice = await PostAsync($"/api/v1/supplier-invoices/{invId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
        Assert.Equal("AP_INVOICE_APPROVAL_ERROR", (await Json(twice)).GetProperty("error").GetProperty("code").GetString());

        // unknown invoice → 404
        var ghost = await PostAsync("/api/v1/supplier-invoices/APV-9999/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.NotFound, ghost.StatusCode);
    }

    // 017/sketch 17 — maker-checker holds on all three approval surfaces: the preparer can
    // never approve their own invoice, payment batch or supplier adjustment.
    [Fact]
    public async Task Self_Approval_Rejected_On_Invoice_Payment_Batch_And_Adjustment()
    {
        var (periodId, date) = await CreatePeriod(102, "self");
        PlantSetting("finance.payment_approval_limit", "100000");
        var supplier = await CreateSupplier("self");
        var invId = await CreateApprovedPayable(supplier, "DOC-P3-S1", date, 60m);

        // invoice: preparer cannot approve their own
        var selfInv = await Capture(supplier, "DOC-P3-S2", date, new[] { InvLine("SKU-P3S", 1m, 40m) });
        var selfInvId = selfInv.GetProperty("id").GetString()!;
        var invSelf = await PostAsync($"/api/v1/supplier-invoices/{selfInvId}/approvals", new { }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, invSelf.StatusCode);
        Assert.Equal("AP_INVOICE_APPROVAL_ERROR", (await Json(invSelf)).GetProperty("error").GetProperty("code").GetString());
        var invOk = await PostAsync($"/api/v1/supplier-invoices/{selfInvId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, invOk.StatusCode);

        // payment batch: preparer cannot approve their own proposal
        var proposalId = await CreateApprovedProposal("self", "BANK-P3-S", date.AddDays(31));
        var paySelf = await PostAsync($"/api/v1/payment-proposals/{proposalId}/approvals", new { }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, paySelf.StatusCode);
        Assert.Equal("PAYMENT_APPROVAL_ERROR", (await Json(paySelf)).GetProperty("error").GetProperty("code").GetString());
        var payOk = await PostAsync($"/api/v1/payment-proposals/{proposalId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, payOk.StatusCode);

        // supplier adjustment: preparer cannot approve their own
        var adj = await PostAsync("/api/v1/supplier-adjustments",
            new { invoiceId = invId, kind = "Credit", amount = 10m, reason = "price correction",
                taxTreatmentOverride = (string?)null }, Fin);
        Assert.Equal(HttpStatusCode.Created, adj.StatusCode);
        var adjId = (await Json(adj)).GetProperty("data").GetProperty("id").GetString()!;
        var adjSelf = await PostAsync($"/api/v1/supplier-adjustments/{adjId}/approvals", new { }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, adjSelf.StatusCode);
        Assert.Equal("SUPPLIER_ADJUSTMENT_APPROVAL_ERROR", (await Json(adjSelf)).GetProperty("error").GetProperty("code").GetString());
        var adjOk = await PostAsync($"/api/v1/supplier-adjustments/{adjId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, adjOk.StatusCode);
    }

    // 024 AC1/AC2 — a batch above the configured limit is not releasable until an approver who
    // is not the preparer approves it; ANY membership change after approval resets the approval
    // state (Invalidated), and revalidation re-derives Proposed only while items stay payable.
    [Fact]
    public async Task Batch_Above_Limit_Needs_Independent_Approval_And_Changes_Reset_It()
    {
        var (periodId, date) = await CreatePeriod(103, "lim");
        PlantSetting("finance.payment_approval_limit", "100");
        var supplier = await CreateSupplier("lim");
        var inv1 = await CreateApprovedPayable(supplier, "DOC-P3-L1", date, 70m);
        var inv2 = await CreateApprovedPayable(supplier, "DOC-P3-L2", date, 80m);

        var created = await PostAsync("/api/v1/payment-proposals",
            new { bankAccount = "BANK-P3-L", asOf = date.AddDays(30) }, Fin);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var proposal = (await Json(created)).GetProperty("data");
        var proposalId = proposal.GetProperty("id").GetString()!;
        var items = proposal.GetProperty("items").EnumerateArray().ToList();
        // each due payable included EXACTLY once (023 AC1) — the per-class database may carry
        // payables from earlier tests, so this pins OUR two without pinning the total
        Assert.Equal(1, items.Count(i => i.GetProperty("invoiceId").GetString() == inv1));
        Assert.Equal(1, items.Count(i => i.GetProperty("invoiceId").GetString() == inv2));

        // above the limit → not releasable before independent approval (024 AC1)
        var early = await PostAsync($"/api/v1/payment-proposals/{proposalId}/releases",
            new { providerOutcome = (string?)null }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Equal("PAYMENT_RELEASE_BLOCKED", (await Json(early)).GetProperty("error").GetProperty("code").GetString());

        // preparer cannot approve their own batch
        var self = await PostAsync($"/api/v1/payment-proposals/{proposalId}/approvals", new { }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        var approved = await PostAsync($"/api/v1/payment-proposals/{proposalId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal("Approved", (await Json(approved)).GetProperty("data").GetProperty("status").GetString());

        // ANY membership change resets the approval state (024 AC2)
        var amend = await PostAsync($"/api/v1/payment-proposals/{proposalId}/amendments",
            new { removeInvoiceId = inv2 }, Fin);
        Assert.Equal(HttpStatusCode.OK, amend.StatusCode);
        Assert.Equal("Invalidated", (await Json(amend)).GetProperty("data").GetProperty("status").GetString());

        // release still refused until the batch is re-approved: the reset state is Invalidated,
        // which blocks release as a state conflict (not a limit conflict)
        var blocked = await PostAsync($"/api/v1/payment-proposals/{proposalId}/releases",
            new { providerOutcome = (string?)null }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("PAYMENT_PROPOSAL_STATE_ERROR", (await Json(blocked)).GetProperty("error").GetProperty("code").GetString());

        // revalidation re-derives the proposal (the remaining item is still payable) → Proposed
        var revalidated = await PostAsync($"/api/v1/payment-proposals/{proposalId}/revalidations", new { }, Fin);
        Assert.Equal(HttpStatusCode.OK, revalidated.StatusCode);
        var rebody = (await Json(revalidated)).GetProperty("data");
        Assert.Equal("Proposed", rebody.GetProperty("status").GetString());
        // the removed invoice is gone; inv1 (still payable) survives exactly once
        Assert.Equal(1, rebody.GetProperty("items").EnumerateArray()
            .Count(i => i.GetProperty("invoiceId").GetString() == inv1));
        Assert.DoesNotContain(rebody.GetProperty("items").EnumerateArray(),
            i => i.GetProperty("invoiceId").GetString() == inv2);
        // the removed invoice comes back as an exclusion with a reason (023 AC1)
        Assert.Contains(rebody.GetProperty("exclusions").EnumerateArray(),
            e => e.GetProperty("invoiceId").GetString() == inv2);

        // re-approve and release below-the-wire — approver ≠ preparer releases
        var reApproved = await PostAsync($"/api/v1/payment-proposals/{proposalId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, reApproved.StatusCode);
        var released = await PostAsync($"/api/v1/payment-proposals/{proposalId}/releases",
            new { providerOutcome = "Settled" }, Admin);
        Assert.Equal(HttpStatusCode.OK, released.StatusCode);
        Assert.Equal("Released", (await Json(released)).GetProperty("data").GetProperty("status").GetString());

        // releasing a released batch is a state conflict; unknown proposal → 404
        var again = await PostAsync($"/api/v1/payment-proposals/{proposalId}/releases",
            new { providerOutcome = (string?)null }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var ghost = await PostAsync("/api/v1/payment-proposals/PPP-9999/releases", new { }, Admin);
        Assert.Equal(HttpStatusCode.NotFound, ghost.StatusCode);
    }

    // 025 AC1/AC2 — a retried release with the SAME idempotency key creates ONE provider
    // instruction and returns the same external reference; a rejected payment never marks the
    // payable settled and creates a reconciliation exception carrying the provider reason.
    [Fact]
    public async Task Release_Retry_Same_Key_Is_One_Instruction_And_Rejected_Never_Settles()
    {
        var (periodId, date) = await CreatePeriod(104, "rel");
        PlantSetting("finance.payment_approval_limit", "100000");
        var supplier = await CreateSupplier("rel");
        var invId = await CreateApprovedPayable(supplier, "DOC-P3-R1", date, 55m);
        var proposalId = await CreateApprovedProposal("rel", "BANK-P3-R", date.AddDays(31));

        var first = await PostAsync($"/api/v1/payment-proposals/{proposalId}/releases",
            new { providerOutcome = "Rejected" }, Admin, idempotencyKey: "P3-REL-1");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstBody = await Json(first);
        Assert.Equal("Released", firstBody.GetProperty("data").GetProperty("status").GetString());
        var instruction = firstBody.GetProperty("data").GetProperty("instructions").EnumerateArray()
            .Single(i => i.GetProperty("invoiceId").GetString() == invId);
        Assert.Equal("Rejected", instruction.GetProperty("status").GetString());
        Assert.False(string.IsNullOrWhiteSpace(instruction.GetProperty("externalRef").GetString()));
        Assert.Contains("Rejected", instruction.GetProperty("providerReason").GetString());
        var externalRef = instruction.GetProperty("externalRef").GetString()!;

        // the payable is NOT settled and a reconciliation exception carries the provider reason
        var stored = await GetAsync($"/api/v1/supplier-invoices/{invId}", Fin);
        Assert.Equal("Approved", stored.GetProperty("data").GetProperty("status").GetString());
        var exceptions = await GetAsync("/api/v1/payment-reconciliation-exceptions", Fin);
        var flagged = exceptions.GetProperty("data").EnumerateArray()
            .Single(e => e.GetProperty("invoiceId").GetString() == invId);
        Assert.Equal(proposalId, flagged.GetProperty("proposalId").GetString());
        Assert.Contains("Rejected", flagged.GetProperty("providerReason").GetString());

        // retry with the SAME key → same reference, still exactly ONE instruction (025 AC1)
        var retry = await PostAsync($"/api/v1/payment-proposals/{proposalId}/releases",
            new { providerOutcome = "Rejected" }, Admin, idempotencyKey: "P3-REL-1");
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var retryBody = await Json(retry);
        Assert.Equal(externalRef, retryBody.GetProperty("data").GetProperty("instructions").EnumerateArray()
            .Single(i => i.GetProperty("invoiceId").GetString() == invId).GetProperty("externalRef").GetString());
        var all = await GetAsync("/api/v1/payment-instructions", Fin);
        Assert.Single(all.GetProperty("data").EnumerateArray()
            .Where(i => i.GetProperty("proposalId").GetString() == proposalId));

        // the same key with a DIFFERENT payload is an idempotency conflict, not a silent replay
        var conflict = await PostAsync($"/api/v1/payment-proposals/{proposalId}/releases",
            new { providerOutcome = "Settled" }, Admin, idempotencyKey: "P3-REL-1");
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("IDEMPOTENCY_CONFLICT", (await Json(conflict)).GetProperty("error").GetProperty("code").GetString());

        // a settled outcome DOES settle the payable (positive path, new invoice + proposal)
        var inv2 = await CreateApprovedPayable(supplier, "DOC-P3-R2", date, 66m);
        var proposal2 = await CreateApprovedProposal("rel2", "BANK-P3-R2", date.AddDays(31));
        var ok = await PostAsync($"/api/v1/payment-proposals/{proposal2}/releases",
            new { providerOutcome = "Settled" }, Admin);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var settled = await GetAsync($"/api/v1/supplier-invoices/{inv2}", Fin);
        Assert.Equal("Settled", settled.GetProperty("data").GetProperty("status").GetString());
        var settledBody = (await Json(ok)).GetProperty("data");
        Assert.Equal("Settled", settledBody.GetProperty("instructions").EnumerateArray()
            .Single(i => i.GetProperty("invoiceId").GetString() == inv2).GetProperty("status").GetString());
    }

    // 025 edge — an UNKNOWN provider outcome stays pending investigation: the instruction keeps
    // the Unknown state, the payable is never auto-classified as paid, and no reconciliation
    // exception (that state belongs to rejected/returned) is fabricated for it.
    [Fact]
    public async Task Unknown_Outcome_Stays_Pending_And_Never_Auto_Pays()
    {
        var (periodId, date) = await CreatePeriod(105, "unk");
        PlantSetting("finance.payment_approval_limit", "100000");
        var supplier = await CreateSupplier("unk");
        var invId = await CreateApprovedPayable(supplier, "DOC-P3-U1", date, 44m);
        var proposalId = await CreateApprovedProposal("unk", "BANK-P3-U", date.AddDays(31));

        var res = await PostAsync($"/api/v1/payment-proposals/{proposalId}/releases",
            new { providerOutcome = "Unknown" }, Admin);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = (await Json(res)).GetProperty("data");
        Assert.Equal("Released", body.GetProperty("status").GetString());
        Assert.Equal("Unknown", body.GetProperty("instructions").EnumerateArray()
            .Single(i => i.GetProperty("invoiceId").GetString() == invId).GetProperty("status").GetString());

        // the payable is NOT marked settled by an unknown outcome
        var stored = await GetAsync($"/api/v1/supplier-invoices/{invId}", Fin);
        Assert.Equal("Approved", stored.GetProperty("data").GetProperty("status").GetString());
        Assert.Null(stored.GetProperty("data").GetProperty("settledAt").GetString());

        // no exception is fabricated for a pending investigation
        var exceptions = await GetAsync("/api/v1/payment-reconciliation-exceptions", Fin);
        Assert.DoesNotContain(exceptions.GetProperty("data").EnumerateArray(),
            e => e.GetProperty("invoiceId").GetString() == invId);

        // the instruction board keeps the Unknown row visible for investigation
        var board = await GetAsync("/api/v1/payment-instructions", Fin);
        Assert.Contains(board.GetProperty("data").EnumerateArray(),
            i => i.GetProperty("invoiceId").GetString() == invId && i.GetProperty("status").GetString() == "Unknown");
    }

    // 026 AC1/edge — a credit note applied to an approved invoice reduces the open balance by
    // the applied amount and KEEPS its own document id; a credit exceeding the remaining
    // balance stays unapplied (never silently discarded) and later credits see the reduced
    // balance; a jurisdiction-inconsistent tax treatment needs ap:override approval (026 AC2).
    [Fact]
    public async Task Credit_Over_Remaining_Balance_Stays_Unapplied_And_Override_Needs_Authority()
    {
        var (periodId, date) = await CreatePeriod(106, "cr");
        var supplier = await CreateSupplier("cr");
        var invId = await CreateApprovedPayable(supplier, "DOC-P3-C1", date, 100m);

        // a credit exceeding the remaining balance: applied 100, unapplied 50 RETAINED
        var big = await PostAsync("/api/v1/supplier-adjustments",
            new { invoiceId = invId, kind = "Credit", amount = 150m, reason = "overpayment credit",
                taxTreatmentOverride = (string?)null }, Fin);
        Assert.Equal(HttpStatusCode.Created, big.StatusCode);
        var bigId = (await Json(big)).GetProperty("data").GetProperty("id").GetString()!;
        var bigOk = await PostAsync($"/api/v1/supplier-adjustments/{bigId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, bigOk.StatusCode);
        var bigBody = (await Json(bigOk)).GetProperty("data");
        Assert.Equal(100m, bigBody.GetProperty("appliedAmount").GetDecimal());
        Assert.Equal(50m, bigBody.GetProperty("unappliedAmount").GetDecimal());

        // the next credit sees the REDUCED balance: applied 0, unapplied 100 retained
        var next = await PostAsync("/api/v1/supplier-adjustments",
            new { invoiceId = invId, kind = "Credit", amount = 100m, reason = "second credit",
                taxTreatmentOverride = (string?)null }, Fin);
        var nextId = (await Json(next)).GetProperty("data").GetProperty("id").GetString()!;
        var nextOk = await PostAsync($"/api/v1/supplier-adjustments/{nextId}/approvals", new { }, Admin);
        var nextBody = (await Json(nextOk)).GetProperty("data");
        Assert.Equal(0m, nextBody.GetProperty("appliedAmount").GetDecimal());
        Assert.Equal(100m, nextBody.GetProperty("unappliedAmount").GetDecimal());

        // both documents persist with their own ids + unapplied amounts (never discarded)
        var ledger = await GetAsync("/api/v1/supplier-adjustments", Fin);
        var rows = ledger.GetProperty("data").EnumerateArray()
            .Where(a => a.GetProperty("invoiceId").GetString() == invId).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal("SAD", r.GetProperty("id").GetString()![..3]));

        // a debit increases the payable and applies in full, posting its journal
        var debit = await PostAsync("/api/v1/supplier-adjustments",
            new { invoiceId = invId, kind = "Debit", amount = 30m, reason = "missed freight",
                taxTreatmentOverride = (string?)null }, Fin);
        Assert.Equal(HttpStatusCode.Created, debit.StatusCode);
        var debitId = (await Json(debit)).GetProperty("data").GetProperty("id").GetString()!;
        var debitOk = await PostAsync($"/api/v1/supplier-adjustments/{debitId}/approvals", new { }, Admin);
        var debitBody = (await Json(debitOk)).GetProperty("data");
        Assert.Equal(30m, debitBody.GetProperty("appliedAmount").GetDecimal());
        Assert.Equal(0m, debitBody.GetProperty("unappliedAmount").GetDecimal());
        Assert.False(string.IsNullOrWhiteSpace(debitBody.GetProperty("journalId").GetString()));

        // 026 AC2: a jurisdiction-inconsistent tax treatment needs authorized exception approval
        var overridden = await PostAsync("/api/v1/supplier-adjustments",
            new { invoiceId = invId, kind = "Credit", amount = 5m, reason = "tax reclass",
                taxTreatmentOverride = "reverse-charge treatment per ruling" }, Fin);
        Assert.Equal(HttpStatusCode.Created, overridden.StatusCode);
        var ovId = (await Json(overridden)).GetProperty("data").GetProperty("id").GetString()!;
        // (approval below runs under Admin who carries ap:override; the maker role is 403-swept in the authz test)
        var ovOk = await PostAsync($"/api/v1/supplier-adjustments/{ovId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, ovOk.StatusCode);

        // adjustments against a captured (unapproved) invoice are refused
        var raw = await Capture(supplier, "DOC-P3-C2", date, new[] { InvLine("SKU-P3C", 1m, 10m) });
        var rawId = raw.GetProperty("id").GetString()!;
        var tooEarly = await PostAsync("/api/v1/supplier-adjustments",
            new { invoiceId = rawId, kind = "Credit", amount = 5m, reason = "x",
                taxTreatmentOverride = (string?)null }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, tooEarly.StatusCode);
        Assert.Equal("AP_ADJUSTMENT_STATE_ERROR", (await Json(tooEarly)).GetProperty("error").GetProperty("code").GetString());

        var ghost = await PostAsync("/api/v1/supplier-adjustments",
            new { invoiceId = "APV-9999", kind = "Credit", amount = 5m, reason = "x" }, Fin);
        Assert.Equal(HttpStatusCode.NotFound, ghost.StatusCode);
    }

    // 019 AC1/AC2 + 021 AC2 — a tax-registered supplier cannot activate for tax-controlled
    // transactions while required jurisdiction fields are missing/failing validation; the
    // valid-from/to registration is resolved by the INVOICE TAX POINT date at capture; an
    // unresolved registration (or reverse charge without local config) flags the invoice
    // instead of assuming a rate, and a flagged invoice cannot be approved.
    [Fact]
    public async Task Tax_Registration_Gates_Activation_And_Capture_Resolves_By_Tax_Point()
    {
        var (periodId, date) = await CreatePeriod(107, "reg");
        await CreateTaxCode("VAT-P3B", 7.5m, "Standard", recoverable: true, Today.AddYears(-1));
        await CreateJurisdiction("JP3B", "QR", facts: new[] { "registration" });
        await CreateProfile("JP3B", "VAT-P3B");
        var supplier = await CreateSupplier("reg");

        // AC1: no registration at all → activation blocked
        var none = await PostAsync($"/api/v1/suppliers/{supplier}/tax-activations", new { }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, none.StatusCode);
        Assert.Equal("SUPPLIER_TAX_REGISTRATION_MISSING", (await Json(none)).GetProperty("error").GetProperty("code").GetString());

        // registration needs jurisdiction + number + validity window
        var badJur = await PostAsync($"/api/v1/suppliers/{supplier}/tax-registrations",
            new { jurisdictionCode = "GHOST", registrationNo = "REG-P3-X", validFrom = Today, validTo = Today.AddDays(30) }, Fin);
        Assert.Equal(HttpStatusCode.NotFound, badJur.StatusCode);
        var inverted = await PostAsync($"/api/v1/suppliers/{supplier}/tax-registrations",
            new { jurisdictionCode = "JP3B", registrationNo = "REG-P3-1", validFrom = Today.AddDays(5), validTo = Today }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, inverted.StatusCode);

        var registered = await PostAsync($"/api/v1/suppliers/{supplier}/tax-registrations",
            new { jurisdictionCode = "JP3B", registrationNo = "REG-P3-1", validFrom = Today.AddDays(1), validTo = Today.AddDays(30) }, Fin);
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);

        // the registration is not valid TODAY → activation fails configured validation
        var notYet = await PostAsync($"/api/v1/suppliers/{supplier}/tax-activations", new { }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, notYet.StatusCode);
        Assert.Equal("SUPPLIER_TAX_REGISTRATION_INVALID", (await Json(notYet)).GetProperty("error").GetProperty("code").GetString());

        // register valid today → activation proceeds
        var current = await PostAsync($"/api/v1/suppliers/{supplier}/tax-registrations",
            new { jurisdictionCode = "JP3B", registrationNo = "REG-P3-2", validFrom = Today.AddDays(-1), validTo = Today.AddDays(60) }, Fin);
        Assert.Equal(HttpStatusCode.Created, current.StatusCode);
        var activated = await PostAsync($"/api/v1/suppliers/{supplier}/tax-activations", new { }, Fin);
        Assert.Equal(HttpStatusCode.OK, activated.StatusCode);

        // AC2: the tax point INSIDE the window resolves the registration
        var inside = await Capture(supplier, "DOC-P3-T1", Today.AddDays(10),
            new[] { InvLine("SKU-P3T", 100m, 1m) }, taxCountry: "QR",
            taxFacts: new Dictionary<string, string> { ["registration"] = "REG-P3-2" });
        Assert.Equal("Resolved", inside.GetProperty("taxResolution").GetString());

        // a tax point AFTER the window → flagged unresolved, never an assumed rate
        var outside = await Capture(supplier, "DOC-P3-T2", Today.AddDays(90),
            new[] { InvLine("SKU-P3T", 100m, 1m) }, taxCountry: "QR",
            taxFacts: new Dictionary<string, string> { ["registration"] = "REG-P3-2" });
        Assert.Equal("Unresolved", outside.GetProperty("taxResolution").GetString());
        Assert.Contains("valid", outside.GetProperty("taxFlagReason").GetString(), StringComparison.OrdinalIgnoreCase);
        var outsideId = outside.GetProperty("id").GetString()!;
        var blocked = await PostAsync($"/api/v1/supplier-invoices/{outsideId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("AP_TAX_UNRESOLVED", (await Json(blocked)).GetProperty("error").GetProperty("code").GetString());

        // reverse-charge without explicit local config flags unresolved (021 edge)
        var rc = await Capture(supplier, "DOC-P3-T3", Today.AddDays(10),
            new[] { InvLine("SKU-P3T", 100m, 1m) }, taxCountry: "QR",
            taxFacts: new Dictionary<string, string> { ["registration"] = "REG-P3-2" }, reverseCharge: true);
        Assert.Equal("Unresolved", rc.GetProperty("taxResolution").GetString());
        Assert.Contains("reverse", rc.GetProperty("taxFlagReason").GetString(), StringComparison.OrdinalIgnoreCase);

        // an unconfigured country never resolves either
        var noJur = await Capture(supplier, "DOC-P3-T4", Today.AddDays(10),
            new[] { InvLine("SKU-P3T", 100m, 1m) }, taxCountry: "QQ");
        Assert.Equal("Unresolved", noJur.GetProperty("taxResolution").GetString());
    }

    // brief §7 item 28 — negative authz sweep: R-FIN2 (U-015) is the AP maker (ap:read +
    // ap:write — capture/proposal/adjustment/registration all work) but every approve/release/
    // override-class call returns an envelope FORBIDDEN; reads stay open.
    [Fact]
    public async Task Authz_Sweep_R_FIN2_Blocked_On_Approve_Release_Override_Class()
    {
        var (periodId, date) = await CreatePeriod(108, "authz");
        PlantSetting("finance.payment_approval_limit", "100000");
        var supplier = await CreateSupplier("authz");
        var invId = await CreateApprovedPayable(supplier, "DOC-P3-A1", date, 20m);

        // reads stay open for the maker (ap:read)
        Assert.True((await GetAsync("/api/v1/supplier-invoices", FinMaker)).GetProperty("success").GetBoolean());
        Assert.True((await GetAsync("/api/v1/payment-proposals", FinMaker)).GetProperty("success").GetBoolean());
        Assert.True((await GetAsync("/api/v1/payment-instructions", FinMaker)).GetProperty("success").GetBoolean());
        Assert.True((await GetAsync("/api/v1/supplier-adjustments", FinMaker)).GetProperty("success").GetBoolean());

        // the maker write surface works (ap:write)
        var makerInv = await Capture(supplier, "DOC-P3-A2", date, new[] { InvLine("SKU-P3A", 1m, 30m) }, token: FinMaker);
        var makerInvId = makerInv.GetProperty("id").GetString()!;
        var makerProposal = await PostAsync("/api/v1/payment-proposals",
            new { bankAccount = "BANK-P3-A", asOf = date.AddDays(30) }, FinMaker);
        Assert.Equal(HttpStatusCode.Created, makerProposal.StatusCode);
        var makerProposalId = (await Json(makerProposal)).GetProperty("data").GetProperty("id").GetString()!;
        var makerAdj = await PostAsync("/api/v1/supplier-adjustments",
            new { invoiceId = invId, kind = "Credit", amount = 5m, reason = "maker correction" }, FinMaker);
        Assert.Equal(HttpStatusCode.Created, makerAdj.StatusCode);
        var makerAdjId = (await Json(makerAdj)).GetProperty("data").GetProperty("id").GetString()!;
        var makerReg = await PostAsync($"/api/v1/suppliers/{supplier}/tax-registrations",
            new { jurisdictionCode = "JP3Z", registrationNo = "REG-P3-AZ", validFrom = Today, validTo = Today.AddDays(30) }, FinMaker);
        // jurisdiction GHOST is a 404 (validation ran) — proves the route itself is open to ap:write
        Assert.Equal(HttpStatusCode.NotFound, makerReg.StatusCode);

        // approve/release/override-class → envelope FORBIDDEN
        var invApproval = await PostAsync($"/api/v1/supplier-invoices/{makerInvId}/approvals", new { }, FinMaker);
        Assert.Equal(HttpStatusCode.Forbidden, invApproval.StatusCode);
        var invApprovalBody = await Json(invApproval);
        Assert.False(invApprovalBody.GetProperty("success").GetBoolean());
        Assert.Equal("FORBIDDEN", invApprovalBody.GetProperty("error").GetProperty("code").GetString());

        var payApproval = await PostAsync($"/api/v1/payment-proposals/{makerProposalId}/approvals", new { }, FinMaker);
        Assert.Equal(HttpStatusCode.Forbidden, payApproval.StatusCode);
        var payRelease = await PostAsync($"/api/v1/payment-proposals/{makerProposalId}/releases", new { }, FinMaker);
        Assert.Equal(HttpStatusCode.Forbidden, payRelease.StatusCode);
        var adjApproval = await PostAsync($"/api/v1/supplier-adjustments/{makerAdjId}/approvals", new { }, FinMaker);
        Assert.Equal(HttpStatusCode.Forbidden, adjApproval.StatusCode);
        var activation = await PostAsync($"/api/v1/suppliers/{supplier}/tax-activations", new { }, FinMaker);
        Assert.Equal(HttpStatusCode.Forbidden, activation.StatusCode);

        // the duplicate override needs ap:override too — first plant a duplicate to act on
        var dup = await PostAsync("/api/v1/supplier-invoices",
            CaptureBody(supplier, "DOC-P3-A1", date, new[] { InvLine("SKU-P3A", 1m, 20m) }), Fin);
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
        var dupId = (await Json(dup)).GetProperty("error").GetProperty("invoice").GetProperty("id").GetString()!;
        var dupOverride = await PostAsync($"/api/v1/supplier-invoices/{dupId}/duplicate-overrides",
            new { reason = "maker override attempt" }, FinMaker);
        Assert.Equal(HttpStatusCode.Forbidden, dupOverride.StatusCode);
        Assert.Equal("FORBIDDEN", (await Json(dupOverride)).GetProperty("error").GetProperty("code").GetString());

        // the finance officer approves the maker's work (maker-checker holds)
        Assert.Equal(HttpStatusCode.OK, (await PostAsync($"/api/v1/supplier-invoices/{makerInvId}/approvals", new { }, Fin)).StatusCode);
    }

    // review fix round 1 / I-1 — 020 qty+receipt tolerance is the eligibility gate: with NOTHING
    // received/accepted against the PO, any invoiced qty is maximally outside tolerance and must
    // produce a named qty hold (never a clean match), leaving the invoice unapprovable.
    [Fact]
    public async Task Zero_Accepted_Qty_Match_Is_A_Named_Hold_And_Stays_Unapprovable()
    {
        var supplier = await CreateSupplier("zero");
        PlantPo("PO-P3Z1", supplier, "SKU-P3Z", 10m, 5m, withReceipt: false);

        var inv = await Capture(supplier, "DOC-P3-Z1", Today,
            new[] { InvLine("SKU-P3Z", 10m, 5m) }, poId: "PO-P3Z1");
        var invId = inv.GetProperty("id").GetString()!;

        var match = await PostAsync($"/api/v1/supplier-invoices/{invId}/matches", new { }, Fin);
        Assert.Equal(HttpStatusCode.Created, match.StatusCode);
        var body = (await Json(match)).GetProperty("data");
        Assert.Equal("OnHold", body.GetProperty("result").GetString());
        Assert.Contains("qty", body.GetProperty("holdReason").GetString());
        Assert.Contains("accepted 0", body.GetProperty("holdReason").GetString(), StringComparison.OrdinalIgnoreCase);

        var stored = await GetAsync($"/api/v1/supplier-invoices/{invId}", Fin);
        Assert.Equal("OnHold", stored.GetProperty("data").GetProperty("status").GetString());
        var blocked = await PostAsync($"/api/v1/supplier-invoices/{invId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("AP_INVOICE_ON_HOLD", (await Json(blocked)).GetProperty("error").GetProperty("code").GetString());
    }

    // review fix round 1 / I-4 — the 024-edge emergency release: a non-approve/override maker is
    // blocked, the override-class user needs a documented reason (400 EMERGENCY_REASON_REQUIRED),
    // and a reasoned emergency release bypasses the above-limit approval gate while recording the
    // batch fields + the finance.payment.emergency_release outbox event for post-event review.
    [Fact]
    public async Task Emergency_Release_Needs_Override_And_Reason_And_Leaves_A_Post_Review_Trail()
    {
        var (periodId, date) = await CreatePeriod(109, "emg");
        PlantSetting("finance.payment_approval_limit", "100");
        var supplier = await CreateSupplier("emg");
        var invId = await CreateApprovedPayable(supplier, "DOC-P3-E1", date, 300m);
        var proposalId = await CreateApprovedProposal("emg", "BANK-P3-E", date.AddDays(31));

        // the maker (no ap:approve, no ap:override) cannot emergency-release at all
        var maker = await PostAsync($"/api/v1/payment-proposals/{proposalId}/releases",
            new { providerOutcome = (string?)null, emergency = true, reason = "bank cutoff" }, FinMaker);
        Assert.Equal(HttpStatusCode.Forbidden, maker.StatusCode);
        Assert.False((await Json(maker)).GetProperty("success").GetBoolean());

        // the override-class user still needs a documented reason — never an unlogged bypass
        var noReason = await PostAsync($"/api/v1/payment-proposals/{proposalId}/releases",
            new { providerOutcome = (string?)null, emergency = true, reason = "" }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.Equal("EMERGENCY_REASON_REQUIRED", (await Json(noReason)).GetProperty("error").GetProperty("code").GetString());

        // reasoned emergency release bypasses the above-limit gate (300 > 100, not approved)
        var released = await PostAsync($"/api/v1/payment-proposals/{proposalId}/releases",
            new { providerOutcome = "Settled", emergency = true, reason = "bank cutoff tonight" }, Fin);
        Assert.Equal(HttpStatusCode.OK, released.StatusCode);
        var body = (await Json(released)).GetProperty("data");
        Assert.Equal("Released", body.GetProperty("status").GetString());
        Assert.Equal("bank cutoff tonight", body.GetProperty("emergencyReason").GetString());
        Assert.Equal(Fin, body.GetProperty("emergencyBy").GetString());

        // the instruction is flagged emergency and the payable settled per the outcome
        var board = await GetAsync("/api/v1/payment-instructions", Fin);
        var instruction = board.GetProperty("data").EnumerateArray()
            .Single(i => i.GetProperty("invoiceId").GetString() == invId);
        Assert.True(instruction.GetProperty("emergency").GetBoolean());
        var settled = await GetAsync($"/api/v1/supplier-invoices/{invId}", Fin);
        Assert.Equal("Settled", settled.GetProperty("data").GetProperty("status").GetString());

        // the outbox carries the post-event review trail (024 edge)
        var options = new DbContextOptionsBuilder<ErpDbContext>().UseNpgsql(_factory.ConnectionString).Options;
        using (var db = new ErpDbContext(options))
            Assert.True(db.OutboxMessages.Any(o => o.Type == "finance.payment.emergency_release"),
                "the emergency release must emit finance.payment.emergency_release for post-event review.");
    }

    // Fix round 2: a credit/debit adjustment approved between batch approval and release makes
    // the stored item amounts stale. The release must re-derive every payable from the live
    // invoice and, on a difference, FAIL — never silently pay a different amount (023's
    // amendment-invalidation semantics: the proposal must be revalidated).
    [Fact]
    public async Task Release_Fails_When_An_Approved_Adjustment_Made_The_Batch_Stale()
    {
        var (periodId, date) = await CreatePeriod(110, "ral");
        PlantSetting("finance.payment_approval_limit", "100000");
        var supplier = await CreateSupplier("ral");
        var invId = await CreateApprovedPayable(supplier, "DOC-P3-RA1", date, 80m);
        var proposalId = await CreateApprovedProposal("ral", "BANK-P3-RA", date.AddDays(31));
        await TrimBatchTo(proposalId, invId);
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/payment-proposals/{proposalId}/approvals", new { }, Admin)).StatusCode);

        // the adjustment lands AFTER the batch was approved: payable drops 80 -> 60
        var credit = await PostAsync("/api/v1/supplier-adjustments",
            new { invoiceId = invId, kind = "Credit", amount = 20m, reason = "post-approval price fix",
                taxTreatmentOverride = (string?)null }, Fin);
        Assert.Equal(HttpStatusCode.Created, credit.StatusCode);
        var creditId = (await Json(credit)).GetProperty("data").GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/supplier-adjustments/{creditId}/approvals", new { }, Admin)).StatusCode);

        var release = await PostAsync($"/api/v1/payment-proposals/{proposalId}/releases",
            new { providerOutcome = "Settled" }, Admin, idempotencyKey: "P3-RA-1");
        Assert.Equal(HttpStatusCode.Conflict, release.StatusCode);
        var body = await Json(release);
        Assert.Equal("PAYMENT_PROPOSAL_STATE_ERROR", body.GetProperty("error").GetProperty("code").GetString());
        var message = body.GetProperty("error").GetProperty("message").GetString();
        Assert.Contains(invId, message);
        Assert.Contains("revalidat", message, StringComparison.OrdinalIgnoreCase);

        // fail-safe: nothing settled, no instructions written for the refused batch
        var stored = await GetAsync($"/api/v1/supplier-invoices/{invId}", Fin);
        Assert.Equal("Approved", stored.GetProperty("data").GetProperty("status").GetString());
        var board = await GetAsync("/api/v1/payment-instructions", Fin);
        Assert.DoesNotContain(board.GetProperty("data").EnumerateArray(),
            i => i.GetProperty("proposalId").GetString() == proposalId);
    }

    // the no-adjustment happy path still releases unchanged — the re-derivation must not
    // disturb a batch whose stored amounts are still exact.
    [Fact]
    public async Task Release_Without_Adjustments_Still_Settles_The_Batch()
    {
        var (periodId, date) = await CreatePeriod(111, "rlh");
        PlantSetting("finance.payment_approval_limit", "100000");
        var supplier = await CreateSupplier("rlh");
        var invId = await CreateApprovedPayable(supplier, "DOC-P3-RH1", date, 45m);
        var proposalId = await CreateApprovedProposal("rlh", "BANK-P3-RH", date.AddDays(31));
        await TrimBatchTo(proposalId, invId);
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/payment-proposals/{proposalId}/approvals", new { }, Admin)).StatusCode);

        var release = await PostAsync($"/api/v1/payment-proposals/{proposalId}/releases",
            new { providerOutcome = "Settled" }, Admin, idempotencyKey: "P3-RH-1");
        Assert.Equal(HttpStatusCode.OK, release.StatusCode);
        var body = (await Json(release)).GetProperty("data");
        Assert.Equal("Released", body.GetProperty("status").GetString());
        Assert.Contains(body.GetProperty("instructions").EnumerateArray(),
            i => i.GetProperty("invoiceId").GetString() == invId);
        var settled = await GetAsync($"/api/v1/supplier-invoices/{invId}", Fin);
        Assert.Equal("Settled", settled.GetProperty("data").GetProperty("status").GetString());
    }

    // the batch scan sweeps EVERY due approved payable in the per-class database, including
    // stale ones inherited from earlier tests — trim the batch to our own invoice through the
    // documented remediation (amend → revalidate → back to Proposed) so both tests pin a
    // deterministic single-item batch regardless of class-DB history or method order.
    private async Task TrimBatchTo(string proposalId, string keepInvoiceId)
    {
        var list = await GetAsync("/api/v1/payment-proposals", Fin);
        var staleIds = list.GetProperty("data").EnumerateArray()
            .Single(p => p.GetProperty("id").GetString() == proposalId)
            .GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("invoiceId").GetString())
            .Where(id => id != keepInvoiceId).ToList();
        foreach (var stale in staleIds)
            Assert.Equal(HttpStatusCode.OK, (await PostAsync($"/api/v1/payment-proposals/{proposalId}/amendments",
                new { removeInvoiceId = stale }, Fin)).StatusCode);
        if (staleIds.Count > 0)
            Assert.Equal(HttpStatusCode.OK,
                (await PostAsync($"/api/v1/payment-proposals/{proposalId}/revalidations", new { }, Fin)).StatusCode);
    }
}
