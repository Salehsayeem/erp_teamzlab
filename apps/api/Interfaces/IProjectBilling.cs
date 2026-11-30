using Erp.Api.Dtos;

namespace Erp.Api.Interfaces;

// ASSETS-deep P5 — project billing & revenue handoff (015/016/017/020). Q-A3: preparation and
// lineage ONLY — the invoice document + posting stay FINANCE/SALES-owned. Billing prep gates on
// the landed pmb:write permission; approval-class endpoints gate on projects:approve with
// maker-checker and an EF concurrency token on the milestone status. Every multi-write path
// commits in ONE SaveChanges; the fx resolver (exactly-one-or-block) is consumed for every
// conversion, never a silent fallback rate.
public interface IProjectBillingService
{
    // 015: milestones, evidence, maker-checked eligibility, once-per-contract-version requests
    object ListMilestones(string projectId);
    (object? data, string? code, string? message) CreateMilestone(CurrentUser user, string projectId, CreateMilestoneRequest request);
    (object? data, string? code, string? message) RecordEvidence(CurrentUser user, string projectId, string milestoneId, MilestoneEvidenceRequest request);
    (object? data, string? code, string? message) RevokeEvidence(CurrentUser approver, string projectId, string milestoneId, RevokeMilestoneEvidenceRequest request);
    (object? data, string? code, string? message) ApproveMilestone(CurrentUser approver, string projectId, string milestoneId);
    (object? data, string? code, string? message) CreateBillingRequest(CurrentUser user, string projectId, string milestoneId);

    // 016: effective-dated rate cards + the T&M billing run
    object ListRateCards(string projectId);
    (object? data, string? code, string? message) CreateRateCard(CurrentUser user, string projectId, CreateRateCardRequest request);
    object ListTmBillingRuns(string projectId);
    (object? data, string? code, string? message) CreateTmBillingRun(CurrentUser user, string projectId, CreateTmBillingRunRequest request);

    // 017: revrec export with idempotent batch replay and reason-coded exclusions
    (object? data, string? code, string? message) GetRevrecExport(string projectId, string batchId);
    (object? data, string? code, string? message, bool replay) CreateRevrecExport(CurrentUser user, string projectId, CreateRevrecExportRequest request);

    // 020: currency conversions with rate metadata, new-record revaluation, basis report
    object ListConversions(string projectId);
    (object? data, string? code, string? message) CreateConversion(CurrentUser user, string projectId, CreateCurrencyConversionRequest request);
    (object? data, string? code, string? message) RevalueConversion(CurrentUser user, string projectId, string conversionId, RevalueCurrencyConversionRequest request);
    object BasisReport(string projectId, string basis);
}
