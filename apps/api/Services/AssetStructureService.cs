using Erp.Api.Data;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;

namespace Erp.Api.Services;

// ERP-ASSETS-045/054 — component structure and the maintenance timeline.
//
// 045: parent/component links over register assets. The rollup reconciles as
// parent + Σ ACTIVE component values (the configured aggregation policy, named in the
// response — retired components drop out). Cycles and self-parents are rejected; links are
// never deleted, so replacement history survives. Component replacement retires the old
// component through the LANDED disposal flow (its own maker-checker + write-off journal),
// which touches only the component — the parent survives.
//
// 054: the timeline is a read-projection over asset events plus the MF7 maintenance feed rows
// (read-only — the feed contract is MFG-owned). A repair link classifies EXPENSE unless an
// authorized (approved) capitalization event references it (054 AC2); un-linking stamps a
// dated correction on the row and never deletes it (054 AC3).
public sealed class AssetStructureService(
    IAssetDeepRepository deep, IAssetsRepository assets, INumberSeries numbers,
    IAuditRepository audit, EntityContext ec) : IAssetStructureService
{
    public (object? data, string? code, string? message) AddComponent(
        CurrentUser user, string parentAssetId, AddComponentRequest request)
    {
        var parent = assets.FindAsset(parentAssetId);
        if (parent is null) return (null, "ASSET_NOT_FOUND", "Fixed asset not found.");
        var component = assets.FindAsset(request.ComponentAssetId);
        if (component is null) return (null, "ASSET_NOT_FOUND", $"Component asset '{request.ComponentAssetId}' not found.");
        if (request.ComponentAssetId == parentAssetId)
            return (null, "VALIDATION_ERROR", "An asset cannot be its own component (045 AC3).");
        if (component.Status == AssetStatus.Disposed)
            return (null, "VALIDATION_ERROR", "A disposed asset cannot be attached as a component.");
        if (deep.FindComponent(parentAssetId, request.ComponentAssetId) is not null)
            return (null, "VALIDATION_ERROR", "This parent/component link already exists.");
        if (WalksUpTo(parentAssetId, request.ComponentAssetId))
            return (null, "VALIDATION_ERROR",
                $"Linking {request.ComponentAssetId} under {parentAssetId} would create a hierarchy cycle (045 AC3).");

        var link = new AssetComponent(numbers.Next("acm"), ec.TenantId, ec.EntityId,
            parentAssetId, request.ComponentAssetId, user.Id, DateTimeOffset.UtcNow);
        deep.AddComponent(link);
        audit.Log(user, "create", "asset_component", link.Id,
            $"Component {request.ComponentAssetId} attached to parent {parentAssetId}");
        deep.Save();
        return (new { link = ProjComponentLink(link), rollup = Rollup(parentAssetId) }, null, null);
    }

    public object Components(string parentAssetId) => new
    {
        parentAssetId,
        rollup = Rollup(parentAssetId),
        aggregationPolicy = "parent + active (non-disposed) components",
        components = deep.ComponentsFor(parentAssetId).Select(c => new
        {
            linkId = c.Id,
            assetId = c.ComponentAssetId,
            asset = assets.FindAsset(c.ComponentAssetId) is { } a
                ? new { a.Id, a.Tag, a.Name, a.Cost, bookValue = a.Cost - a.AccumulatedDepreciation, a.Status }
                : null,
        }).ToList(),
    };

    // 045 AC3 cycle guard: adding child C under parent P closes a cycle iff C is already an
    // ANCESTOR of P — walk UP from P through the links where it is the child looking for C
    private bool WalksUpTo(string startId, string targetId)
    {
        var current = startId;
        for (var depth = 0; depth < 32; depth++)
        {
            var parents = deep.LinksTo(current).Select(l => l.ParentAssetId).ToList();
            if (parents.Contains(targetId)) return true;
            if (parents.Count == 0) return false;
            current = parents[0]; // single-parent structure (045 — one hierarchy, no DAGs)
        }
        return false;
    }

    private object Rollup(string parentAssetId)
    {
        var parent = assets.FindAsset(parentAssetId);
        var active = deep.ComponentsFor(parentAssetId)
            .Select(c => assets.FindAsset(c.ComponentAssetId))
            .Where(a => a is { Status: not AssetStatus.Disposed })
            .ToList();
        var cost = (parent?.Cost ?? 0m) + active.Sum(a => a!.Cost);
        var bookValue = cost - active.Sum(a => a!.AccumulatedDepreciation)
            - (parent?.AccumulatedDepreciation ?? 0m);
        return new { cost, bookValue, componentCount = active.Count };
    }

    // ---- maintenance timeline (054) -------------------------------------------------

    public (object? data, string? code, string? message) Timeline(string assetId)
    {
        if (assets.FindAsset(assetId) is null) return (null, "ASSET_NOT_FOUND", "Fixed asset not found.");
        var approvedEvents = assets.EventsFor(assetId).Where(e => e.EventType == "capitalize" && e.JournalId != "")
            .Select(e => e.Id).ToHashSet();
        return (new
        {
            assetId,
            events = assets.EventsFor(assetId).Select(ProjEvent).ToList(),
            // AC1: the read-projection over the MF7 feed rows for this asset
            maintenance = deep.MaintenanceFor(assetId)
                .OrderByDescending(m => m.WindowStart)
                .Select(m => (object)new
                {
                    m.Id, m.SourceEventId, m.Revision, m.ResourceCode, m.WindowStart, m.WindowEnd,
                    status = m.Status.ToString(), m.Reason,
                })
                .ToList(),
            links = deep.TimelineLinksFor(assetId)
                .Select(l => ProjLinkWithClassification(l, approvedEvents)).ToList(),
        }, null, null);
    }

    public (object? data, string? code, string? message) AddTimelineLink(
        CurrentUser user, string assetId, CreateTimelineLinkRequest request)
    {
        if (assets.FindAsset(assetId) is null) return (null, "ASSET_NOT_FOUND", "Fixed asset not found.");
        var feed = deep.FindMaintenanceEvent(request.SourceId);
        if (feed is null || feed.AssetId != assetId)
            return (null, "MAINTENANCE_EVENT_NOT_FOUND",
                $"Maintenance feed row '{request.SourceId}' not found for this asset (054 — links reference the MF7 feed by id).");
        if (request.Treatment is not ("Repair" or "Capitalize"))
            return (null, "VALIDATION_ERROR", "Treatment must be 'Repair' or 'Capitalize'.");
        if (request.Treatment == "Capitalize")
        {
            if (string.IsNullOrWhiteSpace(request.CapitalizationEventId))
                return (null, "VALIDATION_ERROR",
                    "A Capitalize link must reference its capitalization event (054 AC2 — the reference is the authorization).");
            var evt = assets.FindEvent(request.CapitalizationEventId);
            if (evt is null || evt.EventType != "capitalize" || evt.AssetId != assetId || evt.JournalId == "")
                return (null, "VALIDATION_ERROR",
                    "Only an APPROVED capitalization event on this asset can authorize a Capitalize link (054 AC2 — repairs stay expense otherwise).");
        }
        else if (!string.IsNullOrWhiteSpace(request.CapitalizationEventId))
        {
            return (null, "VALIDATION_ERROR", "A Repair link cannot carry a capitalization reference.");
        }

        var link = new AssetTimelineLink(numbers.Next("atl"), ec.TenantId, ec.EntityId, assetId,
            request.SourceId,
            request.Treatment == "Capitalize" ? TimelineLinkTreatment.Capitalize : TimelineLinkTreatment.Repair,
            request.Treatment == "Capitalize" ? request.CapitalizationEventId : null,
            request.Reason, null, null, null, user.Id, DateTimeOffset.UtcNow);
        deep.AddTimelineLink(link);
        audit.Log(user, "create", "asset_timeline_link", link.Id,
            $"Maintenance feed row {request.SourceId} linked to {assetId} as {request.Treatment}");
        deep.Save();
        return (new { link = ProjLink(link) }, null, null);
    }

    // 054 AC3: removing a link is a dated correction — the prior link row is preserved
    public (object? data, string? code, string? message) UnlinkTimelineLink(
        CurrentUser user, string assetId, string linkId, UnlinkTimelineLinkRequest request)
    {
        if (assets.FindAsset(assetId) is null) return (null, "ASSET_NOT_FOUND", "Fixed asset not found.");
        var link = deep.FindTimelineLink(linkId);
        if (link is null || link.AssetId != assetId)
            return (null, "TIMELINE_LINK_NOT_FOUND", "Timeline link not found.");
        if (link.UnlinkedAt is not null)
            return (null, "ASSET_STATE_ERROR", $"Link {linkId} was already unlinked.");
        deep.SetTimelineLinkUnlinked(link, user.Id, DateTimeOffset.UtcNow, request.Reason);
        audit.Log(user, "unlink", "asset_timeline_link", linkId,
            $"Dated correction: link {linkId} unlinked by {user.Email}: {request.Reason}");
        deep.Save();
        return (new { link = ProjLink(link) }, null, null);
    }

    private static object ProjLinkWithClassification(AssetTimelineLink l, HashSet<string> approvedEvents)
    {
        var authorized = l.Treatment == TimelineLinkTreatment.Capitalize
            && l.CapitalizationEventId is not null && approvedEvents.Contains(l.CapitalizationEventId);
        var classification = authorized && l.UnlinkedAt is null ? "capitalized" : "expense";
        return new
        {
            l.Id, l.MaintenanceEventId, treatment = l.Treatment.ToString(), l.CapitalizationEventId,
            l.Reason, l.UnlinkedAt, l.UnlinkedBy, l.UnlinkReason, classification, l.CreatedBy, l.CreatedAt,
        };
    }

    private static object ProjComponentLink(AssetComponent l) => new
    {
        l.Id, l.ParentAssetId, l.ComponentAssetId, l.CreatedBy, l.CreatedAt,
    };

    private static object ProjLink(AssetTimelineLink l) => new
    {
        l.Id, l.AssetId, l.MaintenanceEventId, treatment = l.Treatment.ToString(),
        l.CapitalizationEventId, l.Reason, l.UnlinkedAt, l.UnlinkedBy, l.UnlinkReason, l.CreatedBy, l.CreatedAt,
    };

    private static object ProjEvent(AssetEvent e) => new
    {
        e.Id, e.AssetId, eventType = e.EventType, e.Amount, e.JournalId,
        state = e.JournalId == "" ? "Pending" : "Posted", actorId = e.ActorId, e.At,
    };
}
