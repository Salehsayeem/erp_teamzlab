using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

// ASSETS-deep P1 — books & depreciation engine (ERP-ASSETS-042/046/047/048-ext/049/050):
// per-book asset accounting with effective-dated method policies, persisted depreciation
// schedules, life/residual reassessment (future-only), and a tax book that never silently
// mirrors corporate. Writer/checker: U-005 assets_officer (R-ASSETS), U-001 admin (*),
// U-016 assets checker (R-ASSETS2 — maker only, NO approve). House TDD: every money-path
// test below was witnessed RED (404s + the projects:read 403) before the engine landed.

namespace Erp.Api.Tests;

public class AssetsDeepP1Tests : IClassFixture<TestApiFactory>
{
    private readonly TestApiFactory _factory;
    public AssetsDeepP1Tests(TestApiFactory factory) => _factory = factory;

    private const string Writer = "U-005";  // assets_officer — read + write + approve
    private const string Checker = "U-001"; // tenant admin — *
    private const string Maker2 = "U-016";  // assets checker (R-ASSETS2) — NO approve perms

    // per-test unique suffix: the class shares one throwaway database
    private readonly string _run = Guid.NewGuid().ToString("N")[..6];

    private async Task<HttpResponseMessage> PostAsync(string path, object body, string? token, string? idemKey = null)
    {
        var client = _factory.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Add("Authorization", $"Bearer {token}");
        if (idemKey is not null) client.DefaultRequestHeaders.Add("Idempotency-Key", idemKey);
        return await client.PostAsJsonAsync(path, body);
    }

    private async Task<JsonElement> GetAsync(string path, string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", $"Bearer {token}");
        await using var stream = await (await client.GetAsync(path)).Content.ReadAsStreamAsync();
        using var doc = await JsonDocument.ParseAsync(stream);
        return doc.RootElement.Clone();
    }

    private async Task<HttpResponseMessage> GetRawAsync(string path, string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", $"Bearer {token}");
        return await client.GetAsync(path);
    }

