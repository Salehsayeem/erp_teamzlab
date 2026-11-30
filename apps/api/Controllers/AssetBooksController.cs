using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// Asset books (ERP-ASSETS-042) and their effective-dated method policies (046).
// Configuration is finance-admin territory: create gates on assets:approve (the maker-only
// R-ASSETS2 drafts nothing here), reads gate on assets:read. Names book/currency/basis/policy
// version in every response (042 AC3).
[ApiController]
[Route("api/v1/asset-books")]
public sealed class AssetBooksController(IAssetBooksService books) : ControllerBase
{
    [HttpGet]
    public IResult List()
    {
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:read")) return Envelope.Fail("FORBIDDEN", "assets:read permission required.", 403);
        return Envelope.Ok<object>(books.ListBooks());
    }

    [HttpPost]
    public IResult Create(CreateAssetBookRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var err = Guards.Check(request.Code, "Code", 40) ?? Guards.Check(request.Name, "Name")
            ?? Guards.Check(request.Currency, "Currency", 10) ?? Guards.Check(request.Basis, "Basis", 20);
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:approve")) return (Envelope.FailBody("FORBIDDEN", "assets:approve permission required."), 403);
        var (data, code, message) = books.CreateBook(u, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });

    [HttpPost("{id}/policies")]
    public IResult AddPolicy(string id, AddBookPolicyRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var err = Guards.Check(request.Method, "Method")
            ?? (request.UsefulLifeMonths <= 0 ? "UsefulLifeMonths must be greater than 0." : null);
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:approve")) return (Envelope.FailBody("FORBIDDEN", "assets:approve permission required."), 403);
        var (data, code, message) = books.AddPolicy(u, id, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });
}
