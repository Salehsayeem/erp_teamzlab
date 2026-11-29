using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// Physical verification campaigns (ERP-ASSETS-052): snapshot population + scans (write) with
// reconciliation proposals (write) approved maker-checked by assets:approve holders — the
// approval ratifies the proposals and never silently overwrites the register.
[ApiController]
[Route("api/v1/asset-count-campaigns")]
public sealed class AssetCountCampaignsController(IAssetCountService counts) : ControllerBase
{
    [HttpGet]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:read")) return Envelope.Fail("FORBIDDEN", "assets:read permission required.", 403);
        return Envelope.Ok<object>(counts.ListCampaigns());
    }

    [HttpGet("{id}")]
    public IResult Get(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:read")) return Envelope.Fail("FORBIDDEN", "assets:read permission required.", 403);
        var (data, code, message) = counts.Campaign(id);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    [HttpPost]
    public IResult Create(CreateCountCampaignRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var err = Guards.Check(request.Name, "Name")
            ?? (request.SnapshotDate == default ? "SnapshotDate is required." : null);
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = counts.CreateCampaign(u, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/scans")]
    public IResult Scan(string id, RecordCountScanRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var err = Guards.Check(request.AssetId, "AssetId");
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, duplicate, code, message) = counts.Scan(u, id, request);
        // a duplicate scan is a FLAG, not an error (052 AC2) — 200 with duplicate=true
        return code is null ? (Envelope.OkBody(data!), duplicate ? 200 : 201)
            : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/reconciliations")]
    public IResult Reconcile(string id) => Idem.Wrap(HttpContext, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = counts.Reconcile(u, id);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/reconciliations/approvals")]
    public IResult ApproveReconciliation(string id) => Idem.Wrap(HttpContext, () =>
    {
        var (data, code, message) = counts.ApproveReconciliation(CurrentUser.From(HttpContext), id);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });
}
