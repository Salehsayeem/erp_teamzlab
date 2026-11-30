using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// ASSETS-deep P4 (brief §5 partition): project time capture + timesheets (Q-A4 seam). Workers
// create their own entries; submission/approval/return are permissioned and maker-checked.
[ApiController]
[Route("api/v1/projects")]
public sealed class ProjectTimesheetsController(IProjectTimesheetService timesheets) : ControllerBase
{
    [HttpGet("{id}/time-entries")]
    public IResult ListEntries(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:read")) return Envelope.Fail("FORBIDDEN", "projects:read permission required.", 403);
        return Envelope.Ok<object>(timesheets.ListTimeEntries(id));
    }

    [HttpPost("{id}/time-entries")]
    public IResult CreateEntry(string id, CreateProjectTimeEntryRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:write")) return (Envelope.FailBody("FORBIDDEN", "projects:write permission required."), 403);
        var (data, code, message) = timesheets.CreateTimeEntry(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/time-entries/{entryId}/adjustments")]
    public IResult AdjustEntry(string id, string entryId, AdjustProjectTimeEntryRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:write")) return (Envelope.FailBody("FORBIDDEN", "projects:write permission required."), 403);
        var (data, code, message) = timesheets.AdjustTimeEntry(u, id, entryId, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpGet("{id}/timesheets")]
    public IResult ListSheets(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:read")) return Envelope.Fail("FORBIDDEN", "projects:read permission required.", 403);
        return Envelope.Ok<object>(timesheets.ListTimesheets(id));
    }

    [HttpPost("{id}/timesheets")]
    public IResult CreateSheet(string id, CreateTimesheetRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:write")) return (Envelope.FailBody("FORBIDDEN", "projects:write permission required."), 403);
        var (data, code, message) = timesheets.CreateTimesheet(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/timesheets/{timesheetId}/submissions")]
    public IResult Submit(string id, string timesheetId, SubmitTimesheetRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:write")) return (Envelope.FailBody("FORBIDDEN", "projects:write permission required."), 403);
        var (data, code, message) = timesheets.Submit(u, id, timesheetId, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/timesheets/{timesheetId}/approvals")]
    public IResult Approve(string id, string timesheetId, ApproveTimesheetRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var (data, code, message) = timesheets.Approve(CurrentUser.From(HttpContext), id, timesheetId, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/timesheets/{timesheetId}/returns")]
    public IResult Return(string id, string timesheetId, ReturnTimesheetRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var (data, code, message) = timesheets.Return(CurrentUser.From(HttpContext), id, timesheetId, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });
}
