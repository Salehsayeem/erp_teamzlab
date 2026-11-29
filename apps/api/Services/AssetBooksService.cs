using Erp.Api.Data;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

// ERP-ASSETS-042/046/047/049/050 — the per-book depreciation engine.
//
// Books are separate value holders (042 AC2): corporate-basis books cover every ACTIVE asset
// with the register's landed values; tax-basis books cover only assets carrying an active tax
// profile — a missing/expired profile is a validation error, never a corporate substitution
// (050 AC2). Policies are append-only effective-dated method versions (046): a new version is
// prospective, and posted schedule rows keep the version that produced them (046 AC3/049 AC1).
// Schedules are persisted per asset+book+period with basis/method-version provenance (047 AC2),
// regenerated from the frozen point (latest posted period) whenever the plan goes stale; the
// final month of every segment clamps so schedule totals land on the depreciable basis exactly
// (047 AC1). Disposal drops unposted future lines (047 AC3).
public sealed class AssetBooksService(
    IAssetBooksRepository books, IAssetsRepository assets, INumberSeries numbers,
    IAuditRepository audit, EntityContext ec) : IAssetBooksService
{
    public const string CorporateCode = "CORPORATE";
    private const string CorporateBookId = "ABK-0001"; // seeded corporate book (see ErpDbContext)

    // ---- configuration ------------------------------------------------------------

    public object ListBooks() => books.AllBooks().Select(ProjBookWithPolicies).ToList();

    public (object? data, string? code, string? message) CreateBook(CurrentUser user, CreateAssetBookRequest request)
    {
        if (request.Basis is not ("corporate" or "tax")) // Q-A1 ruling: two bases only
            return (null, "VALIDATION_ERROR", "Basis must be 'corporate' or 'tax' (ruling Q-A1: corporate + tax books).");
        if (books.FindBookByCode(request.Code) is not null)
            return (null, "VALIDATION_ERROR", $"A book with code '{request.Code}' already exists for this entity.");
        // Q-A1 cap: ONE corporate-basis book (the seeded register book) — a second one's run
        // would double-write the landed register columns, so the two-books-max is enforced here
        if (request.Basis == "corporate" && books.AllBooks().Any(b => b.Basis == "corporate"))
            return (null, "VALIDATION_ERROR",
                "A corporate-basis book already exists; only one is permitted (ruling Q-A1: one corporate + tax books, and the register columns are keyed to the corporate book).");
        var book = new AssetBook(numbers.Next("abk"), ec.TenantId, ec.EntityId, request.Code, request.Name,
            request.Currency, request.Basis, user.Id, DateTimeOffset.UtcNow);
        books.AddBook(book);
        audit.Log(user, "create", "asset_book", book.Id,
            $"Asset book '{request.Code}' ({request.Basis}, {request.Currency}) created");
        books.Save();
        return (ProjBook(book), null, null);
    }

    public (object? data, string? code, string? message) AddPolicy(CurrentUser user, string bookId, AddBookPolicyRequest request)
    {
        var book = books.FindBook(bookId);
        if (book is null) return (null, "BOOK_NOT_FOUND", "Asset book not found.");
        if (!System.Enum.TryParse<DepreciationMethod>(request.Method, out var method))
            return (null, "VALIDATION_ERROR", "Method must be 'StraightLine' or 'ReducingBalance' (units-of-production deferred, ruling Q-A1).");
        if (request.UsefulLifeMonths <= 0)
            return (null, "VALIDATION_ERROR", "UsefulLifeMonths must be greater than 0.");
        var rate = method == DepreciationMethod.ReducingBalance ? request.Rate ?? 0m : 0m;
        if (method == DepreciationMethod.ReducingBalance && rate is <= 0m or > 1m)
            return (null, "VALIDATION_ERROR", "ReducingBalance requires a Rate between 0 and 1 (exclusive of 0).");
        var residualRate = request.ResidualRate ?? 0m;
        if (residualRate is < 0m or >= 1m)
            return (null, "VALIDATION_ERROR", "ResidualRate must be between 0 and 1.");
        var existing = books.PoliciesFor(bookId);
        if (existing.Count > 0 && request.EffectiveFrom <= existing[^1].EffectiveFrom)
            return (null, "VALIDATION_ERROR",
                $"Policy versions are append-only: EffectiveFrom must be after {existing[^1].EffectiveFrom:yyyy-MM-dd} (046 AC2 — no effective-date gaps or overlaps).");

        var policy = new AssetBookPolicy(ec.TenantId, ec.EntityId, bookId, request.EffectiveFrom,
            method, request.UsefulLifeMonths, rate, residualRate);
        books.AddPolicy(policy);
        // prospective versioning: posted history keeps its version, future periods recalculate
        var regenerated = RegenerateEnrolled(book, DateTimeOffset.UtcNow);
        audit.Log(user, "create", "asset_book_policy", bookId,
            $"Policy {request.EffectiveFrom:yyyy-MM-dd} {method}/{request.UsefulLifeMonths}m on book '{book.Code}'; {regenerated} asset schedule(s) recalculated");
        books.Save();
        return (new { policy = ProjPolicy(policy), regeneratedAssets = regenerated }, null, null);
    }

    // ---- projections ----------------------------------------------------------------

    public (object? data, string? code, string? message) Schedules(string assetId, string? bookCode)
    {
        var asset = assets.FindAsset(assetId);
        if (asset is null) return (null, "ASSET_NOT_FOUND", "Fixed asset not found.");
        var (book, code, message) = ResolveBook(bookCode);
        if (book is null) return (null, code, message);
        var profileGate = EnsureTaxProfileGate(asset, book, DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime));
        if (profileGate.code is not null) return (null, profileGate.code, profileGate.message);
        var (rows, _) = RegenerateSchedules(asset, book, DateTimeOffset.UtcNow);
        try
        {
            books.Save(); // the projection may have regenerated a stale plan (idempotent)
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            // lazy-generation race: a concurrent read generated this plan first and its committed
            // rows own the unique index — the winner's persisted plan is the truth, so drop the
            // losing in-memory copy (its implicit transaction rolled back) and return the
            // winner's rows: a plain read never 500s on a collision
            rows = books.SchedulesFor(asset.Id, book.Id);
        }
        return (ProjSchedules(asset, book, rows), null, null);
    }

    public object ListRuns() => books.AllRuns().Select(r => new
    {
        r.Id, r.PeriodId, r.BookId, bookCode = books.FindBook(r.BookId)?.Code,
        r.TotalAmount, r.JournalId, r.CreatedBy, r.CreatedAt,
    }).ToList();

    // ---- life reassessment (049) ------------------------------------------------------

    public (object? data, string? code, string? message) ProposeLifeReassessment(
        CurrentUser user, string assetId, ProposeLifeReassessmentRequest request)
    {
        var asset = assets.FindAsset(assetId);
        if (asset is null) return (null, "ASSET_NOT_FOUND", "Fixed asset not found.");
        if (asset.Status != AssetStatus.Active)
            return (null, "ASSET_STATE_ERROR", $"Only active assets can be reassessed (current: {asset.Status}).");
        var (book, code, message) = ResolveBook(request.BookCode);
        if (book is null) return (null, code, message);
        if (request.UsefulLifeMonths <= 0)
            return (null, "VALIDATION_ERROR", "UsefulLifeMonths must be greater than 0.");
        var residualRate = request.ResidualRate ?? 0m;
        if (residualRate is < 0m or >= 1m)
            return (null, "VALIDATION_ERROR", "ResidualRate must be between 0 and 1.");
        if (LatestPostedMonth(asset.Id, book.Id) is { } posted && MonthStart(request.EffectiveFrom) <= posted)
            return (null, "ASSET_STATE_ERROR",
                $"EffectiveFrom {request.EffectiveFrom:yyyy-MM-dd} precedes the latest posted depreciation period ({posted:yyyy-MM}); prior-period adjustment workflow required (049 AC2).");
        var priorPolicy = PolicyEffectiveAt(books.PoliciesFor(book.Id), MonthStart(request.EffectiveFrom));

        var lra = new AssetLifeReassessment(numbers.Next("lra"), ec.TenantId, ec.EntityId, assetId, book.Id,
            request.EffectiveFrom, request.UsefulLifeMonths, residualRate, request.Reason, ReassessmentStatus.Pending,
            user.Id, DateTimeOffset.UtcNow, null, null,
            priorPolicy?.UsefulLifeMonths ?? 0, priorPolicy?.ResidualRate ?? 0m);
        books.AddReassessment(lra);
        audit.Log(user, "propose", "asset_life_reassessment", lra.Id,
            $"Life reassessment proposed for {assetId} on book '{book.Code}': {request.UsefulLifeMonths}m from {request.EffectiveFrom:yyyy-MM-dd}");
        books.Save();
        return (ProjReassessment(lra, book.Code), null, null);
    }

    public object ListLifeReassessments(string assetId) =>
        books.AllBooks()
            .SelectMany(b => books.ReassessmentsFor(assetId, b.Id))
            .OrderBy(r => r.ProposedAt).Select(r => ProjReassessment(r, books.FindBook(r.BookId)?.Code ?? "")).ToList();

    public (object? data, string? code, string? message) ApproveLifeReassessment(
        CurrentUser approver, string assetId, string reassessmentId)
    {
        var asset = assets.FindAsset(assetId);
        if (asset is null) return (null, "ASSET_NOT_FOUND", "Fixed asset not found.");
        var lra = books.FindReassessment(reassessmentId);
        if (lra is null || lra.AssetId != assetId)
            return (null, "LIFE_REASSESSMENT_NOT_FOUND", "Life reassessment not found.");
        if (lra.Status != ReassessmentStatus.Pending)
            return (null, "ASSET_STATE_ERROR", $"Reassessment {reassessmentId} was already approved.");
        if (lra.ProposedBy == approver.Id)
            return (null, "APPROVAL_MAKER_CHECKER", "Maker-checker: the proposer cannot approve their own reassessment.");
        if (!approver.Has("assets:approve"))
            return (null, "FORBIDDEN", "assets:approve permission required.");
        var book = books.FindBook(lra.BookId)!;
        if (LatestPostedMonth(assetId, book.Id) is { } posted && MonthStart(lra.EffectiveFrom) <= posted)
            return (null, "ASSET_STATE_ERROR",
                $"EffectiveFrom precedes the latest posted depreciation period ({posted:yyyy-MM}); prior-period adjustment workflow required (049 AC2).");

        // capture the plan being replaced so the response shows prior vs revised (049 AC3)
        var priorRows = books.SchedulesFor(assetId, book.Id).Where(s => s.JournalId == null).ToList();
        books.SetReassessmentApproved(lra, approver.Id, DateTimeOffset.UtcNow); // status token UPDATE
        var (rows, _) = RegenerateSchedules(asset, book, DateTimeOffset.UtcNow);
        try
        {
            books.Save();
        }
        catch (DbUpdateConcurrencyException)
        {
            return (null, "ASSET_STATE_ERROR",
                $"Reassessment {reassessmentId} was already approved; the retry carried a stale snapshot and wrote nothing.");
        }
        var priorByPeriod = priorRows.GroupBy(p => p.PeriodId).ToDictionary(g => g.Key, g => g.First().Amount);
        var variance = rows
            .Where(s => s.JournalId == null)
            .Select(s => s.PeriodId)
            .Union(priorRows.Select(p => p.PeriodId))
            .Distinct().OrderBy(p => p)
            .Select(p => new
            {
                periodId = p,
                priorAmount = priorByPeriod.GetValueOrDefault(p),
                revisedAmount = rows.Where(s => s.PeriodId == p && s.JournalId == null).Sum(s => s.Amount),
            })
            .Select(v => new { v.periodId, v.priorAmount, v.revisedAmount, variance = v.revisedAmount - v.priorAmount })
            .ToList();
        audit.Log(approver, "approve", "asset_life_reassessment", reassessmentId,
            $"Life reassessment approved by {approver.Email}: {lra.NewUsefulLifeMonths}m from {lra.EffectiveFrom:yyyy-MM-dd}; future schedule recalculated on book '{book.Code}'");
        audit.Emit(approver, "assets.asset.life_reassessed", new { assetId, reassessmentId, bookId = book.Id });
        return (new
        {
            reassessment = ProjReassessment(lra, book.Code), // lra IS the tracked row — the token update flipped its status
            prior = new { usefulLifeMonths = lra.PriorUsefulLifeMonths, residualRate = lra.PriorResidualRate },
            revised = new { usefulLifeMonths = lra.NewUsefulLifeMonths, residualRate = lra.NewResidualRate },
            variance,
        }, null, null);
    }

    // ---- tax profiles (050) -------------------------------------------------------------

    public (object? data, string? code, string? message) CreateTaxProfile(
        CurrentUser user, string assetId, CreateAssetTaxProfileRequest request)
    {
        var asset = assets.FindAsset(assetId);
        if (asset is null) return (null, "ASSET_NOT_FOUND", "Fixed asset not found.");
        var (book, code, message) = ResolveBook(request.BookCode);
        if (book is null) return (null, code, message);
        if (book.Basis != "tax")
            return (null, "VALIDATION_ERROR", "Tax profiles apply to tax-basis books only.");

        var profile = new AssetTaxProfile(numbers.Next("atp"), ec.TenantId, ec.EntityId, assetId, book.Id,
            request.Jurisdiction, request.ProfileVersion, request.Convention ?? "", request.EffectiveFrom,
            request.EffectiveTo, user.Id, DateTimeOffset.UtcNow);
        books.AddTaxProfile(profile);
        // 050 AC3: a rule update carries a versioned recalculation preview — prior vs revised future lines
        var priorRows = books.SchedulesFor(assetId, book.Id).Where(s => s.JournalId == null).ToList();
        var (rows, _) = RegenerateSchedules(asset, book, DateTimeOffset.UtcNow);
        audit.Log(user, "create", "asset_tax_profile", profile.Id,
            $"Tax profile {request.ProfileVersion} ({request.Jurisdiction}) on {assetId} for book '{book.Code}' from {request.EffectiveFrom:yyyy-MM-dd}");
        books.Save();
        return (new
        {
            profile = ProjProfile(profile, book.Code),
            preview = new
            {
                prior = priorRows.Select(ProjLine).ToList(),
                revised = rows.Where(s => s.JournalId == null).Select(ProjLine).ToList(),
            },
        }, null, null);
    }

    // ---- engine hooks (depreciation run / disposal) ---------------------------------------

    public (AssetBook? book, string? code, string? message) ResolveBook(string? bookCode)
    {
        var book = string.IsNullOrWhiteSpace(bookCode)
            ? books.FindBookByCode(CorporateCode) ?? books.FindBook(CorporateBookId)
            : books.FindBookByCode(bookCode);
        return book is null
            ? (null, "BOOK_NOT_FOUND", $"Asset book '{bookCode ?? CorporateCode}' not found.")
            : (book, null, null);
    }

    public (List<(FixedAsset Asset, DepreciationSchedule Line)> Lines, string? code, string? message) PrepareRunLines(
        List<FixedAsset> runAssets, AssetBook book, string periodId, FiscalPeriod? targetPeriod, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        if (book.Basis == "tax")
        {
            // a tax book runs its ENROLLED assets only (any profile row); an enrolled asset
            // without a covering profile is a validation error — never a corporate substitution
            // (050 AC2). Unenrolled assets are simply not on the tax book.
            runAssets = runAssets.Where(a => books.ProfilesFor(a.Id, book.Id).Count > 0).ToList();
            foreach (var asset in runAssets)
            {
                var gate = EnsureTaxProfileGate(asset, book, today);
                if (gate.code is not null) return ([], gate.code, gate.message);
            }
        }

        var prepared = new List<(FixedAsset, DepreciationSchedule)>();
        foreach (var asset in runAssets)
        {
            var (rows, _) = RegenerateSchedules(asset, book, now);
            // a real fiscal period anchors the line by date; arbitrary run labels consume the
            // earliest planned line (the landed arbitrary-label behavior, period-true rows kept)
            var line = targetPeriod is null
                ? rows.FirstOrDefault(s => s.JournalId == null)
                : rows.FirstOrDefault(s => s.JournalId == null
                    && s.PeriodStart >= targetPeriod.StartDate && s.PeriodStart <= targetPeriod.EndDate);
            if (line is not null) prepared.Add((asset, line));
        }
        return prepared.Count == 0
            ? ([], "DEPRECIATION_NOTHING_TO_POST", "No assets have unposted depreciation planned for this period.")
            : (prepared, null, null);
    }

    public void SetSchedulePosted(DepreciationSchedule line, string journalId) =>
        books.SetScheduleJournal(line, journalId);

    public void DropFutureSchedules(string assetId) // 047 AC3: unposted lines only, every book
    {
        foreach (var book in books.AllBooks())
            books.RemoveSchedules(books.SchedulesFor(assetId, book.Id).Where(s => s.JournalId == null).ToList());
    }

    // ---- schedule generation ------------------------------------------------------------------

    private sealed record Segment(DateOnly Anchor, int LifeMonths, DepreciationMethod Method, decimal Rate,
        decimal ResidualValue, string Version);

    private sealed record PlannedLine(string PeriodId, DateOnly PeriodStart, decimal Basis, string Version, decimal Amount);

    private List<Segment> BuildSegments(FixedAsset asset, AssetBook book, List<AssetLifeReassessment> approved)
    {
        var policies = books.PoliciesFor(book.Id);
        if (policies.Count == 0 || asset.InServiceDate is null) return [];
        var start = MonthStart(asset.InServiceDate.Value);
        var anchors = new SortedDictionary<DateOnly, AssetLifeReassessment?> { [start] = null };
        foreach (var p in policies.Where(p => p.EffectiveFrom > start)) anchors.TryAdd(p.EffectiveFrom, null);
        foreach (var l in approved.Where(l => MonthStart(l.EffectiveFrom) > start)) anchors[MonthStart(l.EffectiveFrom)] = l;

        return anchors.Select(kvp =>
        {
            var (anchor, lra) = kvp;
            var policy = PolicyEffectiveAt(policies, anchor) ?? policies[0];
            var residual = Round2(asset.Cost * (lra?.NewResidualRate ?? policy.ResidualRate));
            return new Segment(anchor, lra?.NewUsefulLifeMonths ?? policy.UsefulLifeMonths,
                policy.Method, policy.Rate, residual,
                lra is null ? $"policy:{policy.EffectiveFrom:yyyy-MM-dd}" : $"lra:{lra.Id}");
        }).ToList();
    }

    private List<PlannedLine> ComputeLines(FixedAsset asset, List<Segment> segments,
        List<DepreciationSchedule> posted)
    {
        var lines = new List<PlannedLine>();
        if (segments.Count == 0) return lines;
        decimal consumed = posted.Sum(p => p.Amount); // posted history is frozen
        var month = posted.Count > 0 ? NextMonth(posted.Max(p => p.PeriodStart)) : segments[0].Anchor;
        var idx = -1;
        decimal segBasis = 0m, segEmitted = 0m, installment = 0m;
        DateOnly horizonEnd = default;

        while (true)
        {
            var i = segments.FindLastIndex(s => s.Anchor <= month);
            if (i < 0) break;
            if (i != idx)
            {
                idx = i;
                var s = segments[i];
                segEmitted = 0m;
                segBasis = asset.Cost - s.ResidualValue - consumed;
                horizonEnd = s.Anchor.AddMonths(s.LifeMonths - 1);
                if (month < s.Anchor) month = s.Anchor;
                if (segBasis <= 0m)
                {
                    var later = SkipTo(segments, idx); // nothing left here — next version or done
                    if (later is null) break;
                    month = later.Anchor;
                    continue;
                }
                var monthsToHorizon = Math.Max(MonthsBetween(month, horizonEnd) + 1, 1);
                installment = s.Method == DepreciationMethod.StraightLine ? Round2(segBasis / monthsToHorizon) : 0m;
            }
            if (month > horizonEnd)
            {
                var later = SkipTo(segments, idx); // life exhausted — a later version takes over, else blocked (046 edge)
                if (later is null) break;
                month = later.Anchor;
                continue;
            }
            var remaining = segBasis - segEmitted;
            // reducing balance applies the rate to the CARRYING value (cost minus everything
            // consumed to date), not to the remaining depreciable basis
            var amount = month == horizonEnd ? remaining
                : segments[idx].Method == DepreciationMethod.StraightLine
                    ? Math.Min(installment, remaining)
                    : Math.Min(Round2((asset.Cost - consumed) * segments[idx].Rate), remaining);
            if (amount <= 0m) break;
            lines.Add(new PlannedLine(month.ToString("yyyy-MM"), month, segBasis, segments[idx].Version, amount));
            segEmitted += amount;
            consumed += amount;
            month = month.AddMonths(1);
        }
        return lines;
    }

    // regenerate the plan for one asset+book from the frozen point; writes only when stale
    private (List<DepreciationSchedule> Rows, bool Changed) RegenerateSchedules(
        FixedAsset asset, AssetBook book, DateTimeOffset now)
    {
        var rows = books.SchedulesFor(asset.Id, book.Id);
        var posted = rows.Where(s => s.JournalId != null).ToList();
        if (asset.Status == AssetStatus.Disposed) return (posted, false); // 047 AC3: posted history only
        var approved = books.ReassessmentsFor(asset.Id, book.Id).Where(r => r.Status == ReassessmentStatus.Approved).ToList();
        var computed = ComputeLines(asset, BuildSegments(asset, book, approved), posted);
        var unposted = rows.Where(s => s.JournalId == null).ToList();
        var unchanged = computed.Count == unposted.Count
            && computed.Zip(unposted, (c, u) => c.PeriodId == u.PeriodId && c.Amount == u.Amount
                && c.Version == u.MethodVersion && c.Basis == u.Basis).All(ok => ok);
        if (unchanged) return (rows, false);
        books.RemoveSchedules(unposted);
        // materialize the fresh rows in memory — an EF query cannot return Added-but-unsaved
        // entities, so the caller (run posting, GET projection) must see them before Save
        var fresh = computed.Select(l => new DepreciationSchedule(numbers.Next("drs"), ec.TenantId, ec.EntityId,
            asset.Id, book.Id, l.PeriodId, l.PeriodStart, l.Basis, l.Version, l.Amount, null, now)).ToList();
        foreach (var s in fresh) books.AddSchedule(s);
        return (posted.Concat(fresh).OrderBy(s => s.PeriodStart).ToList(), true);
    }

    private int RegenerateEnrolled(AssetBook book, DateTimeOffset now)
    {
        var regenerated = 0;
        var candidates = book.Basis == "corporate"
            ? assets.AllAssets(AssetStatus.Active)
            : assets.AllAssets(AssetStatus.Active)
                .Where(a => books.ActiveTaxProfile(a.Id, book.Id, DateOnly.FromDateTime(now.UtcDateTime)) != null).ToList();
        foreach (var asset in candidates)
            if (RegenerateSchedules(asset, book, now).Changed) regenerated++;
        return regenerated;
    }

    // 050 AC2 gate: missing profile = TAX_PROFILE_MISSING, one that exists but does not cover
    // the date = TAX_PROFILE_EXPIRED — a validation error, never a corporate substitution
    private (string? code, string? message) EnsureTaxProfileGate(FixedAsset asset, AssetBook book, DateOnly asOf)
    {
        if (book.Basis != "tax") return (null, null);
        if (books.ActiveTaxProfile(asset.Id, book.Id, asOf) is not null) return (null, null);
        return books.ProfilesFor(asset.Id, book.Id).Count > 0
            ? ((string?)"TAX_PROFILE_EXPIRED",
                $"Asset {asset.Id} has no tax profile covering {asOf:yyyy-MM-dd} on book '{book.Code}'; tax processing is blocked (050 AC2 — never substitute the accounting book).")
            : ((string?)"TAX_PROFILE_MISSING",
                $"Asset {asset.Id} has no tax depreciation profile for book '{book.Code}'; tax processing is blocked (050 AC2 — never substitute the accounting book).");
    }

    private DateOnly? LatestPostedMonth(string assetId, string bookId) =>
        books.SchedulesFor(assetId, bookId).Where(s => s.JournalId != null)
            .Select(s => (DateOnly?)s.PeriodStart).DefaultIfEmpty(null).Max();

    private static Segment? SkipTo(List<Segment> segments, int index) =>
        index + 1 < segments.Count ? segments[index + 1] : null;

    private static AssetBookPolicy? PolicyEffectiveAt(List<AssetBookPolicy> policies, DateOnly date) =>
        policies.LastOrDefault(p => p.EffectiveFrom <= date);

    private static decimal Round2(decimal v) => decimal.Round(v, 2, MidpointRounding.AwayFromZero);

    private static DateOnly MonthStart(DateOnly d) => new(d.Year, d.Month, 1);

    private static DateOnly MonthStart(DateTimeOffset dto) => MonthStart(DateOnly.FromDateTime(dto.UtcDateTime));

    private static DateOnly NextMonth(DateOnly d) => d.AddMonths(1);

    private static int MonthsBetween(DateOnly a, DateOnly b) => (b.Year - a.Year) * 12 + b.Month - a.Month;

    // ---- projections ----------------------------------------------------------------------------

    private static object ProjBook(AssetBook b) => new
    {
        b.Id, b.Code, b.Name, b.Currency, b.Basis, b.CreatedBy, b.CreatedAt,
    };

    private object ProjBookWithPolicies(AssetBook b) => new
    {
        b.Id, b.Code, b.Name, b.Currency, b.Basis, b.CreatedBy, b.CreatedAt,
        policies = books.PoliciesFor(b.Id).Select(ProjPolicy).ToList(),
    };

    private static object ProjPolicy(AssetBookPolicy p) => new
    {
        p.BookId, p.EffectiveFrom, method = p.Method.ToString(), p.UsefulLifeMonths, p.Rate, p.ResidualRate,
    };

    private static object ProjLine(DepreciationSchedule s) => new
    {
        s.PeriodId, s.PeriodStart, s.Basis, s.MethodVersion, s.Amount,
        posted = s.JournalId != null, s.JournalId,
    };

    private static object ProjSchedules(FixedAsset a, AssetBook b, List<DepreciationSchedule> rows) => new
    {
        assetId = a.Id, bookId = b.Id, bookCode = b.Code, b.Currency, b.Basis,
        lines = rows.Select(ProjLine).ToList(),
    };

    private static object ProjReassessment(AssetLifeReassessment r, string bookCode) => new
    {
        r.Id, r.AssetId, bookCode, r.EffectiveFrom, r.NewUsefulLifeMonths, r.NewResidualRate, r.Reason,
        status = r.Status.ToString(), r.ProposedBy, r.ProposedAt, r.ApprovedBy, r.ApprovedAt,
        r.PriorUsefulLifeMonths, r.PriorResidualRate,
    };

    private static object ProjProfile(AssetTaxProfile p, string bookCode) => new
    {
        p.Id, p.AssetId, bookCode, p.Jurisdiction, p.ProfileVersion, p.Convention,
        p.EffectiveFrom, p.EffectiveTo, p.CreatedBy, p.CreatedAt,
    };
}
