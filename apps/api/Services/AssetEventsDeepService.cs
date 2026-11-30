using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Erp.Api.Data;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

// ASSETS-deep P3 (ERP-ASSETS-051/053/055/056/057/058): as-of custody history over the landed
// transfer events, book-specific revaluations with linked corrections, external disposal
// handoffs with the exception queue, and lease/insurance facts as LABELED measures (never book
// value inputs). Revaluation approvals post balanced journals under the shared period lock and
// write the journal + register effect in ONE SaveChanges (finance.md); the register effect
// applies to corporate-basis books only (042 AC2 book isolation). 059 lives in
// AssetRegisterReconService.
public sealed class AssetEventsDeepService(
    IAssetsRepository assets, IAssetEventsDeepRepository deep, IJournalRepository journals,
    IAssetBooksService books, INumberSeries numbers, IAuditRepository audit, EntityContext ec,
    ErpDbContext db) : IAssetEventsDeepService
{
    private const int DefaultNoticeWindowDays = 30; // 058 AC2 notice window (per-call override)

    // ---- 051: as-of custody report -------------------------------------------------------

    public (object? data, string? code, string? message) CustodyAsOf(string assetId, DateOnly date)
    {
        var asset = assets.FindAsset(assetId);
        if (asset is null) return (null, "ASSET_NOT_FOUND", "Fixed asset not found.");
        var asOf = new DateTimeOffset(date.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero); // end of the as-of day
        var transfers = deep.TransfersFor(assetId);
        var applied = transfers.Where(t => t.At <= asOf).ToList();
        if (applied.Count > 0)
        {
            var latest = applied[^1];
            return (new
            {
                assetId, date,
                custodianId = latest.ActorId, // accountable actor for the custody at that instant
                locationId = latest.ToLocationId,
                effectiveAt = latest.At,
                basis = "event-history",
                sourceEventId = latest.Id,
            }, null, null);
        }
        // before any recorded transfer: the from-side of the earliest transfer, else the register
        var historical = transfers.Count > 0 ? transfers[0].FromLocationId : asset.LocationId;
        return (new
        {
            assetId, date, custodianId = (string?)null, locationId = historical,
            effectiveAt = (DateTimeOffset?)null,
            basis = transfers.Count > 0 ? "pre-history" : "register",
            sourceEventId = (string?)null,
        }, null, null);
    }

    // ---- 053: book revaluations -----------------------------------------------------------

    public (object? data, string? code, string? message) ProposeRevaluation(
        CurrentUser user, string assetId, ProposeRevaluationRequest request)
    {
        var asset = assets.FindAsset(assetId);
        if (asset is null) return (null, "ASSET_NOT_FOUND", "Fixed asset not found.");
        if (asset.Status != AssetStatus.Active)
            return (null, "ASSET_STATE_ERROR", $"Only active assets can be revalued (current: {asset.Status}).");
        var (book, bookCode, bookMessage) = books.ResolveBook(request.BookCode);
        if (book is null) return (null, bookCode, bookMessage);
        if (string.IsNullOrWhiteSpace(request.EvidenceRef))
            return (null, "VALIDATION_ERROR", "Valuation evidence is required for a revaluation (053 AC1).");
        if (request.AdjustmentAmount == 0m)
            return (null, "VALIDATION_ERROR", "AdjustmentAmount must be non-zero.");
        var carrying = asset.Cost - asset.AccumulatedDepreciation;
        if (request.AdjustmentAmount < -carrying)
            return (null, "VALIDATION_ERROR", $"A downward revaluation cannot exceed the carrying value of {carrying:0.00}.");

        var target = ResolveReversalTarget(assetId, book.Id, request.ReversalOfRevaluationId, request.AdjustmentAmount,
            out var reversalCode, out var reversalMessage);
        if (reversalCode is not null) return (null, reversalCode, reversalMessage);

        var reval = new AssetRevaluation(numbers.Next("arv"), ec.TenantId, ec.EntityId, assetId, book.Id,
            request.AdjustmentAmount, request.EvidenceRef.Trim(), request.Reason,
            AssetRevaluationStatus.Pending, "", user.Id, DateTimeOffset.UtcNow, null, null,
            target?.Id);
        deep.AddRevaluation(reval);
        audit.Log(user, "propose", "asset_revaluation", reval.Id,
            $"Revaluation {request.AdjustmentAmount:0.00} proposed for {assetId} on book '{book.Code}' (evidence {reval.EvidenceRef})"
            + (reval.ReversalOfId is null ? "" : $"; corrects {reval.ReversalOfId}"));
        deep.Save();
        return (new { revaluation = ProjReval(reval, book.Code), preview = Preview(asset, reval, book, target) }, null, null);
    }

    // 053 AC3: a correction pairs a POSTED revaluation of the same asset+book exactly
    private AssetRevaluation? ResolveReversalTarget(string assetId, string bookId, string? reversalOfId,
        decimal adjustment, out string? code, out string? message)
    {
        code = null;
        message = null;
        if (string.IsNullOrWhiteSpace(reversalOfId)) return null;
        var target = deep.FindRevaluation(reversalOfId);
        if (target is null || target.AssetId != assetId || target.BookId != bookId)
        {
            code = "VALIDATION_ERROR";
            message = "A correction must reference a posted revaluation of the same asset and book.";
            return null;
        }
        if (target.Status != AssetRevaluationStatus.Approved)
        {
            code = "VALIDATION_ERROR";
            message = "Only a posted (approved) revaluation can be corrected.";
            return null;
        }
        if (deep.RevaluationsFor(assetId).Any(r => r.ReversalOfId == target.Id))
        {
            code = "ASSET_STATE_ERROR";
            message = $"Revaluation {reversalOfId} already has a linked correction.";
            return null;
        }
        if (adjustment != -target.AdjustmentAmount)
        {
            code = "VALIDATION_ERROR";
            message = $"A correction must pair the target exactly: adjustment must be {-target.AdjustmentAmount:0.00}.";
            return null;
        }
        return target;
    }

    public object ListRevaluations(string assetId) => deep.RevaluationsFor(assetId)
        .Select(r => ProjReval(r, deep.FindBook(r.BookId)?.Code)).ToList();

    public (object? data, string? code, string? message) ApproveRevaluation(
        CurrentUser approver, string assetId, string revaluationId)
    {
        var asset = assets.FindAsset(assetId);
        if (asset is null) return (null, "ASSET_NOT_FOUND", "Fixed asset not found.");
        var reval = deep.FindRevaluation(revaluationId);
        if (reval is null || reval.AssetId != assetId)
            return (null, "REVALUATION_NOT_FOUND", "Revaluation not found.");
        if (asset.Status != AssetStatus.Active) // finding-2 idiom: re-enforce the propose guard —
            return (null, "ASSET_STATE_ERROR", $"Only active assets can be revalued (current: {asset.Status}).");
        if (reval.Status != AssetRevaluationStatus.Pending)
            return (null, "ASSET_STATE_ERROR", $"Revaluation {revaluationId} was already approved (posted events are immutable — 053 AC3).");
        if (reval.ProposedBy == approver.Id)
            return (null, "APPROVAL_MAKER_CHECKER", "Maker-checker: the proposer cannot approve their own revaluation.");
        if (!approver.Has("assets:approve"))
            return (null, "FORBIDDEN", "assets:approve permission required.");
        var book = deep.FindBook(reval.BookId);
        if (book is null) return (null, "BOOK_NOT_FOUND", "Asset book not found.");

        // the approval posts a balanced journal — the shared period lock applies (finance.md)
        var (periodCode, periodMessage) = FinanceGuards.EnsurePeriodOpen(db, ec, DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime));
        if (periodCode is not null) return (null, periodCode, periodMessage);

        var target = reval.ReversalOfId is null ? null : deep.FindRevaluation(reval.ReversalOfId);
        var amount = Math.Abs(reval.AdjustmentAmount);
        // non-reversal: the adjustment sign picks the pair; a reversal MIRRORS the target's
        // original pair (target-up → Dr 1700 / Cr 1600; target-down → Dr 1500 / Cr 6600)
        var targetUp = target is null ? reval.AdjustmentAmount > 0 : target.AdjustmentAmount > 0;
        var lines = targetUp
            ? new[] { new JournalLine("1600", "Fixed Asset - Cost", amount, 0), new JournalLine("1700", "Revaluation Surplus", 0, amount) }
            : new[] { new JournalLine("6600", "Impairment Loss", amount, 0), new JournalLine("1500", "Accumulated Depreciation", 0, amount) };
        if (target is not null) lines = lines.Select(l => new JournalLine(l.AccountCode, l.AccountName, l.Credit, l.Debit)).ToArray();
        var journal = new Journal(numbers.Next("J"), ec.TenantId, ec.EntityId, JournalStatus.Posted,
            $"Asset revaluation {assetId} ({reval.Id})", lines, DateTimeOffset.UtcNow, approver.Id);
        journals.Add(journal);

        // register effect on the corporate book only (042 AC2); a reversal UNDOES the target's effect
        if (book.Basis == "corporate")
        {
            if (target is null)
            {
                if (targetUp) assets.SetAssetCost(asset, asset.Cost + amount);
                else assets.SetAssetAccumulated(asset, asset.AccumulatedDepreciation + amount);
            }
            else if (targetUp) assets.SetAssetCost(asset, asset.Cost - amount);
            else assets.SetAssetAccumulated(asset, asset.AccumulatedDepreciation - amount);
        }
        deep.SetRevaluationApproved(reval, approver.Id, DateTimeOffset.UtcNow, journal.Id); // status+token flip
        audit.Log(approver, "approve", "asset_revaluation", reval.Id,
            $"Revaluation approved by {approver.Email}: {reval.AdjustmentAmount:0.00} on {assetId} (book '{book.Code}'); journal {journal.Id}");
        audit.Emit(approver, "assets.asset.revalued", new { assetId, revaluationId, adjustment = reval.AdjustmentAmount, journalId = journal.Id });
        try
        {
            deep.Save(); // journal + register effect + approval stamp in ONE transaction
        }
        catch (DbUpdateConcurrencyException)
        {
            return (null, "ASSET_STATE_ERROR",
                $"Revaluation {revaluationId} was already approved; the retry carried a stale snapshot and wrote nothing.");
        }
        return (new { revaluation = ProjReval(reval, book.Code), journalId = journal.Id }, null, null);
    }

    // ---- 056: external disposal handoffs + exception queue --------------------------------

    public (object? data, bool replayed, string? code, string? message) CreateHandoff(
        CurrentUser user, CreateDisposalHandoffRequest request)
    {
        var err = Guards.Check(request.AssetId, "AssetId") ?? Guards.Check(request.DisposalEventId, "DisposalEventId")
            ?? Guards.Check(request.ExternalTransactionId, "ExternalTransactionId", 120);
        if (err is not null) return (null, false, "VALIDATION_ERROR", err);

        // 056 AC1: replay by external transaction id answers the SAME handoff, nothing duplicated
        var existing = deep.FindHandoffByExternalId(request.ExternalTransactionId);
        if (existing is not null)
            return (new { handoff = HandoffProjection(existing, replayed: true) }, true, null, null);

        var asset = assets.FindAsset(request.AssetId);
        if (asset is null) return (null, false, "ASSET_NOT_FOUND", "Fixed asset not found.");
        var evt = assets.FindEvent(request.DisposalEventId);
        if (evt is null || evt.AssetId != request.AssetId || evt.EventType != "dispose")
            return (null, false, "ASSET_EVENT_NOT_FOUND", "Asset event not found.");
        if (evt.JournalId == "")
            return (null, false, "ASSET_STATE_ERROR", "The disposal event is not approved yet; handoffs ride approved disposals only.");

        var (status, exceptions) = ValidateCandidates(evt.JournalId, request.Lines, user);
        var handoff = new AssetDisposalHandoff(numbers.Next("adh"), ec.TenantId, ec.EntityId,
            request.ExternalTransactionId, request.AssetId, request.DisposalEventId, evt.Amount,
            asset.Cost - asset.AccumulatedDepreciation, evt.JournalId, status,
            PayloadHash(request), request.CorrelationId, request.ReceiptRef, user.Id, DateTimeOffset.UtcNow);
        deep.AddHandoff(handoff);
        foreach (var exception in exceptions)
            deep.AddHandoffException(exception with { HandoffId = handoff.Id });
        audit.Log(user, "create", "asset_disposal_handoff", handoff.Id,
            $"Handoff {request.ExternalTransactionId} for disposal {request.DisposalEventId}: {status}"
            + (exceptions.Count > 0 ? $" with {exceptions.Count} exception(s)" : ""));
        try
        {
            deep.Save(); // handoff + exception rows together
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            // concurrent handoff committed first (unique external-transaction id is the guard);
            // the transaction is aborted after 23505, so the retry — not a follow-up query here —
            // replays the winner's acknowledged handoff (056 AC1)
            return (null, false, "ASSET_STATE_ERROR",
                $"A handoff with external transaction id '{request.ExternalTransactionId}' committed concurrently; retry with a NEW Idempotency-Key to receive it (056 AC1).");
        }
        return (new { handoff = HandoffProjection(handoff, replayed: false) }, false, null, null);
    }

    // 056 AC2: every candidate must be balanced AND mapped to the disposal journal's own account
    // set — failures land in the visible exception queue and post NOTHING
    private (DisposalHandoffStatus, List<AssetDisposalHandoffException>) ValidateCandidates(
        string journalId, List<DisposalHandoffLineRequest>? lines, CurrentUser user)
    {
        var exceptions = new List<AssetDisposalHandoffException>();
        if (lines is null || lines.Count == 0) return (DisposalHandoffStatus.Acknowledged, exceptions);
        var mapped = journals.Find(journalId)?.Lines.Select(l => l.AccountCode).ToHashSet() ?? [];
        var debit = lines.Sum(l => l.Debit);
        var credit = lines.Sum(l => l.Credit);
        if (debit != credit)
            exceptions.Add(new AssetDisposalHandoffException(numbers.Next("adhe"), ec.TenantId, ec.EntityId, "",
                "UNBALANCED", $"Candidate lines carry Dr {debit:0.00} / Cr {credit:0.00}.", user.Id, DateTimeOffset.UtcNow));
        foreach (var line in lines.Where(l => !mapped.Contains(l.AccountCode)))
            exceptions.Add(new AssetDisposalHandoffException(numbers.Next("adhe"), ec.TenantId, ec.EntityId, "",
                "UNMAPPED", $"Account {line.AccountCode} is not part of the disposal journal mapping.", user.Id, DateTimeOffset.UtcNow));
        return (exceptions.Count > 0 ? DisposalHandoffStatus.Exception : DisposalHandoffStatus.Acknowledged, exceptions);
    }

    public object ListHandoffs()
    {
        var handoffs = deep.AllHandoffs();
        var assetsById = handoffs.Select(h => h.AssetId).Distinct()
            .ToDictionary(id => id, id => assets.FindAsset(id));
        return handoffs.Select(h => new
        {
            h.Id, h.ExternalTransactionId, h.AssetId, h.DisposalEventId, h.Proceeds, h.CarryingValue,
            h.JournalId, status = h.Status.ToString(), h.ReceiptRef,
            settlementPending = assetsById.GetValueOrDefault(h.AssetId)?.SettlementPending ?? false,
            h.CreatedBy, h.CreatedAt,
        }).ToList();
    }

    public (object? data, string? code, string? message) LinkReceipt(
        CurrentUser user, string handoffId, LinkHandoffReceiptRequest request)
    {
        var handoff = deep.FindHandoff(handoffId);
        if (handoff is null) return (null, "DISPOSAL_HANDOFF_NOT_FOUND", "Disposal handoff not found.");
        var err = Guards.Check(request.ReceiptRef, "ReceiptRef");
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        if (handoff.ReceiptRef is not null)
            return (null, "ASSET_STATE_ERROR", $"Handoff {handoffId} is already linked to receipt {handoff.ReceiptRef}.");

        // 056 edge: the later receipt links to the EXISTING disposal — no repost, no new journal
        deep.SetHandoffReceipt(handoff, request.ReceiptRef);
        var asset = assets.FindAsset(handoff.AssetId);
        if (asset is not null) assets.SetAssetSettlementPending(asset, false); // final settlement arrived
        audit.Log(user, "link", "asset_disposal_handoff", handoff.Id,
            $"Receipt {request.ReceiptRef} linked to handoff {handoffId} (disposal {handoff.DisposalEventId}); no repost");
        assets.Save();
        return (HandoffProjection(handoff, replayed: false), null, null);
    }

    public object ExceptionQueue() => deep.HandoffExceptions().Select(e => new
    {
        e.Id, e.HandoffId,
        externalTransactionId = deep.FindHandoff(e.HandoffId)?.ExternalTransactionId,
        e.ReasonCode, e.Detail, e.CreatedBy, e.CreatedAt,
    }).ToList();

    // ---- 057: lease facts -------------------------------------------------------------------

    public (object? data, string? code, string? message) CreateLease(CurrentUser user, CreateAssetLeaseRequest request)
    {
        // 057 AC3: the fixed-asset module never derives lease liability or term — a payload
        // carrying either is refused outright, not silently ignored
        if (request.LeaseLiability is not null || request.LeaseTermMonths is not null)
            return (null, "LEASE_MEASUREMENT_UNSUPPORTED",
                "The fixed-asset module does not derive lease liability or lease term (057 AC3) — lease measurement stays with the lease/accounting policy component.");
        var err = Guards.Check(request.ContractRef, "ContractRef") ?? Guards.Check(request.SourceVersion, "SourceVersion", 60);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var asset = assets.FindAsset(request.AssetId);
        if (asset is null) return (null, "ASSET_NOT_FOUND", "Fixed asset not found.");
        var (book, bookCode, bookMessage) = books.ResolveBook(request.BookCode);
        if (book is null) return (null, bookCode, bookMessage);

        var lease = new AssetLease(numbers.Next("ale"), ec.TenantId, ec.EntityId, request.AssetId,
            request.ContractRef, request.Lessor, request.StartDate, request.EndDate, request.EffectiveDate,
            book.Id, request.SourceVersion, user.Id, DateTimeOffset.UtcNow);
        deep.AddLease(lease);
        audit.Log(user, "import", "asset_lease", lease.Id,
            $"Lease schedule imported for {request.AssetId}: contract {request.ContractRef} source {request.SourceVersion} on book '{book.Code}'");
        deep.Save();
        return (ProjLease(lease, book.Code), null, null);
    }

    public (object? data, string? code, string? message) LeaseFacts(string assetId)
    {
        var asset = assets.FindAsset(assetId);
        if (asset is null) return (null, "ASSET_NOT_FOUND", "Fixed asset not found.");
        var leases = deep.LeasesFor(assetId);
        return (new
        {
            assetId,
            ownershipStatus = leases.Count > 0 ? "Leased" : "Owned", // 057 AC1
            leaseContractRef = leases.Count > 0 ? leases[^1].ContractRef : null,
            leases = leases.Select(l => ProjLease(l, deep.FindBook(l.BookId)?.Code)).ToList(),
        }, null, null);
    }

    // ---- 058: insurance facts -----------------------------------------------------------------

    public (object? data, string? code, string? message) CreateInsurancePolicy(
        CurrentUser user, CreateInsurancePolicyRequest request)
    {
        var err = Guards.Check(request.PolicyNumber, "PolicyNumber") ?? Guards.Check(request.Provider, "Provider", 120)
            ?? Guards.CheckPositive(request.InsuredValue, "InsuredValue");
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var asset = assets.FindAsset(request.AssetId);
        if (asset is null) return (null, "ASSET_NOT_FOUND", "Fixed asset not found.");

        // 058 AC3: an update is a NEW effective-dated row — prior rows keep values + evidence
        var policy = new AssetInsurancePolicy(numbers.Next("aip"), ec.TenantId, ec.EntityId, request.AssetId,
            request.PolicyNumber, request.Provider, request.InsuredValue, request.ValuationDate,
            request.CoverageScope, request.EvidenceRef, request.EffectiveFrom, request.EffectiveTo, user.Id, DateTimeOffset.UtcNow);
        deep.AddInsurancePolicy(policy);
        audit.Log(user, "create", "asset_insurance_policy", policy.Id,
            $"Insurance policy {request.PolicyNumber} ({request.Provider}) recorded for {request.AssetId}: insured {request.InsuredValue:0.00}");
        deep.Save();
        return (ProjPolicy(policy, DefaultNoticeWindowDays), null, null);
    }

    public (object? data, string? code, string? message) InsuranceReport(string assetId, int noticeWindowDays)
    {
        var asset = assets.FindAsset(assetId);
        if (asset is null) return (null, "ASSET_NOT_FOUND", "Fixed asset not found.");
        var window = noticeWindowDays <= 0 ? DefaultNoticeWindowDays : noticeWindowDays;
        var policies = deep.PoliciesFor(assetId);
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime);
        // 058 AC1: the two measures stay DISTINCT and labeled — coverage never feeds book value
        var current = policies.FirstOrDefault(p => p.EffectiveFrom <= today) ?? policies.FirstOrDefault();
        return (new
        {
            assetId,
            noticeWindowDays = window,
            measures = new
            {
                insuranceValue = current?.InsuredValue ?? 0m, // labeled measure, NOT carrying value
                carryingValue = asset.Cost - asset.AccumulatedDepreciation, // register measure
            },
            policies = policies.Select(p => ProjPolicy(p, window)).ToList(),
        }, null, null);
    }

    // ---- projections + helpers ----------------------------------------------------------------

    private static object Preview(FixedAsset asset, AssetRevaluation reval, AssetBook book, AssetRevaluation? target)
    {
        var prior = asset.Cost - asset.AccumulatedDepreciation;
        var amount = Math.Abs(reval.AdjustmentAmount);
        var up = target is null ? reval.AdjustmentAmount > 0 : target.AdjustmentAmount > 0;
        var lines = up
            ? new[] { new { accountCode = "1600", debit = amount, credit = 0m }, new { accountCode = "1700", debit = 0m, credit = amount } }
            : new[] { new { accountCode = "6600", debit = amount, credit = 0m }, new { accountCode = "1500", debit = 0m, credit = amount } };
        if (target is not null) lines = lines.Select(l => new { l.accountCode, debit = l.credit, credit = l.debit }).ToArray();
        return new
        {
            priorCarryingAmount = prior,
            adjustment = reval.AdjustmentAmount,
            resultingAmount = prior + reval.AdjustmentAmount, // 053 AC2 identity
            bookCode = book.Code,
            journalCandidate = lines,
        };
    }

    private static string PayloadHash(CreateDisposalHandoffRequest request) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(request, Idem.JsonOptions))));

    private object HandoffProjection(AssetDisposalHandoff h, bool replayed)
    {
        var asset = assets.FindAsset(h.AssetId);
        return new
        {
            h.Id, h.ExternalTransactionId, h.AssetId, h.DisposalEventId, h.Proceeds, h.CarryingValue,
            h.JournalId, status = h.Status.ToString(), h.PayloadHash, h.CorrelationId, h.ReceiptRef,
            // 056 AC3 reconciliation data: book disposal total vs posted journal + receipt ref
            settlementPending = asset?.SettlementPending ?? false,
            h.CreatedBy, h.CreatedAt, replayed,
        };
    }

    private static object ProjReval(AssetRevaluation r, string? bookCode) => new
    {
        r.Id, r.AssetId, bookCode, r.AdjustmentAmount, r.EvidenceRef, r.Reason,
        status = r.Status.ToString(), r.JournalId, r.ProposedBy, r.ProposedAt, r.ApprovedBy, r.ApprovedAt, r.ReversalOfId,
    };

    private static object ProjLease(AssetLease l, string? bookCode) => new
    {
        l.Id, l.AssetId, l.ContractRef, l.Lessor, l.StartDate, l.EndDate, l.EffectiveDate,
        l.SourceVersion, bookCode, l.CreatedBy, l.CreatedAt,
    };

    private static string CoverageState(AssetInsurancePolicy p, DateOnly today, int windowDays) =>
        p.EffectiveTo is { } to && to < today ? "Expired"
        : p.EffectiveTo is { } end && end <= today.AddDays(windowDays) ? "Expiring"
        : "Active";

    private static object ProjPolicy(AssetInsurancePolicy p, int windowDays)
    {
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime);
        return new
        {
            p.Id, p.AssetId, p.PolicyNumber, p.Provider, p.InsuredValue, p.ValuationDate,
            p.CoverageScope, p.EvidenceRef, p.EffectiveFrom, p.EffectiveTo,
            coverageState = CoverageState(p, today, windowDays), p.CreatedBy, p.CreatedAt,
        };
    }
}
