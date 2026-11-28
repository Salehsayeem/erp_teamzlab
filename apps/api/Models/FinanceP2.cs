namespace Erp.Api;

// --- FINANCE-deep P2 tax (033/034/036/039/040/041/042): jurisdictional tax profiles with
// exemption evidence and withholding, effective-dated rule publication with impact preview,
// return-mapping workpapers, recovery splits and a flag-only reconciliation.
// Tenant+entity on every table; jurisdiction/profile/evidence/mapping/liability ids come from
// the shared doc_ sequences (doc_tjr/doc_tpf/doc_tev/doc_trn/doc_whl); publications, workpapers
// and recovery classifications use deterministic natural ids (EinvoiceSubmission convention).

// 035: the jurisdictional rounding method — HalfUp (AwayFromZero, the landed journal engine's
// behavior) vs HalfEven (banker's rounding); golden fixtures pin the midpoint difference.
public enum TaxRoundingMethod { HalfUp, HalfEven }

// 033: what a profile does for a transaction; Withholding carries its own rate (040)
public enum TaxTreatment { Standard, Reduced, Zero, Exempt, Withholding }

// 034/040: exemption certificates and withholding certificates share one evidence registry
public enum TaxEvidenceKind { Exemption, Withholding }

// 042: a draft rule is not applied until approved+published — Draft rows carry the revision
// payload; approval materializes the Version++ revision row and stores the impact preview.
public enum TaxPublicationStatus { Draft, Published }

// 033: minimal jurisdiction registry (Q-F1 ratified: code/name/country + profile attrs; the
// full D-01 decision stays open). RequiredFacts are the mandatory facts a transaction must
// carry for resolution (missing → blocked, 033 AC1); provisional evidence holds are a
// jurisdiction policy switch (034 edge).
public record TaxJurisdiction(string Id, string TenantId, string LegalEntityId, string Code, string Name, string Country,
    TaxRoundingMethod RoundingMethod, string[] RequiredFacts, bool AllowProvisionalEvidence,
    string CreatedBy, DateTimeOffset CreatedAt);

// 033: an explicitly configured profile — jurisdiction + treatment + the tax code rule it references
// (no universal country-rate fallback lives anywhere in resolution)
public record TaxProfile(string Id, string TenantId, string LegalEntityId, string JurisdictionCode, string Name,
    TaxTreatment Treatment, string TaxCodeCode, decimal? WithholdingRatePct, string CreatedBy, DateTimeOffset CreatedAt);

// 034: exemption/zero-rating (and withholding, 040) evidence — basis reason, evidence reference,
// validity window and counterparty scope; resolution validates expiry + scope on the test date
public record TaxEvidence(string Id, string TenantId, string LegalEntityId, TaxEvidenceKind Kind,
    string JurisdictionCode, string CounterpartyId, string Reason, string EvidenceRef,
    DateOnly ValidFrom, DateOnly ValidTo, string CreatedBy, DateTimeOffset CreatedAt);

// 042: one row per controlled rule change (draft → published). Approval ≠ preparation
// (maker-checked); the impact preview over open documents is captured at publish time and the
// stored JSON never mutates afterwards. Status is an EF concurrency token (finance.md rule).
public record TaxRulePublication(string Id, string TenantId, string LegalEntityId, string Code,
    decimal RatePct, TaxBasis Basis, bool Recoverable, DateOnly EffectiveFrom, DateOnly? EffectiveTo,
    string? Reason, TaxPublicationStatus Status, string PreparedBy,
    string? ApprovedBy = null, DateTimeOffset? ApprovedAt = null, string? PublishedRevisionId = null, string? ImpactJson = null);

// 036: a versioned mapping of tax code families to jurisdictional return boxes; a changed
// mapping is a NEW row (Version++) — snapshots created from older versions are immutable.
public record TaxReturnMapping(string Id, string TenantId, string LegalEntityId, string JurisdictionCode,
    int Version, string BoxesJson, string CreatedBy, DateTimeOffset CreatedAt);

// 036: a workpaper snapshot — box totals computed from the eligible posted components of one
// period under one mapping version; rows are created, never updated (reproducibility).
public record TaxWorkpaper(string Id, string TenantId, string LegalEntityId, string PeriodId,
    string MappingId, int MappingVersion, string JurisdictionCode, string BoxesJson,
    int SourceCount, decimal Total, string CreatedBy, DateTimeOffset CreatedAt);

// 039: one recovery decision per source line — the percentage split must make recoverable +
// nonrecoverable sum EXACTLY to the source component (non = source − recoverable by construction)
public record TaxRecoveryClassification(string Id, string TenantId, string LegalEntityId, string JournalId,
    int LineIndex, string TaxCodeId, decimal SourceAmount, decimal RecoverablePct,
    decimal RecoverableAmount, decimal NonrecoverableAmount, string? Reason, string ClassifiedBy, DateTimeOffset ClassifiedAt);

// 040: a computed withholding liability linked to its source payment, with the unrounded basis,
// the rate, the jurisdiction rounding method used and the certificate it relied on
public record WithholdingLiability(string Id, string TenantId, string LegalEntityId, string PaymentRef,
    string JurisdictionCode, string CounterpartyId, decimal Basis, decimal RatePct, decimal Withheld,
    TaxRoundingMethod Method, string CertificateRef, string ComputedBy, DateTimeOffset ComputedAt);
