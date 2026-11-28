namespace Erp.Api.Services;

// 035: deterministic tax component math over the jurisdiction's configured rounding method.
// HalfUp matches the landed journal engine (AwayFromZero, scale 2); HalfEven is banker's
// rounding for jurisdictions that configure it. Exact decimal — never locale separators.
public static class TaxMath
{
    public const int Scale = 2;

    public static decimal Component(decimal basis, decimal ratePct, TaxRoundingMethod method) =>
        decimal.Round(basis * ratePct / 100m, Scale,
            method == TaxRoundingMethod.HalfUp ? MidpointRounding.AwayFromZero : MidpointRounding.ToEven);
}
