using Erp.Api.Dtos;

namespace Erp.Api.Interfaces;

// ASSETS-deep P4 — project cost control (003ext/005/006/007/010/011/012/013/014). Every
// multi-write path commits in ONE SaveChanges; consumption paths run the 013 identity
// (available = budget − actuals − included commitments) on concurrency tokens so a
// concurrent pair cannot double-spend.
public interface IProjectCostService
{
    // 003ext: single-level WBS groups + the authorized reclassification of posted work
    object ListWbsGroups(string projectId);
    (object? data, string? code, string? message) CreateWbsGroup(CurrentUser user, string projectId, CreateWbsGroupRequest request);
    (object? data, string? code, string? message) Reclassify(CurrentUser user, string projectId, string groupId, ReclassifyTaskRequest request);

    // 005: versioned baselines, variance vs snapshot, "unbaselined" label
    object ListBaselines(string projectId);
    object BaselineVariance(string projectId);
    (object? data, string? code, string? message) CreateBaseline(CurrentUser user, string projectId, CreateBaselineRequest request);
    (object? data, string? code, string? message) ApproveBaseline(CurrentUser approver, string projectId, string baselineId);

    // 006/013: budget lines by project+category+period with consumption control
    object ListBudgetLines(string projectId);
    (object? data, string? code, string? message) CreateBudgetLine(CurrentUser user, string projectId, CreateBudgetLineRequest request);

    // 007: role demand + named assignments with capacity rules
    object ListAssignments(string projectId);
    (object? data, string? code, string? message) CreateAssignment(CurrentUser user, string projectId, CreateAssignmentRequest request);

    // 010: expenses with evidence threshold and the FINANCE fx-rates resolver
    object ListExpenses(string projectId);
    (object? data, string? code, string? message) CreateExpense(CurrentUser user, string projectId, CreateExpenseRequest request);

    // 011: commitments once per (source id, version), amendments with history, releases
    object ListCommitments(string projectId);
    (object? data, string? code, string? message, bool replay) CreateCommitment(CurrentUser user, string projectId, CreateCommitmentRequest request);
    (object? data, string? code, string? message) AmendCommitment(CurrentUser user, string projectId, string commitmentId, AmendCommitmentRequest request);
    (object? data, string? code, string? message) ReleaseCommitment(CurrentUser user, string projectId, string commitmentId, ReleaseCommitmentRequest request);
    (object? data, string? code, string? message) ApproveCommitment(CurrentUser approver, string projectId, string commitmentId);

    // 012: idempotent actuals, linked reversals, closed-period routing to the current period
    object ListActuals(string projectId);
    (object? data, string? code, string? message, bool replay) CreateActual(CurrentUser user, string projectId, CreateActualRequest request);
    (object? data, string? code, string? message) ReverseActual(CurrentUser user, string projectId, string actualId, ReverseActualRequest request);
    (object? data, string? code, string? message) ApproveActual(CurrentUser approver, string projectId, string actualId);

    // 014: change requests, non-effective until decided
    object ListChangeRequests(string projectId);
    (object? data, string? code, string? message) CreateChangeRequest(CurrentUser user, string projectId, CreateChangeRequestRequest request);
    (object? data, string? code, string? message) ApproveChangeRequest(CurrentUser approver, string projectId, string changeRequestId);
    (object? data, string? code, string? message) RejectChangeRequest(CurrentUser approver, string projectId, string changeRequestId, RejectChangeRequestRequest request);
}

// Q-A4: ASSETS-owned project timesheets consuming PEOPLE workers — 008 capture guards,
// 009 submit/return/approve with the freeze + maker-checker + self-approval block.
public interface IProjectTimesheetService
{
    object ListTimeEntries(string projectId);
    (object? data, string? code, string? message) CreateTimeEntry(CurrentUser user, string projectId, CreateProjectTimeEntryRequest request);
    (object? data, string? code, string? message) AdjustTimeEntry(CurrentUser user, string projectId, string entryId, AdjustProjectTimeEntryRequest request);

    object ListTimesheets(string projectId);
    (object? data, string? code, string? message) CreateTimesheet(CurrentUser user, string projectId, CreateTimesheetRequest request);
    (object? data, string? code, string? message) Submit(CurrentUser user, string projectId, string timesheetId, SubmitTimesheetRequest request);
    (object? data, string? code, string? message) Approve(CurrentUser approver, string projectId, string timesheetId, ApproveTimesheetRequest request);
    (object? data, string? code, string? message) Return(CurrentUser approver, string projectId, string timesheetId, ReturnTimesheetRequest request);
}