    private async Task<string> SeedAsset(string tag, decimal cost)
    {
        var res = await PostAsync("/api/v1/assets", new
        {
            tag, serial = $"SN-{tag}", name = $"Asset {tag}", category = "Equipment",
            cost, locationId = "LOC-A1",
        }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
    }

    private async Task<JsonElement> Json(HttpResponseMessage res)
    {
        await using var stream = await res.Content.ReadAsStreamAsync();
        using var doc = await JsonDocument.ParseAsync(stream);
        return doc.RootElement.Clone();
    }

    // draft asset → capitalize proposal → checker approval (in service)
    private async Task<string> SeedActiveAsset(string tag, decimal cost)
    {
        var assetId = await SeedAsset(tag, cost);
        var res = await PostAsync($"/api/v1/assets/{assetId}/capitalizations",
            new { sourceProjectId = (string?)null, amount = cost }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var eventId = (await Json(res)).GetProperty("data").GetProperty("event").GetProperty("id").GetString()!;
        res = await PostAsync($"/api/v1/assets/{assetId}/capitalizations/{eventId}/approvals", new { }, Checker);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return assetId;
    }

    // book + straight-line policy in one call (policy effective before any fixture in-service date)
    private async Task<string> SeedBookWithPolicy(string code, string basis, string method, int lifeMonths,
        decimal? rate = null, decimal residualRate = 0m)
    {
        var res = await PostAsync("/api/v1/asset-books",
            new { code, name = $"Book {code}", currency = "BDT", basis }, Checker);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var bookId = (await Json(res)).GetProperty("data").GetProperty("id").GetString()!;
        res = await PostAsync($"/api/v1/asset-books/{bookId}/policies",
            new { method, usefulLifeMonths = lifeMonths, rate, residualRate, effectiveFrom = "2026-01-01" }, Checker);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return bookId;
    }

    // fixture books are TAX-basis books (the Q-A1 cap leaves one corporate book, the seeded
    // register) — fixtures therefore enroll their assets via a covering tax profile
    private async Task SeedTaxProfile(string assetId, string bookCode)
    {
        var res = await PostAsync($"/api/v1/assets/{assetId}/tax-profiles",
            new { bookCode, jurisdiction = "BD", profileVersion = $"TP-{bookCode}", effectiveFrom = "2026-01-01" }, Writer);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
    }

    private async Task<JsonElement> Schedules(string assetId, string bookCode)
    {
        var res = await GetRawAsync($"/api/v1/assets/{assetId}/schedules?book={bookCode}", Writer);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await Json(res)).GetProperty("data");
    }

    private static JsonElement Lines(JsonElement schedules) => schedules.GetProperty("lines");

    private static JsonElement LineFor(JsonElement schedules, string periodStart) =>
        Lines(schedules).EnumerateArray().First(l => l.GetProperty("periodStart").GetString()!.StartsWith(periodStart));

    // 042 AC2 book isolation + 042 AC3 named reports + 050 AC1 jurisdiction/profile version:
    // a tax-book run posts the tax schedule and never mutates the corporate values.
    [Fact]
    public async Task Tax_Book_Run_Posts_Tax_Schedule_Leaves_Corporate_Untouched()
    {
        var code = $"TAX{_run}";
        var bookId = await SeedBookWithPolicy(code, basis: "tax", method: "StraightLine", lifeMonths: 60);
        var assetId = await SeedActiveAsset($"TXA-{_run}", 600m);

        var profile = await PostAsync($"/api/v1/assets/{assetId}/tax-profiles",
            new { bookCode = code, jurisdiction = "BD", profileVersion = $"TP-{_run}", effectiveFrom = "2026-01-01" }, Writer);
        Assert.Equal(HttpStatusCode.Created, profile.StatusCode);
        var profileData = (await Json(profile)).GetProperty("data");
        Assert.Equal("BD", profileData.GetProperty("profile").GetProperty("jurisdiction").GetString());
        Assert.Equal($"TP-{_run}", profileData.GetProperty("profile").GetProperty("profileVersion").GetString());

        // corporate run posts the corporate schedule line
        var corpRun = await PostAsync("/api/v1/assets/depreciation-runs",
            new { periodId = $"CORP-{_run}", book = "CORPORATE" }, Checker, $"CORP-{_run}");
        Assert.Equal(HttpStatusCode.OK, corpRun.StatusCode);

        // tax run posts the TAX schedule — its response names the book (048 ext reconciliation row)
        var taxRun = await PostAsync("/api/v1/assets/depreciation-runs",
            new { periodId = $"TAXR-{_run}", book = code }, Checker, $"TAXR-{_run}");
        Assert.Equal(HttpStatusCode.OK, taxRun.StatusCode);
        var runData = (await Json(taxRun)).GetProperty("data");
        Assert.Equal(bookId, runData.GetProperty("bookId").GetString());
        Assert.Equal(code, runData.GetProperty("bookCode").GetString());
        Assert.Equal(10.00m, runData.GetProperty("totalAmount").GetDecimal());

        // 042 AC2: the tax transaction left the corporate book values untouched
        var rows = (await GetAsync("/api/v1/assets", Checker)).GetProperty("data").EnumerateArray().ToList();
        var row = rows.First(a => a.GetProperty("id").GetString() == assetId);
        Assert.Equal(10.00m, row.GetProperty("accumulatedDepreciation").GetDecimal());
        Assert.Equal(590.00m, row.GetProperty("bookValue").GetDecimal());

        // 042 AC3: the report names book, currency, basis and the policy version
        var taxSchedules = await Schedules(assetId, code);
        Assert.Equal(code, taxSchedules.GetProperty("bookCode").GetString());
        Assert.Equal("BDT", taxSchedules.GetProperty("currency").GetString());
        Assert.Equal("tax", taxSchedules.GetProperty("basis").GetString());
        Assert.Equal(10.00m, LineFor(taxSchedules, DateTime.UtcNow.ToString("yyyy-MM")).GetProperty("amount").GetDecimal());
        Assert.StartsWith("policy:", LineFor(taxSchedules, DateTime.UtcNow.ToString("yyyy-MM")).GetProperty("methodVersion").GetString());

        // the posted tax line is stamped with the run journal (048 ext run↔journal↔book row)
        Assert.True(LineFor(taxSchedules, DateTime.UtcNow.ToString("yyyy-MM")).GetProperty("posted").GetBoolean());
    }

    // 046 AC1 / 047 AC1+AC2: golden fixtures to the cent — SL 10.00 over 3 months →
    // 3.33 / 3.33 / 3.34 (Σ = depreciable basis); reducing balance 10%/month over 12 months
    // on 1000 with 10% residual → documented amounts, final-month clamp, Σ = 900 basis.
    // Every line carries basis, method version, period and amount (047 AC2).
    [Fact]
    public async Task Straight_Line_And_Reducing_Balance_Golden_Fixtures()
    {
        var slCode = $"SLG{_run}";
        var slBook = await SeedBookWithPolicy(slCode, "tax", "StraightLine", lifeMonths: 3);
        var slAsset = await SeedActiveAsset($"SLA-{_run}", 10m);
        await SeedTaxProfile(slAsset, slCode);
        var sl = await Schedules(slAsset, slCode);
        var slLines = Lines(sl).EnumerateArray().ToList();
        Assert.Equal(3, slLines.Count);
        Assert.Equal(3.33m, slLines[0].GetProperty("amount").GetDecimal());
        Assert.Equal(3.33m, slLines[1].GetProperty("amount").GetDecimal());
        Assert.Equal(3.34m, slLines[2].GetProperty("amount").GetDecimal()); // last lands on basis
        Assert.Equal(10.00m, slLines.Sum(l => l.GetProperty("amount").GetDecimal()));
        Assert.Equal(10.00m, slLines[0].GetProperty("basis").GetDecimal());
        Assert.NotEmpty(slLines[0].GetProperty("periodId").GetString()!);
        Assert.NotEmpty(slLines[0].GetProperty("methodVersion").GetString()!);

        var rbCode = $"RBG{_run}";
        await SeedBookWithPolicy(rbCode, "tax", "ReducingBalance", lifeMonths: 12, rate: 0.10m, residualRate: 0.10m);
        var rbAsset = await SeedActiveAsset($"RBA-{_run}", 1000m);
        var profile = await PostAsync($"/api/v1/assets/{rbAsset}/tax-profiles",
            new { bookCode = rbCode, jurisdiction = "BD", profileVersion = $"RB-{_run}", effectiveFrom = "2026-01-01" }, Writer);
        Assert.Equal(HttpStatusCode.Created, profile.StatusCode);
        var rb = await Schedules(rbAsset, rbCode);
        var rbLines = Lines(rb).EnumerateArray().ToList();
        Assert.Equal(100.00m, rbLines[0].GetProperty("amount").GetDecimal());
        Assert.Equal(90.00m, rbLines[1].GetProperty("amount").GetDecimal());
        Assert.Equal(81.00m, rbLines[2].GetProperty("amount").GetDecimal());
        // final month clamps so the schedule totals the depreciable basis exactly (047 AC1):
        // Σ(months 1–11) = 686.19 → the 12th line lands carrying on the 100 residual
        Assert.Equal(900.00m, rbLines.Sum(l => l.GetProperty("amount").GetDecimal()));
        Assert.Equal(213.81m, rbLines[11].GetProperty("amount").GetDecimal());
        Assert.Equal(900.00m, rbLines[0].GetProperty("basis").GetDecimal());
    }

    // 046 AC3: a policy version change is prospective — posted history keeps its version,
    // future periods recalculate under the new version.
    [Fact]
    public async Task Policy_Change_Is_Prospective_And_Versioned()
    {
        var code = $"PC{_run}";
        var book = await SeedBookWithPolicy(code, "tax", "StraightLine", lifeMonths: 60);
        var asset = await SeedActiveAsset($"PCA-{_run}", 60m);
        await SeedTaxProfile(asset, code);

        var run = await PostAsync("/api/v1/assets/depreciation-runs",
            new { periodId = $"PC1-{_run}", book = code }, Checker, $"PC1-{_run}");
        Assert.Equal(HttpStatusCode.OK, run.StatusCode);

        var before = await Schedules(asset, code);
        var posted = LineFor(before, DateTime.UtcNow.ToString("yyyy-MM"));
        Assert.True(posted.GetProperty("posted").GetBoolean());
        Assert.Equal(1.00m, posted.GetProperty("amount").GetDecimal());

        // next-month method version: 24-month life from 2027-01
        var v2 = await PostAsync($"/api/v1/asset-books/{book}/policies",
            new { method = "StraightLine", usefulLifeMonths = 24, rate = (decimal?)null, residualRate = 0m,
                  effectiveFrom = "2027-01-01" }, Checker);
        Assert.Equal(HttpStatusCode.Created, v2.StatusCode);

        var after = await Schedules(asset, code);
        var stillPosted = LineFor(after, DateTime.UtcNow.ToString("yyyy-MM"));
        Assert.Equal(1.00m, stillPosted.GetProperty("amount").GetDecimal()); // posted history preserved
        Assert.StartsWith("policy:2026-01-01", stillPosted.GetProperty("methodVersion").GetString());

        // the month before the new version still follows the old policy (60-month installment)
        var gapMonth = DateTime.UtcNow.AddMonths(1).ToString("yyyy-MM");
        var oldVersionLine = LineFor(after, gapMonth);
        Assert.StartsWith("policy:2026-01-01", oldVersionLine.GetProperty("methodVersion").GetString());

        // from the new effective date the schedule recalculates under the 24-month version on
        // what is left after the posted AND the still-planned v1 line: (60 − 1.00 − 1.00) / 24 = 2.42
        var newLine = LineFor(after, "2027-01");
        Assert.StartsWith("policy:2027-01-01", newLine.GetProperty("methodVersion").GetString());
        Assert.Equal(2.42m, newLine.GetProperty("amount").GetDecimal());
        Assert.False(newLine.GetProperty("posted").GetBoolean());
    }

    // 047 AC3: no schedule line before the in-service date and none after the disposal cutoff.
    [Fact]
    public async Task No_Schedule_Lines_Before_InService_Or_After_Disposal_Cutoff()
    {
        var code = $"CUT{_run}";
        await SeedBookWithPolicy(code, "tax", "StraightLine", lifeMonths: 60);

        // a draft asset has no in-service date → zero schedule lines (checked on the corporate
        // book, which carries no profile gate — the fixture book is tax)
        var draft = await SeedAsset($"DR-{_run}", 600m);
        var draftSchedules = await Schedules(draft, "CORPORATE");
        Assert.Equal(0, Lines(draftSchedules).GetArrayLength());

        // an active asset has lines; disposal drops every unposted future line
        var asset = await SeedActiveAsset($"DC-{_run}", 600m);
        await SeedTaxProfile(asset, code);
        var run = await PostAsync("/api/v1/assets/depreciation-runs",
            new { periodId = $"DC1-{_run}", book = code }, Checker, $"DC1-{_run}");
        Assert.Equal(HttpStatusCode.OK, run.StatusCode);
        var before = await Schedules(asset, code);
        Assert.True(Lines(before).GetArrayLength() > 1);

        var dispose = await PostAsync($"/api/v1/assets/{asset}/disposals",
            new { proceeds = 590m, reason = "Sold" }, Writer);
        Assert.Equal(HttpStatusCode.Created, dispose.StatusCode);
        var eventId = (await Json(dispose)).GetProperty("data").GetProperty("event").GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/assets/{asset}/disposals/{eventId}/approvals", new { }, Checker)).StatusCode);

        var after = await Schedules(asset, code);
        var lines = Lines(after).EnumerateArray().ToList();
        Assert.Single(lines); // only the posted line survives the disposal cutoff
        Assert.True(lines[0].GetProperty("posted").GetBoolean());
    }

    // 049 AC1–AC3: approved reassessment recalculates FUTURE periods only, preserves the
    // posted line, shows prior vs revised with variance, and rejects an effective date that
    // precedes the latest posted period.
    [Fact]
    public async Task Life_Reassessment_Recalculates_Future_With_Variance()
    {
        var asset = await SeedActiveAsset($"LRA-{_run}", 10m);
        var run = await PostAsync("/api/v1/assets/depreciation-runs",
            new { periodId = $"LRA1-{_run}", book = "CORPORATE" }, Checker, $"LRA1-{_run}");
        Assert.Equal(HttpStatusCode.OK, run.StatusCode); // posts 0.17 (Round(10/60,2))

        var propose = await PostAsync($"/api/v1/assets/{asset}/life-reassessments",
            new { effectiveFrom = "2026-12-01", usefulLifeMonths = 3, residualRate = 0m,
                  reason = "Revised usage pattern" }, Writer);
        Assert.Equal(HttpStatusCode.Created, propose.StatusCode);
        var proposed = (await Json(propose)).GetProperty("data");
        Assert.Equal("Pending", proposed.GetProperty("status").GetString());
        Assert.Equal(60, proposed.GetProperty("priorUsefulLifeMonths").GetInt32());
        var lraId = proposed.GetProperty("id").GetString()!;

        // maker-checker: the proposer cannot approve
        Assert.Equal(HttpStatusCode.Conflict,
            (await PostAsync($"/api/v1/assets/{asset}/life-reassessments/{lraId}/approvals", new { }, Writer)).StatusCode);

        var approve = await PostAsync($"/api/v1/assets/{asset}/life-reassessments/{lraId}/approvals", new { }, Checker);
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        var approved = (await Json(approve)).GetProperty("data");
        Assert.Equal(3, approved.GetProperty("revised").GetProperty("usefulLifeMonths").GetInt32());
        var variance = approved.GetProperty("variance").EnumerateArray()
            .First(v => v.GetProperty("periodId").GetString() == DateTime.UtcNow.AddMonths(1).ToString("yyyy-MM"));
        Assert.Equal(0.17m, variance.GetProperty("priorAmount").GetDecimal());
        Assert.Equal(3.28m, variance.GetProperty("revisedAmount").GetDecimal()); // (10 − 0.17) / 3

        // schedule: posted line preserved; future lines carry the reassessment version
        var schedules = await Schedules(asset, "CORPORATE");
        var postedLine = LineFor(schedules, DateTime.UtcNow.ToString("yyyy-MM"));
        Assert.Equal(0.17m, postedLine.GetProperty("amount").GetDecimal());
        Assert.True(postedLine.GetProperty("posted").GetBoolean());
        var future = LineFor(schedules, DateTime.UtcNow.AddMonths(1).ToString("yyyy-MM"));
        Assert.Equal(3.28m, future.GetProperty("amount").GetDecimal());
        Assert.Contains("lra:", future.GetProperty("methodVersion").GetString());
        Assert.Equal(10.00m, Lines(schedules).EnumerateArray().Sum(l => l.GetProperty("amount").GetDecimal())); // 0.17 posted + 9.83 future

        // 049 AC2: an effective date inside posted history is rejected
        var stale = await PostAsync($"/api/v1/assets/{asset}/life-reassessments",
            new { effectiveFrom = DateTime.UtcNow.ToString("yyyy-MM-01"), usefulLifeMonths = 5, residualRate = 0m,
                  reason = "Backdated attempt" }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("ASSET_STATE_ERROR", (await Json(stale)).GetProperty("error").GetProperty("code").GetString());

        // re-approving the already-approved reassessment is a stale-state rejection
        Assert.Equal(HttpStatusCode.Conflict,
            (await PostAsync($"/api/v1/assets/{asset}/life-reassessments/{lraId}/approvals", new { }, Checker)).StatusCode);
    }

    // 050 AC2: book-specific processing of an asset without a covering profile is a validation
    // error — never a silent substitution with the corporate book. A tax run only processes
    // ENROLLED assets (any profile row); an enrolled asset whose profile does not cover the
    // run date is rejected by name.
    [Fact]
    public async Task Tax_Run_Without_Active_Profile_Rejected_Never_Corporate_Substitution()
    {
        var code = $"TXM{_run}";
        await SeedBookWithPolicy(code, "tax", "StraightLine", lifeMonths: 60);
        var asset = await SeedActiveAsset($"TXN-{_run}", 600m);

        var journalsBefore = (await GetAsync("/api/v1/journals", Checker)).GetProperty("data").GetArrayLength();

        // no profile at all: per-asset book processing is a validation error (050 AC2 / 042 edge)
        var missing = await GetRawAsync($"/api/v1/assets/{asset}/schedules?book={code}", Writer);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal("TAX_PROFILE_MISSING", (await Json(missing)).GetProperty("error").GetProperty("code").GetString());

        // a run has nothing enrolled — nothing posts, and the corporate amounts are NOT borrowed
        var emptyRun = await PostAsync("/api/v1/assets/depreciation-runs",
            new { periodId = $"TXM1-{_run}", book = code }, Checker);
        Assert.Equal(HttpStatusCode.Conflict, emptyRun.StatusCode);
        Assert.Equal("DEPRECIATION_NOTHING_TO_POST", (await Json(emptyRun)).GetProperty("error").GetProperty("code").GetString());

        // a profile that only becomes effective next year ENROLLS the asset but does not cover
        // this run — the run names it expired instead of substituting
        var futureProfile = await PostAsync($"/api/v1/assets/{asset}/tax-profiles",
            new { bookCode = code, jurisdiction = "BD", profileVersion = $"TXF-{_run}",
                  effectiveFrom = "2027-01-01" }, Writer);
        Assert.Equal(HttpStatusCode.Created, futureProfile.StatusCode);
        var expired = await PostAsync("/api/v1/assets/depreciation-runs",
            new { periodId = $"TXM2-{_run}", book = code }, Checker);
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        Assert.Equal("TAX_PROFILE_EXPIRED", (await Json(expired)).GetProperty("error").GetProperty("code").GetString());

        // no journal posted, and the corporate values were never substituted into the tax run
        Assert.Equal(journalsBefore, (await GetAsync("/api/v1/journals", Checker)).GetProperty("data").GetArrayLength());
        var rows = (await GetAsync("/api/v1/assets", Checker)).GetProperty("data").EnumerateArray().ToList();
        var row = rows.First(a => a.GetProperty("id").GetString() == asset);
        Assert.Equal(0.00m, row.GetProperty("accumulatedDepreciation").GetDecimal());
    }

    // 048 ext: the per-book run keeps the landed pins — corporate and tax post the same
    // period independently, one run per book+period is a DB invariant, and the Idempotency-Key
    // still replays the original run without a second journal.
    [Fact]
    public async Task Per_Book_Runs_Same_Period_Both_Post_Then_Replay_And_Race()
    {
        var code = $"PBR{_run}";
        var book = await SeedBookWithPolicy(code, "tax", "StraightLine", lifeMonths: 60);
        var asset = await SeedActiveAsset($"PBA-{_run}", 600m);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync($"/api/v1/assets/{asset}/tax-profiles",
            new { bookCode = code, jurisdiction = "BD", profileVersion = $"PB-{_run}", effectiveFrom = "2026-01-01" },
            Writer)).StatusCode);

        var corp = await PostAsync("/api/v1/assets/depreciation-runs",
            new { periodId = $"PB-{_run}", book = "CORPORATE" }, Checker, $"PB-C-{_run}");
        Assert.Equal(HttpStatusCode.OK, corp.StatusCode);
        var corpJournal = (await Json(corp)).GetProperty("data").GetProperty("journalId").GetString()!;

        // the SAME period posts for the other book — the unique run index is per book now
        var tax = await PostAsync("/api/v1/assets/depreciation-runs",
            new { periodId = $"PB-{_run}", book = code }, Checker, $"PB-T-{_run}");
        Assert.Equal(HttpStatusCode.OK, tax.StatusCode);

        var journalsAfterBoth = (await GetAsync("/api/v1/journals", Checker)).GetProperty("data").GetArrayLength();

        // same period + same book, different key → the per-book period invariant rejects
        var race = await PostAsync("/api/v1/assets/depreciation-runs",
            new { periodId = $"PB-{_run}", book = "CORPORATE" }, Checker, $"PB-C2-{_run}");
        Assert.Equal(HttpStatusCode.Conflict, race.StatusCode);
        Assert.Equal("DEPRECIATION_PERIOD_ALREADY_POSTED", (await Json(race)).GetProperty("error").GetProperty("code").GetString());

        // same key → replayed response, no new journal (048 AC1)
        var replay = await PostAsync("/api/v1/assets/depreciation-runs",
            new { periodId = $"PB-{_run}", book = "CORPORATE" }, Checker, $"PB-C-{_run}");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(corpJournal, (await Json(replay)).GetProperty("data").GetProperty("journalId").GetString());
        Assert.Equal(journalsAfterBoth, (await GetAsync("/api/v1/journals", Checker)).GetProperty("data").GetArrayLength());

        // the run board lists both runs with their books
        var runRows = (await GetAsync("/api/v1/assets/depreciation-runs", Checker)).GetProperty("data").EnumerateArray().ToList();
        var runs = runRows.Where(r => r.GetProperty("periodId").GetString() == $"PB-{_run}").ToList();
        Assert.Equal(2, runs.Count);
    }

