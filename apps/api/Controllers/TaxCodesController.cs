using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

[ApiController]
[Route("api/v1/tax-codes")]
public sealed class TaxCodesController(ITaxCodeService taxCodes) : ControllerBase
{
    [HttpGet]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        return u.Has("tax:read")
            ? Envelope.Ok<object>(taxCodes.List())
            : Envelope.Fail("FORBIDDEN", "tax:read permission required.", 403);
    }

    [HttpPost]
    public IResult Create(CreateTaxCodeRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        // 032 edge: a zero/exempt rate is distinct from an unconfigured rate and needs a reason;
        // fix round 1: Zero/Exempt with a non-zero rate would tax exempt sales at that rate —
        // rejected at publish so the computation never sees the contradiction
        var err = Guards.Check(request.Code, "Code", 50)
            ?? (request.RatePct < 0 ? "RatePct must be >= 0." : null)
            ?? (request.Basis is TaxBasis.Zero or TaxBasis.Exempt && string.IsNullOrWhiteSpace(request.Reason)
                ? "A reason is required for Zero or Exempt basis tax codes." : null)
            ?? (request.Basis is TaxBasis.Zero or TaxBasis.Exempt && request.RatePct != 0m
                ? "Zero-rated and exempt tax codes must carry rate 0." : null);
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("tax:write")) return (Envelope.FailBody("FORBIDDEN", "tax:write permission required."), 403);
        var jurisdiction = ((LegalEntity)HttpContext.Items["entity"]!).Jurisdiction; // 033: entity-scoped, no fallback
        var (taxCode, code, error) = taxCodes.Create(u, request, jurisdiction);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(taxCode!), 201);
    });
}

// FINANCE-deep P2 (042): controlled rule publication over a code family — {id} anchors the
// family. Drafts carry the revision payload and apply to nothing until approved+published
// (maker-checked: approver ≠ preparer, tax:publish); publishing materializes the landed
// Version++ revision and stores the impact preview over open documents; history is never
// rewritten. The impact preview is also directly readable for a draft.
[ApiController]
[Route("api/v1/tax-codes/{id}")]
public sealed class TaxRulePublicationsController(ITaxCodeRepository taxCodes, ITaxProfileService tax) : ControllerBase
{
    [HttpGet("impact-preview")]
    public IResult ImpactPreview(string id, DateOnly effectiveFrom)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("tax:read")) return Envelope.Fail("FORBIDDEN", "tax:read permission required.", 403);
        var anchor = taxCodes.Find(id);
        if (anchor is null) return Envelope.Fail("TAX_CODE_NOT_FOUND", $"Tax code {id} does not exist.", 404);
        var (preview, code, error) = tax.ImpactPreview(anchor.Code, effectiveFrom == default ? DateOnly.FromDateTime(DateTime.UtcNow) : effectiveFrom);
        return code is null ? Envelope.Ok(preview) : Envelope.Fail(code, error!, ErrorStatus.StatusFor(code));
    }

    [HttpGet("publications")]
    public IResult List(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("tax:read")) return Envelope.Fail("FORBIDDEN", "tax:read permission required.", 403);
        var anchor = taxCodes.Find(id);
        if (anchor is null) return Envelope.Fail("TAX_CODE_NOT_FOUND", $"Tax code {id} does not exist.", 404);
        return Envelope.Ok<object>(tax.ListPublications(anchor.Code));
    }

    [HttpPost("publications")]
    public IResult Draft(string id, DraftTaxPublicationRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("tax:write")) return (Envelope.FailBody("FORBIDDEN", "tax:write permission required."), 403);
        var (publication, code, error) = tax.DraftPublication(u, id, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(publication!), 201);
    });

    // approval = publish: the approver (≠ preparer, tax:publish) materializes the revision and
    // the impact preview in one commit
    [HttpPost("publications/{pubId}/approvals")]
    public IResult Approve(string id, string pubId) => Idem.Wrap(HttpContext, null, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("tax:publish")) return (Envelope.FailBody("FORBIDDEN", "tax:publish permission required."), 403);
        var (published, code, error) = tax.ApprovePublication(u, pubId);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(published!), 200);
    });
}

