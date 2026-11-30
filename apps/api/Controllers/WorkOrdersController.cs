using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// ASSETS-deep P6 — work orders (029) + technician dispatch (030). Creation is swo:write;
// completion (closure) is swo:approve — creation and closure rights are separately granted
// (029 security), so the maker-only role can draft but never close. Dispatch runs on swo:write.
[ApiController]
[Route("api/v1/work-orders")]
public sealed class WorkOrdersController(IWorkOrderService workOrders) : ControllerBase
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
