using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Erp.Api.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

// FINANCE-deep P2 (ERP-FINANCE-032ext/033/034/035/036/037/038/039/040/041/042): jurisdictional
// tax profiles with exemption evidence and withholding, effective-dated rule publication with
// impact preview, return-mapping workpapers and a liability reconciliation that flags without
// mutating, recovery splits, and the einvoice/audit-export monitors.
// Brief §7 items 7–13 + 28. Seeds exercised: TJR-0001 (BD, HalfUp, facts-gated),
// TJR-0002 (XS, HalfEven, provisional allowed), VAT-STD-BD, R-FIN2/U-015 (tax:write, NO publish).
// ORDER-INDEPENDENCE: every test creates its own jurisdictions (unique country codes), tax code
// families, fiscal periods (+90..+96 months — beyond every other suite's coverage) and journals,
// so xUnit's per-class fresh database keeps fixtures disjoint whichever order runs.

namespace Erp.Api.Tests;

public class FinanceDeepP2Tests : IClassFixture<TestApiFactory>
{
    private readonly TestApiFactory _factory;
    public FinanceDeepP2Tests(TestApiFactory factory) => _factory = factory;

    private const string Admin = "U-001";
    private const string Fin = "U-003";
    private const string FinMaker = "U-015"; // R-FIN2: tax:read + tax:write, NO tax:publish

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

