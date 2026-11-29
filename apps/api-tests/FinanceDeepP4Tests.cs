using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Erp.Api.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

// FINANCE-deep P4 — AR close (ERP-FINANCE-028/029/030, 018, 012 + journals UI extension API):
// credit notes & cancellations against issued invoices (correction docs carry reason + their own
// numbering; signed impact visible in both histories; issued invoices are immutable), receipt
// allocation with the exact applied+unapplied identity (wrong-customer/closed targets rejected;
// cross-currency stores both values + exchange difference), apply/refund of unapplied receipts
// with state change + provenance + independent approval, subledger→GL control-account
// reconciliation (mismatch blocks mark-reconciled with a line-level exception report; timing
// differences stay Pending), and recurring journal templates (one draft per eligible period with
// the template revision recorded; closed-period schedules are held, never shifted).
// Brief §7 items 22–24 + 28 (+028/029/030 extras). Q-F8: FINANCE owns the correction DOCUMENT +
// its journal; SALES refund/rebate records stay untouched.
// ORDER-INDEPENDENCE: every test plants its own customers/invoices/receipts (unique ids) and
// creates far-future fiscal periods (+100..+110 months, beyond every other suite), so xUnit's
// per-class fresh database keeps fixtures disjoint whichever order runs.

namespace Erp.Api.Tests;

public class FinanceDeepP4Tests : IClassFixture<TestApiFactory>
{
    private readonly TestApiFactory _factory;
    public FinanceDeepP4Tests(TestApiFactory factory) => _factory = factory;

