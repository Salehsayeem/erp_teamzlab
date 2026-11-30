namespace Erp.Api.Interfaces;

// Books, policies, schedules, life reassessments, tax profiles — every lookup tenant+entity
// scoped (CLAUDE.md); mutations stage into the caller's SaveChanges.
public interface IAssetBooksRepository
{
    List<AssetBook> AllBooks();
    AssetBook? FindBook(string bookId);
    AssetBook? FindBookByCode(string code);
    void AddBook(AssetBook book);

    List<AssetBookPolicy> PoliciesFor(string bookId); // ordered by EffectiveFrom
    void AddPolicy(AssetBookPolicy policy);

    List<DepreciationSchedule> SchedulesFor(string assetId, string bookId); // ordered by PeriodStart
    void AddSchedule(DepreciationSchedule schedule);
    void RemoveSchedules(IEnumerable<DepreciationSchedule> schedules);
    void SetScheduleJournal(object schedule, string journalId);

    void AddReassessment(AssetLifeReassessment reassessment);
    AssetLifeReassessment? FindReassessment(string reassessmentId);
    List<AssetLifeReassessment> ReassessmentsFor(string assetId, string bookId); // ordered by EffectiveFrom
    void SetReassessmentApproved(object reassessment, string approverId, DateTimeOffset approvedAt);

    void AddTaxProfile(AssetTaxProfile profile);
    AssetTaxProfile? ActiveTaxProfile(string assetId, string bookId, DateOnly asOf);
    List<AssetTaxProfile> ProfilesFor(string assetId, string bookId);

    List<DepreciationRun> AllRuns();
    bool DepreciationPeriodAlreadyPosted(string bookId, string periodId);

    int Save();
}
