namespace Erp.Api.Interfaces;

// Fixed assets / asset events / depreciation runs / projects / tasks / service cases — every
// lookup is tenant+entity scoped (CLAUDE.md); mutations stage into the caller's SaveChanges.
public interface IAssetsRepository
{
    // fixed assets
    List<FixedAsset> AllAssets(AssetStatus? status);
    FixedAsset? FindAsset(string assetId);
    bool AssetTagOrSerialInActiveUse(string tag, string serial); // any asset not Disposed (041 AC1)
    void AddAsset(FixedAsset asset);
    void SetAssetStatus(object asset, AssetStatus status);
    void SetAssetLocation(object asset, string locationId);
    void SetAssetAccumulated(object asset, decimal accumulatedDepreciation);
    void SetAssetCost(object asset, decimal cost); // 053 revaluation register effect (audited old→new stays in the event)
    void SetAssetSourceProject(object asset, string? sourceProjectId);
    void SetAssetInServiceDate(object asset, DateTimeOffset inServiceDate);
    void SetAssetSettlementPending(object asset, bool pending); // 055 ext estimate-proceeds flag
    List<FixedAsset> DepreciableAssets(); // Active with remaining depreciable basis

    // asset events (proposals are events with JournalId ""; approval stamps the journal id)
    void AddEvent(AssetEvent assetEvent);
    AssetEvent? FindEvent(string eventId);
    AssetEvent? FindPendingEvent(string assetId, string eventType);
    List<AssetEvent> EventsFor(string assetId); // P1 register detail timeline
    void SetEventJournal(object assetEvent, string journalId);

    // depreciation runs
    void AddRun(DepreciationRun run);
    bool DepreciationPeriodAlreadyPosted(string bookId, string periodId); // finding 4, per book (P1)

    // locations (shared inventory table) — entity-scoped plus tenant-wide for the cross-entity ruling
    StockLocation? FindLocationInEntity(string locationId);
    StockLocation? FindLocationInTenant(string locationId);

    // projects + tasks
    List<Project> AllProjects(ProjectStatus? status);
    Project? FindProject(string projectId);
    void AddProject(Project project);
    void SetProjectStatus(object project, ProjectStatus status);
    List<ProjectTask> TasksForProject(string projectId);
    ProjectTask? FindTask(string projectId, string taskId);
    void AddTask(ProjectTask task);
    void SetTaskDone(object task, decimal hoursActual);
    // P4 002ext/019ext governance stamps — the audit trail carries the full history; the row
    // carries only the current closure/waiver/reopen state (reopen never erases closure data)
    void SetProjectClosureStamp(object project, string closedBy, DateTimeOffset closedAt);
    void SetProjectReopenStamp(object project, string reopenedBy, DateTimeOffset reopenedAt, string reason);
    void SetProjectWaiver(object project, string reason, string grantedBy, DateTimeOffset expiresAt);

    // service cases
    List<ServiceCase> AllCases();
    ServiceCase? FindCase(string caseId);
    void AddCase(ServiceCase serviceCase);
    void SetCaseAssigned(object serviceCase, string assignedTo);
    void SetCaseStatus(object serviceCase, CaseStatus status, string? resolutionCode, DateTimeOffset? dueAt);

    int Save();
}
