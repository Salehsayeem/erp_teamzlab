using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// ERP-ASSETS-059 — register-vs-GL reconciliation: prepare (assets:write), report (assets:read),
// final sign-off (assets:approve, preparer ≠ reviewer; blocked while the GL period is open or
// the variance is non-zero — the gates live in the service).
[ApiController]
[Route("api/v1/asset-register-reconciliations")]
public sealed class AssetRegisterReconciliationsController(IAssetRegisterReconService recons) : ControllerBase
{
    [HttpPost]
    public IResult Prepare(CreateRegisterReconciliationRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var err = Guards.Check(request.PeriodId, "PeriodId");
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = recons.Prepare(u, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpGet("{reconciliationId}")]
    public IResult Report(string reconciliationId)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:read")) return Envelope.Fail("FORBIDDEN", "assets:read permission required.", 403);
        var (data, code, message) = recons.Report(reconciliationId);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    [HttpPost("{reconciliationId}/sign-offs")]
    public IResult SignOff(string reconciliationId)
    {
        var (data, code, message) = recons.SignOff(CurrentUser.From(HttpContext), reconciliationId);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }
}
