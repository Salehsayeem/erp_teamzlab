using System.Text.Json;
using Erp.Api.Data;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

// ERP-ASSETS-059 — book-by-book reconciliation between the asset register and the GL control
// accounts (1600 cost / 1500 accumulated depreciation). Register-minus-ledger variance with
// drill-down rows in the stored snapshot; unposted/rejected/out-of-balance counts identified
// separately; the GL period not final → provisional label and final sign-off blocked; a
// non-zero variance blocks sign-off; completion stores preparer/reviewer/snapshot id.
// Sign-off writes NO journal — the period gate here is the 059 edge (final vs provisional),
// not the posting lock.
public sealed class AssetRegisterReconService(
    IAssetsRepository assets, IAssetEventsDeepRepository deep, IAssetBooksService books,
    INumberSeries numbers, IAuditRepository audit, EntityContext ec) : IAssetRegisterReconService
{
    private const string CostAccount = "1600";
    private const string AccumAccount = "1500";

    public (object? data, string? code, string? message) Prepare(CurrentUser user, CreateRegisterReconciliationRequest request)
    {
        var err = Guards.Check(request.PeriodId, "PeriodId");
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var (book, bookErr, bookMessage) = books.ResolveBook(request.BookCode); // null → corporate default
        if (book is null) return (null, bookErr, bookMessage);
        var period = deep.FindPeriod(request.PeriodId);

        // register side: live register rows (disposed assets had their cost/accum written off —
        // the disposal journal already removed them from the control accounts)
        var registerRows = assets.AllAssets(null)
            .Where(a => a.Status != AssetStatus.Disposed)
            .OrderBy(a => a.Id).ToList();
        var registerCost = registerRows.Sum(a => a.Cost);
        var registerAccum = registerRows.Sum(a => a.AccumulatedDepreciation);

        // ledger side: control-account balances over POSTED journals. 1600 is debit-normal
        // (Dr−Cr); 1500 accumulated depreciation is CREDIT-normal — the landed depreciation and
        // impairment journals credit it (AssetService), so its balance is summed Cr−Dr to come
        // out as the positive contra magnitude the register side carries (C1 fix round 1).
        var journalRows = deep.PostedJournals()
            .Select(j => (Journal: j,
                Cost: j.Lines.Where(l => l.AccountCode == CostAccount).Sum(l => l.Debit - l.Credit),
                Accum: j.Lines.Where(l => l.AccountCode == AccumAccount).Sum(l => l.Credit - l.Debit)))
            .ToList();
        var ledgerCost = journalRows.Sum(r => r.Cost);
        var ledgerAccum = journalRows.Sum(r => r.Accum);
        // NBV identity: (cost − contra-accum) register vs (1600 debit balance − 1500 contra
        // magnitude) ledger; both accum terms are positive credit-normal magnitudes (C1 fix)
        var variance = (registerCost - registerAccum) - (ledgerCost - ledgerAccum);

        // 059 AC2: unposted / rejected / out-of-balance identified separately
        var unposted = deep.PendingAssetEvents().Count + deep.PendingRevaluationCount();
        var rejected = deep.HandoffExceptions().Count;
        var outOfBalance = journalRows.Count(r => r.Journal.Lines.Sum(l => l.Debit) != r.Journal.Lines.Sum(l => l.Credit));

        var snapshotId = $"ARS-{Guid.NewGuid().ToString("N")[..12]}"; // immutable report snapshot reference (059 AC3)
        var drilldown = new
        {
            assets = registerRows.Select(a => new { assetId = a.Id, a.Cost, a.AccumulatedDepreciation }).ToList(),
            journals = journalRows.Where(r => r.Cost != 0m || r.Accum != 0m)
                // deltas carry the account's own normal-balance sign: 1600 Dr−Cr, 1500 Cr−Dr (contra)
                .Select(r => new { journalId = r.Journal.Id, memo = r.Journal.Memo, cost1600Delta = r.Cost, accum1500Delta = r.Accum }).ToList(),
        };
        var recon = new AssetRegisterReconciliation(numbers.Next("arr"), ec.TenantId, ec.EntityId,
            book.Id, request.PeriodId, RegisterReconStatus.Provisional, registerCost, registerAccum,
            ledgerCost, ledgerAccum, variance, unposted, rejected, outOfBalance,
            snapshotId, JsonSerializer.Serialize(drilldown), user.Id, DateTimeOffset.UtcNow, null, null, user.Id, DateTimeOffset.UtcNow);
        deep.AddReconciliation(recon);
        audit.Log(user, "prepare", "asset_register_reconciliation", recon.Id,
            $"Register reconciliation prepared for book '{book.Code}' period {request.PeriodId}: variance {variance:0.00} "
            + $"(unposted {unposted}, rejected {rejected}, out-of-balance {outOfBalance}); snapshot {snapshotId}");
        deep.Save();
        return (new { reconciliation = ProjRecon(recon, book.Code, period), drilldown }, null, null);
    }

    public (object? data, string? code, string? message) Report(string reconciliationId)
    {
        var recon = deep.FindReconciliation(reconciliationId);
        if (recon is null) return (null, "REGISTER_RECON_NOT_FOUND", "Register reconciliation not found.");
        var drilldown = recon.SnapshotJson is null ? null : JsonSerializer.Deserialize<object>(recon.SnapshotJson);
        return (new
        {
            reconciliation = ProjRecon(recon, deep.FindBook(recon.BookId)?.Code, deep.FindPeriod(recon.PeriodId)),
            drilldown,
        }, null, null);
    }

    public (object? data, string? code, string? message) SignOff(CurrentUser approver, string reconciliationId)
    {
        var recon = deep.FindReconciliation(reconciliationId);
        if (recon is null) return (null, "REGISTER_RECON_NOT_FOUND", "Register reconciliation not found.");
        if (recon.Status == RegisterReconStatus.Completed)
            return (null, "ASSET_STATE_ERROR", $"Reconciliation {reconciliationId} was already signed off.");
        if (recon.PreparedBy == approver.Id)
            return (null, "APPROVAL_MAKER_CHECKER", "Maker-checker: the preparer cannot review their own reconciliation.");
        if (!approver.Has("assets:approve"))
            return (null, "FORBIDDEN", "assets:approve permission required.");
        if (recon.Variance != 0m) // AC2: mismatch blocks sign-off — the line-level report stays for investigation
            return (null, "REGISTER_RECON_OUT_OF_BALANCE",
                $"Register-minus-ledger variance is {recon.Variance:0.00}; resolve the drift before final sign-off (059 AC2).");
        var period = deep.FindPeriod(recon.PeriodId);
        if (period is null || period.Status != PeriodStatus.Closed) // 059 edge: GL period not final
            return (null, "GL_PERIOD_NOT_FINAL",
                $"GL period '{recon.PeriodId}' is {(period is null ? "not identifiable" : period.Status.ToString())}; "
                + "the reconciliation stays provisional and final sign-off is blocked (059 edge).");

        deep.SetReconciliationSigned(recon, approver.Id, DateTimeOffset.UtcNow); // status token UPDATE
        audit.Log(approver, "sign-off", "asset_register_reconciliation", recon.Id,
            $"Final sign-off by {approver.Email} on snapshot {recon.SnapshotId}; reconciliation {recon.Id} completed");
        try
        {
            deep.Save();
        }
        catch (DbUpdateConcurrencyException)
        {
            return (null, "ASSET_STATE_ERROR",
                $"Reconciliation {reconciliationId} was already signed off; the retry carried a stale snapshot and wrote nothing.");
        }
        return (ProjRecon(recon, deep.FindBook(recon.BookId)?.Code, period), null, null);
    }

    private static object ProjRecon(AssetRegisterReconciliation r, string? bookCode, FiscalPeriod? period) => new
    {
        r.Id, r.BookId, bookCode, r.PeriodId,
        status = r.Status.ToString(),
        provisional = period is null || period.Status != PeriodStatus.Closed, // 059 edge label
        periodState = period?.Status.ToString(),
        r.RegisterCost, r.RegisterAccumulated, r.LedgerCost, r.LedgerAccumulated, r.Variance,
        r.UnpostedCount, r.RejectedCount, r.OutOfBalanceCount,
        r.SnapshotId, r.PreparedBy, r.PreparedAt, r.ReviewedBy, r.ReviewedAt,
    };
}
