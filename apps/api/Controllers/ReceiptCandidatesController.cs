using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// Receipt candidates + AR reconciliation (ERP-SALES-054/055/056). The recon read is open to
// ar:read OR invoices:read holders (R-FIN and R-SALES both qualify); candidates stay
// receipts-candidates:write. No allocation write exists here — allocation is finance-owned.
[ApiController]
[Route("api/v1")]
public sealed class ReceiptCandidatesController(IReceiptCandidatesService candidates, IArCloseService arClose) : ControllerBase
{
    [HttpGet("receipt-candidates")]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("receipts-candidates:write")) return Envelope.Fail("FORBIDDEN", "receipts-candidates:write permission required.", 403);
        var (data, code, message) = candidates.List();
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    // --- FINANCE-deep P4 (ERP-FINANCE-029/030): allocation + unapplied-cash flows. The intake
    // --- routes above stay SALES-owned; allocation lives here (finance-owned). Additive
    // --- subroutes only — existing routes and responses untouched (partition §5).

    // 030 AC1: the finance unapplied-cash worklist with the applied/unapplied identity per receipt
    [HttpGet("receipt-candidates/unapplied")]
    public IResult UnappliedCash()
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ar:write")) return Envelope.Fail("FORBIDDEN", "ar:write permission required.", 403);
        var (data, code, message) = arClose.UnappliedCash();
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    [HttpGet("receipt-candidates/{id}/allocations")]
    public IResult AllocationLedger(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ar:write")) return Envelope.Fail("FORBIDDEN", "ar:write permission required.", 403);
        return Envelope.Ok<object>(arClose.AllocationLedger(id));
    }

    // 029: invoice-targeted allocation (applied + unapplied = received exactly); wrong targets
    // → 400 ALLOCATION_TARGET_INVALID; approvals below are maker-checked
    [HttpPost("receipt-candidates/{id}/allocations")]
    public IResult Allocate(string id, AllocateReceiptRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ar:write")) return (Envelope.FailBody("FORBIDDEN", "ar:write permission required."), 403);
        var (allocation, code, message) = arClose.Allocate(u, id, request);
        return code is null ? (Envelope.OkBody(allocation!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("receipt-candidates/{id}/allocations/{allocationId}/approvals")]
    public IResult ApproveAllocation(string id, string allocationId) => Idem.Wrap(HttpContext, payload: null, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("invoices:approve")) return (Envelope.FailBody("FORBIDDEN", "invoices:approve permission required."), 403);
        var (allocation, code, message) = arClose.ApproveAllocation(u, id, allocationId);
        return code is null ? (Envelope.OkBody(allocation!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // 030 AC2: applying an unapplied receipt on account — state changes at approval, original
    // receipt linked, maker-checked
    [HttpPost("receipt-candidates/{id}/applications")]
    public IResult ApplyOnAccount(string id, ApplyReceiptRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ar:write")) return (Envelope.FailBody("FORBIDDEN", "ar:write permission required."), 403);
        var (application, code, message) = arClose.ApplyOnAccount(u, id, request);
        return code is null ? (Envelope.OkBody(application!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("receipt-candidates/{id}/applications/{applicationId}/approvals")]
    public IResult ApproveApplication(string id, string applicationId) => Idem.Wrap(HttpContext, payload: null, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("invoices:approve")) return (Envelope.FailBody("FORBIDDEN", "invoices:approve permission required."), 403);
        var (application, code, message) = arClose.ApproveApplication(u, id, applicationId);
        return code is null ? (Envelope.OkBody(application!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // 030 AC2: refunding an unapplied receipt — approval gates on the payment-control
    // permission (refunds:approve, R-FIN only) and posts the balanced cash-out journal
    [HttpPost("receipt-candidates/{id}/refunds")]
    public IResult Refund(string id, RefundReceiptRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ar:write")) return (Envelope.FailBody("FORBIDDEN", "ar:write permission required."), 403);
        var (refund, code, message) = arClose.Refund(u, id, request);
        return code is null ? (Envelope.OkBody(refund!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("receipt-candidates/{id}/refunds/{refundId}/approvals")]
    public IResult ApproveRefund(string id, string refundId) => Idem.Wrap(HttpContext, payload: null, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("refunds:approve")) return (Envelope.FailBody("FORBIDDEN", "refunds:approve permission required."), 403);
        var (refund, code, message) = arClose.ApproveRefund(u, id, refundId);
        return code is null ? (Envelope.OkBody(refund!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("receipt-candidates")]
    public IResult Create(CreateReceiptCandidateRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var err = Guards.Check(request.BankRef, "BankRef") ?? Guards.CheckPositive(request.Amount, "Amount")
            ?? Guards.Check(request.Currency, "Currency", 3) ?? Guards.Check(request.Channel, "Channel", 50);
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        var (data, code, message) = candidates.Create(u, request.CustomerId, request.BankRef,
            request.Amount, request.Currency, request.ValueDate, request.Channel);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("receipt-candidates/{id}/payer-links")]
    public IResult LinkPayer(string id, LinkPayerRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var err = Guards.Check(request.CustomerId, "CustomerId");
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        var (data, code, message) = candidates.LinkPayer(u, id, request.CustomerId);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpGet("ar-reconciliation")]
    public IResult Reconciliation([FromQuery] string? asOf)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ar:read") && !u.Has("invoices:read"))
            return Envelope.Fail("FORBIDDEN", "ar:read or invoices:read permission required.", 403);
        var (data, code, message) = candidates.Reconciliation(asOf);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }
}
