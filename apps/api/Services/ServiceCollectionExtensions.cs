using Erp.Api.Data;
using Erp.Api.Data.Repositories;
using Erp.Api.Interfaces;

namespace Erp.Api.Services;

public static class ServiceCollectionExtensions
{
    // Composition root (task-2): scoped EF DbContext → scoped repositories → scoped services.
    // Everything data-touching shares one scoped ErpDbContext per request, so multi-step writes
    // commit in ONE SaveChanges; controller classes stay stateless.
    public static IServiceCollection AddErpServices(this IServiceCollection services)
    {
        services.AddScoped<EntityContext>();
        services.AddScoped<INumberSeries, NumberSeries>();
        services.AddScoped<IIdempotencyStore, IdempotencyStore>();
        services.AddScoped<IIdentityRepository, IdentityRepository>();
        services.AddScoped<ISupplierRepository, SupplierRepository>();
        services.AddScoped<ISourcingRepository, SourcingRepository>();
        services.AddScoped<IContractsRepository, ContractsRepository>();
        services.AddScoped<IPurchaseOrderRepository, PurchaseOrderRepository>();
        services.AddScoped<ICustomerRepository, CustomerRepository>();
        services.AddScoped<ISalesOrderRepository, SalesOrderRepository>();
        services.AddScoped<ILeadRepository, LeadRepository>();
        services.AddScoped<ICrmRepository, CrmRepository>();
        services.AddScoped<IOpportunityRepository, OpportunityRepository>();
        services.AddScoped<IInvoiceRepository, InvoiceRepository>();
        services.AddScoped<ICollectionsRepository, CollectionsRepository>();
        services.AddScoped<IQuoteRepository, QuoteRepository>();
        services.AddScoped<IPriceBookRepository, PriceBookRepository>();
        services.AddScoped<IPriceResolutionService, PriceResolutionService>();
        services.AddScoped<IQuoteService, QuoteService>();
        services.AddScoped<ICustomer360Repository, Customer360Repository>();
        services.AddScoped<ICustomer360Service, Customer360Service>();
        services.AddScoped<IForecastService, ForecastService>();
        services.AddScoped<IInvoiceAdapter, StubInvoiceAdapter>();
        services.AddScoped<ISalesDeliveryService, SalesDeliveryService>();
        services.AddScoped<ISalesDeferredRepository, SalesDeferredRepository>();
        services.AddScoped<ISalesReturnService, SalesReturnService>();
        services.AddScoped<IRefundService, RefundService>();
        services.AddScoped<IReceiptCandidatesService, ReceiptCandidatesService>();
        services.AddScoped<IRebateService, RebateService>();
        services.AddScoped<ISalesAnalyticsService, SalesAnalyticsService>();
        services.AddScoped<IInventoryRepository, InventoryRepository>();
        services.AddScoped<IJournalRepository, JournalRepository>();
        services.AddScoped<IManufacturingRepository, ManufacturingRepository>();
        services.AddScoped<IMfgDeferredRepository, MfgDeferredRepository>();
        // MFG deferred screens (MF1-MF10) — services + the IRequisitionSink stub register wave by
        // wave with their tests (TDD: each wave's routes ship after its RED is witnessed).
        // Wave A (MF1-MF3): RoutingService, SchedulingService. The buy-side MRP conversion target
        // (IRequisitionSink stub, Q-MF1) registers with the MF4 wave.
        services.AddScoped<IRoutingService, RoutingService>();
        services.AddScoped<ISchedulingService, SchedulingService>();
        // Wave B (MF4): the buy-side MRP conversion target is the IRequisitionSink stub until the
        // PROCUREMENT slice binds real requisitions (Q-MF1, brief §5b)
        services.AddScoped<IRequisitionSink, MfgRequisitionSinkStub>();
        services.AddScoped<IMrpService, MrpService>();
        // Wave C (MF5-MF7): shop floor, subcontract, maintenance
        services.AddScoped<IShopFloorService, ShopFloorService>();
        services.AddScoped<ISubcontractService, SubcontractService>();
        services.AddScoped<IMaintenanceService, MaintenanceService>();
        // Wave D (MF8/MF9): quality plans/inspections/holds/NCR/CAPA — R-QC consumed, never seeded
        services.AddScoped<IQualityService, QualityService>();
        // Wave E (MF10): genealogy, rework, close reconciliation + variance ledger
        services.AddScoped<IGenealogyService, GenealogyService>();
        services.AddScoped<IAssetsRepository, AssetsRepository>();
        // ASSETS-deep P1 — books & depreciation engine (042/046/047/049/050)
        services.AddScoped<IAssetBooksRepository, AssetBooksRepository>();
        services.AddScoped<IAssetBooksService, AssetBooksService>();
        // ASSETS-deep P2 — capitalization depth, components, counts, timeline (043/044/045/052/054)
        services.AddScoped<IAssetDeepRepository, AssetDeepRepository>();
        services.AddScoped<IAssetCapitalizationService, AssetCapitalizationService>();
        services.AddScoped<IAssetStructureService, AssetStructureService>();
        services.AddScoped<IAssetCountService, AssetCountService>();
        // ASSETS-deep P4 — project cost control + timesheets (Q-A4 seam)
        services.AddScoped<IProjectCostService, ProjectCostService>();
        services.AddScoped<IProjectTimesheetService, ProjectTimesheetService>();
        // ASSETS-deep P5 — billing & revenue handoff (015/016/017/020)
        services.AddScoped<IProjectBillingService, ProjectBillingService>();
        // ASSETS-deep P6 — service backbone (021/022/025/026/027/028/029/030/033/037)
        services.AddScoped<IServiceBackboneRepository, ServiceBackboneRepository>();
        services.AddScoped<IServiceOfferingService, ServiceOfferingService>();
        services.AddScoped<ISlaService, SlaService>();
        services.AddScoped<IWorkOrderService, WorkOrderService>();
        // ASSETS-deep P7 — field ops/evidence/notifications/billing prep (031-039), offline
        // sync (036) and PM plans/generations (040, MF7 emission via IMaintenanceService)
        services.AddScoped<IFieldOpsRepository, FieldOpsRepository>();
        services.AddScoped<IFieldOpsService, FieldOpsService>();
        services.AddScoped<IFieldSyncService, FieldSyncService>();
        services.AddScoped<IPmPlanService, PmPlanService>();
        // ASSETS-deep P3 — events depth (051/053/055/056/057/058/059)
        services.AddScoped<IAssetEventsDeepRepository, AssetEventsDeepRepository>();
        services.AddScoped<IAssetEventsDeepService, AssetEventsDeepService>();
        services.AddScoped<IAssetRegisterReconService, AssetRegisterReconService>();
        services.AddScoped<IAuditRepository, AuditRepository>();
        services.AddScoped<IFiscalPeriodRepository, FiscalPeriodRepository>();
        services.AddScoped<IAccountRepository, AccountRepository>();
        services.AddScoped<ITaxCodeRepository, TaxCodeRepository>();
        services.AddScoped<IFinanceSettingRepository, FinanceSettingRepository>();
        services.AddScoped<IPeopleRepository, PeopleRepository>();
        services.AddScoped<IWorkerService, WorkerService>();
        services.AddScoped<ITimeService, TimeService>();
        services.AddScoped<IPayrollService, PayrollService>();
        // deferred screens (PM1–PM10)
        services.AddScoped<IPeopleOrgService, PeopleOrgService>();
        services.AddScoped<IOnboardingService, OnboardingService>();
        services.AddScoped<IJobCatalogService, JobCatalogService>();
        services.AddScoped<IWorkScheduleService, WorkScheduleService>();
        services.AddScoped<ILeaveService, LeaveService>();
        services.AddScoped<IPayrollInputsService, PayrollInputsService>();
        services.AddScoped<IPaymentFileService, PaymentFileService>();
        services.AddScoped<IPayrollCloseService, PayrollCloseService>();
        services.AddScoped<ICredentialService, CredentialService>();
        services.AddScoped<IWorkforceService, WorkforceService>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<ISupplierService, SupplierService>();
        services.AddScoped<ISourcingService, SourcingService>();
        services.AddScoped<IContractsService, ContractsService>();
        services.AddScoped<IPurchaseOrderService, PurchaseOrderService>();
        services.AddScoped<IReceiptService, ReceiptService>();
        // deferred PROCUREMENT wave
        services.AddScoped<IProcurementCatalogRepository, ProcurementCatalogRepository>();
        services.AddScoped<IRequisitionRepository, RequisitionRepository>();
        services.AddScoped<IPurchaseOrderChangeRepository, PurchaseOrderChangeRepository>();
        services.AddScoped<IBlanketOrderRepository, BlanketOrderRepository>();
        services.AddScoped<IReceiptInspectionRepository, ReceiptInspectionRepository>();
        services.AddScoped<IProcurementCatalogService, ProcurementCatalogService>();
        services.AddScoped<IRequisitionService, RequisitionService>();
        services.AddScoped<IApprovalRouteService, ApprovalRouteService>();
        services.AddScoped<IBudgetChecker, BudgetCheckService>();
        services.AddScoped<IPurchaseOrderChangeService, PurchaseOrderChangeService>();
        services.AddScoped<IBlanketOrderService, BlanketOrderService>();
        services.AddScoped<IReceiptInspectionService, ReceiptInspectionService>();
        services.AddScoped<ISupplierQualificationRepository, SupplierQualificationRepository>();
        services.AddScoped<ISupplierScorecardsRepository, SupplierScorecardsRepository>();
        services.AddScoped<IProcurementAnalyticsRepository, ProcurementAnalyticsRepository>();
        services.AddScoped<ISupplierQualificationService, SupplierQualificationService>();
        services.AddScoped<ISupplierScorecardsService, SupplierScorecardsService>();
        services.AddScoped<IProcurementAnalyticsService, ProcurementAnalyticsService>();
        services.AddScoped<IBomService, BomService>();
        services.AddScoped<IProductionOrderService, ProductionOrderService>();
        services.AddScoped<ICustomerService, CustomerService>();
        services.AddScoped<ISalesOrderService, SalesOrderService>();
        services.AddScoped<ILeadService, LeadService>();
        services.AddScoped<ICrmService, CrmService>();
        services.AddScoped<IOpportunityService, OpportunityService>();
        services.AddScoped<IInvoiceService, InvoiceService>();
        services.AddScoped<ICollectionService, CollectionService>();
        services.AddScoped<IJournalService, JournalService>();
        services.AddScoped<IInventoryService, InventoryService>();
        services.AddScoped<IAssetService, AssetService>();
        services.AddScoped<IProjectService, ProjectService>();
        services.AddScoped<IServiceCaseService, ServiceCaseService>();
        services.AddScoped<IPlatformService, PlatformService>();
        services.AddScoped<IFiscalPeriodService, FiscalPeriodService>();
        services.AddScoped<IAccountService, AccountService>();
        services.AddScoped<ITaxCodeService, TaxCodeService>();
        services.AddScoped<IFinanceAgingService, FinanceAgingService>();
        // FINANCE-deep P5 foundations — one scoped CurrencyService serves both faces (008: the
        // resolver is consumed by later phases and by GET fx-rates/resolve)
        services.AddScoped<ICurrencyService, CurrencyService>();
        services.AddScoped<IFxRateResolver, CurrencyService>();
        services.AddScoped<IDimensionService, DimensionService>();
        // FINANCE-deep P1 — fiscal calendars (004) + close checklists/gate (062/063)
        services.AddScoped<IFiscalCalendarService, FiscalCalendarService>();
        services.AddScoped<ICloseService, CloseService>();
        // FINANCE-deep P2 — tax engine (033/034/036/039/040/041/042; publications ride the
        // landed TaxCodeService machinery through the shared ITaxCodeRepository)
        services.AddScoped<ITaxProfileService, TaxProfileService>();
        // FINANCE-deep P3 — AP capture/matching (019–022), payment proposals (023–025) over the
        // Q-F4 provider stub, supplier adjustments (026); 019 subroutes ride SuppliersController
        services.AddScoped<IApInvoiceService, ApInvoiceService>();
        services.AddScoped<IPaymentProposalService, PaymentProposalService>();
        services.AddScoped<IPaymentProvider, PaymentProviderStub>();
        services.AddScoped<ISupplierAdjustmentService, SupplierAdjustmentService>();
        // FINANCE-deep P4 — AR close (028 credit notes/cancellations, 029 allocation,
        // 030 apply/refund, 018 GL reconciliation, 012 recurring templates)
        services.AddScoped<IArCloseService, ArCloseService>();
        services.AddScoped<IGlReconciliationService, GlReconciliationService>();
        services.AddScoped<IRecurringJournalService, RecurringJournalService>();
        return services;
    }
}
