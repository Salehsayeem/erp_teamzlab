using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// FINANCE-deep P3 AP routes (partition §5: FINANCE owns SupplierInvoices/PaymentProposals/
// SupplierAdjustments). Reads gate ap:read, maker writes gate ap:write, approve/release-class
// actions gate ap:approve (maker-checker 020/024/025/026), the duplicate override gates
// ap:override (022). House envelope + Idem on every POST; tenant+entity scope is server-side
// via EntityContext on every query.

[ApiController]
[Route("api/v1/supplier-invoices")]
public sealed class SupplierInvoicesController(IApInvoiceService invoices) : ControllerBase
{
    [HttpGet]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        return u.Has("ap:read")
            ? Envelope.Ok<object>(invoices.List())
            : Envelope.Fail("FORBIDDEN", "ap:read permission required.", 403);
    }

    [HttpGet("{id}")]
    public IResult Find(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ap:read")) return Envelope.Fail("FORBIDDEN", "ap:read permission required.", 403);
        var invoice = invoices.Find(id);
        return invoice is null
            ? Envelope.Fail("AP_INVOICE_NOT_FOUND", $"Supplier invoice {id} does not exist.", 404)
            : Envelope.Ok(invoice);
    }

    // capture (020/021/022): duplicate keys answer 409 with the prior-invoice link while the
    // duplicate document itself rides the error envelope for the override workflow
    [HttpPost]
    public IResult Capture(CaptureSupplierInvoiceRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ap:write")) return (Envelope.FailBody("FORBIDDEN", "ap:write permission required."), 403);
        var (invoice, priorId, code, message) = invoices.Capture(u, request);
        if (code is not null && invoice is null)
            return (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
        if (code is not null) // duplicate: the captured duplicate is surfaced with the prior link
            return (new { success = false, error = new { code, message, priorInvoiceId = priorId, invoice } }, 409);
        return (Envelope.OkBody(invoice!), 201);
    });

    // review fix I-3: the stored match read — 404 when the invoice has not been matched yet
    [HttpGet("{id}/matches")]
    public IResult FindMatch(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ap:read")) return Envelope.Fail("FORBIDDEN", "ap:read permission required.", 403);
        var match = invoices.FindMatch(id);
        return match is null
            ? Envelope.Fail("AP_MATCH_NOT_FOUND", $"Invoice {id} has no two-way match yet.", 404)
            : Envelope.Ok(match);
    }

    // 020: two-way match — a tolerance miss holds the invoice with a NAMED reason
    [HttpPost("{id}/matches")]
    public IResult Match(string id, MatchSupplierInvoiceRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ap:write")) return (Envelope.FailBody("FORBIDDEN", "ap:write permission required."), 403);
        var (match, code, error) = invoices.Match(u, id, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(match!), 201);
    });

    // O-1 (ruled): the re-match path — goods landing after capture re-run the two-way match and
    // clear/refresh the hold; audited, idempotent on retry, blocked once the invoice feeds an
    // open payment proposal (same ap:write family as the capture-time match)
    [HttpPost("{id}/rematches")]
    public IResult Rematch(string id, MatchSupplierInvoiceRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ap:write")) return (Envelope.FailBody("FORBIDDEN", "ap:write permission required."), 403);
        var (match, code, error) = invoices.Rematch(u, id, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(match!), 200);
    });

    // 020 AC1: approval posts the balanced AP journal in ONE SaveChanges (maker-checked)
    [HttpPost("{id}/approvals")]
    public IResult Approve(string id) => Idem.Wrap(HttpContext, payload: null, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ap:approve")) return (Envelope.FailBody("FORBIDDEN", "ap:approve permission required."), 403);
        var (approved, code, error) = invoices.Approve(u, id);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(approved!), 200);
    });

    // 022 AC2: the documented override — reason + approver recorded, warning never deleted
    [HttpPost("{id}/duplicate-overrides")]
    public IResult OverrideDuplicate(string id, DuplicateOverrideRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ap:override")) return (Envelope.FailBody("FORBIDDEN", "ap:override permission required."), 403);
        var (invoice, code, error) = invoices.OverrideDuplicate(u, id, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(invoice!), 200);
    });
}

