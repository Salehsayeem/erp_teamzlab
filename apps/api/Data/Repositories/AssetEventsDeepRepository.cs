using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Data.Repositories;

// ASSETS-deep P3 store (051/053/056/057/058/059). State flips go through the Set helper so EF
// writes positional-record properties via their backing fields (see AssetsRepository); the
// reconciliation status column is the maker-checker token for the sign-off flip.
public sealed class AssetEventsDeepRepository(ErpDbContext db, EntityContext ec) : IAssetEventsDeepRepository
{
    private IQueryable<AssetRevaluation> RevalsScoped() =>
        db.Revaluations.Where(r => r.TenantId == ec.TenantId && r.LegalEntityId == ec.EntityId);

    private IQueryable<AssetDisposalHandoff> HandoffsScoped() =>
        db.DisposalHandoffs.Where(h => h.TenantId == ec.TenantId && h.LegalEntityId == ec.EntityId);

    private IQueryable<AssetLease> LeasesScoped() =>
        db.Leases.Where(l => l.TenantId == ec.TenantId && l.LegalEntityId == ec.EntityId);

    private IQueryable<AssetInsurancePolicy> PoliciesScoped() =>
        db.InsurancePolicies.Where(p => p.TenantId == ec.TenantId && p.LegalEntityId == ec.EntityId);

    public void AddRevaluation(AssetRevaluation revaluation) => db.Revaluations.Add(revaluation);
    public AssetRevaluation? FindRevaluation(string revaluationId) =>
        RevalsScoped().FirstOrDefault(r => r.Id == revaluationId);
    public List<AssetRevaluation> RevaluationsFor(string assetId) =>
        RevalsScoped().Where(r => r.AssetId == assetId).OrderBy(r => r.ProposedAt).ThenBy(r => r.Id).ToList();

    public void AddHandoff(AssetDisposalHandoff handoff) => db.DisposalHandoffs.Add(handoff);
    public AssetDisposalHandoff? FindHandoff(string handoffId) =>
        HandoffsScoped().FirstOrDefault(h => h.Id == handoffId);
    // 056 AC1: the UNIQUE (tenant, entity, external_transaction_id) index is the replay guard —
    // this app-level pre-check names the collision for the caller
    public AssetDisposalHandoff? FindHandoffByExternalId(string externalTransactionId) =>
        HandoffsScoped().FirstOrDefault(h => h.ExternalTransactionId == externalTransactionId);
    public void SetHandoffReceipt(object handoff, string receiptRef) =>
        db.Entry(handoff).Property(nameof(AssetDisposalHandoff.ReceiptRef)).CurrentValue = receiptRef;
    public List<AssetDisposalHandoff> AllHandoffs() =>
        HandoffsScoped().OrderBy(h => h.CreatedAt).ThenBy(h => h.Id).ToList();
    public void AddHandoffException(AssetDisposalHandoffException exception) => db.DisposalHandoffExceptions.Add(exception);
    public List<AssetDisposalHandoffException> HandoffExceptions() =>
        db.DisposalHandoffExceptions
            .Where(e => e.TenantId == ec.TenantId && e.LegalEntityId == ec.EntityId)
            .OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).ToList();

    public void AddLease(AssetLease lease) => db.Leases.Add(lease);
    public List<AssetLease> LeasesFor(string assetId) =>
        LeasesScoped().Where(l => l.AssetId == assetId).OrderBy(l => l.EffectiveDate).ThenBy(l => l.Id).ToList();

    public void AddInsurancePolicy(AssetInsurancePolicy policy) => db.InsurancePolicies.Add(policy);
    public List<AssetInsurancePolicy> PoliciesFor(string assetId) =>
        PoliciesScoped().Where(p => p.AssetId == assetId)
            .OrderByDescending(p => p.EffectiveFrom).ThenByDescending(p => p.Id).ToList();

    public void AddReconciliation(AssetRegisterReconciliation reconciliation) => db.RegisterReconciliations.Add(reconciliation);
    public AssetRegisterReconciliation? FindReconciliation(string reconciliationId) =>
        db.RegisterReconciliations.FirstOrDefault(r => r.Id == reconciliationId
            && r.TenantId == ec.TenantId && r.LegalEntityId == ec.EntityId);
    public void SetReconciliationSigned(object reconciliation, string reviewedBy, DateTimeOffset reviewedAt)
    {
        var entry = db.Entry(reconciliation);
        entry.Property(nameof(AssetRegisterReconciliation.Status)).CurrentValue = RegisterReconStatus.Completed;
        entry.Property(nameof(AssetRegisterReconciliation.ReviewedBy)).CurrentValue = reviewedBy;
        entry.Property(nameof(AssetRegisterReconciliation.ReviewedAt)).CurrentValue = reviewedAt;
    }

    // GL side of the recon (059): posted journals only — draft/pending journals are not ledger state
    public List<Journal> PostedJournals() =>
        db.Journals.Where(j => j.TenantId == ec.TenantId && j.LegalEntityId == ec.EntityId
                && j.Status == JournalStatus.Posted)
            .OrderBy(j => j.CreatedAt).ToList();

    public FiscalPeriod? FindPeriod(string periodIdOrName) =>
        db.FiscalPeriods.FirstOrDefault(p => (p.Id == periodIdOrName || p.Name == periodIdOrName)
            && p.TenantId == ec.TenantId && p.LegalEntityId == ec.EntityId);

    public AssetBook? FindBook(string bookId) =>
        db.AssetBooks.FirstOrDefault(b => b.Id == bookId
            && b.TenantId == ec.TenantId && b.LegalEntityId == ec.EntityId);

    // 053: the pending→approved flip is a status+token UPDATE — a stale second approval matches
    // zero rows and the caller's Save throws DbUpdateConcurrencyException (journal never re-posts)
    public void SetRevaluationApproved(object revaluation, string approvedBy, DateTimeOffset approvedAt, string journalId)
    {
        var entry = db.Entry(revaluation);
        entry.Property(nameof(AssetRevaluation.Status)).CurrentValue = AssetRevaluationStatus.Approved;
        entry.Property(nameof(AssetRevaluation.ApprovedBy)).CurrentValue = approvedBy;
        entry.Property(nameof(AssetRevaluation.ApprovedAt)).CurrentValue = approvedAt;
        entry.Property(nameof(AssetRevaluation.JournalId)).CurrentValue = journalId;
    }

    public List<AssetEvent> PendingAssetEvents() =>
        db.AssetEvents.Where(e => e.TenantId == ec.TenantId && e.LegalEntityId == ec.EntityId
                && e.JournalId == "" && (e.EventType == "capitalize" || e.EventType == "impair" || e.EventType == "dispose"))
            .ToList();

    public int PendingRevaluationCount() =>
        RevalsScoped().Count(r => r.Status == AssetRevaluationStatus.Pending);

    public List<AssetEvent> TransfersFor(string assetId) =>
        db.AssetEvents.Where(e => e.AssetId == assetId
                && e.TenantId == ec.TenantId && e.LegalEntityId == ec.EntityId && e.EventType == "transfer")
            .OrderBy(e => e.At).ThenBy(e => e.Id).ToList();

    public int Save() => db.SaveChanges();
}
