using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// ASSETS-deep P6 — work orders (029) + technician dispatch (030). Creation is swo:write;
// completion (closure) is swo:approve — creation and closure rights are separately granted
// (029 security), so the maker-only role can draft but never close. Dispatch runs on swo:write.
// ASSETS-deep P7 extends ADDITIVELY: the technician loop — parts (031: reservations on
// swo:write; issues/returns on swo:approve — the approve-class field role posts stock moves),
// labor/expense capture + approvals (032), charge-candidate preparation (038,
// pmb:write) and acceptance evidence (039). 035 notification endpoints live in
// ServiceNotificationsController at the bottom of this file.
[ApiController]
[Route("api/v1/work-orders")]
public sealed class WorkOrdersController(IWorkOrderService workOrders, IFieldOpsService ops) : ControllerBase
{
    [HttpPost]
    public IResult Create(CreateWorkOrderRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var err = Guards.Check(request.CaseId, "CaseId") ?? Guards.Check(request.SourceLink, "SourceLink")
            ?? Guards.Check(request.Title, "Title");
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("swo:write")) return (Envelope.FailBody("FORBIDDEN", "swo:write permission required."), 403);
        var (data, existing, code, message) = workOrders.Create(u, request);
        // conversion retry returns the EXISTING work order — 200, never a second row (029 edge)
        return code is null ? (Envelope.OkBody(data!), existing ? 200 : 201)
            : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpGet]
    public IResult List([FromQuery] string? caseId)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:read")) return Envelope.Fail("FORBIDDEN", "cases:read permission required.", 403);
        return Envelope.Ok<object>(workOrders.ListForCase(caseId ?? ""));
    }

    [HttpPost("{id}/completions")]
    public IResult Complete(string id, CompleteWorkOrderRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        // closure right ≠ creation right (029): completion needs swo:approve
        if (!u.Has("swo:approve")) return (Envelope.FailBody("FORBIDDEN", "swo:approve permission required."), 403);
        var (data, code, message) = workOrders.Complete(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // --- P7 technician loop (additive subroutes only) ---------------------------------

    [HttpPost("{id}/part-reservations")]
    public IResult ReservePart(string id, CreatePartReservationRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("swo:write")) return (Envelope.FailBody("FORBIDDEN", "swo:write permission required."), 403);
        var (data, code, message) = ops.ReservePart(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpGet("{id}/part-reservations")]
    public IResult PartReservations(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("swo:write")) return Envelope.Fail("FORBIDDEN", "swo:write permission required.", 403);
        return Envelope.Ok<object>(ops.PartTxsFor(id, "reservations"));
    }

    [HttpGet("{id}/part-issues")]
    public IResult PartIssues(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("swo:write")) return Envelope.Fail("FORBIDDEN", "swo:write permission required.", 403);
        return Envelope.Ok<object>(ops.PartTxsFor(id, "issues"));
    }

    // 031 security RULING: issues/returns MOVE stock, so they sit above the maker role — the
    // approve-class field right (swo:approve) is the stock-posting authority; the seeded role
    // columns carry no inventory:write and this migration ships no seed operations
    [HttpPost("{id}/part-issues")]
    public IResult IssuePart(string id, CreatePartIssueRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("swo:approve")) return (Envelope.FailBody("FORBIDDEN", "swo:approve permission required to post stock moves."), 403);
        var (data, code, message) = ops.IssuePart(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/part-returns")]
    public IResult ReturnPart(string id, CreatePartReturnRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("swo:approve")) return (Envelope.FailBody("FORBIDDEN", "swo:approve permission required to post stock moves."), 403);
        var (data, code, message) = ops.ReturnPart(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/labor")]
    public IResult SubmitLabor(string id, CreateLaborLineRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("swo:write")) return (Envelope.FailBody("FORBIDDEN", "swo:write permission required."), 403);
        var (data, code, message) = ops.SubmitLabor(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/labor/{lineId}/approvals")]
    public IResult ApproveLabor(string id, string lineId, ApproveLaborLineRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("swo:approve")) return (Envelope.FailBody("FORBIDDEN", "swo:approve permission required."), 403);
        var (data, code, message) = ops.ApproveLabor(u, id, lineId, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/expenses")]
    public IResult SubmitExpense(string id, CreateExpenseLineRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("swo:write")) return (Envelope.FailBody("FORBIDDEN", "swo:write permission required."), 403);
        var (data, code, message) = ops.SubmitExpense(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/expenses/{lineId}/approvals")]
    public IResult ApproveExpense(string id, string lineId, ApproveExpenseLineRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("swo:approve")) return (Envelope.FailBody("FORBIDDEN", "swo:approve permission required."), 403);
        var (data, code, message) = ops.ApproveExpense(u, id, lineId, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // 038: billing PREPARATION only (Q-A3) — the invoice document stays FINANCE/SALES-owned.
    // Replay RULING: duplicate processing is answered BY THE SERVICE (unique (wo, type, entry)
    // candidates; create 201, identical replay 200 with existing=true) — deliberately not
    // Idem.Wrap, whose verbatim stored replay would mask the service-level dedupe the card
    // demands (and unlike work orders, which ARE Idem.Wrap-wrapped for the payload hash).
    [HttpPost("{id}/charge-candidates")]
    public IResult CreateChargeCandidates(string id, CreateChargeCandidatesRequest request)
    {
        var err = Guards.Check(request.RateRuleId, "RateRuleId");
        if (err is not null) return Envelope.Fail("VALIDATION_ERROR", err, 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("pmb:write")) return Envelope.Fail("FORBIDDEN", "pmb:write permission required.", 403);
        var (data, existing, code, message) = ops.CreateChargeCandidates(u, id, request);
        return code is null ? Envelope.From(Envelope.OkBody(data!), existing ? 200 : 201)
            : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    [HttpGet("{id}/charge-candidates")]
    public IResult ChargeCandidates(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("pmb:write")) return Envelope.Fail("FORBIDDEN", "pmb:write permission required.", 403);
        return Envelope.Ok<object>(ops.ChargeCandidatesFor(id));
    }

    // 039: acceptance evidence — the closure gate consumes it server-side
    [HttpPost("{id}/acceptance-evidence")]
    public IResult AddAcceptanceEvidence(string id, CreateAcceptanceEvidenceRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("swo:write")) return (Envelope.FailBody("FORBIDDEN", "swo:write permission required."), 403);
        var (data, code, message) = ops.AddAcceptanceEvidence(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // 066 minimal: checksum + authorization-checked read — no binary storage
    [HttpGet("{id}/acceptance-evidence/{evidenceId}")]
    public IResult AcceptanceEvidence(string id, string evidenceId)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:read")) return Envelope.Fail("FORBIDDEN", "cases:read permission required.", 403);
        var (data, code, message) = ops.EvidenceDetail(id, evidenceId);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }
}

// 035: customer notification preferences + configured-event sends. Every send stores the full
// provenance set (template version/recipient/language/event/result/correlation id); the
// delivery/retry LOOP lives here — escalation EMISSION stays with P6's escalation machinery.
[ApiController]
[Route("api/v1/service-notifications")]
public sealed class ServiceNotificationsController(IFieldOpsService ops) : ControllerBase
{
    [HttpPost("preferences")]
    public IResult UpsertPreference(UpsertNotificationPreferenceRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:write")) return (Envelope.FailBody("FORBIDDEN", "cases:write permission required."), 403);
        var (data, code, message) = ops.UpsertPreference(u, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost]
    public IResult Send(SendNotificationRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:write")) return (Envelope.FailBody("FORBIDDEN", "cases:write permission required."), 403);
        var (data, code, message) = ops.Send(u, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });
}

// 030: technician capacity profiles + appointments (dispatch).
[ApiController]
public sealed class TechnicianController(IWorkOrderService workOrders) : ControllerBase
{
    [HttpPost("api/v1/technician-profiles")]
    public IResult UpsertProfile(UpsertTechnicianProfileRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = workOrders.UpsertProfile(u, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("api/v1/technician-assignments")]
    public IResult Assign(CreateTechnicianAssignmentRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var err = Guards.Check(request.WorkOrderId, "WorkOrderId") ?? Guards.Check(request.TechnicianId, "TechnicianId");
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("swo:write")) return (Envelope.FailBody("FORBIDDEN", "swo:write permission required."), 403);
        var (data, code, message) = workOrders.Assign(u, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("api/v1/technician-assignments/{id}/reschedules")]
    public IResult Reschedule(string id, RescheduleAssignmentRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("swo:write")) return (Envelope.FailBody("FORBIDDEN", "swo:write permission required."), 403);
        var (data, code, message) = workOrders.Reschedule(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });
}