[ApiController]
[Route("api/v1/payment-proposals")]
public sealed class PaymentProposalsController(IPaymentProposalService proposals) : ControllerBase
{
    [HttpGet]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        return u.Has("ap:read")
            ? Envelope.Ok<object>(proposals.List())
            : Envelope.Fail("FORBIDDEN", "ap:read permission required.", 403);
    }

    [HttpGet("{id}")]
    public IResult Find(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ap:read")) return Envelope.Fail("FORBIDDEN", "ap:read permission required.", 403);
        var proposal = proposals.Find(id);
        return proposal is null
            ? Envelope.Fail("PAYMENT_PROPOSAL_NOT_FOUND", $"Payment proposal {id} does not exist.", 404)
            : Envelope.Ok(proposal);
    }

    // 023 AC1: built from approved due undisputed payables, each exactly once, exclusions named
    [HttpPost]
    public IResult Create(CreatePaymentProposalRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ap:write")) return (Envelope.FailBody("FORBIDDEN", "ap:write permission required."), 403);
        var (proposal, code, error) = proposals.Create(u, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(proposal!), 201);
    });

    // 023 AC2 / 024 AC2: any bank or membership change invalidates before approval
    [HttpPost("{id}/amendments")]
    public IResult Amend(string id, AmendPaymentProposalRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ap:write")) return (Envelope.FailBody("FORBIDDEN", "ap:write permission required."), 403);
        var (proposal, code, error) = proposals.Amend(u, id, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(proposal!), 200);
    });

    [HttpPost("{id}/revalidations")]
    public IResult Revalidate(string id) => Idem.Wrap(HttpContext, payload: null, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ap:write")) return (Envelope.FailBody("FORBIDDEN", "ap:write permission required."), 403);
        var (proposal, code, error) = proposals.Revalidate(u, id);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(proposal!), 200);
    });

    // 024: maker-checker batch approval
    [HttpPost("{id}/approvals")]
    public IResult Approve(string id) => Idem.Wrap(HttpContext, payload: null, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ap:approve")) return (Envelope.FailBody("FORBIDDEN", "ap:approve permission required."), 403);
        var (proposal, code, error) = proposals.Approve(u, id);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(proposal!), 200);
    });

    // 025/Q-F4: idempotent release over the provider-outcome stub (Idem-Key mandatory in flow)
    [HttpPost("{id}/releases")]
    public IResult Release(string id, ReleasePaymentProposalRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ap:approve")) return (Envelope.FailBody("FORBIDDEN", "ap:approve permission required."), 403);
        var (release, code, error) = proposals.Release(u, id, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(release!), 200);
    });
}

// 025: the execution status board — instructions by outcome + reconciliation exceptions
[ApiController]
[Route("api/v1/payment-instructions")]
public sealed class PaymentInstructionsController(IPaymentProposalService proposals) : ControllerBase
{
    [HttpGet]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        return u.Has("ap:read")
            ? Envelope.Ok<object>(proposals.ListInstructions())
            : Envelope.Fail("FORBIDDEN", "ap:read permission required.", 403);
    }
}

[ApiController]
[Route("api/v1/payment-reconciliation-exceptions")]
public sealed class PaymentReconciliationExceptionsController(IPaymentProposalService proposals) : ControllerBase
{
    [HttpGet]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        return u.Has("ap:read")
            ? Envelope.Ok<object>(proposals.ListExceptions())
            : Envelope.Fail("FORBIDDEN", "ap:read permission required.", 403);
    }
}

// 026: supplier credit/debit adjustments — separately approved documents with unapplied retention
[ApiController]
[Route("api/v1/supplier-adjustments")]
public sealed class SupplierAdjustmentsController(ISupplierAdjustmentService adjustments) : ControllerBase
{
    [HttpGet]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        return u.Has("ap:read")
            ? Envelope.Ok<object>(adjustments.List())
            : Envelope.Fail("FORBIDDEN", "ap:read permission required.", 403);
    }

    [HttpPost]
    public IResult Create(CreateSupplierAdjustmentRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ap:write")) return (Envelope.FailBody("FORBIDDEN", "ap:write permission required."), 403);
        var (adjustment, code, error) = adjustments.Create(u, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(adjustment!), 201);
    });

    // 026 AC2: a jurisdiction-inconsistent tax treatment needs ap:override on the approver
    [HttpPost("{id}/approvals")]
    public IResult Approve(string id) => Idem.Wrap(HttpContext, payload: null, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ap:approve")) return (Envelope.FailBody("FORBIDDEN", "ap:approve permission required."), 403);
        var (approved, code, error) = adjustments.Approve(u, id);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(approved!), 200);
    });
}
