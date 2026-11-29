using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Erp.Api.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

// FINANCE-deep post-union completion — 018 "by ledger" reaches the AP ledger: a GL
// reconciliation batch over subledger=AP compares the posted approval-journal credit of every
// APPROVED supplier invoice (P3: Dr expense + input VAT 1450 / Cr AP 2100) against the actual
// GL lines on the 2100 control account, with the same Diff semantics as the AR leg — a GL line
// with no subledger document blocks mark-reconciled with the line-level exception report, and a
// subledger document whose finance leg has not landed is a timing difference that stays Pending.
// Negative authz mirrors the landed P4 sweep: R-FIN2 (U-015) is blocked on AP recon create,
// mark-reconciled and read — gl:write stays with R-FIN proper.
// ORDER-INDEPENDENCE: fixtures plant their own far-future periods (+120..+123 — beyond every
// other suite) and unique ids, so the per-class fresh database keeps suites disjoint.

namespace Erp.Api.Tests;

public class FinanceDeepPostTests : IClassFixture<TestApiFactory>
{
    private readonly TestApiFactory _factory;
    public FinanceDeepPostTests(TestApiFactory factory) => _factory = factory;

    private const string Admin = "U-001";
    private const string Fin = "U-003";
    private const string FinMaker = "U-015"; // R-FIN2: NO gl:write

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);
    private static DateOnly MonthStart(DateOnly d) => new(d.Year, d.Month, 1);

    private async Task<HttpResponseMessage> PostAsync(string path, object? body, string? token)
    {
        var client = _factory.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Add("Authorization", $"Bearer {token}");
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

    private DbContextOptions<ErpDbContext> DbOptions =>
        new DbContextOptionsBuilder<ErpDbContext>().UseNpgsql(_factory.ConnectionString).Options;

    private async Task<(string periodId, DateOnly inside)> CreatePeriod(int monthsAhead, string tag)
    {
        var start = MonthStart(Today).AddMonths(monthsAhead);
        var res = await PostAsync("/api/v1/fiscal-periods",
            new { name = $"{start:yyyy-MM}-post{tag}", startDate = start, endDate = start.AddMonths(1).AddDays(-1) }, Admin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return ((await Json(res)).GetProperty("data").GetProperty("id").GetString()!, start.AddDays(14));
    }

    // plant the AP chain raw (P4 posted-invoice precedent): a posted approval journal in the
    // landed P3 shape (Dr expense net / Dr 1450 input VAT / Cr 2100 total, accountingDate = the
    // invoice date — approval is the posting event) + the Approved supplier invoice linked to it.
    // withJournal=false plants the timing-difference fixture (approved payable whose finance leg
    // has not landed — JournalId stays null).
    private async Task PlantApprovedPayable(string invoiceId, decimal net, decimal tax, DateOnly date,
        bool withJournal = true)
    {
        await using var db = new ErpDbContext(DbOptions);
        var at = new DateTimeOffset(date.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero);
        var total = net + tax;
        string? jid = null;
        if (withJournal)
        {
            jid = $"J-POST-{invoiceId}";
            var lines = new List<Erp.Api.JournalLine> { new("5100", "Fixture Expense", net, 0m) };
            if (tax > 0m) lines.Add(new Erp.Api.JournalLine("1450", "Input VAT", tax, 0m));
            lines.Add(new Erp.Api.JournalLine("2100", "Accounts Payable", 0m, total));
            db.Journals.Add(new Erp.Api.Journal(jid, "T-001", "LE-001", Erp.Api.JournalStatus.Posted,
                $"AP invoice fixture {invoiceId}", lines, at, Fin, accountingDate: date));
        }
        db.SupplierInvoices.Add(new Erp.Api.SupplierInvoice(invoiceId, "T-001", "LE-001", "SUP-POST",
            $"DOC-{invoiceId}", date, date.AddDays(30), "BDT", net, tax, total, null,
            Erp.Api.SupplierInvoiceStatus.Approved, Erp.Api.ApTaxResolution.None, null, null, false,
            0, 0m, null, null, null, null, null, null, Fin, at, Fin, at, jid));
        db.SaveChanges();
    }

    // plant the AP adjustment leg (026): the approval journal exactly as SupplierAdjustmentService
    // posts it — Credit = Dr 2100 applied / Cr expense; Debit = Dr expense / Cr 2100 applied —
    // plus the Approved adjustment document linked to it.
    private async Task PlantApprovedAdjustment(string adjustmentId, string invoiceId,
        Erp.Api.SupplierAdjustmentKind kind, decimal applied, DateOnly date)
    {
        await using var db = new ErpDbContext(DbOptions);
        var at = new DateTimeOffset(date.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero);
        var lines = kind == Erp.Api.SupplierAdjustmentKind.Credit
            ? new Erp.Api.JournalLine[] { new("2100", "Accounts Payable", applied, 0m), new("5100", "Fixture Expense", 0m, applied) }
            : new Erp.Api.JournalLine[] { new("2100", "Accounts Payable", 0m, applied), new("5100", "Fixture Expense", applied, 0m) };
        var jid = $"J-POST-{adjustmentId}";
        db.Journals.Add(new Erp.Api.Journal(jid, "T-001", "LE-001", Erp.Api.JournalStatus.Posted,
            $"Supplier adjustment fixture {adjustmentId}", lines, at, Fin, accountingDate: date));
        db.SupplierAdjustments.Add(new Erp.Api.SupplierAdjustment(adjustmentId, "T-001", "LE-001", invoiceId,
            kind, applied, 0m, applied, 0m, "fixture correction", null,
            Erp.Api.SupplierAdjustmentStatus.Approved, Fin, at, Fin, at, jid));
        db.SaveChanges();
    }

    // a posted GL-only line on the AP control with no subledger document behind it
    private async Task<string> PlantManualApJournal(string journalId, DateOnly date, decimal debit, decimal credit)
    {
        await using var db = new ErpDbContext(DbOptions);
        var at = new DateTimeOffset(date.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero);
        db.Journals.Add(new Erp.Api.Journal(journalId, "T-001", "LE-001", Erp.Api.JournalStatus.Posted,
            $"POST manual AP fixture {journalId}", new Erp.Api.JournalLine[]
            {
                new Erp.Api.JournalLine("2100", "Accounts Payable", debit, credit),
                new Erp.Api.JournalLine("5100", "Fixture Expense", credit, debit),
            }, at, Fin, accountingDate: date));
        db.SaveChanges();
        return journalId;
    }

    // a missing currency bucket means "no lines at all" — zero on that side
    private static decimal BdtCredit(JsonElement totals) => totals.EnumerateArray()
        .Where(t => t.GetProperty("currency").GetString() == "BDT")
        .Select(t => t.GetProperty("credit").GetDecimal()).SingleOrDefault();

    private static decimal BdtDebit(JsonElement totals) => totals.EnumerateArray()
        .Where(t => t.GetProperty("currency").GetString() == "BDT")
        .Select(t => t.GetProperty("debit").GetDecimal()).SingleOrDefault();

    // (1) an AP batch over a period containing approved supplier invoices (with and without
    // input VAT) matches the GL 2100 control per currency — expense and VAT lines never leak
    // into the control totals — and mark-reconciled succeeds (preparer != marker).
    [Fact]
    public async Task Ap_Batch_Matches_Gl_Control_Totals_And_Reconciles()
    {
        var (periodId, date) = await CreatePeriod(120, "apm");
        await PlantApprovedPayable("APV-POST-APM-1", 1000m, 100m, date); // Dr 5100 1000 + Dr 1450 100 / Cr 2100 1100
        await PlantApprovedPayable("APV-POST-APM-2", 400m, 0m, date);    // Dr 5100 400 / Cr 2100 400

        var batch = await PostAsync("/api/v1/gl-reconciliations",
            new { subledger = "AP", controlAccount = "2100", periodId }, Fin);
        Assert.Equal(HttpStatusCode.Created, batch.StatusCode);
        var body = (await Json(batch)).GetProperty("data");
        Assert.Equal("Ap", body.GetProperty("subledger").GetString());
        Assert.Equal("Pending", body.GetProperty("status").GetString());
        Assert.Equal(0, body.GetProperty("exceptionCount").GetInt32());
        Assert.Equal(1500m, BdtCredit(body.GetProperty("subledgerTotals")));
        Assert.Equal(1500m, BdtCredit(body.GetProperty("glTotals")));
        Assert.Equal(0m, BdtDebit(body.GetProperty("glTotals"))); // 5100/1450 lines are not control lines

        var reconciled = await PostAsync($"/api/v1/gl-reconciliations/{body.GetProperty("id").GetString()}/mark-reconciled",
            new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, reconciled.StatusCode);
        Assert.Equal("Reconciled", (await Json(reconciled)).GetProperty("data").GetProperty("status").GetString());
    }

    // (fix round 1) the AP leg owns its correction family too: 026 adjustments post Dr/Cr 2100
    // at approval — without an adjustment leg the control line is mislabeled gl_unmatched and
    // every period containing a real adjustment blocks mark-reconciled forever. Credit (Dr) and
    // Debit (Cr) legs both explain their GL lines and the batch reconciles clean.
    [Fact]
    public async Task Ap_Adjustment_Legs_Reconcile_With_The_Control_Account()
    {
        var (periodId, date) = await CreatePeriod(124, "apa");
        await PlantApprovedPayable("APV-POST-APA-1", 1000m, 100m, date); // Cr 2100 1100
        await PlantApprovedAdjustment("SAD-POST-APA-C", "APV-POST-APA-1",
            Erp.Api.SupplierAdjustmentKind.Credit, 200m, date); // Dr 2100 200 (credit note-down)
        await PlantApprovedAdjustment("SAD-POST-APA-D", "APV-POST-APA-1",
            Erp.Api.SupplierAdjustmentKind.Debit, 50m, date); // Cr 2100 50 (debit re-bill)

        var batch = await PostAsync("/api/v1/gl-reconciliations",
            new { subledger = "AP", controlAccount = "2100", periodId }, Fin);
        Assert.Equal(HttpStatusCode.Created, batch.StatusCode);
        var body = (await Json(batch)).GetProperty("data");
        Assert.Equal(0, body.GetProperty("exceptionCount").GetInt32());
        Assert.Equal(200m, BdtDebit(body.GetProperty("subledgerTotals")));
        Assert.Equal(1150m, BdtCredit(body.GetProperty("subledgerTotals")));
        Assert.Equal(200m, BdtDebit(body.GetProperty("glTotals")));
        Assert.Equal(1150m, BdtCredit(body.GetProperty("glTotals")));

        var reconciled = await PostAsync($"/api/v1/gl-reconciliations/{body.GetProperty("id").GetString()}/mark-reconciled",
            new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, reconciled.StatusCode);
        Assert.Equal("Reconciled", (await Json(reconciled)).GetProperty("data").GetProperty("status").GetString());
    }

    // (2) a posted GL line on the 2100 control with no AP document behind it is flagged
    // line-level and BLOCKS mark-reconciled; the batch is not mislabeled complete.
    [Fact]
    public async Task Ap_Gl_Line_Without_Document_Blocks_Mark_Reconciled()
    {
        var (periodId, date) = await CreatePeriod(121, "apx");
        await PlantApprovedPayable("APV-POST-APX-1", 200m, 0m, date);
        var manualId = await PlantManualApJournal("J-POST-APX-MANUAL", date, 0m, 25m);

        var batch = await PostAsync("/api/v1/gl-reconciliations",
            new { subledger = "AP", controlAccount = "2100", periodId }, Fin);
        Assert.Equal(HttpStatusCode.Created, batch.StatusCode);
        var batchId = (await Json(batch)).GetProperty("data").GetProperty("id").GetString()!;

        var blocked = await PostAsync($"/api/v1/gl-reconciliations/{batchId}/mark-reconciled", new { }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        var blockedBody = await Json(blocked);
        Assert.Equal("GL_RECON_MISMATCH", blockedBody.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains(blockedBody.GetProperty("error").GetProperty("items").EnumerateArray(),
            e => e.GetProperty("kind").GetString() == "gl_unmatched"
                && e.GetProperty("sourceId").GetString() == manualId);

        var detail = await GetAsync($"/api/v1/gl-reconciliations/{batchId}", Fin);
        Assert.Equal("Pending", detail.GetProperty("data").GetProperty("batch").GetProperty("status").GetString());
        Assert.Contains(detail.GetProperty("data").GetProperty("exceptions").EnumerateArray(),
            e => e.GetProperty("sourceId").GetString() == manualId);
    }

    // (3) an approved payable whose finance leg has not landed is a TIMING DIFFERENCE: it names
    // the invoice line-level, keeps the batch Pending, and is never mislabeled complete.
    [Fact]
    public async Task Ap_Timing_Difference_Stays_Pending_Not_Mislabeled()
    {
        var (periodId, date) = await CreatePeriod(122, "apt");
        await PlantApprovedPayable("APV-POST-APT-1", 300m, 0m, date, withJournal: false);

        var batch = await PostAsync("/api/v1/gl-reconciliations",
            new { subledger = "AP", controlAccount = "2100", periodId }, Fin);
        Assert.Equal(HttpStatusCode.Created, batch.StatusCode);
        var body = (await Json(batch)).GetProperty("data");
        var batchId = body.GetProperty("id").GetString()!;
        Assert.True(body.GetProperty("exceptionCount").GetInt32() >= 1);
        Assert.Equal(300m, BdtCredit(body.GetProperty("subledgerTotals")));
        Assert.Equal(0m, BdtCredit(body.GetProperty("glTotals")));

        var blocked = await PostAsync($"/api/v1/gl-reconciliations/{batchId}/mark-reconciled", new { }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        var blockedBody = await Json(blocked);
        Assert.Equal("GL_RECON_MISMATCH", blockedBody.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains(blockedBody.GetProperty("error").GetProperty("items").EnumerateArray(),
            e => e.GetProperty("kind").GetString() == "subledger_unmatched"
                && e.GetProperty("sourceId").GetString() == "APV-POST-APT-1");

        var detail = await GetAsync($"/api/v1/gl-reconciliations/{batchId}", Fin);
        Assert.Equal("Pending", detail.GetProperty("data").GetProperty("batch").GetProperty("status").GetString());
        Assert.Contains(detail.GetProperty("data").GetProperty("exceptions").EnumerateArray(),
            e => e.GetProperty("sourceId").GetString() == "APV-POST-APT-1");
    }

    // (4) negative authz consistent with the landed P4 sweep: R-FIN2 (U-015) holds no gl:write —
    // AP recon create, mark-reconciled and reads are all envelope FORBIDDEN.
    [Fact]
    public async Task Authz_R_FIN2_Blocked_On_Ap_Recon_Create_Mark_And_Read()
    {
        var (periodId, date) = await CreatePeriod(123, "apz");
        await PlantApprovedPayable("APV-POST-APZ-1", 100m, 0m, date);

        var denials = new[]
        {
            await PostAsync("/api/v1/gl-reconciliations",
                new { subledger = "AP", controlAccount = "2100", periodId }, FinMaker),
            await PostAsync("/api/v1/gl-reconciliations/GLR-1/mark-reconciled", new { }, FinMaker),
        };
        foreach (var denial in denials)
        {
            Assert.Equal(HttpStatusCode.Forbidden, denial.StatusCode);
            var body = await Json(denial);
            Assert.False(body.GetProperty("success").GetBoolean());
            Assert.Equal("FORBIDDEN", body.GetProperty("error").GetProperty("code").GetString());
        }

        var read = await GetRawAsync("/api/v1/gl-reconciliations", FinMaker);
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);

        // R-FIN proper still creates and the maker-checker hold applies (preparer != marker)
        var batch = await PostAsync("/api/v1/gl-reconciliations",
            new { subledger = "AP", controlAccount = "2100", periodId }, Fin);
        Assert.Equal(HttpStatusCode.Created, batch.StatusCode);
        var batchId = (await Json(batch)).GetProperty("data").GetProperty("id").GetString()!;
        var self = await PostAsync($"/api/v1/gl-reconciliations/{batchId}/mark-reconciled", new { }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Equal("GL_RECON_STATE_ERROR", (await Json(self)).GetProperty("error").GetProperty("code").GetString());
    }
}
