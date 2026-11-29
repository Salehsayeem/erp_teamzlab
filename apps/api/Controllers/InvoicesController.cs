using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// Invoice documents (ERP-SALES-042..046/048/052/053): drafts from shipment source events,
// maker-checker posting, credit/debit adjustments. The draft route hangs off the sales-order
// surface; everything else lives under /invoices and /adjustments.
[ApiController]
[Route("api/v1")]
public sealed class InvoicesController(IInvoiceService invoices, ICollectionService collections, ISalesDeliveryService delivery, IArCloseService arClose) : ControllerBase
{
    // --- FINANCE-deep P4 (ERP-FINANCE-028): credit notes + cancellations — the correction
    // --- documents for an ISSUED invoice. FINANCE owns the document + its journal (Q-F8);
    // --- SALES refund/rebate records stay untouched. Additive subroutes only.

    // 028 AC1: the credit-note side of the two histories — signed impacts + provenance
    [HttpGet("credit-notes")]
    public IResult ListCreditNotes([FromQuery] string? invoiceId)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ar:write")) return Envelope.Fail("FORBIDDEN", "ar:write permission required.", 403);
        return Envelope.Ok<object>(arClose.ListCreditNotes(invoiceId));
    }

    // 028: correction history of one invoice — credit notes + cancellations with signed impacts
    [HttpGet("invoices/{id}/credit-notes")]
    public IResult CreditNoteHistory(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ar:write")) return Envelope.Fail("FORBIDDEN", "ar:write permission required.", 403);
        var (data, code, message) = arClose.InvoiceCorrectionHistory(id);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    // 028 AC1/AC2: the credit note references its source invoice and carries the configured
    // correction reason + its own CRN numbering; issuance is maker-checked (approvals below)
    [HttpPost("invoices/{id}/credit-notes")]
    public IResult CreateCreditNote(string id, CreateCreditNoteRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ar:write")) return (Envelope.FailBody("FORBIDDEN", "ar:write permission required."), 403);
        var (note, code, message) = arClose.CreateCreditNote(u, id, request);
        return code is null ? (Envelope.OkBody(note!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // issuance: invoices:approve, approver ≠ preparer — posts the balanced correction journal
    [HttpPost("invoices/{id}/credit-notes/{noteId}/approvals")]
    public IResult ApproveCreditNote(string id, string noteId) => Idem.Wrap(HttpContext, payload: null, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("invoices:approve")) return (Envelope.FailBody("FORBIDDEN", "invoices:approve permission required."), 403);
        var (note, code, message) = arClose.ApproveCreditNote(u, id, noteId);
        return code is null ? (Envelope.OkBody(note!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // 028: the legally configured cancellation document — one per issued invoice, own numbering
    [HttpPost("invoices/{id}/cancellations")]
    public IResult Cancel(string id, CreateCancellationRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("ar:write")) return (Envelope.FailBody("FORBIDDEN", "ar:write permission required."), 403);
        var (cancellation, code, message) = arClose.CancelInvoice(u, id, request);
        return code is null ? (Envelope.OkBody(cancellation!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // drafts are drafted from the order — the editor side of the 043 separation
    [HttpPost("sales-orders/{soId}/invoice-drafts")]
    public IResult Draft(string soId, CreateInvoiceDraftRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("invoices:write")) return (Envelope.FailBody("FORBIDDEN", "invoices:write permission required."), 403);
        var (invoice, code, message) = invoices.DraftFromShipments(u, soId, request.InvoiceDate);
        return code is null ? (Envelope.OkBody(invoice!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpGet("invoices")]
    public IResult List([FromQuery] string? status, [FromQuery] string? customerId)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("invoices:read")) return Envelope.Fail("FORBIDDEN", "invoices:read permission required.", 403);
        InvoiceStatus? statusFilter = null;
        if (status is not null)
        {
            if (!Enum.TryParse<InvoiceStatus>(status, ignoreCase: true, out var parsed))
                return Envelope.Fail("VALIDATION_ERROR", $"status '{status}' is not a valid invoice status (Draft, Posted).", 400);
            statusFilter = parsed;
        }
        return Envelope.Ok<object>(invoices.List(statusFilter, customerId));
    }

    // 045: the posting side of the 043 separation — invoices:approve, approver ≠ drafter
    [HttpPost("invoices/{id}/postings")]
    public IResult Post(string id, PostInvoiceRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        var (data, code, message) = invoices.Post(u, id);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // 046 read: the invoice's adjustment history (kind/status/totals)
    [HttpGet("adjustments")]
    public IResult ListAdjustments([FromQuery] string? invoiceId)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("invoices:read")) return Envelope.Fail("FORBIDDEN", "invoices:read permission required.", 403);
        if (string.IsNullOrWhiteSpace(invoiceId)) return Envelope.Fail("VALIDATION_ERROR", "invoiceId query parameter is required.", 400);
        var (data, code, message) = invoices.AdjustmentsFor(invoiceId);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    [HttpPost("adjustments")]
    public IResult CreateAdjustment(CreateAdjustmentRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var err = Guards.Check(request.Reason, "Reason") ?? Guards.Check(request.InvoiceId, "InvoiceId");
        if (err is null && (request.Lines is null || request.Lines.Count == 0))
            err = "At least one adjustment line is required.";
        if (err is null && request.Lines!.Any(l => l.Qty <= 0 || l.UnitPrice < 0))
            err = "Line qty must be > 0 and unit price must be >= 0.";
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("invoices:write")) return (Envelope.FailBody("FORBIDDEN", "invoices:write permission required."), 403);
        var (adjustment, code, message) = invoices.CreateAdjustment(u, request);
        return code is null ? (Envelope.OkBody(adjustment!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    // 046 elevated approval — same invoices:approve gate as invoice posting, approver ≠ drafter
    [HttpPost("adjustments/{id}/approvals")]
    public IResult ApproveAdjustment(string id, ApproveAdjustmentRequest request)
    {
        var u = CurrentUser.From(HttpContext);
        var (adjustment, code, message) = invoices.ApproveAdjustment(u, id, request.Reason);
        return code is null ? Envelope.Ok<object>(adjustment!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    // 058/059 reads: the collections records hanging off one invoice
    [HttpGet("invoices/{id}/reminders")]
    public IResult Reminders(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("collections:read")) return Envelope.Fail("FORBIDDEN", "collections:read permission required.", 403);
        var (data, code, message) = collections.RemindersFor(id);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    [HttpGet("invoices/{id}/disputes")]
    public IResult Disputes(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("collections:read")) return Envelope.Fail("FORBIDDEN", "collections:read permission required.", 403);
        var (data, code, message) = collections.DisputesFor(id);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    // review 1b: the drafter's (or admin's) escape hatch for a mis-drafted draft — terminal,
    // frees the shipment source event, burns the INV number (audited)
    [HttpPost("invoices/{id}/discards")]
    public IResult Discard(string id)
    {
        var u = CurrentUser.From(HttpContext);
        var (invoice, code, message) = invoices.Discard(u, id);
        return code is null ? Envelope.Ok<object>(invoice!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    // --- deferred-screens wave (S6): e-invoice adapter + delivery tracking ---

    [HttpPost("invoices/{id}/einvoice-submissions")]
    public IResult SubmitEinvoice(string id, SubmitEinvoiceRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("invoices:write")) return (Envelope.FailBody("FORBIDDEN", "invoices:write permission required."), 403);
        var (data, code, message) = delivery.SubmitEinvoice(u, id);
        // NotEnabled keeps the submission record for provenance and blocks transmission
        if (code == "EINVOICE_NOT_ENABLED")
            return (Envelope.FailBodyDetail(code, message!, data!), ErrorStatus.StatusFor(code));
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("invoices/{id}/delivery-attempts")]
    public IResult AddDelivery(string id, DeliveryAttemptRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var err = Guards.Check(request.Channel, "Channel", 50) ?? Guards.CheckEmail(request.Recipient);
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("invoices:write")) return (Envelope.FailBody("FORBIDDEN", "invoices:write permission required."), 403);
        var (data, code, message) = delivery.AddDeliveryAttempt(u, id, request.Channel, request.Recipient);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("invoices/{id}/delivery-attempts/{deliveryId}/bounce")]
    public IResult BounceDelivery(string deliveryId, DeliveryBounceRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var err = Guards.Check(request.Reason, "Reason");
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("invoices:write")) return (Envelope.FailBody("FORBIDDEN", "invoices:write permission required."), 403);
        var (data, code, message) = delivery.MarkBounced(u, deliveryId, request.Reason);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpGet("invoices/{id}/deliveries")]
    public IResult Deliveries(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("invoices:read")) return Envelope.Fail("FORBIDDEN", "invoices:read permission required.", 403);
        var (data, code, message) = delivery.DeliveriesFor(id);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }
}
