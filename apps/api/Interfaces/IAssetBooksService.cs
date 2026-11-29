using Erp.Api.Dtos;

namespace Erp.Api.Interfaces;

// ASSETS-deep P1 (042/046/047/049/050): per-book configuration + the schedule engine.
// House tuple shape (data, code, message) everywhere; money paths run inside the caller's
// SaveChanges so journal + schedule stamps + run row commit atomically.
public interface IAssetBooksService
{
    // configuration (assets:approve gates in the controller)
    object ListBooks();
    (object? data, string? code, string? message) CreateBook(CurrentUser user, CreateAssetBookRequest request);
    (object? data, string? code, string? message) AddPolicy(CurrentUser user, string bookId, AddBookPolicyRequest request);

    // projections + proposals (assets:read / assets:write gates in the controller)
    (object? data, string? code, string? message) Schedules(string assetId, string? bookCode);
    (object? data, string? code, string? message) ProposeLifeReassessment(CurrentUser user, string assetId, ProposeLifeReassessmentRequest request);
    object ListLifeReassessments(string assetId); // P1 detail screen: pending/known reassessments
    (object? data, string? code, string? message) ApproveLifeReassessment(CurrentUser approver, string assetId, string reassessmentId);
    (object? data, string? code, string? message) CreateTaxProfile(CurrentUser user, string assetId, CreateAssetTaxProfileRequest request);
    object ListRuns();

    // engine hooks consumed by AssetService (the landed depreciation run + disposal cutoff)
    (AssetBook? book, string? code, string? message) ResolveBook(string? bookCode); // null code → corporate
    (List<(FixedAsset Asset, DepreciationSchedule Line)> Lines, string? code, string? message) PrepareRunLines(
        List<FixedAsset> assets, AssetBook book, string periodId, FiscalPeriod? targetPeriod, DateTimeOffset now);
    void SetSchedulePosted(DepreciationSchedule line, string journalId);
    void DropFutureSchedules(string assetId); // 047 AC3 disposal cutoff — unposted lines only
}
