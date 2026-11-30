using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Erp.Api.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

// ASSETS-deep P3 — asset events depth (ERP-ASSETS-051*ext/053*ext/055*ext/056*ext/057/058/059):
// as-of custody history, book revaluation with linked corrections, external disposal handoff
// with exception queue, lease/insurance facts as labeled measures, register-vs-GL reconciliation
// with sign-off gates. Writer/checker pairing follows the landed house roles: U-005 assets
// officer (R-ASSETS: read+write+approve), U-001 admin (*), U-016 assets checker (R-ASSETS2 —
// maker only, NO approve). House TDD: every test below witnessed RED (404s on the new routes)
// before the slice landed.

namespace Erp.Api.Tests;

public class AssetsDeepP3Tests : IClassFixture<TestApiFactory>
{
    private readonly TestApiFactory _factory;
    public AssetsDeepP3Tests(TestApiFactory factory) => _factory = factory;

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

    // 051 AC1+AC3: an effective-dated transfer is a controlled event; the as-of report returns
    // the historical custodian/location — before the effective instant the OLD location, after
    // it the NEW one; an unknown asset is a 404 and a missing date is a validation error.
    [Fact]
    public async Task Custody_As_Of_Returns_Historical_Location_Across_Effective_Transfer()
    {
        var asset = await SeedActiveAsset($"CAS-{_run}", 100m);
        var twoDaysAgo = DateTimeOffset.UtcNow.AddDays(-2);

        var transfer = await PostAsync($"/api/v1/assets/{asset}/transfers",
            new { toLocationId = "LOC-B1", effectiveAt = twoDaysAgo }, Writer);
        Assert.Equal(HttpStatusCode.Created, transfer.StatusCode);

        // after the effective instant → the new location, with the accountable actor named
        var afterRes = await GetRawAsync($"/api/v1/assets/{asset}/custody-as-of?date={DateTime.UtcNow:yyyy-MM-dd}", Writer);
        Assert.Equal(HttpStatusCode.OK, afterRes.StatusCode);
        var after = await Json(afterRes);
        Assert.Equal("LOC-B1", after.GetProperty("data").GetProperty("locationId").GetString());
        Assert.NotNull(after.GetProperty("data").GetProperty("custodianId").GetString());

        // before the effective instant → the historical (from) location (051 AC3)
        var threeDaysAgo = DateTime.UtcNow.AddDays(-3).ToString("yyyy-MM-dd");
        var beforeRes = await GetRawAsync($"/api/v1/assets/{asset}/custody-as-of?date={threeDaysAgo}", Writer);
        Assert.Equal(HttpStatusCode.OK, beforeRes.StatusCode);
        Assert.Equal("LOC-A1", (await Json(beforeRes)).GetProperty("data").GetProperty("locationId").GetString());

        // edge: unknown asset → 404; missing date → 400
        var missing = await GetRawAsync($"/api/v1/assets/FA-NOPE-{_run}/custody-as-of?date={threeDaysAgo}", Writer);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("ASSET_NOT_FOUND", (await Json(missing)).GetProperty("error").GetProperty("code").GetString());
        var noDate = await GetRawAsync($"/api/v1/assets/{asset}/custody-as-of", Writer);
        Assert.Equal(HttpStatusCode.BadRequest, noDate.StatusCode);
    }