    // a dedicated far-future open period the other suites never touch (P1 materializes only
    // 2029..2033 from its calendars; +N months from the current month stays clear of those)
    private async Task<(string periodId, DateOnly inside)> CreatePeriod(int monthsAhead, string tag)
    {
        var start = MonthStart(Today).AddMonths(monthsAhead);
        var res = await PostAsync("/api/v1/fiscal-periods",
            new { name = $"{start:yyyy-MM}-p2{tag}", startDate = start, endDate = start.AddMonths(1).AddDays(-1) }, Admin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return ((await Json(res)).GetProperty("data").GetProperty("id").GetString()!, start.AddDays(14));
    }

    private async Task<string> CreateTaxCode(string code, decimal rate, string basis, bool recoverable,
        DateOnly from, DateOnly? to = null, string? reason = null)
    {
        var res = await PostAsync("/api/v1/tax-codes",
            new { code, ratePct = rate, basis, recoverable, effectiveFrom = from, effectiveTo = to, reason }, Fin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
    }

    private async Task<string> CreateJurisdiction(string code, string country, string rounding = "HalfUp",
        string[]? facts = null, bool provisional = false)
    {
        var res = await PostAsync("/api/v1/tax-jurisdictions",
            new { code, name = $"{code} revenue authority", country, roundingMethod = rounding,
                requiredFacts = facts ?? Array.Empty<string>(), allowProvisionalEvidence = provisional }, Fin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
    }

    private async Task<string> CreateProfile(string jurisdictionCode, string treatment, string taxCodeCode,
        decimal? withholdingRatePct = null)
    {
        var res = await PostAsync("/api/v1/tax-profiles",
            new { jurisdictionCode, name = $"{jurisdictionCode} {treatment}", treatment, taxCodeCode,
                withholdingRatePct }, Fin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
    }

    private async Task<(HttpResponseMessage res, string journalId)> PostJournal(object[] lines, DateOnly date, string memo)
    {
        var res = await PostAsync("/api/v1/journals", new { memo, lines, date }, Fin);
        if (res.StatusCode != HttpStatusCode.Created)
            Assert.Fail($"journal create {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return (res, (await Json(res)).GetProperty("data").GetProperty("id").GetString()!);
    }

    private async Task<HttpResponseMessage> Approve(string journalId)
    {
        var res = await PostAsync($"/api/v1/journals/{journalId}/approvals", new { reason = (string?)null }, Admin);
        return res;
    }

    private async Task<string> PostAndApprove(object[] lines, DateOnly date, string memo)
    {
        var (_, journalId) = await PostJournal(lines, date, memo);
        var approved = await Approve(journalId);
        if (approved.StatusCode != HttpStatusCode.OK)
            Assert.Fail($"journal approve {(int)approved.StatusCode}: {await approved.Content.ReadAsStringAsync()}");
        return journalId;
    }

    // stored line order reshuffles at approval (the taxed line is rewritten by the control-line
    // engine), so classification cites the index from the CURRENT stored array
    private async Task<int> SourceLineIndex(string journalId, string accountCode)
    {
        var journals = await GetAsync("/api/v1/journals", Admin);
        var journal = journals.GetProperty("data").EnumerateArray().First(j => j.GetProperty("id").GetString() == journalId);
        return journal.GetProperty("lines").EnumerateArray()
            .Select((l, i) => (l, i))
            .First(x => x.l.GetProperty("accountCode").GetString() == accountCode && x.l.GetProperty("taxAmount").GetDecimal() != 0m).i;
    }

    private async Task<string> CreateEvidence(string kind, string jurisdictionCode, string counterpartyId,
        DateOnly validFrom, DateOnly validTo, string evidenceRef)
    {
        var res = await PostAsync("/api/v1/tax-evidences",
            new { kind, jurisdictionCode, counterpartyId, reason = "statutory relief per certificate",
                evidenceRef, validFrom, validTo }, Fin);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
    }

    private async Task<JsonElement> Resolve(object body)
    {
        var res = await PostAsync("/api/v1/tax-profiles/resolve", body, Fin);
        return await Json(res);
    }

    private static object OutputLine(decimal amount) =>
        new { accountCode = "1200", accountName = "Accounts Receivable", debit = amount, credit = 0m };

    private static object RevenueLine(decimal amount, string? taxCodeId = null) =>
        new { accountCode = "4000", accountName = "Sales Revenue", debit = 0m, credit = amount, taxCodeId };

    private static object ExpenseLine(decimal amount, string? taxCodeId = null) =>
        new { accountCode = "5100", accountName = "Cost of Goods Sold", debit = amount, credit = 0m, taxCodeId };

    private static object ApLine(decimal amount) =>
        new { accountCode = "2100", accountName = "Accounts Payable", debit = 0m, credit = amount };

    // 033 AC1/AC2 — a transaction with missing mandatory jurisdiction facts is blocked (naming the
    // missing facts), an unmatched country never falls back silently, and conflicting applicable
    // profiles — two jurisdictions claiming the same country, or two profiles inside one
    // jurisdiction — return review-required, never a silent pick.
    [Fact]
    public async Task Missing_Facts_Blocked_And_Conflicting_Profiles_Are_Review_Required()
    {
        var a = await CreateJurisdiction("J033A", "QC", facts: new[] { "place_of_supply" });
        await CreateProfile("J033A", "Standard", "VAT-STD-BD");
        var b = await CreateJurisdiction("J033B", "QC", facts: new[] { "place_of_supply" });
        await CreateProfile("J033B", "Standard", "VAT-STD-BD");

        // two jurisdictions claim country QC → review-required, never a silent pick (033 AC2)
        var conflicting = await Resolve(new { country = "QC", facts = new { place_of_supply = "QC" } });
        Assert.False(conflicting.GetProperty("success").GetBoolean());
        Assert.Equal("TAX_PROFILE_REVIEW_REQUIRED", conflicting.GetProperty("error").GetProperty("code").GetString());

        // no configured jurisdiction for the country → no universal fallback (033 normative)
        var unresolved = await Resolve(new { country = "QQ", facts = new { place_of_supply = "QQ" } });
        Assert.Equal("TAX_JURISDICTION_UNRESOLVED", unresolved.GetProperty("error").GetProperty("code").GetString());

        // mandatory facts block: registration is required and missing → 400 naming it (033 AC1)
        var c = await CreateJurisdiction("J033C", "QD", facts: new[] { "place_of_supply", "registration" });
        await CreateProfile("J033C", "Standard", "VAT-STD-BD");
        var missing = await Resolve(new { country = "QD", facts = new { place_of_supply = "QD" } });
        Assert.False(missing.GetProperty("success").GetBoolean());
        Assert.Equal("TAX_FACTS_MISSING", missing.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains("registration", missing.GetProperty("error").GetProperty("message").GetString());

        // with the facts supplied the single applicable profile resolves with its rule reference
        var ok = await Resolve(new { country = "QD", facts = new { place_of_supply = "QD", registration = "R-1" } });
        Assert.True(ok.GetProperty("success").GetBoolean());
        Assert.Equal("J033C", ok.GetProperty("data").GetProperty("jurisdiction").GetProperty("code").GetString());
        Assert.Equal("VAT-STD-BD", ok.GetProperty("data").GetProperty("profile").GetProperty("taxCodeCode").GetString());

        // two profiles inside ONE jurisdiction conflict too unless the request narrows the treatment
        await CreateProfile("J033C", "Exempt", "VAT-STD-BD");
        var ambiguous = await Resolve(new { country = "QD", facts = new { place_of_supply = "QD", registration = "R-1" } });
        Assert.Equal("TAX_PROFILE_REVIEW_REQUIRED", ambiguous.GetProperty("error").GetProperty("code").GetString());
        var narrowed = await Resolve(new { country = "QD", treatment = "Standard",
            facts = new { place_of_supply = "QD", registration = "R-1" } });
        Assert.True(narrowed.GetProperty("success").GetBoolean());
        Assert.Equal("Standard", narrowed.GetProperty("data").GetProperty("profile").GetProperty("treatment").GetString());
    }

    // 034 AC1/AC2 + edge — an exempt resolution is finalized only with a valid evidence ref +
    // reason; an expired certificate fails on the transaction's test date and a counterparty-
    // mismatched one is rejected; a provisional hold is possible ONLY where jurisdiction policy
    // allows it, and is never a silent final exemption.
    [Fact]
    public async Task Exempt_Needs_Valid_Evidence_And_Expired_Or_Mismatched_Certificate_Fails()
    {
        await CreateTaxCode("VAT-EX-P2", 0m, "Exempt", recoverable: false, Today.AddYears(-1), reason: "export exemption");
        var strict = await CreateJurisdiction("JEX", "QE", provisional: false);
        await CreateProfile("JEX", "Exempt", "VAT-EX-P2");
        var lenient = await CreateJurisdiction("JPR", "QF", provisional: true);
        await CreateProfile("JPR", "Exempt", "VAT-EX-P2");

        var testDate = Today.AddDays(5);
        object ResolveBody(string country, object? evidence = null, bool provisional = false, string counterparty = "SUP-P2A") =>
            new { country, facts = new { }, treatment = "Exempt", counterpartyId = counterparty, testDate,
                evidenceRef = evidence, provisionalHold = provisional };

        // no evidence at all → blocked, never a silent exemption (034 AC1)
        var none = await Resolve(ResolveBody("QE"));
        Assert.False(none.GetProperty("success").GetBoolean());
        Assert.Equal("TAX_EVIDENCE_INVALID", none.GetProperty("error").GetProperty("code").GetString());

        // provisional hold where policy forbids → still blocked
        var noPolicy = await Resolve(ResolveBody("QE", provisional: true));
        Assert.Equal("TAX_EVIDENCE_INVALID", noPolicy.GetProperty("error").GetProperty("code").GetString());

        // provisional hold where policy ALLOWS it → explicit hold status, never a silent final
        var held = await Resolve(ResolveBody("QF", provisional: true));
        Assert.True(held.GetProperty("success").GetBoolean());
        Assert.Equal("ProvisionalHold", held.GetProperty("data").GetProperty("status").GetString());

        // a valid certificate finalizes the exemption
        await CreateEvidence("Exemption", "JEX", "SUP-P2A", Today, Today.AddDays(10), "cert-p2-001");
        var final = await Resolve(ResolveBody("QE", "cert-p2-001"));
        Assert.True(final.GetProperty("success").GetBoolean());
        Assert.Equal("Final", final.GetProperty("data").GetProperty("status").GetString());

        // expired on the test date (certificate covers only the next 10 days) → fails (034 AC2)
        var later = await PostAsync("/api/v1/tax-profiles/resolve",
            new { country = "QE", facts = new { }, treatment = "Exempt", counterpartyId = "SUP-P2A",
                testDate = Today.AddDays(30), evidenceRef = "cert-p2-001" }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, later.StatusCode);
        Assert.Equal("TAX_EVIDENCE_INVALID", (await Json(later)).GetProperty("error").GetProperty("code").GetString());

        // counterparty mismatch: the same certificate cited for another party → rejected
        var mismatch = await Resolve(ResolveBody("QE", "cert-p2-001", counterparty: "SUP-P2B"));
        Assert.False(mismatch.GetProperty("success").GetBoolean());
        Assert.Equal("TAX_EVIDENCE_INVALID", mismatch.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains("SUP-P2B", mismatch.GetProperty("error").GetProperty("message").GetString());

        // an inverted validity window is refused at evidence creation
        var inverted = await PostAsync("/api/v1/tax-evidences",
            new { kind = "Exemption", jurisdictionCode = "JEX", counterpartyId = "SUP-P2A",
                reason = "x", evidenceRef = "cert-p2-bad", validFrom = Today.AddDays(10), validTo = Today }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, inverted.StatusCode);
    }

    // 039 AC1/AC2 — a partial-recovery percentage splits the source tax into recoverable and
    // nonrecoverable components whose exact sum equals the source; a transaction lacking the
    // required decision is held from reporting with the missing decision exposed.
    [Fact]
    public async Task Recovery_Split_Sums_Exactly_And_Unclassified_Is_Held()
    {
        var (periodId, date) = await CreatePeriod(92, "rec");
        var inputCode = await CreateTaxCode("VAT-P2IN", 5m, "Standard", recoverable: true, Today.AddYears(-1));

        // two input-tax components: 5.00 on journal A, 2.50 on journal B (5% of 100 / 50)
        var a = await PostAndApprove(new object[] { ExpenseLine(100m, inputCode), ApLine(105m) }, date, "recovery fixture A");
        var b = await PostAndApprove(new object[] { ExpenseLine(50m, inputCode), ApLine(52.5m) }, date, "recovery fixture B");
        var aIndex = await SourceLineIndex(a, "5100");

        // invalid percentage first (request-shaped → 400)
        var badPct = await PostAsync("/api/v1/tax-recovery-classifications",
            new { journalId = a, lineIndex = aIndex, recoverablePct = 150m, reason = "mixed use" }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, badPct.StatusCode);

        // the 40% split: recoverable 2.00 + nonrecoverable 3.00 = 5.00 source exactly (039 AC1)
        var split = await PostAsync("/api/v1/tax-recovery-classifications",
            new { journalId = a, lineIndex = aIndex, recoverablePct = 40m, reason = "mixed use 40% ruling" }, Fin);
        Assert.Equal(HttpStatusCode.Created, split.StatusCode);
        var row = (await Json(split)).GetProperty("data");
        Assert.Equal(2.00m, row.GetProperty("recoverableAmount").GetDecimal());
        Assert.Equal(3.00m, row.GetProperty("nonrecoverableAmount").GetDecimal());
        Assert.Equal(5.00m, row.GetProperty("recoverableAmount").GetDecimal() + row.GetProperty("nonrecoverableAmount").GetDecimal());

        // re-classifying the same source line is a state conflict
        var again = await PostAsync("/api/v1/tax-recovery-classifications",
            new { journalId = a, lineIndex = aIndex, recoverablePct = 60m, reason = "second decision" }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("TAX_RECOVERY_STATE_ERROR", (await Json(again)).GetProperty("error").GetProperty("code").GetString());

        // a line with no tax component cannot be classified
        var plain = await PostAndApprove(new object[] { ExpenseLine(20m), ApLine(20m) }, date, "recovery no-tax probe");
        var noTax = await PostAsync("/api/v1/tax-recovery-classifications",
            new { journalId = plain, lineIndex = 0, recoverablePct = 100m, reason = "x" }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, noTax.StatusCode);

        // reporting view: A is classified, B is HELD with its missing decision exposed (039 AC2)
        var view = await GetAsync($"/api/v1/tax-recovery-classifications?period={periodId}", Fin);
        Assert.True(view.GetProperty("success").GetBoolean());
        var classified = view.GetProperty("data").GetProperty("classifications").EnumerateArray().ToList();
        Assert.Contains(classified, c => c.GetProperty("journalId").GetString() == a && c.GetProperty("recoverablePct").GetDecimal() == 40m);
        var unclassified = view.GetProperty("data").GetProperty("unclassified").EnumerateArray().ToList();
        Assert.Contains(unclassified, u => u.GetProperty("journalId").GetString() == b && u.GetProperty("amount").GetDecimal() == 2.50m);
    }

    // 035 AC1/AC2 — golden fixtures: per-line and document totals under the configured methods
    // (journal engine rounds AwayFromZero per line; withholding carries the jurisdiction method),
    // and a reversal's sign+rounding reconciles to the original component (net zero).
    [Fact]
    public async Task Golden_Rounding_Fixtures_And_Reversal_Reconcile_To_Original_Component()
    {
        var (periodId, date) = await CreatePeriod(93, "rnd");
        var outputCode = await CreateTaxCode("VAT-P2OUT", 10m, "Standard", recoverable: true, Today.AddYears(-1));

        // line 1: 10.05 × 10% = 1.005 → 1.01 (half-up midpoint); line 2: 10.00 × 10% = 1.00;
        // document total 2.01 lands on the 2200 control line
        var journalId = await PostAndApprove(
            new object[] { OutputLine(22.06m), RevenueLine(10.05m, outputCode), RevenueLine(10.00m, outputCode) },
            date, "golden rounding fixture");

        var journals = await GetAsync("/api/v1/journals", Admin);
        var posted = journals.GetProperty("data").EnumerateArray().First(j => j.GetProperty("id").GetString() == journalId);
        var lines = posted.GetProperty("lines").EnumerateArray().ToList();
        var revenue = lines.Where(l => l.GetProperty("accountCode").GetString() == "4000").ToList();
        Assert.Equal(-1.01m, revenue[0].GetProperty("taxAmount").GetDecimal());
        Assert.Equal(-1.00m, revenue[1].GetProperty("taxAmount").GetDecimal());
        // one control line PER taxed line (landed TaxControl): two revenue components → two 2200
        // lines whose document total is 2.01 and whose stored tax matches the credit
        var controls = lines.Where(l => l.GetProperty("accountCode").GetString() == "2200").ToList();
        Assert.Equal(2, controls.Count);
        Assert.Equal(2.01m, controls.Sum(c => c.GetProperty("credit").GetDecimal()));
        Assert.Equal(-2.01m, controls.Sum(c => c.GetProperty("taxAmount").GetDecimal()));

        // reversal parity (035 AC2): the reversal carries the exact opposite control lines and the
        // original + reversal components net to zero
        var revRes = await PostAsync($"/api/v1/journals/{journalId}/reversals", new { }, Admin);
        Assert.Equal(HttpStatusCode.Created, revRes.StatusCode);
        var revId = (await Json(revRes)).GetProperty("data").GetProperty("id").GetString()!;
        var after = await GetAsync("/api/v1/journals", Admin);
        var all = after.GetProperty("data").EnumerateArray().ToList();
        var original = all.First(j => j.GetProperty("id").GetString() == journalId);
        var reversal = all.First(j => j.GetProperty("id").GetString() == revId);
        var originalTax = original.GetProperty("lines").EnumerateArray()
            .Where(l => l.GetProperty("accountCode").GetString() == "2200").Sum(l => l.GetProperty("credit").GetDecimal());
        var reversalTax = reversal.GetProperty("lines").EnumerateArray()
            .Where(l => l.GetProperty("accountCode").GetString() == "2200").Sum(l => l.GetProperty("debit").GetDecimal());
        Assert.Equal(2.01m, originalTax);
        Assert.Equal(2.01m, reversalTax);
        Assert.Equal(0m, originalTax - reversalTax);
    }

    // 040 AC1/AC2 (Q-F9: per-transaction compute) — a valid effective profile computes the
    // withholding per the jurisdiction's rounding method (golden 0.045 fixtures: HalfUp → 0.05,
    // HalfEven → 0.04) and links the liability to the source payment; missing/expired/
    // mismatched certificates or a missing profile block per policy.
    [Fact]
    public async Task Withholding_Computes_Per_Method_Links_Liability_And_Certificate_Gates()
    {
        var halfUp = await CreateJurisdiction("JWH", "QH", rounding: "HalfUp");
        var halfEven = await CreateJurisdiction("JWE", "QI", rounding: "HalfEven");
        await CreateProfile("JWH", "Withholding", "VAT-STD-BD", withholdingRatePct: 15m);
        await CreateProfile("JWE", "Withholding", "VAT-STD-BD", withholdingRatePct: 15m);
        var bare = await CreateJurisdiction("JWN", "QJ"); // no withholding profile

        var testDate = Today.AddDays(1);
        await CreateEvidence("Withholding", "JWH", "SUP-P2W", Today, Today.AddDays(30), "wht-cert-p2-001");
        await CreateEvidence("Withholding", "JWE", "SUP-P2W", Today, Today.AddDays(30), "wht-cert-p2-002");

        object Compute(string jurisdiction, string paymentRef, decimal basis, string? certificateRef, string counterparty = "SUP-P2W") =>
            new { paymentRef, jurisdictionCode = jurisdiction, counterpartyId = counterparty, basis, testDate, certificateRef };

        // golden fixtures: basis 0.30 × 15% = 0.045 exactly — the two methods differ at the midpoint
        var up = await PostAsync("/api/v1/withholding-computations", Compute("JWH", "PAY-P2-1", 0.30m, "wht-cert-p2-001"), Fin);
        Assert.Equal(HttpStatusCode.Created, up.StatusCode);
        Assert.Equal(0.05m, (await Json(up)).GetProperty("data").GetProperty("withheld").GetDecimal());
        var even = await PostAsync("/api/v1/withholding-computations", Compute("JWE", "PAY-P2-2", 0.30m, "wht-cert-p2-002"), Fin);
        Assert.Equal(HttpStatusCode.Created, even.StatusCode);
        Assert.Equal(0.04m, (await Json(even)).GetProperty("data").GetProperty("withheld").GetDecimal());

        // the liability links back to the source payment with the UNROUNDED basis stored
        var ledger = await GetAsync("/api/v1/withholding-computations", Fin);
        var rows = ledger.GetProperty("data").EnumerateArray().ToList();
        var linked = rows.Single(r => r.GetProperty("paymentRef").GetString() == "PAY-P2-1");
        Assert.Equal(0.30m, linked.GetProperty("basis").GetDecimal());
        Assert.Equal("wht-cert-p2-001", linked.GetProperty("certificateRef").GetString());

        // missing certificate → blocked per policy
        var missing = await PostAsync("/api/v1/withholding-computations", Compute("JWH", "PAY-P2-3", 5m, null), Fin);
        Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);
        Assert.Equal("WITHHOLDING_CERTIFICATE_REQUIRED", (await Json(missing)).GetProperty("error").GetProperty("code").GetString());

        // expired certificate on the test date → blocked
        await CreateEvidence("Withholding", "JWH", "SUP-P2W", Today.AddDays(-10), Today.AddDays(-1), "wht-cert-expired");
        var expired = await PostAsync("/api/v1/withholding-computations",
            Compute("JWH", "PAY-P2-4", 5m, "wht-cert-expired"), Fin);
        Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);
        Assert.Equal("WITHHOLDING_CERTIFICATE_REQUIRED", (await Json(expired)).GetProperty("error").GetProperty("code").GetString());

        // counterparty mismatch → blocked
        var mismatch = await PostAsync("/api/v1/withholding-computations",
            Compute("JWH", "PAY-P2-5", 5m, "wht-cert-p2-001", counterparty: "SUP-P2Z"), Fin);
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);

        // no withholding profile for the jurisdiction → blocked; unknown jurisdiction → 404
        var noProfile = await PostAsync("/api/v1/withholding-computations", Compute("JWN", "PAY-P2-6", 5m, "wht-cert-p2-001"), Fin);
        Assert.Equal(HttpStatusCode.Conflict, noProfile.StatusCode);
        Assert.Equal("WITHHOLDING_PROFILE_MISSING", (await Json(noProfile)).GetProperty("error").GetProperty("code").GetString());
        var unknown = await PostAsync("/api/v1/withholding-computations", Compute("NOPE", "PAY-P2-7", 5m, null), Fin);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    // 042 AC1/AC2 — a draft rule is not applied to production transactions until approved and
    // published (no revision row exists → the effective-dated engine cannot pick it); publishing
    // materializes the Version++ revision from the effective date and produces an impact preview
    // over open documents; posted history is never rewritten. Maker-checked (approver ≠ preparer,
    // tax:publish).
    [Fact]
    public async Task Publication_Applies_Only_From_Effective_Date_With_Preview_And_Intact_History()
    {
        // two open periods: April carries the before-date history fixture, May the draft/publish probes
        var (periodId, date) = await CreatePeriod(90, "pub");
        var (_, aprilDate) = await CreatePeriod(89, "pubh");
        var v1 = await CreateTaxCode("VAT-P2R", 10m, "Standard", recoverable: true,
            new DateOnly(2034, 1, 1), new DateOnly(2034, 4, 30));
        Assert.Equal("TC-VAT-P2R-V1", v1);

        // a BEFORE-date journal posts at the old rate and becomes the history that must survive
        var beforeId = await PostAndApprove(
            new object[] { OutputLine(110m), RevenueLine(100m, v1) }, aprilDate, "publication history fixture");

        // draft the rate change effective next period — NOT applied yet (042 AC1)
        var draft = await PostAsync($"/api/v1/tax-codes/{v1}/publications",
            new { ratePct = 12.5m, basis = "Standard", recoverable = true,
                effectiveFrom = new DateOnly(2034, 5, 1), effectiveTo = (DateOnly?)null, reason = "rate revision" }, Fin);
        Assert.Equal(HttpStatusCode.Created, draft.StatusCode);
        var draftBody = await Json(draft);
        var pubId = draftBody.GetProperty("data").GetProperty("id").GetString()!;
        Assert.Equal("Draft", draftBody.GetProperty("data").GetProperty("status").GetString());

        var codes = await GetAsync("/api/v1/tax-codes", Fin);
        Assert.DoesNotContain(codes.GetProperty("data").EnumerateArray(),
            c => c.GetProperty("id").GetString() == "TC-VAT-P2R-V2");

        // a transaction on/after the draft's effective date cannot post — the draft revision does
        // not exist, so the engine fail-closes instead of silently applying it
        var (_, pendingId) = await PostJournal(
            new object[] { OutputLine(112.5m), RevenueLine(100m, v1) }, date, "publication open-doc probe");
        var gate = await Approve(pendingId);
        Assert.Equal(HttpStatusCode.Conflict, gate.StatusCode);
        Assert.Equal("TAX_CODE_NOT_EFFECTIVE", (await Json(gate)).GetProperty("error").GetProperty("code").GetString());

        // impact preview over open documents lists the pending journal, not posted history
        var preview = await GetAsync($"/api/v1/tax-codes/{v1}/impact-preview?effectiveFrom=2034-05-01", Fin);
        Assert.True(preview.GetProperty("success").GetBoolean());
        Assert.Equal(1, preview.GetProperty("data").GetProperty("count").GetInt32());
        Assert.Equal(pendingId, preview.GetProperty("data").GetProperty("openDocuments").EnumerateArray()
            .First().GetProperty("journalId").GetString());

        // zero/exempt drafts inherit the 032 edge rules; overlapping drafts are refused up front
        var noReason = await PostAsync($"/api/v1/tax-codes/{v1}/publications",
            new { ratePct = 5m, basis = "Exempt", recoverable = false, effectiveFrom = new DateOnly(2035, 1, 1) }, Fin);
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        var overlap = await PostAsync($"/api/v1/tax-codes/{v1}/publications",
            new { ratePct = 11m, basis = "Standard", recoverable = true,
                effectiveFrom = new DateOnly(2034, 3, 1), effectiveTo = new DateOnly(2034, 3, 31), reason = "x" }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, overlap.StatusCode);
        Assert.Equal("TAX_CODE_OVERLAP", (await Json(overlap)).GetProperty("error").GetProperty("code").GetString());

        // maker-checker: the preparer cannot approve; R-FIN2 (no tax:publish) cannot either
        var self = await PostAsync($"/api/v1/tax-codes/{v1}/publications/{pubId}/approvals", new { }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Equal("TAX_PUBLICATION_APPROVAL_ERROR", (await Json(self)).GetProperty("error").GetProperty("code").GetString());
        var maker = await PostAsync($"/api/v1/tax-codes/{v1}/publications/{pubId}/approvals", new { }, FinMaker);
        Assert.Equal(HttpStatusCode.Forbidden, maker.StatusCode);
        Assert.Equal("FORBIDDEN", (await Json(maker)).GetProperty("error").GetProperty("code").GetString());

        // approval = publish: revision materialized, preview stored, status terminal
        var approved = await PostAsync($"/api/v1/tax-codes/{v1}/publications/{pubId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var pub = (await Json(approved)).GetProperty("data");
        Assert.Equal("Published", pub.GetProperty("status").GetString());
        Assert.Equal("TC-VAT-P2R-V2", pub.GetProperty("publishedRevisionId").GetString());
        Assert.Contains(pendingId, pub.GetProperty("impactPreview").GetProperty("openDocuments").EnumerateArray()
            .Select(d => d.GetProperty("journalId").GetString()).ToList());

        // the published revision applies only from its effective date (032 engine), the before
        // journal keeps its original component, and the previously-blocked transaction now posts
        var codesAfter = await GetAsync("/api/v1/tax-codes", Fin);
        var v2 = codesAfter.GetProperty("data").EnumerateArray().First(c => c.GetProperty("id").GetString() == "TC-VAT-P2R-V2");
        Assert.Equal(12.5m, v2.GetProperty("ratePct").GetDecimal());
        Assert.Equal(new DateOnly(2034, 5, 1), DateOnly.Parse(v2.GetProperty("effectiveFrom").GetString()!));

        var afterId = await PostAndApprove(
            new object[] { OutputLine(112.5m), RevenueLine(100m, v1) }, date, "publication after-publish probe");
        var all = await GetAsync("/api/v1/journals", Admin);
        var rows = all.GetProperty("data").EnumerateArray().ToList();
        var history = rows.First(j => j.GetProperty("id").GetString() == beforeId);
        var historyRevenue = history.GetProperty("lines").EnumerateArray().First(l => l.GetProperty("accountCode").GetString() == "4000");
        Assert.Equal(-10.00m, historyRevenue.GetProperty("taxAmount").GetDecimal());
        Assert.Equal("TC-VAT-P2R-V1", historyRevenue.GetProperty("taxCodeId").GetString());
        var after = rows.First(j => j.GetProperty("id").GetString() == afterId);
        Assert.Equal(-12.50m, after.GetProperty("lines").EnumerateArray().First(l => l.GetProperty("accountCode").GetString() == "4000").GetProperty("taxAmount").GetDecimal());
        // the pending probe is unchanged open evidence — publishing never mutated it either
        var stillPending = rows.First(j => j.GetProperty("id").GetString() == pendingId);
        Assert.Equal("Pending", stillPending.GetProperty("status").GetString());

        // terminal state is immutable; unknown publication id is a 404
        var reApprove = await PostAsync($"/api/v1/tax-codes/{v1}/publications/{pubId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, reApprove.StatusCode);
        Assert.Equal("TAX_PUBLICATION_STATE_ERROR", (await Json(reApprove)).GetProperty("error").GetProperty("code").GetString());
        var ghost = await PostAsync($"/api/v1/tax-codes/{v1}/publications/TC-VAT-P2R-V1:PUB:99/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.NotFound, ghost.StatusCode);
    }

    // 042 supersede semantics — an open-ended revision (the seeded VAT-STD-BD shape) cannot block
    // its successor: drafting over it succeeds, a backdated candidate still conflicts (032 AC1),
    // and approval closes the open end at the successor's from-date (day precision) in the SAME
    // transaction that materializes the new revision. Without this, every candidate date overlaps
    // and the publication workflow is dead on any open-ended seed.
    [Fact]
    public async Task Draft_Over_Open_Ended_Revision_Supersedes_It_At_Approval()
    {
        var from = MonthStart(Today).AddMonths(92);
        var code = await CreateTaxCode("VAT-P2SUP", 15m, "Standard", recoverable: true, from); // open end
        Assert.Equal("TC-VAT-P2SUP-V1", code);

        // a candidate starting at/before the open revision still competes with it — refused
        var backdated = await PostAsync($"/api/v1/tax-codes/{code}/publications",
            new { ratePct = 10m, basis = "Standard", recoverable = true,
                effectiveFrom = from.AddDays(-1), effectiveTo = (DateOnly?)null, reason = "backdated" }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, backdated.StatusCode);
        Assert.Equal("TAX_CODE_OVERLAP", (await Json(backdated)).GetProperty("error").GetProperty("code").GetString());

        // a true successor drafts cleanly over the open end (was TAX_CODE_OVERLAP before the fix)
        var draft = await PostAsync($"/api/v1/tax-codes/{code}/publications",
            new { ratePct = 12.5m, basis = "Standard", recoverable = true,
                effectiveFrom = from.AddYears(1), effectiveTo = (DateOnly?)null, reason = "rate revision" }, Fin);
        Assert.Equal(HttpStatusCode.Created, draft.StatusCode);
        var pubId = (await Json(draft)).GetProperty("data").GetProperty("id").GetString()!;

        // approval materializes v2 AND bounds v1 in one commit — disjoint ranges (032 AC1) hold
        var approved = await PostAsync($"/api/v1/tax-codes/{code}/publications/{pubId}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);

        var revisions = (await GetAsync("/api/v1/tax-codes", Fin)).GetProperty("data").EnumerateArray().ToList();
        var v1 = revisions.First(c => c.GetProperty("id").GetString() == "TC-VAT-P2SUP-V1");
        var v2 = revisions.First(c => c.GetProperty("id").GetString() == "TC-VAT-P2SUP-V2");
        Assert.Equal(from.AddYears(1).AddDays(-1), DateOnly.Parse(v1.GetProperty("effectiveTo").GetString()!));
        Assert.Equal(from.AddYears(1), DateOnly.Parse(v2.GetProperty("effectiveFrom").GetString()!));
    }

    // 036 AC1/AC2 — workpaper box totals equal the sum of eligible source components with the
    // mapping version shown; a changed mapping is a NEW version and never silently alters a
    // previously created snapshot.
    [Fact]
    public async Task Workpaper_Box_Totals_Equal_Source_And_Mapping_Change_Is_A_New_Version()
    {
        var (periodId, date) = await CreatePeriod(91, "wp");
        var outputCode = await CreateTaxCode("VAT-P2OA", 10m, "Standard", recoverable: true, Today.AddYears(-1));
        var inputCode = await CreateTaxCode("VAT-P2IB", 5m, "Standard", recoverable: true, Today.AddYears(-1));

        var outputJournal = await PostAndApprove(
            new object[] { OutputLine(110m), RevenueLine(100m, outputCode) }, date, "workpaper output fixture");
        var inputJournal = await PostAndApprove(
            new object[] { ExpenseLine(100m, inputCode), ApLine(105m) }, date, "workpaper input fixture");

        var map1 = await PostAsync("/api/v1/tax-return-mappings",
            new { jurisdictionCode = "BD", boxes = new object[]
            {
                new { box = "6.1", taxCodeCode = "VAT-P2OA", direction = "output" },
                new { box = "8.1", taxCodeCode = "VAT-P2IB", direction = "input" },
            } }, Fin);
        Assert.Equal(HttpStatusCode.Created, map1.StatusCode);
        var map1Body = (await Json(map1)).GetProperty("data");
        Assert.Equal(1, map1Body.GetProperty("version").GetInt32());
        var mappingId = map1Body.GetProperty("id").GetString()!;

        var wp = await PostAsync($"/api/v1/tax-returns/{periodId}/workpapers", new { mappingId }, Fin);
        if (wp.StatusCode != HttpStatusCode.Created)
            Assert.Fail($"wp {(int)wp.StatusCode}: {await wp.Content.ReadAsStringAsync()}");
        Assert.Equal(HttpStatusCode.Created, wp.StatusCode);
        var wpBody = (await Json(wp)).GetProperty("data");
        Assert.Equal(1, wpBody.GetProperty("mappingVersion").GetInt32());
        var boxes = wpBody.GetProperty("boxes").EnumerateArray().ToList();
        var outBox = boxes.Single(b => b.GetProperty("box").GetString() == "6.1");
        var inBox = boxes.Single(b => b.GetProperty("box").GetString() == "8.1");
        // eligible sources only: the output box carries the revenue component (−10.00), the input
        // box the recoverable input component (+5.00) — control lines are never double-counted
        Assert.Equal(-10.00m, outBox.GetProperty("amount").GetDecimal());
        Assert.Equal(5.00m, inBox.GetProperty("amount").GetDecimal());
        Assert.Equal(2, wpBody.GetProperty("sourceCount").GetInt32());

        // a changed mapping is a NEW version; the previous snapshot is untouched (036 AC2)
        var map2 = await PostAsync("/api/v1/tax-return-mappings",
            new { jurisdictionCode = "BD", boxes = new object[]
            {
                new { box = "6.1", taxCodeCode = "VAT-P2OA", direction = "output" },
                new { box = "8.2", taxCodeCode = "VAT-P2IB", direction = "input" },
            } }, Fin);
        var map2Body = await Json(map2);
        Assert.Equal(2, map2Body.GetProperty("data").GetProperty("version").GetInt32());
        var mapping2Id = map2Body.GetProperty("data").GetProperty("id").GetString()!;
        var wp2 = await PostAsync($"/api/v1/tax-returns/{periodId}/workpapers", new { mappingId = mapping2Id }, Fin);
        Assert.Equal(2, (await Json(wp2)).GetProperty("data").GetProperty("mappingVersion").GetInt32());

        var list = await GetAsync($"/api/v1/tax-returns/{periodId}/workpapers", Fin);
        var rows = list.GetProperty("data").EnumerateArray().ToList();
        Assert.Equal(2, rows.Count);
        var snapshot1 = rows.Single(r => r.GetProperty("mappingVersion").GetInt32() == 1);
        Assert.Equal("8.1", snapshot1.GetProperty("boxes").EnumerateArray()
            .Single(b => b.GetProperty("amount").GetDecimal() == 5.00m).GetProperty("box").GetString());

        // recreating the same mapping+period workpaper is a state conflict; unknowns are 404s
        var again = await PostAsync($"/api/v1/tax-returns/{periodId}/workpapers", new { mappingId }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var noPeriod = await PostAsync("/api/v1/tax-returns/FP-P2-GHOST/workpapers", new { mappingId }, Fin);
        Assert.Equal(HttpStatusCode.NotFound, noPeriod.StatusCode);
        var noMapping = await PostAsync($"/api/v1/tax-returns/{periodId}/workpapers", new { mappingId = "TRN-9999" }, Fin);
        Assert.Equal(HttpStatusCode.NotFound, noMapping.StatusCode);
    }

    // FINDING-1 contract pin — mappings serialize the stored boxesJson as a `boxes` ARRAY (the
    // same shape as workpaper rows); a raw `boxesJson` string leaks to the client and crashes the
    // workpapers UI (m.boxes.map on undefined), permanently once any mapping exists.
    [Fact]
    public async Task Return_Mapping_Payloads_Serialize_Boxes_As_An_Array()
    {
        await CreateJurisdiction("JR44", "Q4");
        var created = await PostAsync("/api/v1/tax-return-mappings",
            new { jurisdictionCode = "JR44", boxes = new object[]
            {
                new { box = "6.1", taxCodeCode = "VAT-STD-BD", direction = "output" },
            } }, Fin);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createBody = (await Json(created)).GetProperty("data");
        Assert.Equal(1, createBody.GetProperty("version").GetInt32());
        Assert.Equal(JsonValueKind.Array, createBody.GetProperty("boxes").ValueKind);
        Assert.False(createBody.TryGetProperty("boxesJson", out _));

        var list = await GetAsync("/api/v1/tax-return-mappings", Fin);
        var row = list.GetProperty("data").EnumerateArray()
            .First(m => m.GetProperty("jurisdictionCode").GetString() == "JR44");
        Assert.Equal(JsonValueKind.Array, row.GetProperty("boxes").ValueKind);
        Assert.False(row.TryGetProperty("boxesJson", out _));
        var box = row.GetProperty("boxes").EnumerateArray().First();
        Assert.Equal("6.1", box.GetProperty("box").GetString());
        Assert.Equal("VAT-STD-BD", box.GetProperty("taxCodeCode").GetString());
        Assert.Equal("output", box.GetProperty("direction").GetString());
    }

    // 041 AC1/AC2 — reconciliation shows zero unexplained difference on a balanced fixture;
    // missing and duplicated source lines are flagged with id + amount; the read-only endpoint
    // never adjusts posted data.
    [Fact]
    public async Task Reconciliation_Flags_Missing_And_Duplicate_Source_Lines_Without_Mutating()
    {
        var (periodId, date) = await CreatePeriod(95, "rec2");
        var mappedCode = await CreateTaxCode("VAT-P2RX", 10m, "Standard", recoverable: true, Today.AddYears(-1));
        await CreateJurisdiction("JR41", "RR"); // mappings version per jurisdiction — keep this test's chain separate

        var balancedJournal = await PostAndApprove(
            new object[] { OutputLine(110m), RevenueLine(100m, mappedCode) }, date, "reconciliation balanced fixture");

        var map1 = await PostAsync("/api/v1/tax-return-mappings",
            new { jurisdictionCode = "JR41", boxes = new object[]
            {
                new { box = "6.1", taxCodeCode = "VAT-P2RX", direction = "output" },
            } }, Fin);
        var mappingId = (await Json(map1)).GetProperty("data").GetProperty("id").GetString()!;
        var wp = await PostAsync($"/api/v1/tax-returns/{periodId}/workpapers", new { mappingId }, Fin);
        Assert.Equal(HttpStatusCode.Created, wp.StatusCode);

        // balanced fixture: GL components and the return snapshot agree — zero unexplained
        var recon = await GetAsync($"/api/v1/tax-returns/{periodId}/reconciliation", Fin);
        Assert.True(recon.GetProperty("success").GetBoolean());
        Assert.Equal(0m, recon.GetProperty("data").GetProperty("unexplainedDifference").GetDecimal());
        Assert.Empty(recon.GetProperty("data").GetProperty("flags").EnumerateArray());
        Assert.Equal(recon.GetProperty("data").GetProperty("glTotal").GetDecimal(),
            recon.GetProperty("data").GetProperty("returnTotal").GetDecimal());

        // a source line MISSING from the return (its code is unmapped) is flagged by id + amount;
        // the flagged variance keeps the unexplained difference at zero — the flag IS the explanation
        var unmappedCode = await CreateTaxCode("VAT-P2RY", 7.5m, "Standard", recoverable: false, Today.AddYears(-1));
        var missingJournal = await PostAndApprove(
            new object[] { OutputLine(107.5m), RevenueLine(100m, unmappedCode) }, date, "reconciliation missing fixture");
        var afterMissing = await GetAsync($"/api/v1/tax-returns/{periodId}/reconciliation", Fin);
        var missingFlags = afterMissing.GetProperty("data").GetProperty("flags").EnumerateArray().ToList();
        var missing = missingFlags.Single(f => f.GetProperty("kind").GetString() == "missing");
        Assert.Contains(missingJournal, missing.GetProperty("sourceId").GetString());
        Assert.Equal(-7.50m, missing.GetProperty("amount").GetDecimal());
        Assert.Equal(0m, afterMissing.GetProperty("data").GetProperty("unexplainedDifference").GetDecimal());

        // a DUPLICATED mapping entry counts the same source twice — flagged with id + amount
        var map2 = await PostAsync("/api/v1/tax-return-mappings",
            new { jurisdictionCode = "JR41", boxes = new object[]
            {
                new { box = "6.1", taxCodeCode = "VAT-P2RX", direction = "output" },
                new { box = "6.1", taxCodeCode = "VAT-P2RX", direction = "output" },
            } }, Fin);
        var mapping2Id = (await Json(map2)).GetProperty("data").GetProperty("id").GetString()!;
        await PostAsync($"/api/v1/tax-returns/{periodId}/workpapers", new { mappingId = mapping2Id }, Fin);
        var afterDup = await GetAsync($"/api/v1/tax-returns/{periodId}/reconciliation", Fin);
        var dupFlag = afterDup.GetProperty("data").GetProperty("flags").EnumerateArray()
            .Single(f => f.GetProperty("kind").GetString() == "duplicate");
        Assert.Contains(balancedJournal, dupFlag.GetProperty("sourceId").GetString());
        Assert.Equal(-10.00m, dupFlag.GetProperty("amount").GetDecimal());
        // the duplicate over-count explains the variance too: GL −17.50 vs a doubled snapshot
        // −20.00 is a +2.50 residual = missing −7.50 + duplicate over-count +10.00 → unexplained 0
        // (review fix 1: the over-count combines with the OPPOSITE sign to the missing sum)
        Assert.Equal(0m, afterDup.GetProperty("data").GetProperty("unexplainedDifference").GetDecimal());

        // no posted data was auto-adjusted: both journals are still Posted with their lines intact
        var journals = await GetAsync("/api/v1/journals", Admin);
        var rows = journals.GetProperty("data").EnumerateArray().ToList();
        Assert.Equal("Posted", rows.First(j => j.GetProperty("id").GetString() == balancedJournal).GetProperty("status").GetString());
        Assert.Equal("Posted", rows.First(j => j.GetProperty("id").GetString() == missingJournal).GetProperty("status").GetString());

        // a period with no workpaper cannot reconcile; unknown period is a 404
        var (barePeriod, _) = await CreatePeriod(96, "rec3");
        var bare = await GetRawAsync($"/api/v1/tax-returns/{barePeriod}/reconciliation", Fin);
        Assert.Equal(HttpStatusCode.NotFound, bare.StatusCode);
        var ghost = await GetRawAsync("/api/v1/tax-returns/FP-P2-GHOST/reconciliation", Fin);
        Assert.Equal(HttpStatusCode.NotFound, ghost.StatusCode);
    }

    // 037/038 monitors — the submission-state board reads the existing einvoice rows with counts
    // by state; the structured audit export is schema-gated (approved schema → counts, totals and
    // lineage; unsupported or superseded schema → blocked naming the approved schema).
    [Fact]
    public async Task Einvoice_Board_Counts_By_State_And_Audit_Export_Is_Schema_Gated()
    {
        var options = new DbContextOptionsBuilder<ErpDbContext>().UseNpgsql(_factory.ConnectionString).Options;
        using (var db = new ErpDbContext(options))
        {
            // the submissions FK pins real invoice rows, invoices pin a sales order and customer —
            // plant the full chain the monitor board reads over
            var at = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            db.Customers.Add(new Erp.Api.Customer("C-P2EIV", "T-001", "LE-001", "Monitor Probe Ltd", "TIN-P2EIV",
                "monitor@probe.test", at, Fin));
            db.SalesOrders.Add(new Erp.Api.SalesOrder("SO-P2EIV", "T-001", "LE-001", "C-P2EIV",
                Erp.Api.SoStatus.Confirmed, Fin, at));
            db.Invoices.AddRange(
                new Erp.Api.Invoice("INV-P2EIV-1", "T-001", "LE-001", "C-P2EIV", "SO-P2EIV", "EV-P2EIV-1",
                    Erp.Api.InvoiceStatus.Posted, "BDT", new DateOnly(2026, 1, 1), null, "NET30", 100m, 15m, 115m, null, null, null, Fin, at),
                new Erp.Api.Invoice("INV-P2EIV-2", "T-001", "LE-001", "C-P2EIV", "SO-P2EIV", "EV-P2EIV-2",
                    Erp.Api.InvoiceStatus.Posted, "BDT", new DateOnly(2026, 1, 1), null, "NET30", 100m, 15m, 115m, null, null, null, Fin, at),
                new Erp.Api.Invoice("INV-P2EIV-3", "T-001", "LE-001", "C-P2EIV", "SO-P2EIV", "EV-P2EIV-3",
                    Erp.Api.InvoiceStatus.Posted, "BDT", new DateOnly(2026, 1, 1), null, "NET30", 100m, 15m, 115m, null, null, null, Fin, at));
            db.EinvoiceSubmissions.AddRange(
                new Erp.Api.EinvoiceSubmission("INV-P2EIV-1:EIV:1", "T-001", "LE-001", "INV-P2EIV-1", "BD", "BD-EBD-1.0", "CORR-P2-1",
                    Erp.Api.EinvoiceStatus.Transmitted, null, Fin, DateTimeOffset.UtcNow),
                new Erp.Api.EinvoiceSubmission("INV-P2EIV-2:EIV:1", "T-001", "LE-001", "INV-P2EIV-2", "BD", "BD-EBD-1.0", "CORR-P2-2",
                    Erp.Api.EinvoiceStatus.ValidationFailed, "{\"errors\":[\"schema:buyerTin\"]}", Fin, DateTimeOffset.UtcNow),
                new Erp.Api.EinvoiceSubmission("INV-P2EIV-3:EIV:1", "T-001", "LE-001", "INV-P2EIV-3", "BD", "BD-EBD-1.0", "CORR-P2-3",
                    Erp.Api.EinvoiceStatus.NotEnabled, null, Fin, DateTimeOffset.UtcNow));
            db.SaveChanges();
        }

        var board = await GetAsync("/api/v1/tax-monitors/einvoices", Fin);
        Assert.True(board.GetProperty("success").GetBoolean());
        var counts = board.GetProperty("data").GetProperty("counts");
        Assert.Equal(1, counts.GetProperty("NotEnabled").GetInt32());
        Assert.Equal(1, counts.GetProperty("ValidationFailed").GetInt32());
        Assert.Equal(1, counts.GetProperty("Transmitted").GetInt32());
        Assert.Equal(3, board.GetProperty("data").GetProperty("submissions").EnumerateArray().Count());

        // the export needs a period with a posted component — plant one
        var (periodId, date) = await CreatePeriod(94, "exp");
        var outputCode = await CreateTaxCode("VAT-P2EX", 10m, "Standard", recoverable: true, Today.AddYears(-1));
        var journalId = await PostAndApprove(
            new object[] { OutputLine(110m), RevenueLine(100m, outputCode) }, date, "audit export fixture");

        var ok = await GetAsync($"/api/v1/tax-audit-exports?schema=SAF-T-BD-2026&period={periodId}", Fin);
        Assert.True(ok.GetProperty("success").GetBoolean());
        var data = ok.GetProperty("data");
        Assert.Equal("SAF-T-BD-2026", data.GetProperty("schema").GetString());
        Assert.Equal("passed", data.GetProperty("validation").GetString());
        Assert.True(data.GetProperty("recordCounts").GetProperty("postedJournals").GetInt32() >= 1);
        Assert.True(data.GetProperty("recordCounts").GetProperty("taxComponents").GetInt32() >= 1);
        Assert.Contains(data.GetProperty("lineage").EnumerateArray().Select(l => l.GetString()).ToList(), id => id == journalId);
        // output VAT totals read the 2200 control lines as a positive amount due (credit − debit)
        Assert.True(data.GetProperty("totals").GetProperty("outputVat").GetDecimal() == 10.00m);

        // unsupported and superseded schema versions block the export (038 AC2)
        var unknownSchema = await GetRawAsync($"/api/v1/tax-audit-exports?schema=SAF-T-XX&period={periodId}", Fin);
        Assert.Equal(HttpStatusCode.BadRequest, unknownSchema.StatusCode);
        Assert.Equal("TAX_AUDIT_SCHEMA_UNSUPPORTED", (await Json(unknownSchema)).GetProperty("error").GetProperty("code").GetString());
        var superseded = await GetRawAsync($"/api/v1/tax-audit-exports?schema=SAF-T-BD-2025&period={periodId}", Fin);
        Assert.Equal(HttpStatusCode.BadRequest, superseded.StatusCode);
        Assert.Contains("2026", (await Json(superseded)).GetProperty("error").GetProperty("message").GetString());
        var noSchema = await GetRawAsync($"/api/v1/tax-audit-exports?period={periodId}", Fin);
        Assert.Equal(HttpStatusCode.BadRequest, noSchema.StatusCode);
        var ghostPeriod = await GetRawAsync("/api/v1/tax-audit-exports?schema=SAF-T-BD-2026&period=FP-P2-GHOST", Fin);
        Assert.Equal(HttpStatusCode.NotFound, ghostPeriod.StatusCode);
    }

    // Brief §7 item 28 — negative authz sweep: R-FIN2 (U-015, maker) drafts publications and
    // creates tax reference data (tax:write) but every publish/approve-class call returns an
    // envelope FORBIDDEN; reads stay open (tax:read).
    [Fact]
    public async Task Authz_Sweep_R_FIN2_Blocked_On_Publish_Approve_Class_Endpoints()
    {
        var (periodId, date) = await CreatePeriod(97, "authz");
        var v1 = await CreateTaxCode("VAT-P2AZ", 10m, "Standard", recoverable: true,
            new DateOnly(2034, 1, 1), new DateOnly(2034, 4, 30));

        // reads stay open for the maker (reconciliation has no workpaper yet → 404 is fine; not a 403)
        Assert.True((await GetAsync("/api/v1/tax-jurisdictions", FinMaker)).GetProperty("success").GetBoolean());
        Assert.True((await GetAsync("/api/v1/tax-profiles", FinMaker)).GetProperty("success").GetBoolean());
        Assert.True((await GetAsync("/api/v1/tax-monitors/einvoices", FinMaker)).GetProperty("success").GetBoolean());
        var makerRecon = await GetRawAsync($"/api/v1/tax-returns/{periodId}/reconciliation", FinMaker);
        Assert.True(makerRecon.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound);
        Assert.True((await GetAsync($"/api/v1/tax-codes/{v1}/impact-preview?effectiveFrom=2034-05-01", FinMaker)).GetProperty("success").GetBoolean());

        // maker write surface works (tax:write)
        var makerJurisdiction = await PostAsync("/api/v1/tax-jurisdictions",
            new { code = "J033Z", name = "maker jurisdiction", country = "QZ" }, FinMaker);
        Assert.Equal(HttpStatusCode.Created, makerJurisdiction.StatusCode);
        var makerDraft = await PostAsync($"/api/v1/tax-codes/{v1}/publications",
            new { ratePct = 11m, basis = "Standard", recoverable = true,
                effectiveFrom = new DateOnly(2034, 6, 1), effectiveTo = (DateOnly?)null, reason = "maker draft" }, FinMaker);
        Assert.Equal(HttpStatusCode.Created, makerDraft.StatusCode);
        var makerPubId = (await Json(makerDraft)).GetProperty("data").GetProperty("id").GetString()!;

        // publish/approve-class → envelope FORBIDDEN
        var denied = await PostAsync($"/api/v1/tax-codes/{v1}/publications/{makerPubId}/approvals", new { }, FinMaker);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var deniedBody = await Json(denied);
        Assert.False(deniedBody.GetProperty("success").GetBoolean());
        Assert.Equal("FORBIDDEN", deniedBody.GetProperty("error").GetProperty("code").GetString());

        // the finance officer publishes the maker's draft (maker-checker holds)
        var published = await PostAsync($"/api/v1/tax-codes/{v1}/publications/{makerPubId}/approvals", new { }, Fin);
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        Assert.Equal("Published", (await Json(published)).GetProperty("data").GetProperty("status").GetString());
    }

    // Q-F1 (ratified): the minimal registry lands WITH the accounting-basis FinanceSetting keys —
    // the rows must resolve on a fresh database, not just the jurisdiction registry.
    [Fact]
    public void Accounting_Basis_Keys_Are_Seeded_As_FinanceSetting_Rows()
    {
        var options = new DbContextOptionsBuilder<ErpDbContext>().UseNpgsql(_factory.ConnectionString).Options;
        using var db = new ErpDbContext(options);
        var settings = db.FinanceSettings
            .Where(s => s.TenantId == "T-001" && s.LegalEntityId == "LE-001")
            .ToList();
        Assert.Contains(settings, s => s.Key == "finance.accounting_basis" && s.Value == "Accrual");
        Assert.Contains(settings, s => s.Key == "finance.tax_point" && s.Value == "InvoiceDate");
    }

    // Review fix 2 — deterministic-id creates are pre-check-then-insert; two concurrent creates/
    // publishes hit the GLOBAL PK (R14: ids are not entity-segmented yet), and the entity-scoped
    // pre-check cannot see another entity's row (P1 CALENDAR_PERIOD_CONFLICT lesson). Each site
    // plants the colliding row under LE-000 raw and pins the loud 409 — never a 500.
    [Fact]
    public async Task Deterministic_Id_Collisions_Surface_As_Conflicts_Not_500s()
    {
        var (periodId, date) = await CreatePeriod(98, "race");
        var v1 = await CreateTaxCode("VAT-P2RK", 10m, "Standard", recoverable: true,
            new DateOnly(2034, 1, 1), new DateOnly(2034, 4, 30));
        var options = new DbContextOptionsBuilder<ErpDbContext>().UseNpgsql(_factory.ConnectionString).Options;

        // (1) publication draft: LE-000 already holds {code}:PUB:1; the scoped Count+1 here
        // computes the SAME id and the global PK rejects the insert
        using (var db = new ErpDbContext(options))
        {
            db.TaxRulePublications.Add(new Erp.Api.TaxRulePublication("VAT-P2RK:PUB:1", "T-001", "LE-000",
                "VAT-P2RK", 10m, Erp.Api.TaxBasis.Standard, true, new DateOnly(2034, 1, 1), new DateOnly(2034, 4, 30),
                "entity-000 collision probe", Erp.Api.TaxPublicationStatus.Draft, Admin));
            db.SaveChanges();
        }
        var draft = await PostAsync($"/api/v1/tax-codes/{v1}/publications",
            new { ratePct = 11m, basis = "Standard", recoverable = true,
                effectiveFrom = new DateOnly(2034, 6, 1), effectiveTo = (DateOnly?)null, reason = "race draft" }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, draft.StatusCode);
        Assert.Equal("TAX_PUBLICATION_STATE_ERROR", (await Json(draft)).GetProperty("error").GetProperty("code").GetString());

        // (2) workpaper: LE-000 already holds {mappingId}:{periodId} — mappings version per
        // jurisdiction, so this test versions its own chain and stays order-independent
        await CreateJurisdiction("JR42", "RT");
        var map = await PostAsync("/api/v1/tax-return-mappings",
            new { jurisdictionCode = "JR42", boxes = new object[]
            {
                new { box = "6.1", taxCodeCode = "VAT-P2RK", direction = "output" },
            } }, Fin);
        var mappingId = (await Json(map)).GetProperty("data").GetProperty("id").GetString()!;
        using (var db = new ErpDbContext(options))
        {
            db.TaxWorkpapers.Add(new Erp.Api.TaxWorkpaper($"{mappingId}:{periodId}", "T-001", "LE-000",
                periodId, mappingId, 1, "JR42", "[]", 0, 0m, Admin, DateTimeOffset.UtcNow));
            db.SaveChanges();
        }
        var wp = await PostAsync($"/api/v1/tax-returns/{periodId}/workpapers", new { mappingId }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, wp.StatusCode);
        Assert.Equal("TAX_WORKPAPER_EXISTS", (await Json(wp)).GetProperty("error").GetProperty("code").GetString());

        // (3) recovery classification: LE-000 already holds TRC:{journal}:{line}
        var inputCode = await CreateTaxCode("VAT-P2RI", 5m, "Standard", recoverable: true, Today.AddYears(-1));
        var journalId = await PostAndApprove(
            new object[] { ExpenseLine(100m, inputCode), ApLine(105m) }, date, "race classification fixture");
        var lineIndex = await SourceLineIndex(journalId, "5100");
        using (var db = new ErpDbContext(options))
        {
            db.TaxRecoveryClassifications.Add(new Erp.Api.TaxRecoveryClassification(
                $"TRC:{journalId}:{lineIndex}", "T-001", "LE-000", journalId, lineIndex, inputCode,
                5.00m, 40m, 2.00m, 3.00m, "entity-000 collision probe", Admin, DateTimeOffset.UtcNow));
            db.SaveChanges();
        }
        var classification = await PostAsync("/api/v1/tax-recovery-classifications",
            new { journalId, lineIndex, recoverablePct = 50m, reason = "race" }, Fin);
        Assert.Equal(HttpStatusCode.Conflict, classification.StatusCode);
        Assert.Equal("TAX_RECOVERY_STATE_ERROR", (await Json(classification)).GetProperty("error").GetProperty("code").GetString());

        // (4) publication approval: NextVersion is entity-scoped, the revision id PK is global —
        // a fresh family avoids the PUB:1 id the step-1 probe permanently occupies, and LE-000
        // planting TC-VAT-P2R2-V2 makes the publish insert collide (never a silent V3 hop)
        var v1b = await CreateTaxCode("VAT-P2R2", 10m, "Standard", recoverable: true,
            new DateOnly(2034, 1, 1), new DateOnly(2034, 4, 30));
        var draft2 = await PostAsync($"/api/v1/tax-codes/{v1b}/publications",
            new { ratePct = 12m, basis = "Standard", recoverable = true,
                effectiveFrom = new DateOnly(2034, 7, 1), effectiveTo = (DateOnly?)null, reason = "race publish" }, Fin);
        Assert.Equal(HttpStatusCode.Created, draft2.StatusCode);
        var draft2Id = (await Json(draft2)).GetProperty("data").GetProperty("id").GetString()!;
        using (var db = new ErpDbContext(options))
        {
            db.TaxCodes.Add(new Erp.Api.TaxCode("TC-VAT-P2R2-V2", "T-001", "LE-000", "VAT-P2R2", "BD",
                99m, Erp.Api.TaxBasis.Standard, true, new DateOnly(2034, 7, 1), null, 2, Admin, DateTimeOffset.UtcNow));
            db.SaveChanges();
        }
        var approve = await PostAsync($"/api/v1/tax-codes/{v1b}/publications/{draft2Id}/approvals", new { }, Admin);
        Assert.Equal(HttpStatusCode.Conflict, approve.StatusCode);
        Assert.Equal("TAX_PUBLICATION_STATE_ERROR", (await Json(approve)).GetProperty("error").GetProperty("code").GetString());
        // the collision loses loudly AND atomically: the draft stays Draft with nothing half-committed
        var pubs = await GetAsync($"/api/v1/tax-codes/{v1b}/publications", Fin);
        Assert.Contains(pubs.GetProperty("data").EnumerateArray(),
            p => p.GetProperty("id").GetString() == draft2Id && p.GetProperty("status").GetString() == "Draft");
        var codes = await GetAsync("/api/v1/tax-codes", Fin);
        Assert.DoesNotContain(codes.GetProperty("data").EnumerateArray(),
            c => c.GetProperty("id").GetString() == "TC-VAT-P2R2-V2");
    }
}
