using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// ASSETS-deep P7 — preventive maintenance plans (040). Plan ADMINISTRATION is assets:write;
// generation (which creates work orders) is swo:write — plan admin and work-order close are
// separate permissions (040 security). Emission rides the FROZEN MF7 contract via the
// maintenance service; this controller never touches MFG tables.
[ApiController]
[Route("api/v1/pm-plans")]
public sealed class PmPlansController(IPmPlanService plans) : ControllerBase
{
    [HttpGet]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:read")) return Envelope.Fail("FORBIDDEN", "assets:read permission required.", 403);
        return Envelope.Ok<object>(plans.List());
    }

    [HttpPost]
    public IResult Create(CreatePmPlanRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        // the permission gate runs BEFORE validation — an unauthorized caller gets 403
        // regardless of body shape, never validation detail
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var err = Guards.Check(request.ResourceCode, "ResourceCode") ?? Guards.Check(request.Title, "Title");
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var (data, code, message) = plans.Create(u, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // AC3: a revision never rewrites already-created work orders (generations snapshot versions)
    [HttpPost("{id}/revisions")]
    public IResult Revise(string id, RevisePmPlanRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = plans.Revise(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/generations")]
    public IResult Generate(string id, GeneratePmRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("swo:write")) return (Envelope.FailBody("FORBIDDEN", "swo:write permission required."), 403);
        var (data, existing, code, message) = plans.Generate(u, id, request);
        // flagged-for-review rows are NOT a new generation → 200; a fresh cycle → 201
        return code is null ? (Envelope.OkBody(data!), existing ? 200 : 201)
            : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });
}
