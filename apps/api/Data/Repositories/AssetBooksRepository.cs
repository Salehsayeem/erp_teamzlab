using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Data.Repositories;

// ASSETS-deep P1 store: books, effective-dated policies, persisted schedules, life
// reassessments, tax profiles. Every query filters tenant+entity from the scoped
// EntityContext; state flips go through the Set helper (positional-record backing fields).
public sealed class AssetBooksRepository(ErpDbContext db, EntityContext ec) : IAssetBooksRepository
{
    private IQueryable<AssetBook> BooksScoped() =>
        db.AssetBooks.Where(b => b.TenantId == ec.TenantId && b.LegalEntityId == ec.EntityId);

    private IQueryable<DepreciationSchedule> SchedulesScoped() =>
        db.DepreciationSchedules.Where(s => s.TenantId == ec.TenantId && s.LegalEntityId == ec.EntityId);

    private IQueryable<AssetLifeReassessment> ReassessmentsScoped() =>
        db.AssetLifeReassessments.Where(r => r.TenantId == ec.TenantId && r.LegalEntityId == ec.EntityId);

    private IQueryable<AssetTaxProfile> ProfilesScoped() =>
        db.AssetTaxProfiles.Where(p => p.TenantId == ec.TenantId && p.LegalEntityId == ec.EntityId);

    private IQueryable<DepreciationRun> RunsScoped() =>
        db.DepreciationRuns.Where(r => r.TenantId == ec.TenantId && r.LegalEntityId == ec.EntityId);

    public List<AssetBook> AllBooks() => BooksScoped().OrderBy(b => b.Id).ToList();
    public AssetBook? FindBook(string bookId) => BooksScoped().FirstOrDefault(b => b.Id == bookId);
    public AssetBook? FindBookByCode(string code) => BooksScoped().FirstOrDefault(b => b.Code == code);
    public void AddBook(AssetBook book) => db.AssetBooks.Add(book);

    public List<AssetBookPolicy> PoliciesFor(string bookId) =>
        db.AssetBookPolicies.Where(p => p.TenantId == ec.TenantId && p.LegalEntityId == ec.EntityId && p.BookId == bookId)
            .OrderBy(p => p.EffectiveFrom).ToList();

    public void AddPolicy(AssetBookPolicy policy) => db.AssetBookPolicies.Add(policy);

    public List<DepreciationSchedule> SchedulesFor(string assetId, string bookId) =>
        SchedulesScoped().Where(s => s.AssetId == assetId && s.BookId == bookId)
            .OrderBy(s => s.PeriodStart).ToList();

    public void AddSchedule(DepreciationSchedule schedule) => db.DepreciationSchedules.Add(schedule);
    public void RemoveSchedules(IEnumerable<DepreciationSchedule> schedules) => db.DepreciationSchedules.RemoveRange(schedules);
    public void SetScheduleJournal(object schedule, string journalId) =>
        db.Entry(schedule).Property(nameof(DepreciationSchedule.JournalId)).CurrentValue = journalId;

    public void AddReassessment(AssetLifeReassessment reassessment) => db.AssetLifeReassessments.Add(reassessment);
    public AssetLifeReassessment? FindReassessment(string reassessmentId) =>
        ReassessmentsScoped().FirstOrDefault(r => r.Id == reassessmentId);
    public List<AssetLifeReassessment> ReassessmentsFor(string assetId, string bookId) =>
        ReassessmentsScoped().Where(r => r.AssetId == assetId && r.BookId == bookId)
            .OrderBy(r => r.EffectiveFrom).ToList();

    public void SetReassessmentApproved(object reassessment, string approverId, DateTimeOffset approvedAt)
    {
        var entry = db.Entry(reassessment);
        entry.Property(nameof(AssetLifeReassessment.Status)).CurrentValue = ReassessmentStatus.Approved;
        entry.Property(nameof(AssetLifeReassessment.ApprovedBy)).CurrentValue = approverId;
        entry.Property(nameof(AssetLifeReassessment.ApprovedAt)).CurrentValue = approvedAt;
    }

    public void AddTaxProfile(AssetTaxProfile profile) => db.AssetTaxProfiles.Add(profile);

    public AssetTaxProfile? ActiveTaxProfile(string assetId, string bookId, DateOnly asOf) =>
        ProfilesScoped()
            .Where(p => p.AssetId == assetId && p.BookId == bookId
                && p.EffectiveFrom <= asOf && (p.EffectiveTo == null || p.EffectiveTo >= asOf))
            .OrderByDescending(p => p.EffectiveFrom).FirstOrDefault();

    public List<AssetTaxProfile> ProfilesFor(string assetId, string bookId) =>
        ProfilesScoped().Where(p => p.AssetId == assetId && p.BookId == bookId)
            .OrderByDescending(p => p.EffectiveFrom).ToList();

    public List<DepreciationRun> AllRuns() =>
        RunsScoped().OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id).ToList();

    public bool DepreciationPeriodAlreadyPosted(string bookId, string periodId) =>
        RunsScoped().Any(r => r.BookId == bookId && r.PeriodId == periodId);

    public int Save() => db.SaveChanges();
}
