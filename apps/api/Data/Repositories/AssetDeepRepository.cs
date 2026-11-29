using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Data.Repositories;

// ASSETS-deep P2 store (043/044/045/052/054). State flips go through the Set helper so EF
// writes positional-record properties via their backing fields (see AssetsRepository).
public sealed class AssetDeepRepository(ErpDbContext db, EntityContext ec) : IAssetDeepRepository
{
    private IQueryable<AssetCapitalizationLine> LinesScoped() =>
        db.CapitalizationLines.Where(l => l.TenantId == ec.TenantId && l.LegalEntityId == ec.EntityId);

    private IQueryable<AssetCapitalizationAllocation> AllocationsScoped() =>
        db.CapitalizationAllocations.Where(a => a.TenantId == ec.TenantId && a.LegalEntityId == ec.EntityId);

    private IQueryable<AssetComponent> ComponentsScoped() =>
        db.Components.Where(c => c.TenantId == ec.TenantId && c.LegalEntityId == ec.EntityId);

    private IQueryable<AssetCountCampaign> CampaignsScoped() =>
        db.CountCampaigns.Where(c => c.TenantId == ec.TenantId && c.LegalEntityId == ec.EntityId);

    private IQueryable<AssetCountScan> ScansScoped() =>
        db.CountScans.Where(s => s.TenantId == ec.TenantId && s.LegalEntityId == ec.EntityId);

    private IQueryable<AssetTimelineLink> LinksScoped() =>
        db.TimelineLinks.Where(l => l.TenantId == ec.TenantId && l.LegalEntityId == ec.EntityId);

    public void AddCapitalizationLine(AssetCapitalizationLine line) => db.CapitalizationLines.Add(line);
    public List<AssetCapitalizationLine> LinesFor(string eventId) =>
        LinesScoped().Where(l => l.EventId == eventId).OrderBy(l => l.Id).ToList();

    // 043 AC3 probe: any LIVE (included) attachment of this receipt line, pending or approved —
    // excluded lines never consume a source
    public AssetCapitalizationLine? FindCapitalizationLine(string receiptLineId) =>
        LinesScoped().FirstOrDefault(l => l.ReceiptLineId == receiptLineId && l.Included);

    public void AddAllocation(AssetCapitalizationAllocation allocation) => db.CapitalizationAllocations.Add(allocation);
    public List<AssetCapitalizationAllocation> AllocationsFor(string eventId) =>
        AllocationsScoped().Where(a => a.EventId == eventId).OrderBy(a => a.Id).ToList();

    public void AddComponent(AssetComponent component) => db.Components.Add(component);
    public AssetComponent? FindComponent(string parentAssetId, string componentAssetId) =>
        ComponentsScoped().FirstOrDefault(c => c.ParentAssetId == parentAssetId && c.ComponentAssetId == componentAssetId);
    public List<AssetComponent> ComponentsFor(string parentAssetId) =>
        ComponentsScoped().Where(c => c.ParentAssetId == parentAssetId).OrderBy(c => c.Id).ToList();
    public List<AssetComponent> LinksTo(string componentAssetId) =>
        ComponentsScoped().Where(c => c.ComponentAssetId == componentAssetId).ToList();

    public void AddCampaign(AssetCountCampaign campaign) => db.CountCampaigns.Add(campaign);
    public AssetCountCampaign? FindCampaign(string campaignId) =>
        CampaignsScoped().FirstOrDefault(c => c.Id == campaignId);
    public List<AssetCountCampaign> AllCampaigns() =>
        CampaignsScoped().OrderByDescending(c => c.CreatedAt).ThenBy(c => c.Id).ToList();

    public void SetCampaignRecon(object campaign, string reconJson, string proposedBy, DateTimeOffset proposedAt)
    {
        var entry = db.Entry(campaign);
        entry.Property(nameof(AssetCountCampaign.Status)).CurrentValue = CountCampaignStatus.Proposed;
        entry.Property(nameof(AssetCountCampaign.ReconJson)).CurrentValue = reconJson;
        entry.Property(nameof(AssetCountCampaign.ProposedBy)).CurrentValue = proposedBy;
        entry.Property(nameof(AssetCountCampaign.ProposedAt)).CurrentValue = proposedAt;
    }

