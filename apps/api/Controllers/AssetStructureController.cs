using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// Component structure (ERP-ASSETS-045) and the maintenance timeline (054) — additive subroutes
// beside the landed AssetsController. Component replacement itself rides the LANDED disposal
// flow on the component asset (its maker-checker + write-off journal), so only link management
// lives here. Reads gate on assets:read, writes on assets:write.
[ApiController]
[Route("api/v1/assets/{id}")]
public sealed class AssetStructureController(IAssetStructureService structure) : ControllerBase
{
    [HttpPost("components")]
    public IResult AddComponent(string id, AddComponentRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var err = Guards.Check(request.ComponentAssetId, "ComponentAssetId");
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = structure.AddComponent(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpGet("components")]
    public IResult Components(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:read")) return Envelope.Fail("FORBIDDEN", "assets:read permission required.", 403);
        return Envelope.Ok<object>(structure.Components(id));
    }

    [HttpGet("timeline")]
    public IResult Timeline(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:read")) return Envelope.Fail("FORBIDDEN", "assets:read permission required.", 403);
        var (data, code, message) = structure.Timeline(id);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    [HttpPost("timeline-links")]
    public IResult AddTimelineLink(string id, CreateTimelineLinkRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var err = Guards.Check(request.SourceId, "SourceId") ?? Guards.Check(request.Treatment, "Treatment", 20);
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = structure.AddTimelineLink(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("timeline-links/{linkId}/unlinks")]
    public IResult UnlinkTimelineLink(string id, string linkId, UnlinkTimelineLinkRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var err = Guards.Check(request.Reason, "Reason");
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = structure.UnlinkTimelineLink(u, id, linkId, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });
}
