using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// ASSETS-deep P5 (brief §5 partition): project billing & revenue handoff. Q-A3: preparation
// only — no invoice document, no journal. Preparation writes gate on the landed pmb:write
// permission; approval-class endpoints gate on projects:approve (maker-checked inside the
// service); reads gate on projects:read.
[ApiController]
[Route("api/v1/projects")]
public sealed class ProjectBillingController(IProjectBillingService billing) : ControllerBase
{
    // ---- 015: milestones -------------------------------------------------------------------

    [HttpGet("{id}/milestones")]
    public IResult ListMilestones(string id) => GateRead(billing.ListMilestones(id));

    [HttpPost("{id}/milestones")]
    public IResult CreateMilestone(string id, CreateMilestoneRequest request) => Idem.Wrap(HttpContext, () =>
        GateWrite(billing.CreateMilestone(CurrentUser.From(HttpContext), id, request)));

    [HttpPost("{id}/milestones/{milestoneId}/evidence")]
    public IResult RecordEvidence(string id, string milestoneId, MilestoneEvidenceRequest request) =>
        Idem.Wrap(HttpContext, () => GateModify(billing.RecordEvidence(CurrentUser.From(HttpContext), id, milestoneId, request)));

    [HttpPost("{id}/milestones/{milestoneId}/evidence/revocations")]
    public IResult RevokeEvidence(string id, string milestoneId, RevokeMilestoneEvidenceRequest request) =>
        Idem.Wrap(HttpContext, () => GateApprove(billing.RevokeEvidence(CurrentUser.From(HttpContext), id, milestoneId, request)));

    [HttpPost("{id}/milestones/{milestoneId}/approvals")]
    public IResult ApproveMilestone(string id, string milestoneId) => Idem.Wrap(HttpContext, () =>
        GateApprove(billing.ApproveMilestone(CurrentUser.From(HttpContext), id, milestoneId)));

    [HttpPost("{id}/milestones/{milestoneId}/billing-requests")]
    public IResult CreateBillingRequest(string id, string milestoneId) => Idem.Wrap(HttpContext, () =>
        GateWrite(billing.CreateBillingRequest(CurrentUser.From(HttpContext), id, milestoneId)));

    // ---- 016: rate cards + T&M runs ---------------------------------------------------------

    [HttpGet("{id}/rate-cards")]
    public IResult ListRateCards(string id) => GateRead(billing.ListRateCards(id));

    [HttpPost("{id}/rate-cards")]
    public IResult CreateRateCard(string id, CreateRateCardRequest request) => Idem.Wrap(HttpContext, () =>
        GateWrite(billing.CreateRateCard(CurrentUser.From(HttpContext), id, request)));

    [HttpGet("{id}/tm-billing-runs")]
    public IResult ListRuns(string id) => GateRead(billing.ListTmBillingRuns(id));

    [HttpPost("{id}/tm-billing-runs")]
    public IResult CreateRun(string id, CreateTmBillingRunRequest request) => Idem.Wrap(HttpContext, () =>
        GateWrite(billing.CreateTmBillingRun(CurrentUser.From(HttpContext), id, request)));

    // ---- 017: revrec exports -----------------------------------------------------------------

    [HttpGet("{id}/revrec-exports/{batchId}")]
    public IResult GetBatch(string id, string batchId)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:read")) return Envelope.Fail("FORBIDDEN", "projects:read permission required.", 403);
        var (data, code, message) = billing.GetRevrecExport(id, batchId);
        return data is null
            ? Envelope.From(Envelope.FailBody(code!, message!), ErrorStatus.StatusFor(code!))
            : Envelope.Ok<object>(data);
    }

    [HttpPost("{id}/revrec-exports")]
    public IResult CreateBatch(string id, CreateRevrecExportRequest request) => Idem.Wrap(HttpContext, () =>
        GateWriteReplay(billing.CreateRevrecExport(CurrentUser.From(HttpContext), id, request)));

    // ---- 020: currency conversions + basis report ---------------------------------------------

    [HttpGet("{id}/currency-conversions")]
    public IResult ListConversions(string id) => GateRead(billing.ListConversions(id));

    [HttpPost("{id}/currency-conversions")]
    public IResult CreateConversion(string id, CreateCurrencyConversionRequest request) => Idem.Wrap(HttpContext, () =>
        GateWrite(billing.CreateConversion(CurrentUser.From(HttpContext), id, request)));

    [HttpPost("{id}/currency-conversions/{conversionId}/revaluations")]
    public IResult Revalue(string id, string conversionId, RevalueCurrencyConversionRequest request) =>
        Idem.Wrap(HttpContext, () => GateWrite(billing.RevalueConversion(CurrentUser.From(HttpContext), id, conversionId, request)));

    [HttpGet("{id}/currency-basis-report")]
    public IResult BasisReport(string id, [FromQuery] string basis)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:read")) return Envelope.Fail("FORBIDDEN", "projects:read permission required.", 403);
        if (string.IsNullOrWhiteSpace(basis))
            return Envelope.Fail("VALIDATION_ERROR", "The basis query parameter is required.", 400);
        return Envelope.Ok<object>(billing.BasisReport(id, basis));
    }

    // ---- gate shims: one permission check + one envelope mapping per class ---------------------

    private IResult GateRead(object data)
    {
        var u = CurrentUser.From(HttpContext);
        return u.Has("projects:read")
            ? Envelope.Ok<object>(data)
            : Envelope.Fail("FORBIDDEN", "projects:read permission required.", 403);
    }

    private (object body, int status) GateWrite((object? data, string? code, string? message) r) => GatePerm("pmb:write", r, created: true);
    private (object body, int status) GateModify((object? data, string? code, string? message) r) => GatePerm("pmb:write", r, created: false);
    private (object body, int status) GateApprove((object? data, string? code, string? message) r) => GatePerm("projects:approve", r, created: false);

    private (object body, int status) GateWriteReplay((object? data, string? code, string? message, bool replay) r) =>
        GatePerm("pmb:write", (r.data, r.code, r.message), created: !r.replay);

    private (object body, int status) GatePerm(string permission, (object? data, string? code, string? message) r, bool created)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has(permission)) return (Envelope.FailBody("FORBIDDEN", $"{permission} permission required."), 403);
        return r.data is null
            ? (Envelope.FailBody(r.code!, r.message!), ErrorStatus.StatusFor(r.code!))
            : (Envelope.OkBody(r.data), created ? 201 : 200);
    }
}
