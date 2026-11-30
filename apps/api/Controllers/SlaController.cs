using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// ASSETS-deep P6 (brief §5: calendars / pauses / routes / escalations). Calendar + target-rule
// configuration is assets:write (controlled, audited — 026); clocks, pauses and routing run on
// cases:write; escalations are cases:approve — an approval-class gate (brief §3), and R-ASSETS2
// (maker-only) stays write-less there by design. One controller per the partition contract;
// each action carries its full route (no class prefix).
[ApiController]
public sealed class SlaController(ISlaService sla) : ControllerBase
{
    [HttpPost("api/v1/sla-calendars")]
    public IResult CreateCalendar(CreateSlaCalendarRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = sla.CreateCalendar(u, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("api/v1/sla-calendars/{id}/instances")]
    public IResult CreateInstance(string id, CreateSlaInstanceRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:write")) return (Envelope.FailBody("FORBIDDEN", "cases:write permission required."), 403);
        var (data, code, message) = sla.CreateInstance(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("api/v1/service-cases/{caseId}/pauses")]
    public IResult Pause(string caseId, CasePauseRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:write")) return (Envelope.FailBody("FORBIDDEN", "cases:write permission required."), 403);
        var (data, code, message) = sla.Pause(u, caseId, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("api/v1/service-cases/{caseId}/resumes")]
    public IResult Resume(string caseId, CaseResumeRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:write")) return (Envelope.FailBody("FORBIDDEN", "cases:write permission required."), 403);
        var (data, code, message) = sla.Resume(u, caseId, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("api/v1/service-routes")]
    public IResult Route(CreateServiceRouteRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:write")) return (Envelope.FailBody("FORBIDDEN", "cases:write permission required."), 403);
        var (data, code, message) = sla.Route(u, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("api/v1/service-routes/{routeId}/reassignments")]
    public IResult Reassign(string routeId, RouteReassignmentRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:write")) return (Envelope.FailBody("FORBIDDEN", "cases:write permission required."), 403);
        var (data, code, message) = sla.Reassign(u, routeId, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // brief §3: cases:approve gates the approval-class endpoints — escalations among them
    [HttpPost("api/v1/service-cases/{caseId}/escalations")]
    public IResult Escalate(string caseId, EscalationStepsRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:approve")) return (Envelope.FailBody("FORBIDDEN", "cases:approve permission required."), 403);
        var (data, code, message) = sla.Escalate(u, caseId, request.RuleVersion, request.Steps);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });
}

public sealed record EscalationStepsRequest(int RuleVersion, IReadOnlyList<EscalationStepRequest> Steps);