    private const string Admin = "U-001";
    private const string Fin = "U-003";
    private const string FinMaker = "U-015"; // R-FIN2: journals:write + ar:write, NO approve-class perms

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);
    private static DateOnly MonthStart(DateOnly d) => new(d.Year, d.Month, 1);

    private async Task<HttpResponseMessage> PostAsync(string path, object? body, string? token)
    {
        var client = _factory.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Add("Authorization", $"Bearer {token}");
        return await client.PostAsJsonAsync(path, body);
    }

    private async Task<HttpResponseMessage> PostIdemAsync(string path, object? body, string token, string idemKey)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", $"Bearer {token}");
        client.DefaultRequestHeaders.Add("Idempotency-Key", idemKey);
        return await client.PostAsJsonAsync(path, body);
    }

    private async Task<HttpResponseMessage> MethodAsync(string method, string path, string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", $"Bearer {token}");
        return await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));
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

    // a far-future OPEN period no other suite touches, plus a date and the yyyy-MM schedule key
    // inside it (the created period id is FP-{name})
    private async Task<(string periodId, DateOnly inside, string monthKey)> CreatePeriod(int monthsAhead, string tag)
    {
        var start = MonthStart(Today).AddMonths(monthsAhead);
        var res = await PostAsync("/api/v1/fiscal-periods",
            new { name = $"{start:yyyy-MM}-p4{tag}", startDate = start, endDate = start.AddMonths(1).AddDays(-1) }, Admin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var id = (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
        return (id, start.AddDays(14), start.ToString("yyyy-MM"));
    }

    private async Task EnsureCustomer(string customerId, DateOnly date)
    {
        await using var db = new ErpDbContext(DbOptions);
        if (await db.Customers.AnyAsync(c => c.Id == customerId)) return;
        db.Customers.Add(new Erp.Api.Customer(customerId, "T-001", "LE-001", $"P4 customer {customerId}",
            $"TIN-{customerId}", $"{customerId.ToLowerInvariant()}@p4.test",
            new DateTimeOffset(date.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero), Fin));
        db.SaveChanges();
    }

    // plant the full AR chain raw (P2 einvoice-board precedent): customer → SO → posted invoice
    // + its posted AR journal (Dr 1200 total / Cr 4000 net + 2200 tax) dated inside the invoice's
    // period. withJournal=false plants the "timing difference" fixture (posted invoice whose
    // finance leg has not landed — JournalId stays null).
    private async Task<string?> PlantPostedInvoice(string invoiceId, string customerId, decimal total,
        DateOnly date, string? journalId = null, decimal tax = 0m, bool withJournal = true)
    {
        await EnsureCustomer(customerId, date);
        await using var db = new ErpDbContext(DbOptions);
        var at = new DateTimeOffset(date.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero);
        db.SalesOrders.Add(new Erp.Api.SalesOrder($"SO-{invoiceId}", "T-001", "LE-001", customerId,
            Erp.Api.SoStatus.Invoiced, Fin, at));
        string? jid = null;
        if (withJournal)
        {
            jid = journalId ?? $"J-P4-{invoiceId}";
            var lines = new List<Erp.Api.JournalLine>
            {
                new("1200", "Accounts Receivable", total, 0),
                new("4000", "Sales Revenue", 0, total - tax),
            };
            if (tax != 0) lines.Add(new Erp.Api.JournalLine("2200", "VAT Payable", 0, tax));
            db.Journals.Add(new Erp.Api.Journal(jid, "T-001", "LE-001", Erp.Api.JournalStatus.Posted,
                $"AR invoice fixture {invoiceId}", lines, at, Fin, accountingDate: date));
        }
        db.Invoices.Add(new Erp.Api.Invoice(invoiceId, "T-001", "LE-001", customerId, $"SO-{invoiceId}",
            $"EV-{invoiceId}", Erp.Api.InvoiceStatus.Posted, "BDT", date, date.AddDays(30), "NET30",
            total - tax, tax, total, jid, Fin, at, Fin, at));
        db.SaveChanges();
        return jid;
    }

    private async Task PlantDraftInvoice(string invoiceId, string customerId, decimal total, DateOnly date)
    {
        await EnsureCustomer(customerId, date);
        await using var db = new ErpDbContext(DbOptions);
        var at = new DateTimeOffset(date.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero);
        db.SalesOrders.Add(new Erp.Api.SalesOrder($"SO-{invoiceId}", "T-001", "LE-001", customerId,
            Erp.Api.SoStatus.Confirmed, Fin, at));
        db.Invoices.Add(new Erp.Api.Invoice(invoiceId, "T-001", "LE-001", customerId, $"SO-{invoiceId}",
            $"EV-{invoiceId}", Erp.Api.InvoiceStatus.Draft, "BDT", date, null, "NET30", total, 0m, total,
            null, null, null, Fin, at));
        db.SaveChanges();
    }

    private async Task<string> PlantReceipt(string receiptId, string customerId, decimal amount,
        string currency, DateOnly valueDate)
    {
        if (customerId is not null) await EnsureCustomer(customerId, valueDate);
        await using var db = new ErpDbContext(DbOptions);
        db.ReceiptCandidates.Add(new Erp.Api.ReceiptCandidate(receiptId, "T-001", "LE-001", customerId,
            $"BANK-{receiptId}", amount, currency, valueDate, "bank-transfer",
            Erp.Api.ReceiptCandidateStatus.Unapplied, null, Fin,
            new DateTimeOffset(valueDate.ToDateTime(new TimeOnly(10, 0)), TimeSpan.Zero)));
        db.SaveChanges();
        return receiptId;
    }

    private async Task<string> PlantManualJournal(string journalId, DateOnly date, string accountCode,
        decimal debit, decimal credit)
    {
        await using var db = new ErpDbContext(DbOptions);
        var at = new DateTimeOffset(date.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero);
        db.Journals.Add(new Erp.Api.Journal(journalId, "T-001", "LE-001", Erp.Api.JournalStatus.Posted,
            $"P4 manual GL fixture {journalId}", new Erp.Api.JournalLine[]
            {
                new Erp.Api.JournalLine(accountCode, "fixture", debit, credit),
                new Erp.Api.JournalLine(accountCode == "1200" ? "4000" : "1200", "fixture", credit, debit),
            }, at, Fin, accountingDate: date));
        db.SaveChanges();
        return journalId;
    }

    private async Task ApproveFxRate(string @base, string quote, DateOnly date, decimal rate)
    {
        var created = await PostAsync("/api/v1/fx-rates", new
        {
            baseCurrency = @base, quoteCurrency = quote, rateDate = date, rateType = "Spot", rate,
            precision = 6, source = "p4-test-fixture",
        }, Fin);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var rateId = (await Json(created)).GetProperty("data").GetProperty("id").GetString()!;
        var approved = await PostAsync($"/api/v1/fx-rates/{rateId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
    }

    // ---------------------------------------------------------------- 028

    // 028 AC1/AC2 + spec verification method (wrong-source rejection, original snapshot
    // immutability): a credit note references its source invoice, carries reason + its own CRN
    // numbering, its signed impact shows in BOTH histories, issuance is maker-checked, and the
    // issued invoice itself has no edit/delete path and stays byte-identical.
    [Fact]
    public async Task Credit_Note_Signed_Impact_Both_Histories_Maker_Checked_Invoice_Immutable()
    {
        var (periodId, date, monthKey) = await CreatePeriod(100, "crn");
        const string invoice = "INV-P4-CRN-SRC";
        await PlantPostedInvoice(invoice, "C-P4-CRN", 115m, date, tax: 15m);
        await PlantDraftInvoice("INV-P4-CRN-DRAFT", "C-P4-CRN", 50m, date);

        // wrong source: a draft invoice cannot carry a credit note
        var wrongSource = await PostAsync("/api/v1/invoices/INV-P4-CRN-DRAFT/credit-notes",
            new { reason = "wrong source" }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, wrongSource.StatusCode);
        Assert.Equal("CREDIT_NOTE_SOURCE_INVALID", (await Json(wrongSource)).GetProperty("error").GetProperty("code").GetString());

        // reason is mandatory (configured correction-document reason, 028 AC2)
        var noReason = await PostAsync($"/api/v1/invoices/{invoice}/credit-notes", new { reason = "" }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);

        // credit over the open amount is refused
        var over = await PostAsync($"/api/v1/invoices/{invoice}/credit-notes",
            new { reason = "over", amount = 200m }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, over.StatusCode);

        // draft the credit note (ar:write) under an Idempotency-Key; its own CRN numbering +
        // reason are on the document
        var draft = await PostIdemAsync($"/api/v1/invoices/{invoice}/credit-notes",
            new { reason = "pricing error on line 2", amount = 23m }, Fin, "p4-crn-src");
        Assert.Equal(HttpStatusCode.Created, draft.StatusCode);
        var noteBody = (await Json(draft)).GetProperty("data");
        var noteId = noteBody.GetProperty("id").GetString()!;
        Assert.StartsWith("CRN-", noteId);
        Assert.Equal("Draft", noteBody.GetProperty("status").GetString());
        Assert.Equal("pricing error on line 2", noteBody.GetProperty("reason").GetString());
        Assert.Equal(23m, noteBody.GetProperty("total").GetDecimal());

        // Idem-Key replay (same key + same payload) returns the SAME document, creating nothing
        var replay = await PostIdemAsync($"/api/v1/invoices/{invoice}/credit-notes",
            new { reason = "pricing error on line 2", amount = 23m }, Fin, "p4-crn-src");
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(noteId, (await Json(replay)).GetProperty("data").GetProperty("id").GetString());

        // maker-checker: the preparer cannot issue their own credit note
        var self = await PostAsync($"/api/v1/invoices/{invoice}/credit-notes/{noteId}/approvals", new { }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Equal("CREDIT_NOTE_APPROVAL_ERROR", (await Json(self)).GetProperty("error").GetProperty("code").GetString());

        // approval issues it: balanced correction journal Dr revenue+VAT / Cr AR, dated in the
        // source invoice's period (a locked period would be refused — no backdated postings)
        var issued = await PostAsync($"/api/v1/invoices/{invoice}/credit-notes/{noteId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        var issuedBody = (await Json(issued)).GetProperty("data");
        Assert.Equal("Issued", issuedBody.GetProperty("status").GetString());
        var journalId = issuedBody.GetProperty("journalId").GetString()!;
        var journals = await GetAsync("/api/v1/journals", Admin);
        var journal = journals.GetProperty("data").EnumerateArray()
            .First(j => j.GetProperty("id").GetString() == journalId);
        var lines = journal.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(3.45m, lines.Single(l => l.GetProperty("accountCode").GetString() == "2200").GetProperty("debit").GetDecimal());
        Assert.Equal(19.55m, lines.Single(l => l.GetProperty("accountCode").GetString() == "4000").GetProperty("debit").GetDecimal());
        Assert.Equal(23m, lines.Single(l => l.GetProperty("accountCode").GetString() == "1200").GetProperty("credit").GetDecimal());
        Assert.Equal(date, DateOnly.Parse(journal.GetProperty("accountingDate").GetString()!));

        // terminal state is immutable
        var reIssue = await PostAsync($"/api/v1/invoices/{invoice}/credit-notes/{noteId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, reIssue.StatusCode);
        Assert.Equal("CREDIT_NOTE_STATE_ERROR", (await Json(reIssue)).GetProperty("error").GetProperty("code").GetString());

        // signed impact visible in BOTH histories (028 AC1): the credit-note history carries the
        // negative impact + provenance, and the invoice's own correction history lists it too
        var noteHistory = await GetAsync("/api/v1/credit-notes?invoiceId=" + invoice, Fin);
        var listed = noteHistory.GetProperty("data").EnumerateArray()
            .Single(n => n.GetProperty("id").GetString() == noteId);
        Assert.Equal(-23m, listed.GetProperty("signedImpact").GetDecimal());
        Assert.Equal(journalId, listed.GetProperty("journalId").GetString());
        var invoiceHistory = await GetAsync($"/api/v1/invoices/{invoice}/credit-notes", Fin);
        var corrections = invoiceHistory.GetProperty("data");
        Assert.Contains(corrections.GetProperty("creditNotes").EnumerateArray(),
            n => n.GetProperty("id").GetString() == noteId && n.GetProperty("signedImpact").GetDecimal() == -23m);

        // 028 AC2: an issued invoice has no edit/delete path — the routes do not exist, and the
        // posted snapshot is untouched after all of the above (total 115, Posted)
        var put = await MethodAsync("PUT", $"/api/v1/invoices/{invoice}", Admin);
        Assert.False(put.IsSuccessStatusCode);
        var delete = await MethodAsync("DELETE", $"/api/v1/invoices/{invoice}", Admin);
        Assert.False(delete.IsSuccessStatusCode);
        var invoices = await GetAsync("/api/v1/invoices", Fin);
        var snapshot = invoices.GetProperty("data").EnumerateArray()
            .Single(i => i.GetProperty("id").GetString() == invoice);
        Assert.Equal("Posted", snapshot.GetProperty("status").GetString());
        Assert.Equal(115m, snapshot.GetProperty("total").GetDecimal());

        // unknown source invoice is a 404; unknown credit-note id on approval is a 404
        var ghost = await PostAsync("/api/v1/invoices/INV-P4-GHOST/credit-notes", new { reason = "x" }, Fin);
        Assert.Equal(HttpStatusCode.NotFound, ghost.StatusCode);
        var ghostNote = await PostAsync($"/api/v1/invoices/{invoice}/credit-notes/CRN-9999/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.NotFound, ghostNote.StatusCode);
    }

    // 028 cancellation: the legally configured full-void document — one per issued invoice, its
    // own numbering, reason mandatory, posts the invoice's full reversal, and the invoice can
    // never be cancelled twice.
    [Fact]
    public async Task Cancellation_Voids_Issued_Invoice_Once_With_Own_Numbering()
    {
        var (periodId, date, monthKey) = await CreatePeriod(101, "can");
        const string invoice = "INV-P4-CAN-SRC";
        await PlantPostedInvoice(invoice, "C-P4-CAN", 80m, date);
        await PlantDraftInvoice("INV-P4-CAN-D2", "C-P4-CAN", 10m, date);

        var draftCancel = await PostAsync("/api/v1/invoices/INV-P4-CAN-D2/cancellations", new { reason = "x" }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, draftCancel.StatusCode);
        Assert.Equal("CREDIT_NOTE_SOURCE_INVALID", (await Json(draftCancel)).GetProperty("error").GetProperty("code").GetString());

        var noReason = await PostAsync($"/api/v1/invoices/{invoice}/cancellations", new { reason = " " }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);

        var cancelled = await PostAsync($"/api/v1/invoices/{invoice}/cancellations",
            new { reason = "issued against superseded contract" }, Fin);
        Assert.Equal(HttpStatusCode.Created, cancelled.StatusCode);
        var body = (await Json(cancelled)).GetProperty("data");
        Assert.StartsWith("CAN-", body.GetProperty("id").GetString());
        Assert.Equal(80m, body.GetProperty("total").GetDecimal());
        Assert.Equal("issued against superseded contract", body.GetProperty("reason").GetString());
        var reversalJournal = body.GetProperty("journalId").GetString()!;
        var journals = await GetAsync("/api/v1/journals", Admin);
        var journal = journals.GetProperty("data").EnumerateArray()
            .First(j => j.GetProperty("id").GetString() == reversalJournal);
        Assert.Equal(80m, journal.GetProperty("lines").EnumerateArray()
            .Single(l => l.GetProperty("accountCode").GetString() == "1200").GetProperty("credit").GetDecimal());

        // a second cancellation is a state conflict — the invoice is already voided
        var again = await PostAsync($"/api/v1/invoices/{invoice}/cancellations", new { reason = "again" }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("CANCELLATION_STATE_ERROR", (await Json(again)).GetProperty("error").GetProperty("code").GetString());

        // the invoice's correction history shows the cancellation with its signed impact
        var history = await GetAsync($"/api/v1/invoices/{invoice}/credit-notes", Fin);
        Assert.Contains(history.GetProperty("data").GetProperty("cancellations").EnumerateArray(),
            c => c.GetProperty("signedImpact").GetDecimal() == -80m);

        var ghost = await PostAsync("/api/v1/invoices/INV-P4-GHOST/cancellations", new { reason = "x" }, Fin);
        Assert.Equal(HttpStatusCode.NotFound, ghost.StatusCode);
    }

    // ---------------------------------------------------------------- 029

    // §7 item 22 + 029 AC1/AC2 + cross-currency edge: applied + unapplied equals received
    // exactly at every step; allocation to a wrong-customer or cancelled invoice is rejected
    // (400 ALLOCATION_TARGET_INVALID); a cross-currency allocation stores both values, the rate
    // and the exchange difference; a missing FX rate blocks (no silent conversion).
    [Fact]
    public async Task Allocation_Identity_Wrong_Target_Rejected_CrossCurrency_Stores_Both_Values()
    {
        var (periodId, date, monthKey) = await CreatePeriod(102, "alc");
        const string inv1 = "INV-P4-ALC-1"; // 1000 open, customer C-P4-ALC
        const string invOther = "INV-P4-ALC-OTH"; // another customer's invoice
        await PlantPostedInvoice(inv1, "C-P4-ALC", 1000m, date);
        await PlantPostedInvoice(invOther, "C-P4-ALC-OTHER", 500m, date);
        await PlantReceipt("RCP-P4-ALC-1", "C-P4-ALC", 400m, "BDT", date);

        // wrong-customer target → 400 ALLOCATION_TARGET_INVALID (029 AC2)
        var wrongCustomer = await PostAsync("/api/v1/receipt-candidates/RCP-P4-ALC-1/allocations",
            new { invoiceId = invOther, reason = "mismatched payer" }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, wrongCustomer.StatusCode);
        Assert.Equal("ALLOCATION_TARGET_INVALID", (await Json(wrongCustomer)).GetProperty("error").GetProperty("code").GetString());

        // a cancelled invoice is a closed target → rejected
        await PlantPostedInvoice("INV-P4-ALC-CX", "C-P4-ALC", 100m, date);
        await PostAsync("/api/v1/invoices/INV-P4-ALC-CX/cancellations", new { reason = "voided" }, Fin);
        var cancelledTarget = await PostAsync("/api/v1/receipt-candidates/RCP-P4-ALC-1/allocations",
            new { invoiceId = "INV-P4-ALC-CX", reason = "stale target" }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, cancelledTarget.StatusCode);
        Assert.Equal("ALLOCATION_TARGET_INVALID", (await Json(cancelledTarget)).GetProperty("error").GetProperty("code").GetString());

        // unknown invoice / unknown receipt are 404s
        var ghostInvoice = await PostAsync("/api/v1/receipt-candidates/RCP-P4-ALC-1/allocations",
            new { invoiceId = "INV-P4-GHOST", reason = "x" }, Fin);
        Assert.Equal(HttpStatusCode.NotFound, ghostInvoice.StatusCode);
        var ghostReceipt = await PostAsync("/api/v1/receipt-candidates/RCP-P4-GHOST/allocations",
            new { invoiceId = inv1, reason = "x" }, Fin);
        Assert.Equal(HttpStatusCode.NotFound, ghostReceipt.StatusCode);

        // partial allocation 250: pending until independently approved (maker-checker)
        var allocation = await PostAsync("/api/v1/receipt-candidates/RCP-P4-ALC-1/allocations",
            new { invoiceId = inv1, amount = 250m, reason = "part payment" }, Fin);
        Assert.Equal(HttpStatusCode.Created, allocation.StatusCode);
        var allocationBody = (await Json(allocation)).GetProperty("data");
        var allocationId = allocationBody.GetProperty("id").GetString()!;
        Assert.StartsWith("RAL-", allocationId);
        Assert.Equal("Pending", allocationBody.GetProperty("status").GetString());

        var self = await PostAsync($"/api/v1/receipt-candidates/RCP-P4-ALC-1/allocations/{allocationId}/approvals",
            new { }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Equal("ALLOCATION_STATE_ERROR", (await Json(self)).GetProperty("error").GetProperty("code").GetString());

        var approved = await PostAsync($"/api/v1/receipt-candidates/RCP-P4-ALC-1/allocations/{allocationId}/approvals",
            new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal("Approved", (await Json(approved)).GetProperty("data").GetProperty("status").GetString());

        // identity (029 AC1): applied 250 + unapplied 150 = received 400 exactly; the worklist
        // view carries both sides of the identity per receipt
        var worklist = await GetAsync("/api/v1/receipt-candidates/unapplied", Fin);
        var row = worklist.GetProperty("data").EnumerateArray()
            .Single(r => r.GetProperty("id").GetString() == "RCP-P4-ALC-1");
        Assert.Equal(400m, row.GetProperty("amount").GetDecimal());
        Assert.Equal(250m, row.GetProperty("applied").GetDecimal());
        Assert.Equal(150m, row.GetProperty("unapplied").GetDecimal());
        Assert.Equal(400m, row.GetProperty("applied").GetDecimal() + row.GetProperty("unapplied").GetDecimal());

        // over-allocating past the remainder is refused
        var over = await PostAsync("/api/v1/receipt-candidates/RCP-P4-ALC-1/allocations",
            new { invoiceId = inv1, amount = 200m, reason = "over" }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, over.StatusCode);

        // the rest settles toward the invoice; the receipt flips to Applied at zero remainder
        var rest = await PostAsync("/api/v1/receipt-candidates/RCP-P4-ALC-1/allocations",
            new { invoiceId = inv1, reason = "balance" }, Fin); // default amount = remainder
        Assert.Equal(HttpStatusCode.Created, rest.StatusCode);
        var restId = (await Json(rest)).GetProperty("data").GetProperty("id").GetString()!;
        var restApproved = await PostAsync($"/api/v1/receipt-candidates/RCP-P4-ALC-1/allocations/{restId}/approvals",
            new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, restApproved.StatusCode);
        var settled = await GetAsync("/api/v1/receipt-candidates/unapplied", Fin);
        Assert.DoesNotContain(settled.GetProperty("data").EnumerateArray(),
            r => r.GetProperty("id").GetString() == "RCP-P4-ALC-1");

        // re-approval of a terminal allocation is a state conflict
        var reApprove = await PostAsync($"/api/v1/receipt-candidates/RCP-P4-ALC-1/allocations/{allocationId}/approvals",
            new { }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, reApprove.StatusCode);
        Assert.Equal("ALLOCATION_STATE_ERROR", (await Json(reApprove)).GetProperty("error").GetProperty("code").GetString());

        // cross-currency edge: USD receipt against a BDT invoice stores BOTH values + the rate
        // + the exchange difference (10 USD × 110 = 1100 BDT settled; open 600 → applied 600,
        // difference 500 stays as the stored exchange difference)
        await PlantPostedInvoice("INV-P4-ALC-FX", "C-P4-ALC", 600m, date);
        await PlantReceipt("RCP-P4-ALC-FX", "C-P4-ALC", 10m, "USD", date);
        await ApproveFxRate("USD", "BDT", date, 110m);
        var fx = await PostAsync("/api/v1/receipt-candidates/RCP-P4-ALC-FX/allocations",
            new { invoiceId = "INV-P4-ALC-FX", reason = "usd wire" }, Fin);
        Assert.Equal(HttpStatusCode.Created, fx.StatusCode);
        var fxBody = (await Json(fx)).GetProperty("data");
        Assert.Equal(10m, fxBody.GetProperty("amount").GetDecimal());
        Assert.Equal("USD", fxBody.GetProperty("currency").GetString());
        Assert.Equal(1100m, fxBody.GetProperty("amountSettled").GetDecimal());
        Assert.Equal("BDT", fxBody.GetProperty("settledCurrency").GetString());
        Assert.Equal(110m, fxBody.GetProperty("rateUsed").GetDecimal());
        Assert.Equal(500m, fxBody.GetProperty("exchangeDifference").GetDecimal());
        var fxId = fxBody.GetProperty("id").GetString()!;
        var fxApproved = await PostAsync($"/api/v1/receipt-candidates/RCP-P4-ALC-FX/allocations/{fxId}/approvals",
            new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, fxApproved.StatusCode);

        // the FX invoice is now fully settled (open 0) → a further allocation is an invalid target
        var settledTarget = await PostAsync("/api/v1/receipt-candidates/RCP-P4-ALC-FX/allocations",
            new { invoiceId = "INV-P4-ALC-FX", amount = 100m, reason = "nothing open" }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, settledTarget.StatusCode);
        Assert.Equal("ALLOCATION_TARGET_INVALID", (await Json(settledTarget)).GetProperty("error").GetProperty("code").GetString());

        // a receipt with no approved FX rate for its pair/date blocks — never a silent conversion
        await PlantReceipt("RCP-P4-ALC-NOFX", "C-P4-ALC", 5m, "EUR", date);
        var noFx = await PostAsync("/api/v1/receipt-candidates/RCP-P4-ALC-NOFX/allocations",
            new { invoiceId = inv1, reason = "no rate" }, Fin);
        Assert.Equal(HttpStatusCode.NotFound, noFx.StatusCode);
        Assert.Equal("FX_RATE_MISSING", (await Json(noFx)).GetProperty("error").GetProperty("code").GetString());
    }

    // ---------------------------------------------------------------- 030

    // 030 AC2: applying or refunding an unapplied receipt changes its state, retains the link to
    // the original receipt, and carries an independent approval; the refund approval posts a
    // balanced cash-out journal and gates on the payment-control permission (refunds:approve).
    [Fact]
    public async Task Application_And_Refund_Change_State_Link_Receipt_And_Need_Approval()
    {
        var (periodId, date, monthKey) = await CreatePeriod(103, "app");
        await PlantReceipt("RCP-P4-APP-1", "C-P4-APP", 300m, "BDT", date);
        await PlantReceipt("RCP-P4-REF-1", "C-P4-APP", 200m, "BDT", date);
        await PlantReceipt("RCP-P4-APP-NP", null, 50m, "BDT", date); // no payer linked

        // on-account application without a linked payer is refused
        var noPayer = await PostAsync("/api/v1/receipt-candidates/RCP-P4-APP-NP/applications",
            new { reason = "x" }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, noPayer.StatusCode);

        // application: state changes only at approval; the record links the original receipt
        var application = await PostAsync("/api/v1/receipt-candidates/RCP-P4-APP-1/applications",
            new { reason = "on-account credit confirmed with payer" }, Fin);
        Assert.Equal(HttpStatusCode.Created, application.StatusCode);
        var applicationBody = (await Json(application)).GetProperty("data");
        var applicationId = applicationBody.GetProperty("id").GetString()!;
        Assert.Equal("RCP-P4-APP-1", applicationBody.GetProperty("receiptCandidateId").GetString());
        Assert.Equal(300m, applicationBody.GetProperty("amount").GetDecimal());

        // before approval the receipt is still on the unapplied worklist
        var before = await GetAsync("/api/v1/receipt-candidates/unapplied", Fin);
        Assert.Contains(before.GetProperty("data").EnumerateArray(),
            r => r.GetProperty("id").GetString() == "RCP-P4-APP-1");

        var self = await PostAsync($"/api/v1/receipt-candidates/RCP-P4-APP-1/applications/{applicationId}/approvals",
            new { }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Equal("ALLOCATION_STATE_ERROR", (await Json(self)).GetProperty("error").GetProperty("code").GetString());

        var applicationApproved = await PostAsync(
            $"/api/v1/receipt-candidates/RCP-P4-APP-1/applications/{applicationId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, applicationApproved.StatusCode);
        var applicationData = (await Json(applicationApproved)).GetProperty("data");
        Assert.Equal("Approved", applicationData.GetProperty("status").GetString());
        Assert.Equal(Admin, applicationData.GetProperty("approvedBy").GetString());

        // the state changed and left the worklist; the approved record keeps the receipt link
        var after = await GetAsync("/api/v1/receipt-candidates/unapplied", Fin);
        Assert.DoesNotContain(after.GetProperty("data").EnumerateArray(),
            r => r.GetProperty("id").GetString() == "RCP-P4-APP-1");
        var ledger = await GetAsync("/api/v1/receipt-candidates/RCP-P4-APP-1/allocations", Fin);
        Assert.Contains(ledger.GetProperty("data").EnumerateArray(),
            a => a.GetProperty("id").GetString() == applicationId
                && a.GetProperty("receiptCandidateId").GetString() == "RCP-P4-APP-1"
                && a.GetProperty("status").GetString() == "Approved");

        // refund: maker prepares, a refunds:approve holder other than the preparer approves,
        // and approval posts the balanced cash-out journal (Dr unapplied-cash liability / Cr bank)
        var refund = await PostAsync("/api/v1/receipt-candidates/RCP-P4-REF-1/refunds",
            new { reason = "duplicate payment returned per policy" }, Fin);
        Assert.Equal(HttpStatusCode.Created, refund.StatusCode);
        var refundBody = (await Json(refund)).GetProperty("data");
        var refundId = refundBody.GetProperty("id").GetString()!;
        Assert.Equal("RCP-P4-REF-1", refundBody.GetProperty("receiptCandidateId").GetString());

        var refundSelf = await PostAsync($"/api/v1/receipt-candidates/RCP-P4-REF-1/refunds/{refundId}/approvals",
            new { }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, refundSelf.StatusCode);
        Assert.Equal("ALLOCATION_STATE_ERROR", (await Json(refundSelf)).GetProperty("error").GetProperty("code").GetString());

        var refundApproved = await PostAsync(
            $"/api/v1/receipt-candidates/RCP-P4-REF-1/refunds/{refundId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, refundApproved.StatusCode);
        var refundData = (await Json(refundApproved)).GetProperty("data");
        var refundJournal = refundData.GetProperty("journalId").GetString()!;
        var journals = await GetAsync("/api/v1/journals", Admin);
        var journal = journals.GetProperty("data").EnumerateArray()
            .First(j => j.GetProperty("id").GetString() == refundJournal);
        var lines = journal.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(200m, lines.Sum(l => l.GetProperty("debit").GetDecimal()));
        Assert.Equal(200m, lines.Sum(l => l.GetProperty("credit").GetDecimal()));
        Assert.Equal(200m, lines.Single(l => l.GetProperty("accountCode").GetString() == "1000").GetProperty("credit").GetDecimal());

        var refunded = await GetAsync("/api/v1/receipt-candidates/unapplied", Fin);
        Assert.DoesNotContain(refunded.GetProperty("data").EnumerateArray(),
            r => r.GetProperty("id").GetString() == "RCP-P4-REF-1");

        // terminal states refuse re-approval
        var reApplication = await PostAsync(
            $"/api/v1/receipt-candidates/RCP-P4-APP-1/applications/{applicationId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, reApplication.StatusCode);
        var reRefund = await PostAsync(
            $"/api/v1/receipt-candidates/RCP-P4-REF-1/refunds/{refundId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, reRefund.StatusCode);

        var ghost = await PostAsync("/api/v1/receipt-candidates/RCP-P4-GHOST/applications", new { reason = "x" }, Fin);
        Assert.Equal(HttpStatusCode.NotFound, ghost.StatusCode);
    }

    // ---------------------------------------------------------------- 018

    // §7 item 23 + 018 AC1/AC2 + timing-difference edge: the batch compares control-account
    // Dr/Cr totals with the GL journal totals by currency; a mismatch blocks mark-reconciled and
    // produces a line-level exception report naming the offending line; a legitimate timing
    // difference (subledger document with no finance leg yet) stays Pending — never mislabeled
    // complete. Mark-reconciled is maker-checked (preparer ≠ marker) and gl:write-gated.
    [Fact]
    public async Task Gl_Recon_Mismatch_Blocks_Mark_Reconciled_And_Timing_Difference_Stays_Pending()
    {
        var (mismatchPeriod, mismatchDate, _) = await CreatePeriod(104, "glm");
        // subledger: one explained invoice (journal leg) + one timing difference (no leg yet)
        await PlantPostedInvoice("INV-P4-GLM-1", "C-P4-GLM", 200m, mismatchDate);
        await PlantPostedInvoice("INV-P4-GLM-2", "C-P4-GLM", 50m, mismatchDate, withJournal: false);

        var batch = await PostAsync("/api/v1/gl-reconciliations",
            new { subledger = "AR", controlAccount = "1200", periodId = mismatchPeriod }, Fin);
        Assert.Equal(HttpStatusCode.Created, batch.StatusCode);
        var batchBody = (await Json(batch)).GetProperty("data");
        var batchId = batchBody.GetProperty("id").GetString()!;
        Assert.StartsWith("GLR-", batchId);
        Assert.Equal("Pending", batchBody.GetProperty("status").GetString());
        // the timing difference is visible in the batch's stored exception report
        Assert.True(batchBody.GetProperty("exceptionCount").GetInt32() >= 1);
        // subledger Dr 250 vs GL Dr 200 by currency (018 AC1 totals are exposed)
        Assert.Equal(250m, batchBody.GetProperty("subledgerTotals").EnumerateArray()
            .Single(t => t.GetProperty("currency").GetString() == "BDT").GetProperty("debit").GetDecimal());
        Assert.Equal(200m, batchBody.GetProperty("glTotals").EnumerateArray()
            .Single(t => t.GetProperty("currency").GetString() == "BDT").GetProperty("debit").GetDecimal());

        // mismatch blocks mark-reconciled with a line-level exception report (018 AC2)
        var blocked = await PostAsync($"/api/v1/gl-reconciliations/{batchId}/mark-reconciled", new { }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        var blockedBody = await Json(blocked);
        Assert.Equal("GL_RECON_MISMATCH", blockedBody.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains(blockedBody.GetProperty("error").GetProperty("items").EnumerateArray(),
            e => e.GetProperty("kind").GetString() == "subledger_unmatched"
                && e.GetProperty("sourceId").GetString()!.Contains("INV-P4-GLM-2"));

        // the batch is NOT mislabeled complete — still Pending with its exceptions retained
        var detail = await GetAsync($"/api/v1/gl-reconciliations/{batchId}", Fin);
        Assert.Equal("Pending", detail.GetProperty("data").GetProperty("batch").GetProperty("status").GetString());
        Assert.Contains(detail.GetProperty("data").GetProperty("exceptions").EnumerateArray(),
            e => e.GetProperty("sourceId").GetString()!.Contains("INV-P4-GLM-2"));

        // a GL line with no subledger document is flagged line-level too (manual 1200 entry)
        var (glOnlyPeriod, glOnlyDate, _) = await CreatePeriod(105, "glg");
        await PlantPostedInvoice("INV-P4-GLG-1", "C-P4-GLG", 100m, glOnlyDate);
        var manualId = await PlantManualJournal("J-P4-GLG-MANUAL", glOnlyDate, "1200", 0m, 10m);
        var glBatch = await PostAsync("/api/v1/gl-reconciliations",
            new { subledger = "AR", controlAccount = "1200", periodId = glOnlyPeriod }, Fin);
        var glBatchId = (await Json(glBatch)).GetProperty("data").GetProperty("id").GetString()!;
        var glBlocked = await PostAsync($"/api/v1/gl-reconciliations/{glBatchId}/mark-reconciled", new { }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, glBlocked.StatusCode);
        Assert.Contains((await Json(glBlocked)).GetProperty("error").GetProperty("items").EnumerateArray(),
            e => e.GetProperty("kind").GetString() == "gl_unmatched" && e.GetProperty("sourceId").GetString() == manualId);

        // matched fixture: subledger and control account agree → zero exceptions
        var (okPeriod, okDate, _) = await CreatePeriod(106, "glok");
        await PlantPostedInvoice("INV-P4-GLOK-1", "C-P4-GLOK", 300m, okDate);
        var okBatch = await PostAsync("/api/v1/gl-reconciliations",
            new { subledger = "AR", controlAccount = "1200", periodId = okPeriod }, Fin);
        Assert.Equal(HttpStatusCode.Created, okBatch.StatusCode);
        var okBody = (await Json(okBatch)).GetProperty("data");
        var okBatchId = okBody.GetProperty("id").GetString()!;
        Assert.Equal(0, okBody.GetProperty("exceptionCount").GetInt32());

        // maker-checker: the batch preparer cannot mark their own batch reconciled
        var self = await PostAsync($"/api/v1/gl-reconciliations/{okBatchId}/mark-reconciled", new { }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Equal("GL_RECON_STATE_ERROR", (await Json(self)).GetProperty("error").GetProperty("code").GetString());

        var reconciled = await PostAsync($"/api/v1/gl-reconciliations/{okBatchId}/mark-reconciled", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, reconciled.StatusCode);
        Assert.Equal("Reconciled", (await Json(reconciled)).GetProperty("data").GetProperty("status").GetString());

        // terminal state; unknown ids are 404s; unknown subledger kind is a 400
        var reMark = await PostAsync($"/api/v1/gl-reconciliations/{okBatchId}/mark-reconciled", new { }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, reMark.StatusCode);
        Assert.Equal("GL_RECON_STATE_ERROR", (await Json(reMark)).GetProperty("error").GetProperty("code").GetString());
        var ghostBatch = await PostAsync("/api/v1/gl-reconciliations/GLR-9999/mark-reconciled", new { }, Admin);
        Assert.Equal(HttpStatusCode.NotFound, ghostBatch.StatusCode);
        var ghostPeriod = await PostAsync("/api/v1/gl-reconciliations",
            new { subledger = "AR", controlAccount = "1200", periodId = "FP-P4-GHOST" }, Fin);
        Assert.Equal(HttpStatusCode.NotFound, ghostPeriod.StatusCode);
        var badKind = await PostAsync("/api/v1/gl-reconciliations",
            new { subledger = "ZZ", controlAccount = "1200", periodId = okPeriod }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, badKind.StatusCode);
    }

    // ---------------------------------------------------------------- 012

    // §7 item 24 + 012 AC1/AC2 + closed-period edge: an approved monthly template generates
    // exactly ONE draft per eligible period (regeneration never duplicates) and records the
    // template revision; a schedule falling in a closed/unconfigured period is HELD, not
    // shifted; a draft citing an invalid account is created unposted and REFUSES to post.
    [Fact]
    public async Task Recurring_Template_Generates_One_Draft_Per_Period_Records_Revision_And_Holds_Closed()
    {
        // two open months + one that will be closed before its schedule fires
        var (open1, _, open1Month) = await CreatePeriod(107, "rj1");
        var (open2, _, open2Month) = await CreatePeriod(108, "rj2");
        var (closed, closedDate, closedMonth) = await CreatePeriod(109, "rjc");
        var closeRes = await PostAsync($"/api/v1/fiscal-periods/{closed}/close",
            new { reason = "p4 recurring hold fixture" }, Admin);
        Assert.Equal(HttpStatusCode.OK, closeRes.StatusCode);

        object[] BalancedLines() =>
            new object[] { new { accountCode = "6100", accountName = "Salaries and Wages Expense", debit = 50m, credit = 0m },
                           new { accountCode = "2100", accountName = "Accounts Payable", debit = 0m, credit = 50m } };

        // unbalanced templates are refused at draft time
        var unbalanced = await PostAsync("/api/v1/recurring-journal-templates",
            new { name = "p4 unbalanced", memo = "x", lines = new object[]
            {
                new { accountCode = "6100", accountName = "Salaries", debit = 50m, credit = 0m },
            }, startPeriod = closedMonth }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, unbalanced.StatusCode);

        var template = await PostAsync("/api/v1/recurring-journal-templates",
            new { name = "p4 monthly accrual", memo = "monthly accrual fixture", lines = BalancedLines(),
                startPeriod = closedMonth }, Fin);
        Assert.Equal(HttpStatusCode.Created, template.StatusCode);
        var templateBody = (await Json(template)).GetProperty("data");
        var templateId = templateBody.GetProperty("id").GetString()!;
        Assert.StartsWith("RJT-", templateId);
        Assert.Equal("Draft", templateBody.GetProperty("status").GetString());
        Assert.Equal(1, templateBody.GetProperty("version").GetInt32());

        // maker-checker on activation
        var self = await PostAsync($"/api/v1/recurring-journal-templates/{templateId}/approvals", new { }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Equal("TEMPLATE_STATE_ERROR", (await Json(self)).GetProperty("error").GetProperty("code").GetString());
        var approved = await PostAsync($"/api/v1/recurring-journal-templates/{templateId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal("Approved", (await Json(approved)).GetProperty("data").GetProperty("status").GetString());

        // generate for three schedule keys: two eligible months + the closed month
        var generation = await PostAsync($"/api/v1/recurring-journal-templates/{templateId}/generations",
            new { periods = new[] { open1Month, open2Month, closedMonth } }, Fin);
        Assert.Equal(HttpStatusCode.Created, generation.StatusCode);
        var genBody = (await Json(generation)).GetProperty("data");
        Assert.Equal(2, genBody.GetProperty("createdDrafts").GetInt32());
        Assert.Equal(1, genBody.GetProperty("held").GetInt32());
        var generations = genBody.GetProperty("generations").EnumerateArray().ToList();
        // the closed-period schedule is HELD with its scheduled date intact — never shifted
        var held = generations.Single(g => g.GetProperty("status").GetString() == "Held");
        Assert.Equal(closedMonth, held.GetProperty("periodKey").GetString());
        Assert.Null(held.GetProperty("journalId").GetString());
        // each generated draft records the template revision used (012 AC1)
        Assert.All(generations, g => Assert.Equal(1, g.GetProperty("templateVersion").GetInt32()));
        var draftIds = generations.Where(g => g.GetProperty("journalId").GetString() is not null)
            .Select(g => g.GetProperty("journalId").GetString()!).ToList();
        Assert.Equal(2, draftIds.Count);

        // exactly ONE draft per period: regenerating the same keys creates nothing new
        var journalsBefore = await GetAsync("/api/v1/journals", Admin);
        var countBefore = journalsBefore.GetProperty("data").EnumerateArray()
            .Count(j => draftIds.Contains(j.GetProperty("id").GetString()));
        var regeneration = await PostAsync($"/api/v1/recurring-journal-templates/{templateId}/generations",
            new { periods = new[] { open1Month, open2Month, closedMonth } }, Fin);
        var regenBody = (await Json(regeneration)).GetProperty("data");
        Assert.Equal(0, regenBody.GetProperty("createdDrafts").GetInt32());
        Assert.Equal(3, regenBody.GetProperty("skipped").GetInt32());
        var journalsAfter = await GetAsync("/api/v1/journals", Admin);
        Assert.Equal(countBefore, journalsAfter.GetProperty("data").EnumerateArray()
            .Count(j => draftIds.Contains(j.GetProperty("id").GetString())));

        // the drafts carry the template provenance and stay Pending until the landed approval
        // control posts them (generation creates drafts, never bypasses posting controls)
        var pending = journalsAfter.GetProperty("data").EnumerateArray()
            .First(j => j.GetProperty("id").GetString() == draftIds[0]);
        Assert.Equal("Pending", pending.GetProperty("status").GetString());
        Assert.Contains(templateId, pending.GetProperty("memo").GetString());
        var posted = await PostAsync($"/api/v1/journals/{draftIds[0]}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);

        // 012 AC2: a draft citing an invalid account is generated UNPOSTED and refuses to post
        var badTemplate = await PostAsync("/api/v1/recurring-journal-templates",
            new { name = "p4 invalid account", memo = "x", lines = new object[]
            {
                new { accountCode = "9999", accountName = "Does Not Exist", debit = 5m, credit = 0m },
                new { accountCode = "4000", accountName = "Sales Revenue", debit = 0m, credit = 5m },
            }, startPeriod = open1Month }, Fin);
        Assert.Equal(HttpStatusCode.Created, badTemplate.StatusCode);
        var badTemplateId = (await Json(badTemplate)).GetProperty("data").GetProperty("id").GetString()!;
        await PostAsync($"/api/v1/recurring-journal-templates/{badTemplateId}/approvals", new { }, Admin);
        var badGeneration = await PostAsync($"/api/v1/recurring-journal-templates/{badTemplateId}/generations",
            new { periods = new[] { open2Month } }, Fin);
        Assert.Equal(HttpStatusCode.Created, badGeneration.StatusCode);
        var badDraft = (await Json(badGeneration)).GetProperty("data").GetProperty("generations").EnumerateArray()
            .Single().GetProperty("journalId").GetString();
        Assert.NotNull(badDraft);
        var badJournal = (await GetAsync("/api/v1/journals", Admin)).GetProperty("data").EnumerateArray()
            .First(j => j.GetProperty("id").GetString() == badDraft);
        Assert.Equal("Pending", badJournal.GetProperty("status").GetString());
        var badPost = await PostAsync($"/api/v1/journals/{badDraft}/approvals", new { }, Admin);
        Assert.False(badPost.IsSuccessStatusCode);
        Assert.Equal("ACCOUNT_NOT_FOUND", (await Json(badPost)).GetProperty("error").GetProperty("code").GetString());

        // generation needs an APPROVED template (drafts cannot schedule themselves)
        var draftTemplate = await PostAsync("/api/v1/recurring-journal-templates",
            new { name = "p4 never approved", memo = "x", lines = BalancedLines(), startPeriod = open1Month }, Fin);
        var draftTemplateId = (await Json(draftTemplate)).GetProperty("data").GetProperty("id").GetString()!;
        var notApproved = await PostAsync($"/api/v1/recurring-journal-templates/{draftTemplateId}/generations",
            new { periods = new[] { open1Month } }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, notApproved.StatusCode);
        Assert.Equal("TEMPLATE_STATE_ERROR", (await Json(notApproved)).GetProperty("error").GetProperty("code").GetString());

        // an unparseable schedule key is a 400; unknown template is a 404
        var badKey = await PostAsync($"/api/v1/recurring-journal-templates/{templateId}/generations",
            new { periods = new[] { "not-a-month" } }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, badKey.StatusCode);
        var ghost = await PostAsync("/api/v1/recurring-journal-templates/RJT-9999/generations",
            new { periods = new[] { open1Month } }, Fin);
        Assert.Equal(HttpStatusCode.NotFound, ghost.StatusCode);
    }

    // Review fix I-1: the receipt-side identity (029 AC1) is re-checked AT COMMIT. Draft-time
    // checks only see APPROVED allocations, so two pending allocations drafted against one
    // receipt cannot both be approved: the second approval loses loudly (409, named code),
    // writes no journal, and the worklist stays consistent (no negative unapplied).
    [Fact]
    public async Task Sequential_Over_Allocation_Blocked_At_Approval()
    {
        var (periodId, date, monthKey) = await CreatePeriod(111, "ovr");
        await PlantPostedInvoice("INV-P4-OVR-1", "C-P4-OVR", 1000m, date);
        await PlantPostedInvoice("INV-P4-OVR-2", "C-P4-OVR", 1000m, date);
        await PlantReceipt("RCP-P4-OVR-1", "C-P4-OVR", 400m, "BDT", date);

        // two 300 drafts: each passes at draft time because the remainder counts only APPROVED
        var first = await PostAsync("/api/v1/receipt-candidates/RCP-P4-OVR-1/allocations",
            new { invoiceId = "INV-P4-OVR-1", amount = 300m, reason = "first settlement" }, Fin);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstId = (await Json(first)).GetProperty("data").GetProperty("id").GetString()!;
        var second = await PostAsync("/api/v1/receipt-candidates/RCP-P4-OVR-1/allocations",
            new { invoiceId = "INV-P4-OVR-2", amount = 300m, reason = "second settlement" }, Fin);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var secondId = (await Json(second)).GetProperty("data").GetProperty("id").GetString()!;

        // the first approval consumes the remainder (300 of 400)
        var firstApproved = await PostAsync($"/api/v1/receipt-candidates/RCP-P4-OVR-1/allocations/{firstId}/approvals",
            new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, firstApproved.StatusCode);

        // approving the second is refused at commit: 300 asked, 100 left
        var secondApproved = await PostAsync($"/api/v1/receipt-candidates/RCP-P4-OVR-1/allocations/{secondId}/approvals",
            new { }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, secondApproved.StatusCode);
        var denied = await Json(secondApproved);
        Assert.Equal("ALLOCATION_STATE_ERROR", denied.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains("100", denied.GetProperty("error").GetProperty("message").GetString());

        // nothing half-committed: exactly ONE settlement journal for this receipt
        var journals = await GetAsync("/api/v1/journals", Admin);
        Assert.Equal(1, journals.GetProperty("data").EnumerateArray()
            .Count(j => j.GetProperty("memo").GetString()!.Contains("RCP-P4-OVR-1")));

        // the worklist stays consistent: applied 300 + unapplied 100 = received 400 exactly
        var worklist = await GetAsync("/api/v1/receipt-candidates/unapplied", Fin);
        var row = worklist.GetProperty("data").EnumerateArray()
            .Single(r => r.GetProperty("id").GetString() == "RCP-P4-OVR-1");
        Assert.Equal(300m, row.GetProperty("applied").GetDecimal());
        Assert.Equal(100m, row.GetProperty("unapplied").GetDecimal());

        // the refused allocation is still Pending, so a corrected retry remains possible
        var ledger = await GetAsync("/api/v1/receipt-candidates/RCP-P4-OVR-1/allocations", Fin);
        Assert.Equal("Pending", ledger.GetProperty("data").EnumerateArray()
            .Single(a => a.GetProperty("id").GetString() == secondId).GetProperty("status").GetString());
    }

    // Review fix I-2: the AR leg of an allocation is created by its APPROVAL (the settlement
    // journal), so the 018 expected-side window follows the posting event. A settlement
    // approved in a later month than its invoice counts in EXACTLY ONE period and never
    // surfaces as a false timing difference in either.
    [Fact]
    public async Task Allocation_Leg_Recon_Follows_The_Approval_Period()
    {
        var (invoicePeriod, invoiceDate, invoiceMonth) = await CreatePeriod(112, "aws");
        const string invoice = "INV-P4-AWS-1";
        await PlantPostedInvoice(invoice, "C-P4-AWS", 1000m, invoiceDate);
        await PlantReceipt("RCP-P4-AWS-1", "C-P4-AWS", 600m, "BDT", invoiceDate);

        var allocation = await PostAsync("/api/v1/receipt-candidates/RCP-P4-AWS-1/allocations",
            new { invoiceId = invoice, amount = 600m, reason = "settled long after the invoice month" }, Fin);
        Assert.Equal(HttpStatusCode.Created, allocation.StatusCode);
        var allocationId = (await Json(allocation)).GetProperty("data").GetProperty("id").GetString()!;
        var approved = await PostAsync($"/api/v1/receipt-candidates/RCP-P4-AWS-1/allocations/{allocationId}/approvals",
            new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);

        // the OPEN seeded period covering today, where the settlement journal actually posted
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var periods = await GetAsync("/api/v1/fiscal-periods", Fin);
        var currentPeriod = periods.GetProperty("data").EnumerateArray()
            .Single(p => p.GetProperty("status").GetString() == "Open"
                && DateOnly.Parse(p.GetProperty("startDate").GetString()!) <= today
                && DateOnly.Parse(p.GetProperty("endDate").GetString()!) >= today)
            .GetProperty("id").GetString()!;

        // batch over the INVOICE period: the invoice explains itself; the allocation leg (and
        // its GL line, posted later) must NOT appear here in any shape
        var invoiceBatch = await PostAsync("/api/v1/gl-reconciliations",
            new { subledger = "AR", controlAccount = "1200", periodId = invoicePeriod }, Fin);
        Assert.Equal(HttpStatusCode.Created, invoiceBatch.StatusCode);
        var invoiceBatchBody = (await Json(invoiceBatch)).GetProperty("data");
        Assert.Equal(0, invoiceBatchBody.GetProperty("exceptionCount").GetInt32());
        Assert.Equal(0m, invoiceBatchBody.GetProperty("subledgerTotals").EnumerateArray()
            .Where(t => t.GetProperty("currency").GetString() == "BDT")
            .Sum(t => t.GetProperty("credit").GetDecimal()));

        // batch over the APPROVAL month: expected Cr 600 meets the actual Cr 600, zero exceptions
        var currentBatch = await PostAsync("/api/v1/gl-reconciliations",
            new { subledger = "AR", controlAccount = "1200", periodId = currentPeriod }, Fin);
        Assert.Equal(HttpStatusCode.Created, currentBatch.StatusCode);
        var currentBatchBody = (await Json(currentBatch)).GetProperty("data");
        Assert.Equal(0, currentBatchBody.GetProperty("exceptionCount").GetInt32());
        Assert.Equal(600m, currentBatchBody.GetProperty("subledgerTotals").EnumerateArray()
            .Single(t => t.GetProperty("currency").GetString() == "BDT").GetProperty("credit").GetDecimal());
        Assert.Equal(600m, currentBatchBody.GetProperty("glTotals").EnumerateArray()
            .Single(t => t.GetProperty("currency").GetString() == "BDT").GetProperty("credit").GetDecimal());

        // and the clean current-month batch reconciles (preparer != marker)
        var reconciled = await PostAsync($"/api/v1/gl-reconciliations/{currentBatchBody.GetProperty("id").GetString()}/mark-reconciled",
            new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, reconciled.StatusCode);
    }

    // ---------------------------------------------------------------- item 28

    // Brief §7 item 28 — negative authz sweep: R-FIN2 (U-015) holds ar:write + journals:write so
    // it prepares credit notes, allocations, applications and recurring drafts, but every
    // approve-class action (credit-note issuance, allocation/application approval, refund
    // approval, GL reconciliation + mark-reconciled, template approval) returns an envelope
    // FORBIDDEN — the money gates stay with R-FIN proper.
    [Fact]
    public async Task Authz_Sweep_R_FIN2_Blocked_On_Approve_Class_And_Gl_Endpoints()
    {
        var (periodId, date, monthKey) = await CreatePeriod(110, "az");
        await PlantPostedInvoice("INV-P4-AZ-1", "C-P4-AZ", 100m, date);
        await PlantReceipt("RCP-P4-AZ-1", "C-P4-AZ", 40m, "BDT", date);

        // maker write surfaces work (ar:write / journals:write)
        var note = await PostAsync("/api/v1/invoices/INV-P4-AZ-1/credit-notes",
            new { reason = "maker draft note", amount = 10m }, FinMaker);
        Assert.Equal(HttpStatusCode.Created, note.StatusCode);
        var noteId = (await Json(note)).GetProperty("data").GetProperty("id").GetString()!;
        var allocation = await PostAsync("/api/v1/receipt-candidates/RCP-P4-AZ-1/allocations",
            new { invoiceId = "INV-P4-AZ-1", amount = 10m, reason = "maker allocation" }, FinMaker);
        Assert.Equal(HttpStatusCode.Created, allocation.StatusCode);
        var allocationId = (await Json(allocation)).GetProperty("data").GetProperty("id").GetString()!;
        var application = await PostAsync("/api/v1/receipt-candidates/RCP-P4-AZ-1/applications",
            new { reason = "maker application" }, FinMaker);
        Assert.Equal(HttpStatusCode.Created, application.StatusCode);
        var applicationId = (await Json(application)).GetProperty("data").GetProperty("id").GetString()!;
        var refund = await PostAsync("/api/v1/receipt-candidates/RCP-P4-AZ-1/refunds",
            new { reason = "maker refund" }, FinMaker);
        Assert.Equal(HttpStatusCode.Created, refund.StatusCode);
        var refundId = (await Json(refund)).GetProperty("data").GetProperty("id").GetString()!;
        var template = await PostAsync("/api/v1/recurring-journal-templates",
            new { name = "maker template", memo = "x", lines = new object[]
            {
                new { accountCode = "6100", accountName = "Salaries and Wages Expense", debit = 5m, credit = 0m },
                new { accountCode = "2100", accountName = "Accounts Payable", debit = 0m, credit = 5m },
            }, startPeriod = monthKey }, FinMaker);
        Assert.Equal(HttpStatusCode.Created, template.StatusCode);

        // approve-class actions → envelope FORBIDDEN
        var denials = new[]
        {
            await PostAsync($"/api/v1/invoices/INV-P4-AZ-1/credit-notes/{noteId}/approvals", new { }, FinMaker),
            await PostAsync($"/api/v1/receipt-candidates/RCP-P4-AZ-1/allocations/{allocationId}/approvals", new { }, FinMaker),
            await PostAsync($"/api/v1/receipt-candidates/RCP-P4-AZ-1/applications/{applicationId}/approvals", new { }, FinMaker),
            await PostAsync($"/api/v1/receipt-candidates/RCP-P4-AZ-1/refunds/{refundId}/approvals", new { }, FinMaker),
            await PostAsync("/api/v1/gl-reconciliations",
                new { subledger = "AR", controlAccount = "1200", periodId }, FinMaker),
            await PostAsync("/api/v1/gl-reconciliations/GLR-1/mark-reconciled", new { }, FinMaker),
            await PostAsync("/api/v1/recurring-journal-templates/RJT-1/approvals", new { }, FinMaker),
        };
        foreach (var denial in denials)
        {
            Assert.Equal(HttpStatusCode.Forbidden, denial.StatusCode);
            var body = await Json(denial);
            Assert.False(body.GetProperty("success").GetBoolean());
            Assert.Equal("FORBIDDEN", body.GetProperty("error").GetProperty("code").GetString());
        }

        // 018 lives with R-FIN proper: the maker cannot even read reconciliation batches
        var glRead = await GetRawAsync("/api/v1/gl-reconciliations", FinMaker);
        Assert.Equal(HttpStatusCode.Forbidden, glRead.StatusCode);

        // R-FIN proper approves the maker's documents (maker-checker holds end to end)
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(
            $"/api/v1/receipt-candidates/RCP-P4-AZ-1/applications/{applicationId}/approvals", new { }, Admin)).StatusCode);
        var issued = await PostAsync($"/api/v1/invoices/INV-P4-AZ-1/credit-notes/{noteId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
    }

    // Fix round 2: a refund's cash-out journal posts at TODAY (the approval is the money moment),
    // so the period guard must check the posting date — not the receipt's value date. A receipt
    // valued inside an open far-future month must not land its bank leg inside a closed current
    // month; the approval is refused and nothing is written.
    [Fact]
    public async Task Refund_Approval_Guards_The_Posting_Period_Not_The_Value_Date()
    {
        var (periodId, date, monthKey) = await CreatePeriod(113, "rfg");
        await PlantReceipt("RCP-P4-RFG-1", "C-P4-RFG", 200m, "BDT", date);
        var refund = await PostAsync("/api/v1/receipt-candidates/RCP-P4-RFG-1/refunds",
            new { reason = "payer returned the funds", amount = 50m }, Fin);
        Assert.Equal(HttpStatusCode.Created, refund.StatusCode);
        var refundId = (await Json(refund)).GetProperty("data").GetProperty("id").GetString()!;

        // close the period covering TODAY — where the approval journal actually posts
        var periods = await GetAsync("/api/v1/fiscal-periods", Fin);
        var currentId = periods.GetProperty("data").EnumerateArray()
            .Single(p => p.GetProperty("status").GetString() == "Open"
                && DateOnly.Parse(p.GetProperty("startDate").GetString()!) <= Today
                && DateOnly.Parse(p.GetProperty("endDate").GetString()!) >= Today)
            .GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/fiscal-periods/{currentId}/close",
                new { waiveBlockers = true, reason = "refund guard probe" }, Admin)).StatusCode);
        try
        {
            var denied = await PostAsync($"/api/v1/receipt-candidates/RCP-P4-RFG-1/refunds/{refundId}/approvals",
                new { }, Admin);
            Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
            Assert.Equal("PERIOD_LOCKED",
                (await Json(denied)).GetProperty("error").GetProperty("code").GetString());

            // nothing half-committed: the refund allocation stays Pending, retryable after reopen
            var ledger = await GetAsync("/api/v1/receipt-candidates/RCP-P4-RFG-1/allocations", Fin);
            Assert.Equal("Pending", ledger.GetProperty("data").EnumerateArray()
                .Single(a => a.GetProperty("id").GetString() == refundId).GetProperty("status").GetString());
        }
        finally
        {
            Assert.Equal(HttpStatusCode.OK,
                (await PostAsync($"/api/v1/fiscal-periods/{currentId}/reopen",
                    new { reason = "restore after refund guard probe" }, Admin)).StatusCode);
        }
    }
}
