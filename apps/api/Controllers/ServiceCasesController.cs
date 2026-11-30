using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// Service cases: intake (channel idempotency via Idempotency-Key), queue view with breach flag,
// assignment, transitions and resolution (ERP-ASSETS-023/024/026/037). ASSETS-deep P6 extends
// ADDITIVELY: a single-case read with a derived work-order summary (029 AC3) and the 033
// taxonomy gate on new resolution codes (inactive KNOWN codes are historical-only).
// ASSETS-deep P7 extends ADDITIVELY again: visibility-flagged notes (034) and the
// notification send-log read (035) — new subroutes only, never a reshaped response.
[ApiController]
[Route("api/v1/service-cases")]
public sealed class ServiceCasesController(IServiceCaseService cases, IServiceOfferingService taxonomy,
    IFieldOpsService ops) : ControllerBase
{
    [HttpGet]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        return u.Has("cases:read")
            ? Envelope.Ok<object>(cases.List())
            : Envelope.Fail("FORBIDDEN", "cases:read permission required.", 403);
    }

    [HttpGet("{id}")]
    public IResult Get(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:read")) return Envelope.Fail("FORBIDDEN", "cases:read permission required.", 403);
        var (data, code, message) = cases.Detail(id);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    [HttpPost]
    public IResult Create(CreateCaseRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var err = Guards.Check(request.Title, "Title") ?? Guards.Check(request.Channel, "Channel")
            ?? Guards.Check(request.RequesterId, "RequesterId");
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:write")) return (Envelope.FailBody("FORBIDDEN", "cases:write permission required."), 403);
        var (data, code, message) = cases.Create(u, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/assignment")]
    public IResult Assign(string id, AssignCaseRequest request)
    {
        var err = Guards.Check(request.AssigneeId, "AssigneeId");
        if (err is not null) return Envelope.Fail("VALIDATION_ERROR", err, 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:write")) return Envelope.Fail("FORBIDDEN", "cases:write permission required.", 403);
        var (data, code, message) = cases.Assign(u, id, request.AssigneeId);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    [HttpPost("{id}/transitions")]
    public IResult Transition(string id, TransitionCaseRequest request)
    {
        // 024 AC2 on the transitions path too: reaching Resolved must carry a code
        if (request.Status == CaseStatus.Resolved && string.IsNullOrWhiteSpace(request.ResolutionCode))
            return Envelope.Fail("VALIDATION_ERROR", "ResolutionCode is required when transitioning to Resolved.", 400);
        // 033 AC1/AC2: a KNOWN inactive code cannot start a new selection (historical-only)
        if (request.Status == CaseStatus.Resolved)
        {
            var (ok, taxCode, taxMessage) = taxonomy.ValidateTaxonomyCode(request.ResolutionCode, TaxonomyCodeKind.Resolution);
            if (!ok) return Envelope.Fail(taxCode!, taxMessage!, ErrorStatus.StatusFor(taxCode!));
        }
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:write")) return Envelope.Fail("FORBIDDEN", "cases:write permission required.", 403);
        var (data, code, message) = cases.Transition(u, id, request.Status, request.Reason, request.ResolutionCode);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    [HttpPost("{id}/resolution")]
    public IResult Resolve(string id, ResolveCaseRequest request)
    {
        var err = Guards.Check(request.ResolutionCode, "ResolutionCode");
        if (err is not null) return Envelope.Fail("VALIDATION_ERROR", err, 400);
        // 033 AC1/AC2: configured transitions reject missing/invalid mandatory codes — an
        // inactive KNOWN code stays on history but is rejected for NEW selections
        var (ok, taxCode, taxMessage) = taxonomy.ValidateTaxonomyCode(request.ResolutionCode, TaxonomyCodeKind.Resolution);
        if (!ok) return Envelope.Fail(taxCode!, taxMessage!, ErrorStatus.StatusFor(taxCode!));
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:write")) return Envelope.Fail("FORBIDDEN", "cases:write permission required.", 403);
        var (data, code, message) = cases.Resolve(u, id, request.ResolutionCode);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    // --- ASSETS-deep P7 (034/035) — additive subroutes ---------------------------------

    // 034: the note carries its visibility flag; READS are filtered server-side — internal-only
    // rows never reach callers without the approval-class right (customer-portal principal class)
    [HttpPost("{id}/notes")]
    public IResult AddNote(string id, CreateCaseNoteRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:write")) return (Envelope.FailBody("FORBIDDEN", "cases:write permission required."), 403);
        var (data, code, message) = ops.AddNote(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpGet("{id}/notes")]
    public IResult Notes(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:read")) return Envelope.Fail("FORBIDDEN", "cases:read permission required.", 403);
        return Envelope.Ok<object>(ops.NotesFor(u, id));
    }

    // 034 AC2: visibility changes need the authorized role (cases:approve) and are audited
    [HttpPost("~/api/v1/service-case-notes/{noteId}/visibility")]
    public IResult ChangeNoteVisibility(string noteId, ChangeNoteVisibilityRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:approve")) return (Envelope.FailBody("FORBIDDEN", "cases:approve permission required."), 403);
        var (data, code, message) = ops.ChangeNoteVisibility(u, noteId, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // 066 minimal: the attachment path exposes the CHECKSUM only, authorization-checked
    [HttpGet("~/api/v1/service-case-notes/{noteId}/attachment")]
    public IResult NoteAttachment(string noteId)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:read")) return Envelope.Fail("FORBIDDEN", "cases:read permission required.", 403);
        var (data, code, message) = ops.NoteAttachment(u, noteId);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    // 035: the send log for a case (full provenance per row)
    [HttpGet("{id}/notifications")]
    public IResult Notifications(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:read")) return Envelope.Fail("FORBIDDEN", "cases:read permission required.", 403);
        return Envelope.Ok<object>(ops.NotificationsFor(id));
    }
}
