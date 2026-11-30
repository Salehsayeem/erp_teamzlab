using Erp.Api.Dtos;

namespace Erp.Api.Interfaces;

// ASSETS-deep P3 store: book revaluations (053), external disposal handoffs + exception queue
// (056), lease facts (057), insurance policy versions (058), register-vs-GL reconciliations
// (059), and the transfer-event read for the as-of custody report (051). Every lookup is
// tenant+entity scoped; mutations stage into the caller's SaveChanges (one transaction with the
// journal they belong to).
public interface IAssetEventsDeepRepository
{
    // revaluations (053)
    void AddRevaluation(AssetRevaluation revaluation);
    AssetRevaluation? FindRevaluation(string revaluationId);
    List<AssetRevaluation> RevaluationsFor(string assetId);

    // disposal handoffs + exception queue (056)
    void AddHandoff(AssetDisposalHandoff handoff);
    AssetDisposalHandoff? FindHandoff(string handoffId);
    AssetDisposalHandoff? FindHandoffByExternalId(string externalTransactionId);
    void SetHandoffReceipt(object handoff, string receiptRef);
    List<AssetDisposalHandoff> AllHandoffs();
    void AddHandoffException(AssetDisposalHandoffException exception);
    List<AssetDisposalHandoffException> HandoffExceptions();

    // lease + insurance facts (057/058)
    void AddLease(AssetLease lease);
    List<AssetLease> LeasesFor(string assetId);
    void AddInsurancePolicy(AssetInsurancePolicy policy);
    List<AssetInsurancePolicy> PoliciesFor(string assetId);

    // register reconciliations (059) + the GL/register read seams they consume
    void AddReconciliation(AssetRegisterReconciliation reconciliation);
    AssetRegisterReconciliation? FindReconciliation(string reconciliationId);
    void SetReconciliationSigned(object reconciliation, string reviewedBy, DateTimeOffset reviewedAt);
    void SetRevaluationApproved(object revaluation, string approvedBy, DateTimeOffset approvedAt, string journalId); // token flip
    List<Journal> PostedJournals(); // GL side — control-account scan over posted journals
    FiscalPeriod? FindPeriod(string periodIdOrName); // id or label (RunDepreciation convention)
    AssetBook? FindBook(string bookId); // revaluation/recon projections carry the book code
    List<AssetEvent> PendingAssetEvents(); // unposted proposals (059 AC2)
    int PendingRevaluationCount(); // pending revaluations are unposted ledger candidates too
    List<AssetEvent> TransfersFor(string assetId); // as-of custody history (051 AC3)

    int Save();
}

// P3 — as-of custody history (051), book revaluations with linked corrections (053), external
// disposal handoffs with the exception queue (056), lease + insurance labeled-measure facts
// (057/058). Approvals ride the assets:write/assets:approve maker-checker gates.
public interface IAssetEventsDeepService
{
    (object? data, string? code, string? message) CustodyAsOf(string assetId, DateOnly date);
    (object? data, string? code, string? message) ProposeRevaluation(CurrentUser user, string assetId, ProposeRevaluationRequest request);
    object ListRevaluations(string assetId);
    (object? data, string? code, string? message) ApproveRevaluation(CurrentUser approver, string assetId, string revaluationId);
    (object? data, bool replayed, string? code, string? message) CreateHandoff(CurrentUser user, CreateDisposalHandoffRequest request);
    object ListHandoffs();
    (object? data, string? code, string? message) LinkReceipt(CurrentUser user, string handoffId, LinkHandoffReceiptRequest request);
    object ExceptionQueue();
    (object? data, string? code, string? message) CreateLease(CurrentUser user, CreateAssetLeaseRequest request);
    (object? data, string? code, string? message) LeaseFacts(string assetId);
    (object? data, string? code, string? message) CreateInsurancePolicy(CurrentUser user, CreateInsurancePolicyRequest request);
    (object? data, string? code, string? message) InsuranceReport(string assetId, int noticeWindowDays);
}

// 059 — register-vs-GL reconciliation with sign-off gates (provisional while the GL period is
// open, out-of-balance blocked, preparer ≠ reviewer).
public interface IAssetRegisterReconService
{
    (object? data, string? code, string? message) Prepare(CurrentUser user, CreateRegisterReconciliationRequest request);
    (object? data, string? code, string? message) Report(string reconciliationId);
    (object? data, string? code, string? message) SignOff(CurrentUser approver, string reconciliationId);
}
