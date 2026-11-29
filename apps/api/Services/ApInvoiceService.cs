using Erp.Api.Data;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;

namespace Erp.Api.Services;

// FINANCE-deep P3 (019/020/021/022): supplier invoice capture with duplicate control, two-way
// match against procurement balances with named holds, and approval posting the balanced AP
// journal. Implementation lands with the GREEN commit — the RED commit ships the contract
// scaffold so the failing tests compile and run.
public sealed class ApInvoiceService(
    ErpDbContext db, EntityContext ec, INumberSeries numbers, IAuditRepository audit,
    IAccountRepository accounts, ITaxCodeRepository taxCodes, ITaxProfileService tax,
    ISupplierService suppliers, IPaymentProvider provider) : IApInvoiceService
{
    private const string ApAccount = "2100";
    private const string InputVatAccount = "1450";

    public object List() => throw new NotSupportedException("P3 GREEN pending");

    public object? Find(string invoiceId) => throw new NotSupportedException("P3 GREEN pending");

    public (SupplierInvoice? invoice, string? code, string? message) Capture(CurrentUser user, CaptureSupplierInvoiceRequest request) =>
        throw new NotSupportedException("P3 GREEN pending");

    public (object? match, string? code, string? message) Match(CurrentUser user, string invoiceId) =>
        throw new NotSupportedException("P3 GREEN pending");

    public (object? approved, string? code, string? message) Approve(CurrentUser user, string invoiceId) =>
        throw new NotSupportedException("P3 GREEN pending");

    public (object? invoice, string? code, string? message) OverrideDuplicate(CurrentUser user, string invoiceId, DuplicateOverrideRequest request) =>
        throw new NotSupportedException("P3 GREEN pending");

    public (object? registration, string? code, string? message) RegisterTax(CurrentUser user, string supplierId, SupplierTaxRegistrationRequest request) =>
        throw new NotSupportedException("P3 GREEN pending");

    public (object? supplier, string? code, string? message) ActivateTax(CurrentUser user, string supplierId) =>
        throw new NotSupportedException("P3 GREEN pending");
}
