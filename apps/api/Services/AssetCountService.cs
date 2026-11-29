using System.Text.Json;
using Erp.Api.Data;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Erp.Api.Services;

// ERP-ASSETS-052 — physical verification campaigns.
//
// A campaign is a snapshot: the population (active assets, optionally location-scoped) is
// frozen at creation, so later register changes never silently move the goalposts (052 AC1).
// UNIQUE (campaign, asset) on scans makes the double scan a flagged duplicate, never a second
// count (052 AC2) — the 23505 catch re-reads the persisted truth (race-safe house pattern).
// Reconciliation computes found/mismatch/not-found outcomes and PROPOSES master changes or
// investigation cases; approval is maker-checked and never applies the proposals (052 AC3 —
// no silent overwrite; the register is only ever changed by its own audited flows).
public sealed class AssetCountService(
    IAssetDeepRepository deep, INumberSeries numbers, IAuditRepository audit, EntityContext ec) : IAssetCountService
{
    public (object? data, string? code, string? message) CreateCampaign(CurrentUser user, CreateCountCampaignRequest request)
    {
        var population = deep.ActiveAssets(request.LocationId).Select(a => a.Id).ToList();
        if (population.Count == 0)
            return (null, "VALIDATION_ERROR",
                "The campaign population is empty — no active assets match (052 AC1 — a campaign assigns a defined population).");

        var campaign = new AssetCountCampaign(numbers.Next("ccm"), ec.TenantId, ec.EntityId,
            request.Name, request.LocationId, request.SnapshotDate, population, CountCampaignStatus.Open,
            0, null, null, null, null, null, user.Id, DateTimeOffset.UtcNow);
        deep.AddCampaign(campaign);
        audit.Log(user, "create", "asset_count_campaign", campaign.Id,
            $"Count campaign '{request.Name}' created with a population of {population.Count} asset(s) snapshot {request.SnapshotDate:yyyy-MM-dd}");
        deep.Save();
        return (ProjCampaign(campaign, 0), null, null);
    }

    public object ListCampaigns() => deep.AllCampaigns()
        .Select(c => ProjCampaign(c, deep.ScansFor(c.Id).Count)).ToList();

    public (object? data, string? code, string? message) Campaign(string campaignId)
    {
        var campaign = deep.FindCampaign(campaignId);
        if (campaign is null) return (null, "COUNT_CAMPAIGN_NOT_FOUND", "Count campaign not found.");
        var scans = deep.ScansFor(campaignId);
        return (new
        {
            campaign = ProjCampaign(campaign, scans.Count),
            scans = scans.Select(ProjScan).ToList(),
            recon = campaign.ReconJson is null ? null : JsonSerializer.Deserialize<object>(campaign.ReconJson),
        }, null, null);
    }

    public (object? data, bool duplicate, string? code, string? message) Scan(
        CurrentUser user, string campaignId, RecordCountScanRequest request)
    {
        var campaign = deep.FindCampaign(campaignId);
        if (campaign is null) return (null, false, "COUNT_CAMPAIGN_NOT_FOUND", "Count campaign not found.");
        if (campaign.Status != CountCampaignStatus.Open)
            return (null, false, "ASSET_STATE_ERROR", $"Campaign {campaignId} is {campaign.Status} — scans are closed.");
        if (!campaign.Population.Contains(request.AssetId))
            return (null, false, "VALIDATION_ERROR",
                $"Asset {request.AssetId} is outside this campaign's snapshot population (052 AC1).");

        // 052 AC2: the second scan of the same tag is a flagged duplicate — no second row
        var existing = deep.FindScan(campaignId, request.AssetId);
        if (existing is not null) return (FlagDuplicate(campaign, existing), true, null, null);

        var scan = new AssetCountScan(numbers.Next("acs"), ec.TenantId, ec.EntityId, campaignId,
            request.AssetId, request.CountedLocationId, request.Note, user.Id, DateTimeOffset.UtcNow);
        deep.AddScan(scan);
        audit.Log(user, "scan", "asset_count_campaign", campaignId,
            $"Asset {request.AssetId} scanned at {request.CountedLocationId ?? "(unspecified)"}");
        try
        {
            deep.Save();
        }
        catch (DbUpdateException ex) when (UniqueViolation(ex))
        {
            // race-safe: a concurrent scan of the same tag committed first — re-read the
            // persisted truth and answer duplicate instead of writing a second row
            var winner = deep.FindScan(campaignId, request.AssetId);
            if (winner is null) throw;
            deep.SetCampaignDuplicates(campaign, campaign.DuplicateScans + 1);
            deep.Save();
            return (new { scan = ProjScan(winner), duplicate = true }, true, null, null);
        }
        return (new { scan = ProjScan(scan), duplicate = false }, false, null, null);
    }

    private object FlagDuplicate(AssetCountCampaign campaign, AssetCountScan existing)
    {
        deep.SetCampaignDuplicates(campaign, campaign.DuplicateScans + 1); // flagged, counted once
        deep.Save();
        return new { scan = ProjScan(existing), duplicate = true };
    }

    public (object? data, string? code, string? message) Reconcile(CurrentUser user, string campaignId)
    {
        var campaign = deep.FindCampaign(campaignId);
        if (campaign is null) return (null, "COUNT_CAMPAIGN_NOT_FOUND", "Count campaign not found.");
        if (campaign.Status != CountCampaignStatus.Open)
            return (null, "ASSET_STATE_ERROR", $"Campaign {campaignId} is {campaign.Status} — reconciliation already proposed.");

        var scans = deep.ScansFor(campaignId).ToDictionary(s => s.AssetId);
        var activeById = deep.ActiveAssets(null).ToDictionary(a => a.Id);
        var outcomes = campaign.Population.Select(assetId =>
        {
            var expectedLocation = activeById.GetValueOrDefault(assetId)?.LocationId ?? "(asset no longer active)";
            string? scannedLocation = null, proposedLocationId = null;
            if (!scans.TryGetValue(assetId, out var scan))
                return new { assetId, outcome = "NotFound", expectedLocation, scannedLocation, proposedLocationId };
            if (scan.CountedLocationId is not null && scan.CountedLocationId != expectedLocation)
            {
                scannedLocation = scan.CountedLocationId;
                proposedLocationId = scan.CountedLocationId;
                return new { assetId, outcome = "Mismatch", expectedLocation, scannedLocation, proposedLocationId };
            }
            return new { assetId, outcome = "Found", expectedLocation, scannedLocation, proposedLocationId };
        }).ToList();

        // 052 AC3: proposals only — relocate suggestions and investigation cases, never applied
        var proposals = outcomes
            .Where(o => o.outcome == "Mismatch")
            .Select(o => (object)new { type = "relocate", o.assetId, toLocationId = o.proposedLocationId, fromLocationId = o.expectedLocation })
            .Concat(outcomes.Where(o => o.outcome == "NotFound")
                .Select(o => (object)new { type = "investigate", o.assetId, reason = "In population but never found on the floor" }))
            .ToList();
        var recon = new
        {
            outcomes,
            proposals,
            duplicateScans = campaign.DuplicateScans,
            snapshotDate = campaign.SnapshotDate,
            proposedBy = user.Id,
            proposedAt = DateTimeOffset.UtcNow,
        };
        var json = JsonSerializer.Serialize(recon);
        deep.SetCampaignRecon(campaign, json, user.Id, DateTimeOffset.UtcNow);
        audit.Log(user, "reconcile", "asset_count_campaign", campaignId,
            $"Reconciliation proposed: {outcomes.Count(o => o.outcome == "Found")} found / {outcomes.Count(o => o.outcome == "Mismatch")} mismatch / {outcomes.Count(o => o.outcome == "NotFound")} not found; {proposals.Count} proposal(s)");
        try
        {
            deep.Save();
        }
        catch (DbUpdateConcurrencyException)
        {
            return (null, "ASSET_STATE_ERROR",
                $"Campaign {campaignId} was already reconciled; the retry carried a stale snapshot and wrote nothing.");
        }
        return (JsonSerializer.Deserialize<object>(json)!, null, null);
    }

    public (object? data, string? code, string? message) ApproveReconciliation(CurrentUser approver, string campaignId)
    {
        var campaign = deep.FindCampaign(campaignId);
        if (campaign is null) return (null, "COUNT_CAMPAIGN_NOT_FOUND", "Count campaign not found.");
        if (campaign.Status != CountCampaignStatus.Proposed)
            return (null, "ASSET_STATE_ERROR",
                campaign.Status == CountCampaignStatus.Open
                    ? $"Campaign {campaignId} has no proposed reconciliation yet."
                    : $"Campaign {campaignId} reconciliation was already approved.");
        if (campaign.ProposedBy == approver.Id)
            return (null, "APPROVAL_MAKER_CHECKER", "Maker-checker: the proposer cannot approve their own reconciliation.");
        if (!approver.Has("assets:approve"))
            return (null, "FORBIDDEN", "assets:approve permission required.");

        deep.SetCampaignApproved(campaign, approver.Id, DateTimeOffset.UtcNow);
        // 052 AC3: approval ratifies the PROPOSALS — it must not silently overwrite the
        // register; the proposed changes stay listed as the worklist for the audited flows
        audit.Log(approver, "approve", "asset_count_campaign", campaignId,
            $"Reconciliation approved by {approver.Email}; proposals remain a worklist — the register was not modified by the count");
        try
        {
            deep.Save();
        }
        catch (DbUpdateConcurrencyException)
        {
            return (null, "ASSET_STATE_ERROR",
                $"Campaign {campaignId} reconciliation was already approved; the retry carried a stale snapshot and wrote nothing.");
        }
        var recon = campaign.ReconJson is null ? null : JsonSerializer.Deserialize<object>(campaign.ReconJson);
        return (new { campaignId, status = campaign.Status.ToString(), recon }, null, null);
    }

    private object ProjCampaign(AssetCountCampaign c, int scanCount) => new
    {
        c.Id, c.Name, c.LocationId, c.SnapshotDate, populationSize = c.Population.Count,
        scanCount, c.DuplicateScans, status = c.Status.ToString(),
        c.ProposedBy, c.ProposedAt, c.ApprovedBy, c.ApprovedAt, c.CreatedBy, c.CreatedAt,
    };

    private static object ProjScan(AssetCountScan s) => new
    {
        s.Id, s.AssetId, s.CountedLocationId, s.Note, s.ScannedBy, s.At,
    };

    private static bool UniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