    // QA Gate 2 sweep: U-016 (R-ASSETS2, maker-only) is 403 on every approve/run/config gate
    // while its assets:write paths work, and the seed fix pins projects:read for both asset
    // roles (U-005 got 403 before — no role carried projects:read).
    [Fact]
    public async Task U016_Maker_Only_Sweep_And_Projects_Read_Seed_Fix()
    {
        Assert.Equal(HttpStatusCode.OK, (await GetRawAsync("/api/v1/projects", Writer)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetRawAsync("/api/v1/projects", Maker2)).StatusCode);

        // U-016 read is fine…
        Assert.Equal(HttpStatusCode.OK, (await GetRawAsync("/api/v1/asset-books", Maker2)).StatusCode);

        // …but book configuration (finance-admin) and the run gate stay with R-ASSETS proper
        var createBook = await PostAsync("/api/v1/asset-books",
            new { code = $"U16B{_run}", name = "Book", currency = "BDT", basis = "corporate" }, Maker2);
        Assert.Equal(HttpStatusCode.Forbidden, createBook.StatusCode);

        var run = await PostAsync("/api/v1/assets/depreciation-runs",
            new { periodId = $"U16-{_run}", book = "CORPORATE" }, Maker2);
        Assert.Equal(HttpStatusCode.Forbidden, run.StatusCode);

        // propose (assets:write) is open to makers; a DIFFERENT user without assets:approve
        // is 403 on the approval (U-016 approving its own proposal would trip maker-checker first)
        var asset = await SeedActiveAsset($"U16A-{_run}", 600m);
        var propose = await PostAsync($"/api/v1/assets/{asset}/life-reassessments",
            new { effectiveFrom = "2026-12-01", usefulLifeMonths = 12, residualRate = 0m,
                  reason = "Usage change" }, Writer);
        Assert.Equal(HttpStatusCode.Created, propose.StatusCode);
        var lraId = (await Json(propose)).GetProperty("data").GetProperty("id").GetString()!;
        var approve = await PostAsync($"/api/v1/assets/{asset}/life-reassessments/{lraId}/approvals", new { }, Maker2);
        Assert.Equal(HttpStatusCode.Forbidden, approve.StatusCode);
        Assert.Equal("FORBIDDEN", (await Json(approve)).GetProperty("error").GetProperty("code").GetString());
    }

