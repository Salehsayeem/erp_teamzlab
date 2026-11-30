using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// ASSETS-deep P6 (brief §5: catalog / installed-base / entitlements / taxonomy). Catalog
// maintenance is assets:write; request resolution and reads are cases:read (021 security
// separation). Entitlement rules are assets:write, determinations evaluate + persist as
// cases:write (request-level users can never ALTER entitlements — they only read coverage).
[ApiController]
[Route("api/v1/service-offerings")]
public sealed class ServiceOfferingsController(IServiceOfferingService offerings) : ControllerBase
{
    [HttpGet]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        return u.Has("cases:read")
            ? Envelope.Ok<object>(offerings.ListOfferings())
            : Envelope.Fail("FORBIDDEN", "cases:read permission required.", 403);
    }

    // 021 AC1/AC2/AC3 + edge: active-version resolution for new intake
    [HttpGet("resolve")]
    public IResult Resolve([FromQuery] string channel, [FromQuery] string category, [FromQuery] string? code)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:read")) return Envelope.Fail("FORBIDDEN", "cases:read permission required.", 403);
        var (data, err, message) = offerings.ResolveOffering(channel, category, code);
        return err is null ? Envelope.Ok<object>(data!) : Envelope.Fail(err, message!, ErrorStatus.StatusFor(err));
    }

    [HttpPost]
    public IResult Create(CreateServiceOfferingRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = offerings.CreateOffering(u, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/retirements")]
    public IResult Retire(string id) => Idem.Wrap(HttpContext, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = offerings.RetireOffering(u, id);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });
}

// 022: customer installed-base assets — serial uniqueness by configured scope, manufacturer
// serial preserved as entered, account links access-checked, effective-dated state history.
[ApiController]
[Route("api/v1/installed-base-assets")]
public sealed class InstalledBaseAssetsController(IServiceOfferingService offerings) : ControllerBase
{
    [HttpPost]
    public IResult Create(CreateInstalledBaseAssetRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = offerings.CreateInstalledBase(u, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpGet("{id}")]
    public IResult Get(string id)
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:read")) return Envelope.Fail("FORBIDDEN", "cases:read permission required.", 403);
        var (data, code, message) = offerings.InstalledBaseDetail(id);
        return code is null ? Envelope.Ok<object>(data!) : Envelope.Fail(code, message!, ErrorStatus.StatusFor(code));
    }

    [HttpPost("{id}/status-changes")]
    public IResult StatusChange(string id, IbaStatusChangeRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = offerings.ChangeInstalledBaseState(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });
}

// 025 + 033: entitlement rules/determinations and the diagnosis/resolution taxonomy.
[ApiController]
[Route("api/v1")]
public sealed class ServiceEntitlementsController(IServiceOfferingService offerings) : ControllerBase
{
    [HttpPost("entitlement-rules")]
    public IResult AddRule(CreateEntitlementRuleRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = offerings.AddEntitlementRule(u, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("entitlement-determinations")]
    public IResult Determine(EntitlementDeterminationRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("cases:write")) return (Envelope.FailBody("FORBIDDEN", "cases:write permission required."), 403);
        var (data, code, message) = offerings.DetermineEntitlement(u, request);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("service-taxonomy-codes")]
    public IResult AddTaxonomyCode(CreateTaxonomyCodeRequest request) => Idem.Wrap(HttpContext, request, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = offerings.CreateTaxonomyCode(u, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("service-taxonomy-codes/{id}/retirements")]
    public IResult RetireTaxonomyCode(string id) => Idem.Wrap(HttpContext, () =>
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = offerings.RetireTaxonomyCode(u, id);
        return code is null ? (Envelope.OkBody(data!), 200) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });
}
