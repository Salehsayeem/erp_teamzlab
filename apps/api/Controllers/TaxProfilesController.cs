using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// FINANCE-deep P2 tax routes (partition §5: FINANCE owns jurisdictions/profiles/evidence/
// publications/workpapers/recovery/withholding/exports). Every route is tenant+entity-scoped
// server-side via EntityContext; reads gate on tax:read, writes on tax:write — publish/
// approve-class actions gate on tax:publish (R-FIN only; R-FIN2 is the maker role).

[ApiController]
[Route("api/v1/tax-jurisdictions")]
public sealed class TaxJurisdictionsController(ITaxProfileService tax) : ControllerBase
{
    [HttpGet]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        return u.Has("tax:read")
            ? Envelope.Ok<object>(tax.ListJurisdictions())
            : Envelope.Fail("FORBIDDEN", "tax:read permission required.", 403);
    }

    [HttpPost]
    public IResult Create(CreateTaxJurisdictionRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("tax:write")) return (Envelope.FailBody("FORBIDDEN", "tax:write permission required."), 403);
        var (jurisdiction, code, error) = tax.CreateJurisdiction(u, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(jurisdiction!), 201);
    });
}

[ApiController]
[Route("api/v1/tax-profiles")]
public sealed class TaxProfilesController(ITaxProfileService tax) : ControllerBase
{
    [HttpGet]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        return u.Has("tax:read")
            ? Envelope.Ok<object>(tax.ListProfiles())
            : Envelope.Fail("FORBIDDEN", "tax:read permission required.", 403);
    }

    [HttpPost]
    public IResult Create(CreateTaxProfileRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("tax:write")) return (Envelope.FailBody("FORBIDDEN", "tax:write permission required."), 403);
        var (profile, code, error) = tax.CreateProfile(u, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(profile!), 201);
    });

    // 033 AC1/AC2 + 034: facts-driven resolution — blocked on missing mandatory facts,
    // review-required on conflicting applicable profiles, evidence-gated for exempt treatments
    [HttpPost("resolve")]
    public IResult Resolve(ResolveTaxProfileRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("tax:read")) return (Envelope.FailBody("FORBIDDEN", "tax:read permission required."), 403);
        var (result, code, error) = tax.Resolve(u, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(result!), 200);
    });
}

[ApiController]
[Route("api/v1/tax-evidences")]
public sealed class TaxEvidencesController(ITaxProfileService tax) : ControllerBase
{
    [HttpGet]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        return u.Has("tax:read")
            ? Envelope.Ok<object>(tax.ListEvidences())
            : Envelope.Fail("FORBIDDEN", "tax:read permission required.", 403);
    }

    [HttpPost]
    public IResult Create(CreateTaxEvidenceRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("tax:write")) return (Envelope.FailBody("FORBIDDEN", "tax:write permission required."), 403);
        var (evidence, code, error) = tax.CreateEvidence(u, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(evidence!), 201);
    });
}

[ApiController]
[Route("api/v1/tax-returns/{period}")]
public sealed class TaxReturnsController(ITaxProfileService tax) : ControllerBase
{
    [HttpGet("workpapers")]
    public IResult ListWorkpapers(string period)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("tax:read")) return Envelope.Fail("FORBIDDEN", "tax:read permission required.", 403);
        return Envelope.Ok<object>(tax.ListWorkpapers(period));
    }

    [HttpPost("workpapers")]
    public IResult CreateWorkpaper(string period, CreateTaxWorkpaperRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("tax:write")) return (Envelope.FailBody("FORBIDDEN", "tax:write permission required."), 403);
        var (workpaper, code, error) = tax.CreateWorkpaper(u, period, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(workpaper!), 201);
    });

    // 041: flag-only reconciliation — never mutates posted data
    [HttpGet("reconciliation")]
    public IResult Reconcile(string period)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("tax:read")) return Envelope.Fail("FORBIDDEN", "tax:read permission required.", 403);
        var (recon, code, error) = tax.Reconcile(period);
        return code is null ? Envelope.Ok(recon) : Envelope.Fail(code, error!, ErrorStatus.StatusFor(code));
    }
}