    // 053 AC1–AC3: revaluation is book-specific, evidence-gated, preview carried
    // (prior carrying + adjustment = resulting), posted events immutable and corrections are
    // NEW linked reversals that restore the prior carrying amount exactly.
    [Fact]
    public async Task Revaluation_Preview_Gate_Immutable_Linked_Correction()
    {
        var asset = await SeedActiveAsset($"REV-{_run}", 600m);

        // AC1: missing valuation evidence is rejected
        var noEvidence = await PostAsync($"/api/v1/assets/{asset}/revaluations", new
        {
            bookCode = "CORPORATE", adjustmentAmount = 100m, evidenceRef = "", reason = "Market revaluation",
        }, Writer, $"REV-{_run}-1");
        Assert.Equal(HttpStatusCode.BadRequest, noEvidence.StatusCode);

        // unknown book → 404
        var badBook = await PostAsync($"/api/v1/assets/{asset}/revaluations", new
        {
            bookCode = $"NOBOOK-{_run}", adjustmentAmount = 100m, evidenceRef = "VAL-1", reason = "x",
        }, Writer, $"REV-{_run}-2");
        Assert.Equal(HttpStatusCode.NotFound, badBook.StatusCode);

        var propose = await PostAsync($"/api/v1/assets/{asset}/revaluations", new
        {
            bookCode = "CORPORATE", adjustmentAmount = 100m, evidenceRef = $"VAL-{_run}",
            reason = "Independent appraisal uplift",
        }, Writer, $"REV-{_run}-3");
        Assert.Equal(HttpStatusCode.Created, propose.StatusCode);
        var proposed = (await Json(propose)).GetProperty("data");
        var revalId = proposed.GetProperty("revaluation").GetProperty("id").GetString()!;

        // AC2: preview identity — prior carrying + adjustment = resulting, with a journal candidate
        var preview = proposed.GetProperty("preview");
        Assert.Equal(600m, preview.GetProperty("priorCarryingAmount").GetDecimal());
        Assert.Equal(100m, preview.GetProperty("adjustment").GetDecimal());
        Assert.Equal(700m, preview.GetProperty("resultingAmount").GetDecimal());
        Assert.NotNull(preview.GetProperty("journalCandidate"));

        // maker-checker: the proposer cannot approve; the maker-only role is 403
        var self = await PostAsync($"/api/v1/assets/{asset}/revaluations/{revalId}/approvals", new { }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Equal("APPROVAL_MAKER_CHECKER", (await Json(self)).GetProperty("error").GetProperty("code").GetString());
        var maker = await PostAsync($"/api/v1/assets/{asset}/revaluations/{revalId}/approvals", new { }, Maker2);
        Assert.Equal(HttpStatusCode.Forbidden, maker.StatusCode);

        var journalsBefore = await JournalCount();
        var approve = await PostAsync($"/api/v1/assets/{asset}/revaluations/{revalId}/approvals", new { }, Checker);
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        Assert.Equal(journalsBefore + 1, await JournalCount()); // the approval posts ONE balanced journal
        Assert.Equal(700m, (await GetAsync($"/api/v1/assets/{asset}", Writer))
            .GetProperty("data").GetProperty("asset").GetProperty("cost").GetDecimal());

        // AC3: a posted revaluation is immutable — a second approval is a state conflict
        var again = await PostAsync($"/api/v1/assets/{asset}/revaluations/{revalId}/approvals", new { }, Checker);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("ASSET_STATE_ERROR", (await Json(again)).GetProperty("error").GetProperty("code").GetString());

        // a correction must pair the target exactly — a wrong-direction adjustment is rejected
        var wrongPair = await PostAsync($"/api/v1/assets/{asset}/revaluations", new
        {
            bookCode = "CORPORATE", adjustmentAmount = 50m, evidenceRef = $"VAL-{_run}-C",
            reason = "Bad correction", reversalOfRevaluationId = revalId,
        }, Writer, $"REV-{_run}-4");
        Assert.Equal(HttpStatusCode.BadRequest, wrongPair.StatusCode);

        // AC3: the correction is a NEW LINKED reversal carrying the paired adjustment
        var reversal = await PostAsync($"/api/v1/assets/{asset}/revaluations", new
        {
            bookCode = "CORPORATE", adjustmentAmount = -100m, evidenceRef = $"VAL-{_run}-C",
            reason = "Appraisal withdrawn", reversalOfRevaluationId = revalId,
        }, Writer, $"REV-{_run}-5");
        Assert.Equal(HttpStatusCode.Created, reversal.StatusCode);
        var reversalId = (await Json(reversal)).GetProperty("data").GetProperty("revaluation")
            .GetProperty("id").GetString()!;
        Assert.Equal(journalsBefore + 1, await JournalCount()); // reversals post only on approval
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/assets/{asset}/revaluations/{reversalId}/approvals", new { }, Checker)).StatusCode);
        Assert.Equal(journalsBefore + 2, await JournalCount());
        var after = (await GetAsync($"/api/v1/assets/{asset}", Writer))
            .GetProperty("data").GetProperty("asset");
        Assert.Equal(600m, after.GetProperty("cost").GetDecimal()); // carrying restored exactly
        Assert.Equal(revalId, (await GetAsync($"/api/v1/assets/{asset}/revaluations", Writer))
            .GetProperty("data").EnumerateArray()
            .First(r => r.GetProperty("id").GetString() == reversalId)
            .GetProperty("reversalOfId").GetString());
    }

    // 056 AC1–AC3 + edge: replay with the same external transaction id posts nothing new;
    // unbalanced/unmapped candidates are rejected into a VISIBLE exception queue; a later
    // receipt links to the existing disposal without reposting carrying value.
    [Fact]
    public async Task Disposal_Handoff_Replay_Exception_Queue_Receipt_Link()
    {
        // 055 ext edge: proceeds unknown at retirement → estimated-proceeds path flags final
        // settlement pending; the handoff projection surfaces the flag until the receipt links
        var asset = await SeedActiveAsset($"DHO-{_run}", 100m);
        var dispose = await PostAsync($"/api/v1/assets/{asset}/disposals",
            new { proceeds = 0m, reason = "Scrapped", proceedsEstimated = true }, Writer);
        Assert.Equal(HttpStatusCode.Created, dispose.StatusCode);
        var evtId = (await Json(dispose)).GetProperty("data").GetProperty("event").GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/assets/{asset}/disposals/{evtId}/approvals", new { }, Checker)).StatusCode);

        // a handoff for an UNAPPROVED disposal is a state conflict; an unknown event is a 404
        var live = await SeedActiveAsset($"DHO2-{_run}", 80m);
        var pending = await PostAsync($"/api/v1/assets/{live}/disposals",
            new { proceeds = 0m, reason = "Not yet approved" }, Writer);
        var pendingEvt = (await Json(pending)).GetProperty("data").GetProperty("event").GetProperty("id").GetString()!;
        var early = await PostAsync("/api/v1/asset-disposal-handoffs", new
        {
            assetId = live, disposalEventId = pendingEvt, externalTransactionId = $"EXT-E-{_run}",
        }, Writer, $"ADH-{_run}-E1");
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Equal("ASSET_STATE_ERROR", (await Json(early)).GetProperty("error").GetProperty("code").GetString());
        var unknown = await PostAsync("/api/v1/asset-disposal-handoffs", new
        {
            assetId = asset, disposalEventId = $"FAE-NOPE-{_run}", externalTransactionId = $"EXT-X-{_run}",
        }, Writer, $"ADH-{_run}-E2");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        var journalsBefore = await JournalCount();

        // AC1: acknowledged handoff with balanced, mapped candidates
        var handoff = await PostAsync("/api/v1/asset-disposal-handoffs", new
        {
            assetId = asset, disposalEventId = evtId, externalTransactionId = $"EXT-1-{_run}",
            correlationId = $"COR-{_run}",
            lines = new object[] { new { accountCode = "6500", accountName = "Loss on Asset Disposal", debit = 100m, credit = 0m },
                                   new { accountCode = "1600", accountName = "Fixed Asset - Cost", debit = 0m, credit = 100m } },
        }, Writer, $"ADH-{_run}-1");
        Assert.Equal(HttpStatusCode.Created, handoff.StatusCode);
        var created = (await Json(handoff)).GetProperty("data");
        var handoffId = created.GetProperty("handoff").GetProperty("id").GetString()!;
        Assert.Equal("Acknowledged", created.GetProperty("handoff").GetProperty("status").GetString());
        Assert.NotNull(created.GetProperty("handoff").GetProperty("payloadHash").GetString());
        Assert.True(created.GetProperty("handoff").GetProperty("settlementPending").GetBoolean()); // 055 ext flag
        Assert.Equal(journalsBefore, await JournalCount()); // the handoff posts no NEW journal

        // AC1 replay: same external id → same handoff, nothing duplicated
        var replay = await PostAsync("/api/v1/asset-disposal-handoffs", new
        {
            assetId = asset, disposalEventId = evtId, externalTransactionId = $"EXT-1-{_run}",
        }, Writer, $"ADH-{_run}-2");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(handoffId, (await Json(replay)).GetProperty("data").GetProperty("handoff").GetProperty("id").GetString());
        Assert.Equal(journalsBefore, await JournalCount());

        // AC2: an UNMAPPED candidate lands in the visible exception queue, nothing posted
        var unmapped = await PostAsync("/api/v1/asset-disposal-handoffs", new
        {
            assetId = asset, disposalEventId = evtId, externalTransactionId = $"EXT-2-{_run}",
            lines = new object[] { new { accountCode = "1600", accountName = "Fixed Asset - Cost", debit = 50m, credit = 0m },
                                   new { accountCode = "9999", accountName = "Unknown", debit = 0m, credit = 50m } },
        }, Writer, $"ADH-{_run}-3");
        Assert.Equal(HttpStatusCode.Created, unmapped.StatusCode);
        Assert.Equal("Exception", (await Json(unmapped)).GetProperty("data").GetProperty("handoff").GetProperty("status").GetString());

        // AC2: an UNBALANCED candidate lands in the queue too
        var unbalanced = await PostAsync("/api/v1/asset-disposal-handoffs", new
        {
            assetId = asset, disposalEventId = evtId, externalTransactionId = $"EXT-3-{_run}",
            lines = new object[] { new { accountCode = "1600", accountName = "Fixed Asset - Cost", debit = 100m, credit = 0m } },
        }, Writer, $"ADH-{_run}-4");
        Assert.Equal(HttpStatusCode.Created, unbalanced.StatusCode);

        var queue = await GetAsync("/api/v1/asset-disposal-handoffs/exceptions", Writer);
        var reasons = queue.GetProperty("data").EnumerateArray()
            .Select(e => e.GetProperty("reasonCode").GetString()).ToHashSet();
        Assert.Subset(reasons, new[] { "UNMAPPED", "UNBALANCED" }.ToHashSet<string>());
        Assert.Equal(journalsBefore, await JournalCount()); // rejected candidates post NOTHING

        // edge (056): the later receipt links to the existing disposal WITHOUT reposting
        var link = await PostAsync($"/api/v1/asset-disposal-handoffs/{handoffId}/receipts",
            new { receiptRef = $"RCP-{_run}" }, Writer);
        Assert.Equal(HttpStatusCode.OK, link.StatusCode);
        var linked = (await Json(link)).GetProperty("data");
        Assert.Equal($"RCP-{_run}", linked.GetProperty("receiptRef").GetString());
        Assert.False(linked.GetProperty("settlementPending").GetBoolean()); // final settlement arrived
        Assert.Equal(journalsBefore, await JournalCount()); // linking never reposts carrying value

        // a second, different receipt ref on the same handoff is a state conflict
        var relink = await PostAsync($"/api/v1/asset-disposal-handoffs/{handoffId}/receipts",
            new { receiptRef = $"RCP-OTHER-{_run}" }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, relink.StatusCode);
    }

    // 057 AC1–AC3: the asset record identifies ownership/lease status + contract reference; a
    // lease schedule import validates contract/asset/book/effective date/source version; the
    // module NEVER derives lease liability or term itself.
    [Fact]
    public async Task Lease_Facts_Import_Validation_Never_Derives_Liability()
    {
        var asset = await SeedActiveAsset($"LES-{_run}", 100m);

        // AC3 negative: any attempt to smuggle in derived lease measurement is refused
        var liability = await PostAsync("/api/v1/asset-leases", new
        {
            assetId = asset, contractRef = $"LSE-{_run}", lessor = (string?)null,
            startDate = "2026-01-01", endDate = (string?)null, effectiveDate = "2026-01-01",
            bookCode = "CORPORATE", sourceVersion = "v1", leaseLiability = 500m,
        }, Writer, $"ALE-{_run}-1");
        Assert.Equal(HttpStatusCode.BadRequest, liability.StatusCode);
        Assert.Equal("LEASE_MEASUREMENT_UNSUPPORTED",
            (await Json(liability)).GetProperty("error").GetProperty("code").GetString());

        var term = await PostAsync("/api/v1/asset-leases", new
        {
            assetId = asset, contractRef = $"LSE-{_run}", lessor = (string?)null,
            startDate = "2026-01-01", endDate = (string?)null, effectiveDate = "2026-01-01",
            bookCode = "CORPORATE", sourceVersion = "v1", leaseTermMonths = 36,
        }, Writer, $"ALE-{_run}-2");
        Assert.Equal(HttpStatusCode.BadRequest, term.StatusCode);

        // AC2: the import validates contract, asset, book, effective date and source version
        var noVersion = await PostAsync("/api/v1/asset-leases", new
        {
            assetId = asset, contractRef = "", lessor = (string?)null,
            startDate = "2026-01-01", endDate = (string?)null, effectiveDate = "2026-01-01",
            bookCode = "CORPORATE", sourceVersion = "",
        }, Writer, $"ALE-{_run}-3");
        Assert.Equal(HttpStatusCode.BadRequest, noVersion.StatusCode);

        var badBook = await PostAsync("/api/v1/asset-leases", new
        {
            assetId = asset, contractRef = $"LSE-{_run}", lessor = (string?)null,
            startDate = "2026-01-01", endDate = (string?)null, effectiveDate = "2026-01-01",
            bookCode = $"NOBOOK-{_run}", sourceVersion = "v1",
        }, Writer, $"ALE-{_run}-4");
        Assert.Equal(HttpStatusCode.NotFound, badBook.StatusCode);

        var unknownAsset = await PostAsync("/api/v1/asset-leases", new
        {
            assetId = $"FA-NOPE-{_run}", contractRef = $"LSE-{_run}", lessor = (string?)null,
            startDate = "2026-01-01", endDate = (string?)null, effectiveDate = "2026-01-01",
            bookCode = "CORPORATE", sourceVersion = "v1",
        }, Writer, $"ALE-{_run}-5");
        Assert.Equal(HttpStatusCode.NotFound, unknownAsset.StatusCode);

        // before the import the asset reads as OWNED with no contract reference (AC1)
        var before = await GetAsync($"/api/v1/assets/{asset}/lease", Writer);
        Assert.Equal("Owned", before.GetProperty("data").GetProperty("ownershipStatus").GetString());

        var import = await PostAsync("/api/v1/asset-leases", new
        {
            assetId = asset, contractRef = $"LSE-{_run}", lessor = "BD Leasing Ltd",
            startDate = "2026-01-01", endDate = "2028-12-31", effectiveDate = "2026-01-01",
            bookCode = "CORPORATE", sourceVersion = "v1",
        }, Writer, $"ALE-{_run}-6");
        Assert.Equal(HttpStatusCode.Created, import.StatusCode);

        var after = await GetAsync($"/api/v1/assets/{asset}/lease", Writer);
        Assert.Equal("Leased", after.GetProperty("data").GetProperty("ownershipStatus").GetString());
        Assert.Equal($"LSE-{_run}", after.GetProperty("data").GetProperty("leaseContractRef").GetString());
        Assert.Equal("v1", after.GetProperty("data").GetProperty("leases").EnumerateArray().First()
            .GetProperty("sourceVersion").GetString());
    }

    // 058 AC1–AC3: insurance value and carrying value are DISTINCT labeled measures; expired
    // policies are flagged inside the configured notice window; a policy update creates a new
    // effective-dated row and prior rows keep their values and evidence.
    [Fact]
    public async Task Insurance_Distinct_Measures_Expiry_Flags_Effective_Dated_History()
    {
        var asset = await SeedActiveAsset($"INS-{_run}", 600m);
        var today = DateTime.UtcNow;

        var first = await PostAsync("/api/v1/asset-insurance-policies", new
        {
            assetId = asset, policyNumber = $"POL-1-{_run}", provider = "Delta Insurance",
            insuredValue = 500m, valuationDate = today.AddDays(-10).ToString("yyyy-MM-dd"),
            effectiveFrom = today.AddDays(-10).ToString("yyyy-MM-dd"),
            effectiveTo = today.AddDays(5).ToString("yyyy-MM-dd"),
            coverageScope = "Full asset", evidenceRef = $"EVD-{_run}-1",
        }, Writer, $"AIP-{_run}-1");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        // AC1: the two measures are labeled distinctly — insurance value is NOT book value
        var report = await GetAsync($"/api/v1/assets/{asset}/insurance", Writer);
        var measures = report.GetProperty("data").GetProperty("measures");
        Assert.Equal(500m, measures.GetProperty("insuranceValue").GetDecimal());
        Assert.Equal(600m, measures.GetProperty("carryingValue").GetDecimal());

        // AC2: expiring within the notice window → flagged
        Assert.Equal("Expiring", report.GetProperty("data").GetProperty("policies").EnumerateArray().First()
            .GetProperty("coverageState").GetString());

        // already-ended policy → Expired flag
        var ended = await PostAsync("/api/v1/asset-insurance-policies", new
        {
            assetId = asset, policyNumber = $"POL-0-{_run}", provider = "Old Mutual",
            insuredValue = 400m, valuationDate = today.AddDays(-40).ToString("yyyy-MM-dd"),
            effectiveFrom = today.AddDays(-60).ToString("yyyy-MM-dd"),
            effectiveTo = today.AddDays(-5).ToString("yyyy-MM-dd"),
        }, Writer, $"AIP-{_run}-2");
        Assert.Equal(HttpStatusCode.Created, ended.StatusCode);

        // AC3: a policy UPDATE is a new effective-dated row — prior rows keep values + evidence
        var update = await PostAsync("/api/v1/asset-insurance-policies", new
        {
            assetId = asset, policyNumber = $"POL-2-{_run}", provider = "Delta Insurance",
            insuredValue = 700m, valuationDate = today.ToString("yyyy-MM-dd"),
            effectiveFrom = today.ToString("yyyy-MM-dd"), effectiveTo = (string?)null,
            coverageScope = "Full asset", evidenceRef = $"EVD-{_run}-2",
        }, Writer, $"AIP-{_run}-3");
        Assert.Equal(HttpStatusCode.Created, update.StatusCode);

        var history = await GetAsync($"/api/v1/assets/{asset}/insurance", Writer);
        var policies = history.GetProperty("data").GetProperty("policies").EnumerateArray().ToList();
        Assert.Equal(3, policies.Count);
        Assert.Contains(policies, p => p.GetProperty("policyNumber").GetString() == $"POL-1-{_run}"
            && p.GetProperty("insuredValue").GetDecimal() == 500m
            && p.GetProperty("evidenceRef").GetString() == $"EVD-{_run}-1"); // retained
        Assert.Contains(policies, p => p.GetProperty("coverageState").GetString() == "Expired");
        Assert.Equal(700m, history.GetProperty("data").GetProperty("measures").GetProperty("insuranceValue").GetDecimal());
        Assert.Equal(600m, history.GetProperty("data").GetProperty("measures").GetProperty("carryingValue").GetDecimal());
    }

    // 059 AC1–AC3 + edge: register-minus-ledger variance with drill-down; unposted/rejected/
    // out-of-balance identified separately; the GL period open → provisional + no final sign-off;
    // a mismatch blocks sign-off; a completed recon stores preparer/reviewer/snapshot id.
    [Fact]
    public async Task Register_Recon_Variance_Provisional_SignOff_Gates()
    {
        var asset = await SeedActiveAsset($"REC-{_run}", 100m);
        var periodId = await PeriodContaining(DateOnly.FromDateTime(DateTime.UtcNow));

        // unposted fixture: a PENDING impairment proposal (no journal yet)
        var impair = await PostAsync($"/api/v1/assets/{asset}/impairments",
            new { amount = 10m, reason = "Unposted fixture" }, Writer);
        Assert.Equal(HttpStatusCode.Created, impair.StatusCode);

        // AC1: balanced fixture → zero variance, drill-down rows present
        var recon = await PostAsync("/api/v1/asset-register-reconciliations",
            new { periodId, bookCode = "CORPORATE" }, Writer, $"ARR-{_run}-1");
        Assert.Equal(HttpStatusCode.Created, recon.StatusCode);
        var r1 = (await Json(recon)).GetProperty("data");
        var reconId = r1.GetProperty("reconciliation").GetProperty("id").GetString()!;
        Assert.Equal(0m, r1.GetProperty("reconciliation").GetProperty("variance").GetDecimal());
        Assert.True(r1.GetProperty("reconciliation").GetProperty("unpostedCount").GetInt32() >= 1); // AC2
        Assert.NotEmpty(r1.GetProperty("drilldown").GetProperty("assets").EnumerateArray());

        // edge: GL period not final → provisional label + final sign-off prevented
        Assert.True(r1.GetProperty("reconciliation").GetProperty("provisional").GetBoolean());
        var makerSign = await PostAsync($"/api/v1/asset-register-reconciliations/{reconId}/sign-offs", new { }, Maker2);
        Assert.Equal(HttpStatusCode.Forbidden, makerSign.StatusCode); // no assets:approve
        var selfSign = await PostAsync($"/api/v1/asset-register-reconciliations/{reconId}/sign-offs", new { }, Writer);
        Assert.Equal(HttpStatusCode.Conflict, selfSign.StatusCode); // preparer cannot review their own recon
        var earlyFinal = await PostAsync($"/api/v1/asset-register-reconciliations/{reconId}/sign-offs", new { }, Checker);
        Assert.Equal(HttpStatusCode.Conflict, earlyFinal.StatusCode);
        Assert.Equal("GL_PERIOD_NOT_FINAL", (await Json(earlyFinal)).GetProperty("error").GetProperty("code").GetString());

        // AC2: a ledger-only drift breaks the identity — the NEXT recon carries the mismatch and
        // the mismatch blocks sign-off even with the period final. Planted RAW (the journals API
        // validates against the chart of accounts, which has no 1600 row — the asset module's
        // own journals carry these control codes as line constants; PlantReceipts precedent).
        var options = new DbContextOptionsBuilder<ErpDbContext>().UseNpgsql(_factory.ConnectionString).Options;
        using var db = new ErpDbContext(options);
        var drift = new Erp.Api.Journal($"J-P3DRIFT-{_run}", "T-001", "LE-001", Erp.Api.JournalStatus.Posted,
            $"Register drift fixture {_run}",
            new List<Erp.Api.JournalLine> {
                new("1600", "Fixed Asset - Cost", 999m, 0m),
                new("6399", "Drift", 0m, 999m),
            }, DateTimeOffset.UtcNow, Checker);
        db.Journals.Add(drift);
        db.SaveChanges();

        var recon2 = await PostAsync("/api/v1/asset-register-reconciliations",
            new { periodId, bookCode = "CORPORATE" }, Writer, $"ARR-{_run}-2");
        Assert.Equal(HttpStatusCode.Created, recon2.StatusCode);
        var r2 = (await Json(recon2)).GetProperty("data");
        var recon2Id = r2.GetProperty("reconciliation").GetProperty("id").GetString()!;
        Assert.NotEqual(0m, r2.GetProperty("reconciliation").GetProperty("variance").GetDecimal());
        Assert.NotEmpty(r2.GetProperty("drilldown").GetProperty("journals").EnumerateArray());

        var currentId = periodId;
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/fiscal-periods/{currentId}/close", new { reason = "recon sign-off probe" }, Checker)).StatusCode);
        try
        {
            // mismatch blocks the FINAL sign-off (AC2) — balance gate, then the period gate
            var blocked = await PostAsync($"/api/v1/asset-register-reconciliations/{recon2Id}/sign-offs", new { }, Checker);
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
            Assert.Equal("REGISTER_RECON_OUT_OF_BALANCE", (await Json(blocked)).GetProperty("error").GetProperty("code").GetString());

            // the balanced recon CAN be finally signed once the GL period is final (AC3)
            var sign = await PostAsync($"/api/v1/asset-register-reconciliations/{reconId}/sign-offs", new { }, Checker);
            Assert.Equal(HttpStatusCode.OK, sign.StatusCode);
            var signed = (await Json(sign)).GetProperty("data");
            Assert.Equal("Completed", signed.GetProperty("status").GetString());
            Assert.NotNull(signed.GetProperty("reviewedBy").GetString());
            Assert.NotNull(signed.GetProperty("reviewedAt"));
            Assert.NotNull(signed.GetProperty("snapshotId"));
            Assert.False(signed.GetProperty("provisional").GetBoolean());

            // a second sign-off is a state conflict
            var again = await PostAsync($"/api/v1/asset-register-reconciliations/{reconId}/sign-offs", new { }, Checker);
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        }
        finally
        {
            await PostAsync($"/api/v1/fiscal-periods/{currentId}/reopen",
                new { reason = "restore after recon sign-off probe" }, Checker);
        }
    }

    // QA Gate 2 sweep (P3 surface): U-016 (R-ASSETS2, maker-only) proposes everything writeable
    // and reads everything readable, but is 403 on every approve/sign-off gate — revaluation
    // approvals + recon sign-offs (approve attempts ride ANOTHER user's proposal, so the
    // maker-checker gate passes first and the permission gate is what answers).
    [Fact]
    public async Task U016_Maker_Only_Sweep_P3_Approve_Gates()
    {
        var asset = await SeedActiveAsset($"U16P3-{_run}", 100m);

        // maker proposes: fine
        var makerProposal = await PostAsync($"/api/v1/assets/{asset}/revaluations", new
        {
            bookCode = "CORPORATE", adjustmentAmount = 20m, evidenceRef = $"VAL-U16-{_run}", reason = "Maker proposal",
        }, Maker2, $"U16P3-{_run}-1");
        Assert.Equal(HttpStatusCode.Created, makerProposal.StatusCode);

        // …but approving a proposal made by ANOTHER user is 403 (no assets:approve)
        var writersProposal = await PostAsync($"/api/v1/assets/{asset}/revaluations", new
        {
            bookCode = "CORPORATE", adjustmentAmount = 10m, evidenceRef = $"VAL-W-{_run}", reason = "Writer proposal",
        }, Writer, $"U16P3-{_run}-2");
        Assert.Equal(HttpStatusCode.Created, writersProposal.StatusCode);
        var revalId = (await Json(writersProposal)).GetProperty("data").GetProperty("revaluation").GetProperty("id").GetString()!;
        var approve = await PostAsync($"/api/v1/assets/{asset}/revaluations/{revalId}/approvals", new { }, Maker2);
        Assert.Equal(HttpStatusCode.Forbidden, approve.StatusCode);
        Assert.Equal("FORBIDDEN", (await Json(approve)).GetProperty("error").GetProperty("code").GetString());

        // reads are fine for the maker role
        Assert.Equal(HttpStatusCode.OK,
            (await GetRawAsync($"/api/v1/assets/{asset}/custody-as-of?date={DateTime.UtcNow:yyyy-MM-dd}", Maker2)).StatusCode);

        // recon: the writer prepares, the maker-only role cannot sign off
        var periodId = await PeriodContaining(DateOnly.FromDateTime(DateTime.UtcNow));
        var recon = await PostAsync("/api/v1/asset-register-reconciliations",
            new { periodId, bookCode = "CORPORATE" }, Writer, $"U16P3-{_run}-3");
        Assert.Equal(HttpStatusCode.Created, recon.StatusCode);
        var reconId = (await Json(recon)).GetProperty("data").GetProperty("reconciliation").GetProperty("id").GetString()!;
        var sign = await PostAsync($"/api/v1/asset-register-reconciliations/{reconId}/sign-offs", new { }, Maker2);
        Assert.Equal(HttpStatusCode.Forbidden, sign.StatusCode);
    }

    // I-1 house rule: the revaluation APPROVAL posts a balanced journal — it must respect the
    // shared period lock (EnsurePeriodOpen) so a closed period can never swallow the posting.
    // Period closed TRANSIENTLY, reopened in finally (P2 Z_-test pattern; sorts last alphabetically).
    [Fact]
    public async Task Z_Revaluation_Approval_Into_Closed_Period_Return_PERIOD_LOCKED()
    {
        var asset = await SeedActiveAsset($"PERP3-{_run}", 100m);
        var propose = await PostAsync($"/api/v1/assets/{asset}/revaluations", new
        {
            bookCode = "CORPORATE", adjustmentAmount = 10m, evidenceRef = $"VAL-{_run}", reason = "Lock probe",
        }, Writer, $"PERP3-{_run}-1");
        Assert.Equal(HttpStatusCode.Created, propose.StatusCode);
        var revalId = (await Json(propose)).GetProperty("data").GetProperty("revaluation").GetProperty("id").GetString()!;

        var currentId = await PeriodContaining(DateOnly.FromDateTime(DateTime.UtcNow));
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync($"/api/v1/fiscal-periods/{currentId}/close", new { reason = "reval lock probe" }, Checker)).StatusCode);
        try
        {
            var res = await PostAsync($"/api/v1/assets/{asset}/revaluations/{revalId}/approvals", new { }, Checker);
            Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
            Assert.Equal("PERIOD_LOCKED", (await Json(res)).GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            await PostAsync($"/api/v1/fiscal-periods/{currentId}/reopen",
                new { reason = "restore after reval lock probe" }, Checker);
        }
    }

