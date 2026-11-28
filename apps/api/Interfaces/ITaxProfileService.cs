using Erp.Api.Dtos;

namespace Erp.Api.Interfaces;

// FINANCE-deep P2 tax: jurisdictions/profiles/resolution (033), evidences (034), controlled
// publications + impact preview (042), return mappings/workpapers (036), recovery splits (039),
// withholding computations (040), the flag-only reconciliation (041) and the monitors (037/038).
public interface ITaxProfileService
{
    object ListJurisdictions();
    (TaxJurisdiction? jurisdiction, string? code, string? message) CreateJurisdiction(CurrentUser user, CreateTaxJurisdictionRequest request);
    object ListProfiles();
    (TaxProfile? profile, string? code, string? message) CreateProfile(CurrentUser user, CreateTaxProfileRequest request);
    (object? result, string? code, string? message) Resolve(CurrentUser user, ResolveTaxProfileRequest request);
    object ListEvidences();
    (TaxEvidence? evidence, string? code, string? message) CreateEvidence(CurrentUser user, CreateTaxEvidenceRequest request);

    object ListPublications(string code);
    (object? preview, string? code, string? message) ImpactPreview(string code, DateOnly effectiveFrom);
    (TaxRulePublication? publication, string? code, string? message) DraftPublication(CurrentUser user, string taxCodeId, DraftTaxPublicationRequest request);
    (object? published, string? code, string? message) ApprovePublication(CurrentUser user, string pubId);

    object ListMappings(string? jurisdictionCode);
    (TaxReturnMapping? mapping, string? code, string? message) CreateMapping(CurrentUser user, CreateTaxReturnMappingRequest request);
    object ListWorkpapers(string periodId);
    (object? workpaper, string? code, string? message) CreateWorkpaper(CurrentUser user, string periodId, CreateTaxWorkpaperRequest request);
    (object? recon, string? code, string? message) Reconcile(string periodId);

    (TaxRecoveryClassification? classification, string? code, string? message) CreateClassification(CurrentUser user, CreateRecoveryClassificationRequest request);
    (object? view, string? code, string? message) RecoveryView(string periodId);

    object ListWithholdings();
    (WithholdingLiability? liability, string? code, string? message) ComputeWithholding(CurrentUser user, CreateWithholdingRequest request);

    object EinvoiceBoard();
    (object? export, string? code, string? message) AuditExport(CurrentUser user, string? schema, string periodId);
}