    // Q-A1 cap (fix round 1): exactly ONE corporate-basis book may exist — the seeded register
    // book. A second corporate book's run would double-write the landed register columns
    // (FixedAsset.AccumulatedDepreciation feeds impairment carrying, disposal gain/loss and
    // register bookValue), so the cap is enforced at the boundary. Tax books stay unlimited.
    [Fact]
    public async Task Second_Corporate_Book_Rejected_Tax_Books_Unlimited()
    {
        var dup = await PostAsync("/api/v1/asset-books",
            new { code = $"CORPDUP{_run}", name = "Second corporate", currency = "BDT", basis = "corporate" }, Checker);
        Assert.Equal(HttpStatusCode.BadRequest, dup.StatusCode);
        Assert.Equal("VALIDATION_ERROR", (await Json(dup)).GetProperty("error").GetProperty("code").GetString());

        // Q-A1's second slot stays open: another tax book is fine
        var tax2 = await PostAsync("/api/v1/asset-books",
            new { code = $"TAX2{_run}", name = "Second tax book", currency = "BDT", basis = "tax" }, Checker);
        Assert.Equal(HttpStatusCode.Created, tax2.StatusCode);
    }

    // 042/046 AC2 edge: book creation validates code/basis, and policy versions must be
    // compatible (method params) and append-only in time (no overlaps or backdated versions).
    [Fact]
    public async Task Book_And_Policy_Configuration_Validation()
    {
        var code = $"VAL{_run}";
        var book = await SeedBookWithPolicy(code, "tax", "StraightLine", lifeMonths: 60);

        // duplicate code → validation error
        var dup = await PostAsync("/api/v1/asset-books",
            new { code, name = "Other", currency = "BDT", basis = "corporate" }, Checker);
        Assert.Equal(HttpStatusCode.BadRequest, dup.StatusCode);
        Assert.Equal("VALIDATION_ERROR", (await Json(dup)).GetProperty("error").GetProperty("code").GetString());

        // ruling Q-A1: two bases only — corporate and tax
        var badBasis = await PostAsync("/api/v1/asset-books",
            new { code = $"V2{_run}", name = "Other", currency = "BDT", basis = "management" }, Checker);
        Assert.Equal(HttpStatusCode.BadRequest, badBasis.StatusCode);

        // unknown book → 404
        var missing = await PostAsync("/api/v1/asset-books/NOPE/policies",
            new { method = "StraightLine", usefulLifeMonths = 12, rate = (decimal?)null, residualRate = 0m,
                  effectiveFrom = "2027-01-01" }, Checker);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("BOOK_NOT_FOUND", (await Json(missing)).GetProperty("error").GetProperty("code").GetString());

        // reducing balance without a rate → incompatible parameters (046 AC2)
        var noRate = await PostAsync($"/api/v1/asset-books/{book}/policies",
            new { method = "ReducingBalance", usefulLifeMonths = 12, rate = (decimal?)null, residualRate = 0m,
                  effectiveFrom = "2027-01-01" }, Checker);
        Assert.Equal(HttpStatusCode.BadRequest, noRate.StatusCode);

        // zero life → invalid
        var zeroLife = await PostAsync($"/api/v1/asset-books/{book}/policies",
            new { method = "StraightLine", usefulLifeMonths = 0, rate = (decimal?)null, residualRate = 0m,
                  effectiveFrom = "2027-01-01" }, Checker);
        Assert.Equal(HttpStatusCode.BadRequest, zeroLife.StatusCode);

        // a backdated version (before the latest effectiveFrom) → rejected (046 AC2)
        var backdated = await PostAsync($"/api/v1/asset-books/{book}/policies",
            new { method = "StraightLine", usefulLifeMonths = 24, rate = (decimal?)null, residualRate = 0m,
                  effectiveFrom = "2025-01-01" }, Checker);
        Assert.Equal(HttpStatusCode.BadRequest, backdated.StatusCode);
        Assert.Equal("VALIDATION_ERROR", (await Json(backdated)).GetProperty("error").GetProperty("code").GetString());
    }
}