    // C1 fix-round pin (059 AC1): a depreciation run CREDITS 1500 (contra asset), so the ledger
    // accumulated term of the variance identity is a credit-normal balance. Every earlier recon
    // fixture ran on accum=0, which is exactly why the wrong-sign identity passed 8/8. The pin
    // is DELTA-based (order-independent): a depreciation run must move registerAccumulated and
    // ledgerAccumulated by the SAME POSITIVE amount and leave the variance untouched.
    [Fact]
    public async Task Recon_Variance_With_Depreciated_Register_Stays_Zero()
    {
        var asset = await SeedActiveAsset($"RECD-{_run}", 10000m);
        var periodId = await PeriodContaining(DateOnly.FromDateTime(DateTime.UtcNow));

        var beforeRes = await PostAsync("/api/v1/asset-register-reconciliations",
            new { periodId, bookCode = "CORPORATE" }, Writer, $"ARRD-{_run}-0");
        Assert.Equal(HttpStatusCode.Created, beforeRes.StatusCode);
        var before = (await Json(beforeRes)).GetProperty("data").GetProperty("reconciliation");
        var regAccum0 = before.GetProperty("registerAccumulated").GetDecimal();
        var ledAccum0 = before.GetProperty("ledgerAccumulated").GetDecimal();
        var variance0 = before.GetProperty("variance").GetDecimal();

        var run = await PostAsync("/api/v1/assets/depreciation-runs",
            new { periodId = $"DR-{_run}", book = "CORPORATE" }, Checker, $"DR-{_run}");
        Assert.Equal(HttpStatusCode.OK, run.StatusCode);
        var amount = (await Json(run)).GetProperty("data").GetProperty("totalAmount").GetDecimal();
        Assert.True(amount > 0m); // Dr 6400 expense / Cr 1500 accumulated across the register

        var afterRes = await PostAsync("/api/v1/asset-register-reconciliations",
            new { periodId, bookCode = "CORPORATE" }, Writer, $"ARRD-{_run}-1");
        Assert.Equal(HttpStatusCode.Created, afterRes.StatusCode);
        var after = (await Json(afterRes)).GetProperty("data").GetProperty("reconciliation");

        // both sides move by +amount (the ledger's 1500 balance is the CONTRA magnitude —
        // credit-normal, never a negative that double-counts the NBV gap), and the variance
        // identity is untouched by the run (any pre-existing drift delta cancels)
        Assert.Equal(regAccum0 + amount, after.GetProperty("registerAccumulated").GetDecimal());
        Assert.Equal(ledAccum0 + amount, after.GetProperty("ledgerAccumulated").GetDecimal());
        Assert.Equal(variance0, after.GetProperty("variance").GetDecimal());
    }

    private async Task<int> JournalCount()
    {
        var data = (await GetAsync("/api/v1/journals", Checker)).GetProperty("data");
        return data.GetArrayLength();
    }

    private async Task<string> PeriodContaining(DateOnly date)
    {
        var list = await GetAsync("/api/v1/fiscal-periods", Checker);
        return list.GetProperty("data").EnumerateArray()
            .First(p => DateOnly.Parse(p.GetProperty("startDate").GetString()!) <= date
                     && DateOnly.Parse(p.GetProperty("endDate").GetString()!) >= date)
            .GetProperty("id").GetString()!;
    }
}
