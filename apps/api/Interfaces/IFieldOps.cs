using Erp.Api.Dtos;

namespace Erp.Api.Interfaces;

// ASSETS-deep P7 store: part transactions (031), labor/expense lines (032), case notes (034),
// notification log/preferences (035), field-sync batches/conflicts (036), charge candidates
// (038), acceptance evidence (039), PM plans/generations (040). Every lookup is tenant+entity
// scoped; mutations stage into the caller's SaveChanges. The INVENTORY stock ledger and the MFG
// MF7 feed stay owned by their domains — consumed, never reshaped.
public interface IFieldOpsRepository
{
    // 031 part transactions
    void AddPartTx(WoPartTransaction tx);
    WoPartTransaction? FindPartTx(string id);
    List<WoPartTransaction> PartTxsFor(string workOrderId);
    decimal OpenReservedQty(string locationId, string itemSku);
    void SetPartTxStatus(object tx, WoPartTxStatus status, string? policyNote = null);
    void SetPartTxQty(object tx, decimal qty);

    // 032 labor + expense lines
    void AddLaborLine(WoLaborLine line);
    WoLaborLine? FindLaborLine(string id);
    List<WoLaborLine> LaborLinesFor(string workOrderId);
    List<WoLaborLine> LaborLinesForTechnician(string technicianId);
    void SetLaborApproved(object line, string costCategory, string chargeCategory, string by, DateTimeOffset at);
    void AddExpenseLine(WoExpenseLine line);
    WoExpenseLine? FindExpenseLine(string id);
    void SetExpenseApproved(object line, string chargeCategory, string by, DateTimeOffset at);

    // 034 notes
    void AddNote(ServiceCaseNote note);
    ServiceCaseNote? FindNote(string id);
    List<ServiceCaseNote> NotesFor(string caseId);
    void SetNoteVisibility(object note, NoteVisibility visibility, string by, DateTimeOffset at);

    // 035 notifications
    ServiceNotificationPreference? FindPreference(string recipientId);
    void UpsertPreference(ServiceNotificationPreference preference);
    void AddNotificationLog(ServiceNotificationLog log);
    List<ServiceNotificationLog> NotificationsFor(string caseId);

    // 036 field sync
    void AddBatch(FieldSyncBatch batch);
    List<FieldSyncBatch> AllBatches();
    FieldSyncConflict? FindClientMutation(string clientMutationId);
    void AddConflict(FieldSyncConflict conflict);
    void SetWorkOrderRequestedWork(object workOrder, string requestedWork);

    // 038 charge candidates
    void AddChargeCandidate(WoChargeCandidate candidate);
    WoChargeCandidate? FindChargeCandidate(string workOrderId, string sourceEntryType, string sourceEntryId);
    List<WoChargeCandidate> ChargeCandidatesFor(string workOrderId);

    // 039 acceptance evidence
    void AddEvidence(WoAcceptanceEvidence evidence);
    WoAcceptanceEvidence? FindEvidence(string id);
    List<WoAcceptanceEvidence> EvidenceFor(string workOrderId);

    // 040 PM plans + generations
    void AddPlan(PmPlan plan);
    PmPlan? FindPlan(string id);
    List<PmPlan> AllPlans();
    void SetPlanRevision(object plan, int intervalDays, int version);
    void AddGeneration(PmGeneration generation);
    List<PmGeneration> GenerationsFor(string planId);

    int Save();
}

// 031/032/034/035/038/039 — the technician loop, communication discipline, billing prep
public interface IFieldOpsService
{
    (object? data, string? code, string? message) ReservePart(CurrentUser user, string workOrderId, CreatePartReservationRequest request);
    (object? data, string? code, string? message) IssuePart(CurrentUser user, string workOrderId, CreatePartIssueRequest request);
    (object? data, string? code, string? message) ReturnPart(CurrentUser user, string workOrderId, CreatePartReturnRequest request);
    object PartTxsFor(string workOrderId, string kind);
    (object? data, string? code, string? message) SubmitLabor(CurrentUser user, string workOrderId, CreateLaborLineRequest request);
    (object? data, string? code, string? message) ApproveLabor(CurrentUser user, string workOrderId, string lineId, ApproveLaborLineRequest request);
    (object? data, string? code, string? message) SubmitExpense(CurrentUser user, string workOrderId, CreateExpenseLineRequest request);
    (object? data, string? code, string? message) ApproveExpense(CurrentUser user, string workOrderId, string lineId, ApproveExpenseLineRequest request);
    (object? data, string? code, string? message) AddNote(CurrentUser user, string caseId, CreateCaseNoteRequest request);
    object NotesFor(CurrentUser user, string caseId); // server-side visibility filter (034 AC1)
    (object? data, string? code, string? message) ChangeNoteVisibility(CurrentUser user, string noteId, ChangeNoteVisibilityRequest request);
    (object? data, string? code, string? message) NoteAttachment(CurrentUser user, string noteId);
    (object? data, string? code, string? message) UpsertPreference(CurrentUser user, UpsertNotificationPreferenceRequest request);
    (object? data, string? code, string? message) Send(CurrentUser user, SendNotificationRequest request);
    object NotificationsFor(string caseId);
    (object? data, bool existing, string? code, string? message) CreateChargeCandidates(CurrentUser user, string workOrderId, CreateChargeCandidatesRequest request);
    object ChargeCandidatesFor(string workOrderId);
    (object? data, string? code, string? message) AddAcceptanceEvidence(CurrentUser user, string workOrderId, CreateAcceptanceEvidenceRequest request);
    (object? data, string? code, string? message) EvidenceDetail(string workOrderId, string evidenceId);
}

// 036 — offline-safe sync with conflicts
public interface IFieldSyncService
{
    (object? data, string? code, string? message) UploadBatch(CurrentUser user, CreateFieldSyncBatchRequest request);
    object Batches();
}

// 040 — PM plans, generations, MF7 emission
public interface IPmPlanService
{
    (object? data, string? code, string? message) Create(CurrentUser user, CreatePmPlanRequest request);
    object List();
    (object? data, string? code, string? message) Revise(CurrentUser user, string planId, RevisePmPlanRequest request);
    (object? data, bool existing, string? code, string? message) Generate(CurrentUser user, string planId, GeneratePmRequest request);
}
