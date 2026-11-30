using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// ASSETS-deep P3 event surface (ERP-ASSETS-051/053/055/056/057/058) — additive subroutes beside
// the landed AssetsController: as-of custody history, book revaluations with approvals, and the
// lease/insurance fact reads. Writes gate on assets:write, approvals on assets:approve,
// reads on assets:read (maker-checker inside the services).
[ApiController]
[Route("api/v1/assets/{id}")]
public sealed class AssetEventsDeepController(IAssetEventsDeepService events) : ControllerBase
{
    // 051 AC3: the as-of custodian/location report — a missing or unparseable date is a 400
    [HttpGet("custody-as-of")]
    public IResult CustodyAsOf(string id, [FromQuery] string? date)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:read")) return Envelope.Fail("FORBIDDEN", "assets:read permission required.", 403);
        if (!DateOnly.TryParse(date, out var asOf))
            return Envelope.Fail("VALIDATION_ERROR", "A date (yyyy-MM-dd) is required for the as-of custody report.", 400);
        var (data, code, message) = events.CustodyAsOf(id, asOf);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    // 053: book revaluation proposal (evidence-gated, preview carried)
    [HttpPost("revaluations")]
    public IResult ProposeRevaluation(string id, ProposeRevaluationRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var err = Guards.Check(request.EvidenceRef, "EvidenceRef") ?? Guards.Check(request.Reason, "Reason")
            ?? (request.AdjustmentAmount == 0 ? "AdjustmentAmount must be non-zero." : null);
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = events.ProposeRevaluation(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpGet("revaluations")]
    public IResult ListRevaluations(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:read")) return Envelope.Fail("FORBIDDEN", "assets:read permission required.", 403);
        return Envelope.Ok<object>(events.ListRevaluations(id));
    }

    [HttpPost("revaluations/{revaluationId}/approvals")]
    public IResult ApproveRevaluation(string id, string revaluationId)
    {
        var (data, code, message) = events.ApproveRevaluation(CurrentUser.From(HttpContext), id, revaluationId);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    // 057 AC1: ownership/lease status + contract reference on the asset record
    [HttpGet("lease")]
    public IResult LeaseFacts(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:read")) return Envelope.Fail("FORBIDDEN", "assets:read permission required.", 403);
        var (data, code, message) = events.LeaseFacts(id);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    // 058: insurance value + carrying value as DISTINCT labeled measures, expiry flags, history
    [HttpGet("insurance")]
    public IResult InsuranceReport(string id, [FromQuery] int noticeWindowDays = 30)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:read")) return Envelope.Fail("FORBIDDEN", "assets:read permission required.", 403);
        var (data, code, message) = events.InsuranceReport(id, noticeWindowDays);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }
}

// 057 AC2: lease schedule import — validates contract/asset/book/effective date/source version;
// refuses derived lease measurement outright (057 AC3).
[ApiController]
[Route("api/v1/asset-leases")]
public sealed class AssetLeasesController(IAssetEventsDeepService events) : ControllerBase
{
    [HttpPost]
    public IResult Create(CreateAssetLeaseRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var err = Guards.Check(request.AssetId, "AssetId") ?? Guards.Check(request.ContractRef, "ContractRef")
            ?? Guards.Check(request.SourceVersion, "SourceVersion", 60);
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = events.CreateLease(u, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });
}

// 058: insurance policy versions — append-only effective-dated facts, never book value inputs.
[ApiController]
[Route("api/v1/asset-insurance-policies")]
public sealed class AssetInsurancePoliciesController(IAssetEventsDeepService events) : ControllerBase
{
    [HttpPost]
    public IResult Create(CreateInsurancePolicyRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var err = Guards.Check(request.AssetId, "AssetId") ?? Guards.Check(request.PolicyNumber, "PolicyNumber")
            ?? Guards.Check(request.Provider, "Provider", 120) ?? Guards.CheckPositive(request.InsuredValue, "InsuredValue");
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = events.CreateInsurancePolicy(u, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });
}

// 056: external disposal handoffs — acknowledged by external transaction id, replay-safe,
// with the visible exception queue and the later-receipt link.
[ApiController]
[Route("api/v1/asset-disposal-handoffs")]
public sealed class AssetDisposalHandoffsController(IAssetEventsDeepService events) : ControllerBase
{
    [HttpGet]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:read")) return Envelope.Fail("FORBIDDEN", "assets:read permission required.", 403);
        return Envelope.Ok<object>(events.ListHandoffs());
    }

    [HttpPost]
    public IResult Create(CreateDisposalHandoffRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, replayed, code, message) = events.CreateHandoff(u, request);
        if (code is not null) return (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
        return (Envelope.OkBody(data!), replayed ? 200 : 201); // replay answers 200 with the SAME handoff
    });

    // 056 AC2: rejected candidates stay visible
    [HttpGet("exceptions")]
    public IResult Exceptions()
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:read")) return Envelope.Fail("FORBIDDEN", "assets:read permission required.", 403);
        return Envelope.Ok<object>(events.ExceptionQueue());
    }

    // 056 edge: the later receipt links to the existing disposal — never a repost
    [HttpPost("{handoffId}/receipts")]
    public IResult LinkReceipt(string handoffId, LinkHandoffReceiptRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var err = Guards.Check(request.ReceiptRef, "ReceiptRef");
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = events.LinkReceipt(u, handoffId, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });
}
