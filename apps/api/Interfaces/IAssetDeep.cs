using Erp.Api.Dtos;

namespace Erp.Api.Interfaces;

// ASSETS-deep P2 store: capitalization source lines + settlement allocations (043/044),
// component structure (045), count campaigns + scans (052), maintenance timeline links (054).
// Every lookup is tenant+entity scoped; mutations stage into the caller's SaveChanges. PROC
// receipts and MF7 maintenance rows are read-only here (cross-domain seams — consume, don't own).
public interface IAssetDeepRepository
{
    // capitalization lines + allocations
    void AddCapitalizationLine(AssetCapitalizationLine line);
    List<AssetCapitalizationLine> LinesFor(string eventId);
    AssetCapitalizationLine? FindCapitalizationLine(string receiptLineId); // any live (included) attachment
    void AddAllocation(AssetCapitalizationAllocation allocation);
    List<AssetCapitalizationAllocation> AllocationsFor(string eventId);

    // component structure
    void AddComponent(AssetComponent component);
    AssetComponent? FindComponent(string parentAssetId, string componentAssetId);
    List<AssetComponent> ComponentsFor(string parentAssetId);
    List<AssetComponent> LinksTo(string componentAssetId); // links where the asset is the CHILD (cycle walk)

    // count campaigns + scans
    void AddCampaign(AssetCountCampaign campaign);
    AssetCountCampaign? FindCampaign(string campaignId);
    List<AssetCountCampaign> AllCampaigns();
    void SetCampaignRecon(object campaign, string reconJson, string proposedBy, DateTimeOffset proposedAt);
    void SetCampaignApproved(object campaign, string approvedBy, DateTimeOffset approvedAt);
    void SetCampaignDuplicates(object campaign, int duplicateScans);
    void AddScan(AssetCountScan scan);
    AssetCountScan? FindScan(string campaignId, string assetId);
    List<AssetCountScan> ScansFor(string campaignId);

    // maintenance timeline
    void AddTimelineLink(AssetTimelineLink link);
    AssetTimelineLink? FindTimelineLink(string linkId);
    List<AssetTimelineLink> TimelineLinksFor(string assetId);
    void SetTimelineLinkUnlinked(object link, string unlinkedBy, DateTimeOffset unlinkedAt, string reason);

    // cross-domain read-only seams + register helpers
    Receipt? FindReceipt(string receiptId); // the capitalization source line (043)
    PurchaseOrder? FindPurchaseOrder(string purchaseOrderId);
    MaintenanceAvailabilityEvent? FindMaintenanceEvent(string eventId);
    List<MaintenanceAvailabilityEvent> MaintenanceFor(string assetId); // MF7 read-projection (054 AC1)
    List<FixedAsset> ActiveAssets(string? locationId);
    void SetAssetCost(object asset, decimal cost); // 044 settlement allocation basis (audited, never silent)

    int Save();
}

// 043/044 ext — line-level capitalization proposals (procurement receipts by id) and multi-asset
// CIP settlement allocations; approvals ride the landed per-asset approval endpoint.
public interface IAssetCapitalizationService
{
    (object? data, string? code, string? message) Propose(CurrentUser user, ProposeAssetCapitalizationRequest request);
}

// 045/052/054 — component structure + rollup, count campaigns + scans + reconciliation, and the
// asset maintenance timeline over the MF7 feed.
public interface IAssetStructureService
{
    (object? data, string? code, string? message) AddComponent(CurrentUser user, string parentAssetId, AddComponentRequest request);
    object Components(string parentAssetId);
    (object? data, string? code, string? message) Timeline(string assetId);
    (object? data, string? code, string? message) AddTimelineLink(CurrentUser user, string assetId, CreateTimelineLinkRequest request);
    (object? data, string? code, string? message) UnlinkTimelineLink(CurrentUser user, string assetId, string linkId, UnlinkTimelineLinkRequest request);
}

public interface IAssetCountService
{
    (object? data, string? code, string? message) CreateCampaign(CurrentUser user, CreateCountCampaignRequest request);
    object ListCampaigns();
    (object? data, string? code, string? message) Campaign(string campaignId);
    // duplicate is a FLAG, not an error (052 AC2): true → 200 with the existing scan, false → 201
    (object? data, bool duplicate, string? code, string? message) Scan(CurrentUser user, string campaignId, RecordCountScanRequest request);
    (object? data, string? code, string? message) Reconcile(CurrentUser user, string campaignId);
    (object? data, string? code, string? message) ApproveReconciliation(CurrentUser approver, string campaignId);
}
