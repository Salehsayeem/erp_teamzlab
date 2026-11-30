using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Data.Repositories;

// ASSETS-deep P7 store (see IFieldOpsRepository). State flips go through entry.Property writes
// so positional records update via backing fields (house AssetsRepository pattern).
public sealed class FieldOpsRepository(ErpDbContext db, EntityContext ec) : IFieldOpsRepository
{
    private IQueryable<T> Scoped<T>(IQueryable<T> set) where T : class =>
        set.Where(e => EF.Property<string>(e!, "TenantId") == ec.TenantId
                    && EF.Property<string>(e!, "LegalEntityId") == ec.EntityId);

    // 031 part transactions
    public void AddPartTx(WoPartTransaction tx) => db.WoPartTransactions.Add(tx);
    public WoPartTransaction? FindPartTx(string id) =>
        Scoped(db.WoPartTransactions).FirstOrDefault(t => t.Id == id);
    public List<WoPartTransaction> PartTxsFor(string workOrderId) =>
        Scoped(db.WoPartTransactions).Where(t => t.WorkOrderId == workOrderId)
            .OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).ToList();
    // open reservations count against availability (031 AC1) — issued/consumed/expired ones don't
    public decimal OpenReservedQty(string locationId, string itemSku) =>
        Scoped(db.WoPartTransactions).Where(t => t.LocationId == locationId && t.ItemSku == itemSku
                && t.Kind == WoPartTxKind.Reserve && t.Status == WoPartTxStatus.Reserved)
            .Sum(t => (decimal?)t.Qty) ?? 0m;
    public void SetPartTxStatus(object tx, WoPartTxStatus status, string? policyNote = null)
    {
        Set(tx, nameof(WoPartTransaction.Status), status);
        if (policyNote is not null) Set(tx, nameof(WoPartTransaction.PolicyNote), policyNote);
    }
    public void SetPartTxQty(object tx, decimal qty) => Set(tx, nameof(WoPartTransaction.Qty), qty);

    // 032 labor + expense lines
    public void AddLaborLine(WoLaborLine line) => db.WoLaborLines.Add(line);
    public WoLaborLine? FindLaborLine(string id) =>
        Scoped(db.WoLaborLines).FirstOrDefault(l => l.Id == id);
    public List<WoLaborLine> LaborLinesFor(string workOrderId) =>
        Scoped(db.WoLaborLines).Where(l => l.WorkOrderId == workOrderId).OrderBy(l => l.StartAt).ToList();
    public List<WoLaborLine> LaborLinesForTechnician(string technicianId) =>
        Scoped(db.WoLaborLines).Where(l => l.TechnicianId == technicianId).ToList();
    public void SetLaborApproved(object line, string costCategory, string chargeCategory, string by, DateTimeOffset at)
    {
        Set(line, nameof(WoLaborLine.Status), WoLineStatus.Approved);
        Set(line, nameof(WoLaborLine.CostCategory), costCategory);
        Set(line, nameof(WoLaborLine.ChargeCategory), chargeCategory);
        Set(line, nameof(WoLaborLine.ApprovedBy), by);
        Set(line, nameof(WoLaborLine.ApprovedAt), at);
    }
    public void AddExpenseLine(WoExpenseLine line) => db.WoExpenseLines.Add(line);
    public WoExpenseLine? FindExpenseLine(string id) =>
        Scoped(db.WoExpenseLines).FirstOrDefault(l => l.Id == id);
    public void SetExpenseApproved(object line, string chargeCategory, string by, DateTimeOffset at)
    {
        Set(line, nameof(WoExpenseLine.Status), WoLineStatus.Approved);
        Set(line, nameof(WoExpenseLine.ChargeCategory), chargeCategory);
        Set(line, nameof(WoExpenseLine.ApprovedBy), by);
        Set(line, nameof(WoExpenseLine.ApprovedAt), at);
    }

    // 034 notes
    public void AddNote(ServiceCaseNote note) => db.ServiceCaseNotes.Add(note);
    public ServiceCaseNote? FindNote(string id) =>
        Scoped(db.ServiceCaseNotes).FirstOrDefault(n => n.Id == id);
    public List<ServiceCaseNote> NotesFor(string caseId) =>
        Scoped(db.ServiceCaseNotes).Where(n => n.CaseId == caseId).OrderBy(n => n.CreatedAt).ToList();
    public void SetNoteVisibility(object note, NoteVisibility visibility, string by, DateTimeOffset at)
    {
        Set(note, nameof(ServiceCaseNote.Visibility), visibility);
        Set(note, nameof(ServiceCaseNote.VisibilityChangedBy), by);
        Set(note, nameof(ServiceCaseNote.VisibilityChangedAt), at);
    }

    // 035 notifications
    public ServiceNotificationPreference? FindPreference(string recipientId) =>
        Scoped(db.ServiceNotificationPreferences).FirstOrDefault(p => p.RecipientId == recipientId);
    public void UpsertPreference(ServiceNotificationPreference preference)
    {
        var existing = FindPreference(preference.RecipientId);
        if (existing is null) db.ServiceNotificationPreferences.Add(preference);
        else
        {
            Set(existing, nameof(ServiceNotificationPreference.Language), preference.Language);
            Set(existing, nameof(ServiceNotificationPreference.Channels), preference.Channels);
            Set(existing, nameof(ServiceNotificationPreference.OptedOutEvents), preference.OptedOutEvents);
            Set(existing, nameof(ServiceNotificationPreference.UpdatedBy), preference.UpdatedBy);
            Set(existing, nameof(ServiceNotificationPreference.UpdatedAt), preference.UpdatedAt);
        }
    }
    public void AddNotificationLog(ServiceNotificationLog log) => db.ServiceNotificationLogs.Add(log);
    public List<ServiceNotificationLog> NotificationsFor(string caseId) =>
        Scoped(db.ServiceNotificationLogs).Where(l => l.CaseId == caseId).OrderBy(l => l.SentAt).ToList();

    // 036 field sync
    public void AddBatch(FieldSyncBatch batch) => db.FieldSyncBatches.Add(batch);
    public List<FieldSyncBatch> AllBatches() =>
        Scoped(db.FieldSyncBatches).OrderByDescending(b => b.CreatedAt).Take(50).ToList();
    public FieldSyncConflict? FindClientMutation(string clientMutationId) =>
        Scoped(db.FieldSyncConflicts).FirstOrDefault(c => c.ClientMutationId == clientMutationId);
    public void AddConflict(FieldSyncConflict conflict) => db.FieldSyncConflicts.Add(conflict);
    public void SetWorkOrderRequestedWork(object workOrder, string requestedWork) =>
        Set(workOrder, "RequestedWork", requestedWork);

    // 038 charge candidates
    public void AddChargeCandidate(WoChargeCandidate candidate) => db.WoChargeCandidates.Add(candidate);
    public WoChargeCandidate? FindChargeCandidate(string workOrderId, string sourceEntryType, string sourceEntryId) =>
        Scoped(db.WoChargeCandidates).FirstOrDefault(c =>
            c.WorkOrderId == workOrderId && c.SourceEntryType == sourceEntryType && c.SourceEntryId == sourceEntryId);
    public List<WoChargeCandidate> ChargeCandidatesFor(string workOrderId) =>
        Scoped(db.WoChargeCandidates).Where(c => c.WorkOrderId == workOrderId).OrderBy(c => c.Id).ToList();

    // 039 acceptance evidence
    public void AddEvidence(WoAcceptanceEvidence evidence) => db.WoAcceptanceEvidence.Add(evidence);
    public WoAcceptanceEvidence? FindEvidence(string id) =>
        Scoped(db.WoAcceptanceEvidence).FirstOrDefault(e => e.Id == id);
    public List<WoAcceptanceEvidence> EvidenceFor(string workOrderId) =>
        Scoped(db.WoAcceptanceEvidence).Where(e => e.WorkOrderId == workOrderId).ToList();

    // 040 PM plans + generations
    public void AddPlan(PmPlan plan) => db.PmPlans.Add(plan);
    public PmPlan? FindPlan(string id) => Scoped(db.PmPlans).FirstOrDefault(p => p.Id == id);
    public List<PmPlan> AllPlans() =>
        Scoped(db.PmPlans).OrderBy(p => p.CreatedAt).ToList();
    public void SetPlanRevision(object plan, int intervalDays, int version)
    {
        Set(plan, nameof(PmPlan.IntervalDays), intervalDays);
        Set(plan, nameof(PmPlan.Version), version);
    }
    public void AddGeneration(PmGeneration generation) => db.PmGenerations.Add(generation);
    public List<PmGeneration> GenerationsFor(string planId) =>
        Scoped(db.PmGenerations).Where(g => g.PlanId == planId).ToList();

    public int Save() => db.SaveChanges();

    private void Set<T>(object entity, string name, T value) => db.Entry(entity).Property(name).CurrentValue = value;
}