[ApiController]
[Route("api/v1/tax-return-mappings")]
public sealed class TaxReturnMappingsController(ITaxProfileService tax) : ControllerBase
{
    [HttpGet]
    public IResult List([FromQuery] string? jurisdictionCode)
    {
        var u = CurrentUser.From(HttpContext);
        return u.Has("tax:read")
            ? Envelope.Ok<object>(tax.ListMappings(jurisdictionCode))
            : Envelope.Fail("FORBIDDEN", "tax:read permission required.", 403);
    }

    [HttpPost]
    public IResult Create(CreateTaxReturnMappingRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("tax:write")) return (Envelope.FailBody("FORBIDDEN", "tax:write permission required."), 403);
        var (mapping, code, error) = tax.CreateMapping(u, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(mapping!), 201);
    });
}

[ApiController]
[Route("api/v1/tax-recovery-classifications")]
public sealed class TaxRecoveryClassificationsController(ITaxProfileService tax) : ControllerBase
{
    // 039 AC2: the reporting view — classified splits + components HELD for a missing decision
    [HttpGet]
    public IResult View([FromQuery] string period)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("tax:read")) return Envelope.Fail("FORBIDDEN", "tax:read permission required.", 403);
        var (view, code, error) = tax.RecoveryView(period);
        return code is null ? Envelope.Ok(view) : Envelope.Fail(code, error!, ErrorStatus.StatusFor(code));
    }

    [HttpPost]
    public IResult Create(CreateRecoveryClassificationRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("tax:write")) return (Envelope.FailBody("FORBIDDEN", "tax:write permission required."), 403);
        var (classification, code, error) = tax.CreateClassification(u, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(classification!), 201);
    });
}

[ApiController]
[Route("api/v1/withholding-computations")]
public sealed class WithholdingComputationsController(ITaxProfileService tax) : ControllerBase
{
    [HttpGet]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        return u.Has("tax:read")
            ? Envelope.Ok<object>(tax.ListWithholdings())
            : Envelope.Fail("FORBIDDEN", "tax:read permission required.", 403);
    }

    // 040 (Q-F9): per-transaction compute; certificate gating blocks per policy
    [HttpPost]
    public IResult Create(CreateWithholdingRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("tax:write")) return (Envelope.FailBody("FORBIDDEN", "tax:write permission required."), 403);
        var (liability, code, error) = tax.ComputeWithholding(u, request);
        return code is not null ? (Envelope.FailBody(code, error!), ErrorStatus.StatusFor(code)) : (Envelope.OkBody(liability!), 201);
    });
}

[ApiController]
[Route("api/v1/tax-monitors")]
public sealed class TaxMonitorsController(ITaxProfileService tax) : ControllerBase
{
    // 037: submission-state board over the existing einvoice rows (read-only, Q-F7 stub depth)
    [HttpGet("einvoices")]
    public IResult EinvoiceBoard()
    {
        var u = CurrentUser.From(HttpContext);
        return u.Has("tax:read")
            ? Envelope.Ok(tax.EinvoiceBoard())
            : Envelope.Fail("FORBIDDEN", "tax:read permission required.", 403);
    }
}

[ApiController]
[Route("api/v1/tax-audit-exports")]
public sealed class TaxAuditExportsController(ITaxProfileService tax) : ControllerBase
{
    // 038: structured audit export — schema-gated, period-scoped, audit-logged
    [HttpGet]
    public IResult Export([FromQuery] string? schema, [FromQuery] string period)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("tax:read")) return Envelope.Fail("FORBIDDEN", "tax:read permission required.", 403);
        var (export, code, error) = tax.AuditExport(u, schema, period);
        return code is null ? Envelope.Ok(export) : Envelope.Fail(code, error!, ErrorStatus.StatusFor(code));
    }
}
