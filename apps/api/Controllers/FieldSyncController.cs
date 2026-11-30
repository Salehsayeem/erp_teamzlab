using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// ASSETS-deep P7 — offline field-service synchronization (036). The PERMISSION check lives in
// the service (server-side reauthorization on sync — AC3) so an expired/absent right returns
// the actionable SYNC_PERMISSION_EXPIRED envelope, not a generic gate rejection.
[ApiController]
[Route("api/v1/field-sync")]
public sealed class FieldSyncController(IFieldSyncService sync) : ControllerBase
{
    [HttpPost("batches")]
    public IResult Upload(CreateFieldSyncBatchRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var (data, code, message) = sync.UploadBatch(CurrentUser.From(HttpContext), request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // sync/conflict worklist read for the later field screen
    [HttpGet("batches")]
    public IResult Batches()
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("swo:write")) return Envelope.Fail("FORBIDDEN", "swo:write permission required.", 403);
        return Envelope.Ok<object>(sync.Batches());
    }
}