    public void SetCampaignApproved(object campaign, string approvedBy, DateTimeOffset approvedAt)
    {
        var entry = db.Entry(campaign);
        entry.Property(nameof(AssetCountCampaign.Status)).CurrentValue = CountCampaignStatus.Approved;
        entry.Property(nameof(AssetCountCampaign.ApprovedBy)).CurrentValue = approvedBy;
        entry.Property(nameof(AssetCountCampaign.ApprovedAt)).CurrentValue = approvedAt;
    }

    public void SetCampaignDuplicates(object campaign, int duplicateScans) =>
        db.Entry(campaign).Property(nameof(AssetCountCampaign.DuplicateScans)).CurrentValue = duplicateScans;

    public void AddScan(AssetCountScan scan) => db.CountScans.Add(scan);
    public AssetCountScan? FindScan(string campaignId, string assetId) =>
        ScansScoped().FirstOrDefault(s => s.CampaignId == campaignId && s.AssetId == assetId);
    public List<AssetCountScan> ScansFor(string campaignId) =>
        ScansScoped().Where(s => s.CampaignId == campaignId).OrderBy(s => s.At).ToList();

    public void AddTimelineLink(AssetTimelineLink link) => db.TimelineLinks.Add(link);
    public AssetTimelineLink? FindTimelineLink(string linkId) =>
        LinksScoped().FirstOrDefault(l => l.Id == linkId);
    public List<AssetTimelineLink> TimelineLinksFor(string assetId) =>
        LinksScoped().Where(l => l.AssetId == assetId).OrderBy(l => l.CreatedAt).ToList();

    public void SetTimelineLinkUnlinked(object link, string unlinkedBy, DateTimeOffset unlinkedAt, string reason)
    {
        var entry = db.Entry(link);
        entry.Property(nameof(AssetTimelineLink.UnlinkedAt)).CurrentValue = unlinkedAt;
        entry.Property(nameof(AssetTimelineLink.UnlinkedBy)).CurrentValue = unlinkedBy;
        entry.Property(nameof(AssetTimelineLink.UnlinkReason)).CurrentValue = reason;
    }

    public Receipt? FindReceipt(string receiptId) =>
        db.Receipts.FirstOrDefault(r => r.Id == receiptId && r.TenantId == ec.TenantId && r.LegalEntityId == ec.EntityId);

    public PurchaseOrder? FindPurchaseOrder(string purchaseOrderId) =>
        db.PurchaseOrders.FirstOrDefault(p => p.Id == purchaseOrderId
            && p.TenantId == ec.TenantId && p.LegalEntityId == ec.EntityId);

    public MaintenanceAvailabilityEvent? FindMaintenanceEvent(string eventId) =>
        db.MaintenanceAvailabilityEvents.FirstOrDefault(m => m.Id == eventId
            && m.TenantId == ec.TenantId && m.LegalEntityId == ec.EntityId);

    // the MF7 read-projection for one asset (054 AC1) — read-only, the feed contract is MFG-owned
    public List<MaintenanceAvailabilityEvent> MaintenanceFor(string assetId) =>
        db.MaintenanceAvailabilityEvents.Where(m => m.AssetId == assetId
                && m.TenantId == ec.TenantId && m.LegalEntityId == ec.EntityId)
            .OrderByDescending(m => m.WindowStart).ToList();

    public List<FixedAsset> ActiveAssets(string? locationId) =>
        db.Assets.Where(a => a.TenantId == ec.TenantId && a.LegalEntityId == ec.EntityId
                && a.Status == AssetStatus.Active
                && (locationId == null || a.LocationId == locationId))
            .OrderBy(a => a.Id).ToList();

    public void SetAssetCost(object asset, decimal cost) => Set(asset, nameof(FixedAsset.Cost), cost);

    public int Save() => db.SaveChanges();

    private void Set<T>(object entity, string name, T value) => db.Entry(entity).Property(name).CurrentValue = value;
}
