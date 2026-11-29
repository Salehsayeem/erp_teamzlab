using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// FINANCE-deep P4 net-new controllers (brief §5 partition): GL reconciliation (018) and
// recurring journal templates (012). Reads and writes gate on the phase's owning permission
// (gl:write / journals:*) — 018 evidence is R-FIN-only (it feeds the 063 close gate), while the
// recurring maker surface rides journals:write and its approval stays journals:approve.
// House envelope + Idem on POSTs.

[ApiController]
[Route("api/v1/gl-reconciliations")]
public sealed class GlReconciliationsController(IGlReconciliationService recon) : ControllerBase
{
    [HttpGet]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        return u.Has("gl:write")
            ? Envelope.Ok<object>(recon.List())
            : Envelope.Fail("FORBIDDEN", "gl:write permission required.", 403);
    }

    [HttpGet("{id}")]
    public IResult Get(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("gl:write")) return Envelope.Fail("FORBIDDEN", "gl:write permission required.", 403);
        var (batch, code, error) = recon.Get(id);
        return code is null ? Envelope.Ok<object>(batch!) : Envelope.Fail(code, error!, ErrorStatus.StatusFor(code));
    }

    [HttpPost]
    public IResult Create(CreateGlReconciliationRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("gl:write")) return (Envelope.FailBody("FORBIDDEN", "gl:write permission required."), 403);
        var (batch, code, error) = recon.Create(u, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(batch!), 201);
    });

    // 018 AC2: blocked on mismatch → the line-level exception report rides the error envelope
    [HttpPost("{id}/mark-reconciled")]
    public IResult MarkReconciled(string id) => Idem.Wrap(HttpContext, payload: null, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("gl:write")) return (Envelope.FailBody("FORBIDDEN", "gl:write permission required."), 403);
        var (batch, code, error, items) = recon.MarkReconciled(u, id);
        if (code is null) return (Envelope.OkBody(batch!), 200);
        return items is not null
            ? (Envelope.FailBodyItems(code, error!, items), ErrorStatus.StatusFor(code))
            : (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code));
    });
}

[ApiController]
[Route("api/v1/recurring-journal-templates")]
public sealed class RecurringJournalTemplatesController(IRecurringJournalService recurring) : ControllerBase
{
    [HttpGet]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        return u.Has("journals:write")
            ? Envelope.Ok<object>(recurring.List())
            : Envelope.Fail("FORBIDDEN", "journals:write permission required.", 403);
    }

    [HttpPost]
    public IResult Create(CreateRecurringTemplateRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("journals:write")) return (Envelope.FailBody("FORBIDDEN", "journals:write permission required."), 403);
        var (template, code, error) = recurring.Create(u, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(template!), 201);
    });

    // 012: activation is maker-checked — journals:approve, approver ≠ preparer
    [HttpPost("{id}/approvals")]
    public IResult Approve(string id) => Idem.Wrap(HttpContext, payload: null, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("journals:approve")) return (Envelope.FailBody("FORBIDDEN", "journals:approve permission required."), 403);
        var (template, code, error) = recurring.Approve(u, id);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(template!), 200);
    });

    [HttpGet("{id}/generations")]
    public IResult Generations(string id)
    {
        var u = CurrentUser.From(HttpContext);
        return u.Has("journals:write")
            ? Envelope.Ok<object>(recurring.Generations(id))
            : Envelope.Fail("FORBIDDEN", "journals:write permission required.", 403);
    }

    // 012 AC1/AC2 + edge: one draft per eligible period, revision recorded, closed-period held
    [HttpPost("{id}/generations")]
    public IResult Generate(string id, GenerateRecurringRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("journals:write")) return (Envelope.FailBody("FORBIDDEN", "journals:write permission required."), 403);
        var (result, code, error) = recurring.Generate(u, id, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(result!), 201);
    });
}
