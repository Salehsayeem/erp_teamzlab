using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// ASSETS-deep P4 (brief §5 partition): project cost control — wbs/budgets/assignments/expenses/
// commitments/actuals/change-requests. Reads gate on projects:read, drafts on projects:write,
// approvals/waivers on projects:approve with maker-checker in the service. Envelope + status
// mapping match the house (404 *_NOT_FOUND, 400 validation, 409 state/limit conflicts).
[ApiController]
[Route("api/v1/projects")]
public sealed class ProjectCostsController(IProjectCostService costs) : ControllerBase
{
    // ---- 003ext: WBS groups ----------------------------------------------------------

    [HttpGet("{id}/wbs-groups")]
    public IResult ListWbs(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:read")) return Envelope.Fail("FORBIDDEN", "projects:read permission required.", 403);
        return Envelope.Ok<object>(costs.ListWbsGroups(id));
    }

    [HttpPost("{id}/wbs-groups")]
    public IResult CreateWbs(string id, CreateWbsGroupRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:write")) return (Envelope.FailBody("FORBIDDEN", "projects:write permission required."), 403);
        var (data, code, message) = costs.CreateWbsGroup(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/wbs-groups/{groupId}/reclassifications")]
    public IResult Reclassify(string id, string groupId, ReclassifyTaskRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var (data, code, message) = costs.Reclassify(CurrentUser.From(HttpContext), id, groupId, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // ---- 005: baselines ----------------------------------------------------------------

    [HttpGet("{id}/baselines")]
    public IResult ListBaselines(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:read")) return Envelope.Fail("FORBIDDEN", "projects:read permission required.", 403);
        return Envelope.Ok<object>(costs.ListBaselines(id));
    }

    [HttpGet("{id}/baselines/variance")]
    public IResult BaselineVariance(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:read")) return Envelope.Fail("FORBIDDEN", "projects:read permission required.", 403);
        return Envelope.Ok(costs.BaselineVariance(id));
    }

    [HttpPost("{id}/baselines")]
    public IResult CreateBaseline(string id, CreateBaselineRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:write")) return (Envelope.FailBody("FORBIDDEN", "projects:write permission required."), 403);
        var (data, code, message) = costs.CreateBaseline(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/baselines/{baselineId}/approvals")]
    public IResult ApproveBaseline(string id, string baselineId) => Idem.Wrap(HttpContext, () =>
    {
        var (data, code, message) = costs.ApproveBaseline(CurrentUser.From(HttpContext), id, baselineId);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // ---- 006/013: budget lines -----------------------------------------------------------

    [HttpGet("{id}/budget-lines")]
    public IResult ListBudgetLines(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:read")) return Envelope.Fail("FORBIDDEN", "projects:read permission required.", 403);
        return Envelope.Ok<object>(costs.ListBudgetLines(id));
    }

    [HttpPost("{id}/budget-lines")]
    public IResult CreateBudgetLine(string id, CreateBudgetLineRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:write")) return (Envelope.FailBody("FORBIDDEN", "projects:write permission required."), 403);
        var (data, code, message) = costs.CreateBudgetLine(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // ---- 007: assignments ------------------------------------------------------------------

    [HttpGet("{id}/assignments")]
    public IResult ListAssignments(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:read")) return Envelope.Fail("FORBIDDEN", "projects:read permission required.", 403);
        return Envelope.Ok<object>(costs.ListAssignments(id));
    }

    [HttpPost("{id}/assignments")]
    public IResult CreateAssignment(string id, CreateAssignmentRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:write")) return (Envelope.FailBody("FORBIDDEN", "projects:write permission required."), 403);
        var (data, code, message) = costs.CreateAssignment(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // ---- 010: expenses ------------------------------------------------------------------------

    [HttpGet("{id}/expenses")]
    public IResult ListExpenses(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:read")) return Envelope.Fail("FORBIDDEN", "projects:read permission required.", 403);
        return Envelope.Ok<object>(costs.ListExpenses(id));
    }

    [HttpPost("{id}/expenses")]
    public IResult CreateExpense(string id, CreateExpenseRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:write")) return (Envelope.FailBody("FORBIDDEN", "projects:write permission required."), 403);
        var (data, code, message) = costs.CreateExpense(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // ---- 011: commitments ------------------------------------------------------------------------

    [HttpGet("{id}/commitments")]
    public IResult ListCommitments(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:read")) return Envelope.Fail("FORBIDDEN", "projects:read permission required.", 403);
        return Envelope.Ok<object>(costs.ListCommitments(id));
    }

    [HttpPost("{id}/commitments")]
    public IResult CreateCommitment(string id, CreateCommitmentRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:write")) return (Envelope.FailBody("FORBIDDEN", "projects:write permission required."), 403);
        var (data, code, message, replay) = costs.CreateCommitment(u, id, request);
        return code is null ? (Envelope.OkBody(data!), replay ? 200 : 201)
            : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/commitments/{commitmentId}/amendments")]
    public IResult AmendCommitment(string id, string commitmentId, AmendCommitmentRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:write")) return (Envelope.FailBody("FORBIDDEN", "projects:write permission required."), 403);
        var (data, code, message) = costs.AmendCommitment(u, id, commitmentId, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/commitments/{commitmentId}/releases")]
    public IResult ReleaseCommitment(string id, string commitmentId, ReleaseCommitmentRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:write")) return (Envelope.FailBody("FORBIDDEN", "projects:write permission required."), 403);
        var (data, code, message) = costs.ReleaseCommitment(u, id, commitmentId, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/commitments/{commitmentId}/approvals")]
    public IResult ApproveCommitment(string id, string commitmentId) => Idem.Wrap(HttpContext, () =>
    {
        var (data, code, message) = costs.ApproveCommitment(CurrentUser.From(HttpContext), id, commitmentId);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // ---- 012: actuals -------------------------------------------------------------------------------

    [HttpGet("{id}/actuals")]
    public IResult ListActuals(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:read")) return Envelope.Fail("FORBIDDEN", "projects:read permission required.", 403);
        return Envelope.Ok<object>(costs.ListActuals(id));
    }

    [HttpPost("{id}/actuals")]
    public IResult CreateActual(string id, CreateActualRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:write")) return (Envelope.FailBody("FORBIDDEN", "projects:write permission required."), 403);
        var (data, code, message, replay) = costs.CreateActual(u, id, request);
        return code is null ? (Envelope.OkBody(data!), replay ? 200 : 201)
            : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/actuals/{actualId}/reversals")]
    public IResult ReverseActual(string id, string actualId, ReverseActualRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:write")) return (Envelope.FailBody("FORBIDDEN", "projects:write permission required."), 403);
        var (data, code, message) = costs.ReverseActual(u, id, actualId, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/actuals/{actualId}/approvals")]
    public IResult ApproveActual(string id, string actualId) => Idem.Wrap(HttpContext, () =>
    {
        var (data, code, message) = costs.ApproveActual(CurrentUser.From(HttpContext), id, actualId);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // ---- 014: change requests ------------------------------------------------------------------------

    [HttpGet("{id}/change-requests")]
    public IResult ListChangeRequests(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:read")) return Envelope.Fail("FORBIDDEN", "projects:read permission required.", 403);
        return Envelope.Ok<object>(costs.ListChangeRequests(id));
    }

    [HttpPost("{id}/change-requests")]
    public IResult CreateChangeRequest(string id, CreateChangeRequestRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("projects:write")) return (Envelope.FailBody("FORBIDDEN", "projects:write permission required."), 403);
        var (data, code, message) = costs.CreateChangeRequest(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/change-requests/{changeRequestId}/approvals")]
    public IResult ApproveChangeRequest(string id, string changeRequestId) => Idem.Wrap(HttpContext, () =>
    {
        var (data, code, message) = costs.ApproveChangeRequest(CurrentUser.From(HttpContext), id, changeRequestId);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/change-requests/{changeRequestId}/rejections")]
    public IResult RejectChangeRequest(string id, string changeRequestId, RejectChangeRequestRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var (data, code, message) = costs.RejectChangeRequest(CurrentUser.From(HttpContext), id, changeRequestId, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });
}
