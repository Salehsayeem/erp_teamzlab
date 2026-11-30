using Erp.Api.Data;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Erp.Api.Services;

// ERP-ASSETS-043/044-ext — line-level capitalization proposals.
//
// 043 (ruling Q-A5): propose-based capitalization referencing PROC receipt lines by id,
// READ-ONLY — receipts never auto-draft assets, and the capitalization-threshold policy stays
// manual. Only approved eligible sources are selectable (043 AC1: the receipt's PO must be
// Approved/Sent/Received); every line records included/excluded with a mandatory exclusion
// reason (043 AC2); the partial unique index over INCLUDED receipt lines makes replayed
// source ids idempotent — the same line can never fund a second addition (043 AC3).
//
// 044 ext: the exclusive ALLOCATIONS mode settles one CIP asset across MULTIPLE resulting
// assets whose shares sum EXACTLY to the CIP cost (short/over rejected), each with an explicit
// residual policy. Approval rides the landed per-asset approval endpoint, which reads these
// rows and posts one balanced journal.
public sealed class AssetCapitalizationService(
    IAssetDeepRepository deep, IAssetsRepository assets, INumberSeries numbers,
    IAuditRepository audit, EntityContext ec) : IAssetCapitalizationService
{
    private static readonly PoStatus[] EligiblePoStates = [PoStatus.Approved, PoStatus.Sent, PoStatus.Received];

    public (object? data, string? code, string? message) Propose(CurrentUser user, ProposeAssetCapitalizationRequest request)
    {
        var asset = assets.FindAsset(request.AssetId);
        if (asset is null) return (null, "ASSET_NOT_FOUND", "Fixed asset not found.");
        if (asset.Status is not (AssetStatus.Draft or AssetStatus.Cip))
            return (null, "ASSET_STATE_ERROR", $"Only draft/CIP assets can be capitalized (current: {asset.Status}).");
        if (assets.FindPendingEvent(request.AssetId, "capitalize") is not null)
            return (null, "ASSET_STATE_ERROR", "A capitalization proposal is already pending for this asset.");
        var hasLines = request.Lines is { Count: > 0 };
        var hasAllocations = request.Allocations is { Count: > 0 };
        if (hasLines == hasAllocations)
            return (null, "VALIDATION_ERROR",
                "Provide exactly one of 'lines' (043 receipt-source proposal) or 'allocations' (044 multi-asset settlement); amount-only proposals stay on the landed per-asset route.");

        var evt = new AssetEvent(numbers.Next("FAE"), ec.TenantId, ec.EntityId, request.AssetId, "capitalize",
            asset.Cost, "", user.Id, DateTimeOffset.UtcNow);
        if (!string.IsNullOrWhiteSpace(request.SourceProjectId))
        {
            if (assets.FindProject(request.SourceProjectId) is null)
                return (null, "PROJECT_NOT_FOUND", "Source project not found.");
            assets.SetAssetSourceProject(asset, request.SourceProjectId);
        }

        List<object> projections;
        if (hasLines)
        {
            var (lines, code, message) = BuildLines(user, asset, evt.Id, request.Lines!);
            if (code is not null) return (null, code, message);
            foreach (var line in lines) deep.AddCapitalizationLine(line);
            projections = lines.Select(l => ProjLine(l)).Cast<object>().ToList();
        }
        else
        {
            var (allocations, code, message) = BuildAllocations(user, asset, evt.Id, request.Allocations!);
            if (code is not null) return (null, code, message);
            foreach (var allocation in allocations) deep.AddAllocation(allocation);
            projections = allocations.Select(ProjAllocation).Cast<object>().ToList();
        }

        assets.AddEvent(evt);
        audit.Log(user, "propose", "asset_capitalization", evt.Id,
            hasLines
                ? $"Capitalization of {asset.Cost:0.00} proposed for {request.AssetId} over {request.Lines!.Count} receipt source line(s)"
                : $"Multi-asset CIP settlement of {asset.Cost:0.00} proposed for {request.AssetId} across {request.Allocations!.Count} resulting asset(s)");
        try
        {
            assets.Save();
        }
        catch (DbUpdateException ex) when (UniqueViolation(ex))
        {
            // 043 AC3 race: a concurrent proposal committed the same included receipt line first —
            // the partial unique index rejected this transaction, nothing was written
            return (null, "ASSET_STATE_ERROR",
                "A concurrent capitalization proposal already consumed one of these receipt lines; this retry wrote nothing.");
        }
        return (new { @event = ProjEvent(evt), asset = ProjAsset(asset),
            lines = hasLines ? projections : null, allocations = hasLines ? null : projections }, null, null);
    }

    private (List<AssetCapitalizationLine> lines, string? code, string? message) BuildLines(
        CurrentUser user, FixedAsset asset, string eventId, List<CapitalizationLineRequest> requests)
    {
        var lines = new List<AssetCapitalizationLine>();
        foreach (var r in requests)
        {
            if (r.Included)
            {
                if (r.Amount <= 0)
                    return ([], "VALIDATION_ERROR", $"Included line {r.ReceiptLineId} needs an amount greater than 0.");
                if (deep.FindCapitalizationLine(r.ReceiptLineId) is { } existing)
                    return ([], "VALIDATION_ERROR",
                        $"Receipt line {r.ReceiptLineId} is already attached to capitalization {existing.EventId} (043 AC3 — never a duplicate addition).");
            }
            else if (string.IsNullOrWhiteSpace(r.Reason))
            {
                return ([], "VALIDATION_ERROR",
                    $"Excluded line {r.ReceiptLineId} needs a reason (043 AC2 — excluded amounts are preserved with why).");
            }

            var (receipt, code, message) = EligibleReceipt(r.ReceiptLineId);
            if (code is not null) return ([], code, message);
            lines.Add(new AssetCapitalizationLine(numbers.Next("acl"), ec.TenantId, ec.EntityId,
                asset.Id, eventId, r.ReceiptLineId, r.Included, r.Amount, r.Reason ?? "", user.Id, DateTimeOffset.UtcNow));
        }

        var includedSum = lines.Where(l => l.Included).Sum(l => l.Amount);
        return includedSum != asset.Cost
            ? ([], "VALIDATION_ERROR",
                $"Included source lines sum to {includedSum:0.00} but the asset cost is {asset.Cost:0.00} — the capitalized amount must trace exactly.")
            : (lines, null, null);
    }

    // 043 AC1: only approved eligible source costs are selectable — the receipt's PO must be
    // Approved or downstream (Sent/Received); Draft/PendingApproval/Rejected are ineligible
    private (Receipt? receipt, string? code, string? message) EligibleReceipt(string receiptLineId)
    {
        var receipt = deep.FindReceipt(receiptLineId);
        if (receipt is null) return (null, "SOURCE_LINE_NOT_FOUND", $"Receipt source line '{receiptLineId}' not found.");
        var po = deep.FindPurchaseOrder(receipt.PurchaseOrderId);
        if (po is null || !EligiblePoStates.Contains(po.Status))
            return (null, "SOURCE_LINE_INELIGIBLE",
                $"Receipt line '{receiptLineId}' sits on purchase order {receipt.PurchaseOrderId} that is not approved (043 AC1 — only approved eligible source costs are selectable).");
        return (receipt, null, null);
    }

    private (List<AssetCapitalizationAllocation> allocations, string? code, string? message) BuildAllocations(
        CurrentUser user, FixedAsset cip, string eventId, List<CapitalizationAllocationRequest> requests)
    {
        var allocations = new List<AssetCapitalizationAllocation>();
        var seen = new HashSet<string>();
        foreach (var r in requests)
        {
            if (r.Amount <= 0)
                return ([], "VALIDATION_ERROR", $"Allocation for {r.AssetId} needs an amount greater than 0.");
            if (r.ResidualRate is < 0m or >= 1m)
                return ([], "VALIDATION_ERROR",
                    $"Allocation for {r.AssetId} needs an explicit residual policy between 0 and 1 (044 AC1 — residual policy is never implicit).");
            if (!seen.Add(r.AssetId))
                return ([], "VALIDATION_ERROR", $"Asset {r.AssetId} appears twice in the settlement allocations.");
            var resulting = assets.FindAsset(r.AssetId);
            if (resulting is null) return ([], "ASSET_NOT_FOUND", $"Resulting asset '{r.AssetId}' not found.");
            if (resulting.Status is not (AssetStatus.Draft or AssetStatus.Cip))
                return ([], "ASSET_STATE_ERROR", $"Resulting asset {r.AssetId} is {resulting.Status} — only draft/CIP assets can receive a settlement share.");
            if (assets.FindPendingEvent(r.AssetId, "capitalize") is not null)
                return ([], "ASSET_STATE_ERROR", $"Resulting asset {r.AssetId} already has a pending capitalization proposal.");
            allocations.Add(new AssetCapitalizationAllocation(numbers.Next("aca"), ec.TenantId, ec.EntityId,
                eventId, r.AssetId, r.Amount, r.ResidualRate, user.Id, DateTimeOffset.UtcNow));
        }

        if (allocations.All(a => a.AssetId != cip.Id))
            return ([], "VALIDATION_ERROR",
                $"The CIP asset {cip.Id} must be among the allocations — its retained share is what the register keeps (044 AC1).");
        var sum = allocations.Sum(a => a.Amount);
        return sum != cip.Cost
            ? ([], "VALIDATION_ERROR",
                $"Settlement allocations sum to {sum:0.00} but the CIP amount is {cip.Cost:0.00} (044 AC1 — allocations sum exactly; short/over rejected).")
            : (allocations, null, null);
    }

    private static bool UniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    // pending capitalize events sit Pending until the landed approval stamps the journal id
    internal static object ProjEvent(AssetEvent e) => new
    {
        e.Id, e.AssetId, eventType = e.EventType, e.Amount, e.JournalId,
        state = e.JournalId == "" ? "Pending" : "Posted", actorId = e.ActorId, e.At,
    };

    internal static object ProjAsset(FixedAsset a) => new
    {
        a.Id, a.Tag, a.Serial, a.Name, a.Category, a.Cost, a.AccumulatedDepreciation,
        bookValue = a.Cost - a.AccumulatedDepreciation, a.LocationId, a.Status,
        a.SourceProjectId, a.InServiceDate, a.CreatedBy, a.CreatedAt,
    };

    internal static object ProjLine(AssetCapitalizationLine l) => new
    {
        l.Id, l.ReceiptLineId, l.Included, l.Amount, l.Reason, l.CreatedBy, l.CreatedAt,
    };

    internal static object ProjAllocation(AssetCapitalizationAllocation a) => new
    {
        a.Id, a.AssetId, a.Amount, a.ResidualRate, a.CreatedBy, a.CreatedAt,
    };
}
