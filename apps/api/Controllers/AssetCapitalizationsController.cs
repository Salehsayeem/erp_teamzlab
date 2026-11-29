using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// Line-level capitalization proposals (ERP-ASSETS-043/044-ext): PROC receipt-source lines by
// id (Q-A5 — read-only, no auto-drafted assets) or multi-asset CIP settlement allocations.
// Approvals ride the LANDED per-asset approval endpoint (maker-checker + race token there),
// so this controller only proposes — assets:write gate, Idempotency-Key honored.
[ApiController]
[Route("api/v1/asset-capitalizations")]
public sealed class AssetCapitalizationsController(IAssetCapitalizationService capitalizations) : ControllerBase
{
    [HttpPost]
    public IResult Propose(ProposeAssetCapitalizationRequest request) => Idem.Wrap(HttpContext, () =>
    {
        var err = Guards.Check(request.AssetId, "AssetId")
            ?? (request.Lines is not null && request.Lines.Count > 0 && request.Lines.Any(l => string.IsNullOrWhiteSpace(l.ReceiptLineId))
                ? "Every source line needs a receiptLineId." : null);
        if (err is not null) return (Envelope.FailBody("VALIDATION_ERROR", err), 400);
        var u = CurrentUser.From(HttpContext);
        if (!u.Has("assets:write")) return (Envelope.FailBody("FORBIDDEN", "assets:write permission required."), 403);
        var (data, code, message) = capitalizations.Propose(u, request);
        return code is null ? (Envelope.OkBody(data!), 201) : (Envelope.FailBody(code, message!), ErrorStatus.StatusFor(code));
    });
}
