using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;

namespace ERP.Web.Data;

public class ErpDbContext : DbContext
{
    public ErpDbContext(DbContextOptions<ErpDbContext> options) : base(options) { }

    // ------------------------------------------------------------------ Phạm vi chi nhánh & người thao tác (gán theo request)
    /// <summary>Bật lọc dữ liệu theo chi nhánh cho request hiện tại</summary>
    public bool BranchFilterOn { get; set; }
    public int[] ScopeBranchIds { get; set; } = Array.Empty<int>();
    /// <summary>Chi nhánh gán cho chứng từ mới tạo (chưa chọn chi nhánh)</summary>
    public int? DefaultBranchId { get; set; }
    public int? AuditUserId { get; set; }
    public string? AuditUserName { get; set; }
    public string? AuditIp { get; set; }
    /// <summary>Tạm tắt nhật ký (khi ghi chính bảng nhật ký)</summary>
    private bool _auditing;

    /// <summary>Chạy một đoạn với phạm vi chi nhánh khác (dùng cho báo cáo hợp nhất theo từng công ty)</summary>
    public async Task<T> WithScopeAsync<T>(int[]? branches, Func<Task<T>> action)
    {
        var (on, ids) = (BranchFilterOn, ScopeBranchIds);
        try { BranchFilterOn = branches != null; ScopeBranchIds = branches ?? Array.Empty<int>(); ChangeTracker.Clear(); return await action(); }
        finally { BranchFilterOn = on; ScopeBranchIds = ids; ChangeTracker.Clear(); }
    }

    private static readonly Type[] BranchFiltered =
    {
        typeof(JournalEntry), typeof(Invoice), typeof(PurchaseOrder), typeof(SalesOrder), typeof(InventoryDoc), typeof(CashVoucher), typeof(ProductionOrder),
        typeof(SalesCreditNote), typeof(FixedAsset), typeof(Contract), typeof(PayrollRun), typeof(BankStatement), typeof(DebtOffset), typeof(ToolItem),
        typeof(VatDeclaration), typeof(CitDeclaration), typeof(PurchaseRequisition), typeof(SalesQuote), typeof(Stocktake), typeof(LandedCost)
    };

    private void SetBranchFilter<T>(ModelBuilder mb) where T : class, IBranchOwned =>
        mb.Entity<T>().HasQueryFilter(e => !BranchFilterOn || e.BranchId == null || ScopeBranchIds.Contains(e.BranchId!.Value));

    private static int? _hqBranch;

    public override int SaveChanges(bool acceptAllChangesOnSuccess) => SaveChangesAsync(acceptAllChangesOnSuccess).GetAwaiter().GetResult();

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        if (_auditing) return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        // Chi nhánh mặc định cho chứng từ mới
        var added = ChangeTracker.Entries<IBranchOwned>().Where(e => e.State == EntityState.Added && e.Entity.BranchId == null).ToList();
        if (added.Count > 0)
        {
            var branch = DefaultBranchId;
            if (branch == null)
            {
                try { _hqBranch ??= await Branches.IgnoreQueryFilters().OrderBy(b => b.Id).Select(b => (int?)b.Id).FirstOrDefaultAsync(cancellationToken); }
                catch { /* bảng chưa có (đang khởi tạo) */ }
                branch = _hqBranch;
            }
            foreach (var e in added)
            {
                // Phiếu kho / phiếu thu chi lấy chi nhánh của kho / quỹ nếu có
                if (e.Entity is InventoryDoc d) e.Entity.BranchId = (await Warehouses.FindAsync(new object[] { d.WarehouseId }, cancellationToken))?.BranchId ?? branch;
                else if (e.Entity is CashVoucher v) e.Entity.BranchId = (await CashAccounts.FindAsync(new object[] { v.CashAccountId }, cancellationToken))?.BranchId ?? branch;
                else e.Entity.BranchId = branch;
            }
        }
        var pending = AuditUserId == null ? null : AuditTrail.Capture(this);
        var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        if (pending is { Count: > 0 })
        {
            _auditing = true;
            try { AuditLogs.AddRange(AuditTrail.Build(pending, AuditUserId, AuditUserName, AuditIp)); await base.SaveChangesAsync(true, cancellationToken); }
            catch { /* nhật ký không được làm hỏng nghiệp vụ */ }
            finally { _auditing = false; }
        }
        return result;
    }

    /// <summary>Ghi một dòng nhật ký nghiệp vụ (duyệt, đăng nhập...)</summary>
    public async Task LogAsync(string action, string entityType, string entityName, object? entityId, string? docNumber, string? changes = null)
    {
        _auditing = true;
        try
        {
            AuditLogs.Add(new AuditLog { Action = action, EntityType = entityType, EntityName = entityName, EntityId = entityId?.ToString(), DocNumber = docNumber, Changes = changes, UserId = AuditUserId, UserName = AuditUserName, Ip = AuditIp });
            await base.SaveChangesAsync(true, default);
        }
        catch { }
        finally { _auditing = false; }
    }

    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<WordDocumentTemplate> WordDocumentTemplates => Set<WordDocumentTemplate>();
    public DbSet<WordMergeField> WordMergeFields => Set<WordMergeField>();
    public DbSet<PostingRuleCondition> PostingRuleConditions => Set<PostingRuleCondition>();
    public DbSet<PostingRuleHistory> PostingRuleHistories => Set<PostingRuleHistory>();
    public DbSet<JournalLineCounter> JournalLineCounters => Set<JournalLineCounter>();
    public DbSet<ReceivableAdjustment> ReceivableAdjustments => Set<ReceivableAdjustment>();
    public DbSet<DashboardRoleLayout> DashboardRoleLayouts => Set<DashboardRoleLayout>();
    public DbSet<WordIssuedDocument> WordIssuedDocuments => Set<WordIssuedDocument>();
    public DbSet<WordTemplateVersion> WordTemplateVersions => Set<WordTemplateVersion>();
    public DbSet<WordAsset> WordAssets => Set<WordAsset>();
    // Kế toán tổng hợp
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<FiscalPeriod> FiscalPeriods => Set<FiscalPeriod>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalLine> JournalLines => Set<JournalLine>();
    // Đối tác
    public DbSet<Partner> Partners => Set<Partner>();
    // Kho
    public DbSet<Item> Items => Set<Item>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<StockLevel> StockLevels => Set<StockLevel>();
    public DbSet<StockMove> StockMoves => Set<StockMove>();
    public DbSet<InventoryDoc> InventoryDocs => Set<InventoryDoc>();
    public DbSet<InventoryDocLine> InventoryDocLines => Set<InventoryDocLine>();
    // Mua / bán / hóa đơn
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();
    public DbSet<SalesOrder> SalesOrders => Set<SalesOrder>();
    public DbSet<SalesOrderLine> SalesOrderLines => Set<SalesOrderLine>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceLine> InvoiceLines => Set<InvoiceLine>();
    // Tiền
    public DbSet<CashAccount> CashAccounts => Set<CashAccount>();
    public DbSet<CashVoucher> CashVouchers => Set<CashVoucher>();
    public DbSet<PaymentAllocation> PaymentAllocations => Set<PaymentAllocation>();
    // Tài sản
    public DbSet<AssetCategory> AssetCategories => Set<AssetCategory>();
    public DbSet<FixedAsset> FixedAssets => Set<FixedAsset>();
    public DbSet<DepreciationRun> DepreciationRuns => Set<DepreciationRun>();
    public DbSet<DepreciationLine> DepreciationLines => Set<DepreciationLine>();
    // Sản xuất
    public DbSet<Bom> Boms => Set<Bom>();
    public DbSet<BomLine> BomLines => Set<BomLine>();
    public DbSet<ProductionOrder> ProductionOrders => Set<ProductionOrder>();
    public DbSet<ProductionOrderLine> ProductionOrderLines => Set<ProductionOrderLine>();
    public DbSet<WorkCenter> WorkCenters => Set<WorkCenter>();
    public DbSet<ReportSchedule> ReportSchedules => Set<ReportSchedule>();
    public DbSet<EmailOutbox> EmailOutbox => Set<EmailOutbox>();
    public DbSet<AlertRule> AlertRules => Set<AlertRule>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<SchemaMigration> SchemaMigrations => Set<SchemaMigration>();
    public DbSet<PermissionOverride> PermissionOverrides => Set<PermissionOverride>();
    public DbSet<SalaryAdvance> SalaryAdvances => Set<SalaryAdvance>();
    public DbSet<JobOpening> JobOpenings => Set<JobOpening>();
    public DbSet<Candidate> Candidates => Set<Candidate>();
    public DbSet<AppraisalCycle> AppraisalCycles => Set<AppraisalCycle>();
    public DbSet<AppraisalCriterion> AppraisalCriteria => Set<AppraisalCriterion>();
    public DbSet<Appraisal> Appraisals => Set<Appraisal>();
    public DbSet<AppraisalScore> AppraisalScores => Set<AppraisalScore>();
    public DbSet<TrainingCourse> TrainingCourses => Set<TrainingCourse>();
    public DbSet<TrainingAttendee> TrainingAttendees => Set<TrainingAttendee>();
    public DbSet<EmployeeAssetIssue> EmployeeAssetIssues => Set<EmployeeAssetIssue>();
    public DbSet<Campaign> Campaigns => Set<Campaign>();
    public DbSet<ServiceTicket> ServiceTickets => Set<ServiceTicket>();
    public DbSet<OperationCrew> OperationCrews => Set<OperationCrew>();
    public DbSet<ResourceStatusLog> ResourceStatusLogs => Set<ResourceStatusLog>();
    public DbSet<ResourceStandard> ResourceStandards => Set<ResourceStandard>();
    public DbSet<ChangeoverRule> ChangeoverRules => Set<ChangeoverRule>();
    public DbSet<ScheduleRun> ScheduleRuns => Set<ScheduleRun>();
    public DbSet<WorkJob> WorkJobs => Set<WorkJob>();
    public DbSet<DowntimeReason> DowntimeReasons => Set<DowntimeReason>();
    public DbSet<MesDevice> MesDevices => Set<MesDevice>();
    public DbSet<ProcessSpec> ProcessSpecs => Set<ProcessSpec>();
    public DbSet<ProcessReading> ProcessReadings => Set<ProcessReading>();
    public DbSet<ScanLog> ScanLogs => Set<ScanLog>();
    public DbSet<MaterialRequest> MaterialRequests => Set<MaterialRequest>();
    public DbSet<MaterialRequestLine> MaterialRequestLines => Set<MaterialRequestLine>();
    public DbSet<ScrapReason> ScrapReasons => Set<ScrapReason>();
    public DbSet<LotLink> LotLinks => Set<LotLink>();
    public DbSet<LotCodeRule> LotCodeRules => Set<LotCodeRule>();
    public DbSet<LotCodeCounter> LotCodeCounters => Set<LotCodeCounter>();
    public DbSet<LotHold> LotHolds => Set<LotHold>();
    public DbSet<CcpDeviation> CcpDeviations => Set<CcpDeviation>();
    public DbSet<Sop> Sops => Set<Sop>();
    public DbSet<SopStep> SopSteps => Set<SopStep>();
    public DbSet<SopAck> SopAcks => Set<SopAck>();
    public DbSet<Skill> Skills => Set<Skill>();
    public DbSet<EmployeeSkill> EmployeeSkills => Set<EmployeeSkill>();
    public DbSet<SkillRequirement> SkillRequirements => Set<SkillRequirement>();
    public DbSet<ShiftAssignment> ShiftAssignments => Set<ShiftAssignment>();
    public DbSet<WorkTimeEntry> WorkTimeEntries => Set<WorkTimeEntry>();
    public DbSet<PieceRateRule> PieceRateRules => Set<PieceRateRule>();
    public DbSet<ControlledDoc> ControlledDocs => Set<ControlledDoc>();
    public DbSet<EbrApproval> EbrApprovals => Set<EbrApproval>();
    public DbSet<AndonCall> AndonCalls => Set<AndonCall>();
    public DbSet<WorkshopAccess> WorkshopAccesses => Set<WorkshopAccess>();
    public DbSet<ScheduleChange> ScheduleChanges => Set<ScheduleChange>();
    public DbSet<ERP.Web.Services.BackupRecord> BackupRecords => Set<ERP.Web.Services.BackupRecord>();
    public DbSet<ERP.Web.Services.BackupDrill> BackupDrills => Set<ERP.Web.Services.BackupDrill>();
    public DbSet<Lead> Leads => Set<Lead>();
    public DbSet<Opportunity> Opportunities => Set<Opportunity>();
    public DbSet<CrmActivity> CrmActivities => Set<CrmActivity>();
    public DbSet<LaborContract> LaborContracts => Set<LaborContract>();
    public DbSet<EmployeeHistory> EmployeeHistories => Set<EmployeeHistory>();
    public DbSet<Shift> Shifts => Set<Shift>();
    public DbSet<TimeClockPunch> TimeClockPunches => Set<TimeClockPunch>();
    public DbSet<AttendanceDay> AttendanceDays => Set<AttendanceDay>();
    public DbSet<LeaveType> LeaveTypes => Set<LeaveType>();
    public DbSet<LeaveRequest> LeaveRequests => Set<LeaveRequest>();
    public DbSet<SalaryComponent> SalaryComponents => Set<SalaryComponent>();
    public DbSet<EmployeeSalaryComponent> EmployeeSalaryComponents => Set<EmployeeSalaryComponent>();
    public DbSet<PayrollBonus> PayrollBonuses => Set<PayrollBonus>();
    public DbSet<PieceRateEntry> PieceRateEntries => Set<PieceRateEntry>();
    public DbSet<MaintenanceType> MaintenanceTypes => Set<MaintenanceType>();
    public DbSet<Equipment> Equipments => Set<Equipment>();
    public DbSet<EquipmentDocument> EquipmentDocuments => Set<EquipmentDocument>();
    public DbSet<MaintenancePlan> MaintenancePlans => Set<MaintenancePlan>();
    public DbSet<MaintenanceOrder> MaintenanceOrders => Set<MaintenanceOrder>();
    public DbSet<MaintenancePart> MaintenanceParts => Set<MaintenancePart>();
    public DbSet<MaintenanceTask> MaintenanceTasks => Set<MaintenanceTask>();
    public DbSet<BomOperation> BomOperations => Set<BomOperation>();
    public DbSet<ProductionOperation> ProductionOperations => Set<ProductionOperation>();
    public DbSet<ProductionOutput> ProductionOutputs => Set<ProductionOutput>();
    public DbSet<MpsPlan> MpsPlans => Set<MpsPlan>();
    public DbSet<MpsLine> MpsLines => Set<MpsLine>();
    public DbSet<OutsourceOrder> OutsourceOrders => Set<OutsourceOrder>();
    public DbSet<OutsourceMaterial> OutsourceMaterials => Set<OutsourceMaterial>();
    public DbSet<OutsourceReceipt> OutsourceReceipts => Set<OutsourceReceipt>();
    // Danh mục dùng chung & tùy chọn người dùng
    public DbSet<CatalogItem> CatalogItems => Set<CatalogItem>();
    public DbSet<UserPreference> UserPreferences => Set<UserPreference>();
    // Cấu hình bút toán theo giao dịch
    public DbSet<PostingRule> PostingRules => Set<PostingRule>();
    // Quản lý chất lượng
    public DbSet<QcPlan> QcPlans => Set<QcPlan>();
    public DbSet<QcPlanLine> QcPlanLines => Set<QcPlanLine>();
    public DbSet<QcInspection> QcInspections => Set<QcInspection>();
    public DbSet<QcNcrAction> QcNcrActions => Set<QcNcrAction>();
    public DbSet<QcInspectionLine> QcInspectionLines => Set<QcInspectionLine>();
    public DbSet<QcNonconformance> QcNonconformances => Set<QcNonconformance>();
    public DbSet<PurchaseReturn> PurchaseReturns => Set<PurchaseReturn>();
    public DbSet<InvoiceOffset> InvoiceOffsets => Set<InvoiceOffset>();
    public DbSet<SavedReport> SavedReports => Set<SavedReport>();
    public DbSet<SalesCreditNote> SalesCreditNotes => Set<SalesCreditNote>();
    public DbSet<SalesCreditLine> SalesCreditLines => Set<SalesCreditLine>();
    public DbSet<SalesCreditOffset> SalesCreditOffsets => Set<SalesCreditOffset>();
    // Nền tảng: đa công ty, nhật ký, phê duyệt, cài đặt
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<ApprovalRule> ApprovalRules => Set<ApprovalRule>();
    public DbSet<ApprovalDelegation> ApprovalDelegations => Set<ApprovalDelegation>();
    public DbSet<BankMatchRule> BankMatchRules => Set<BankMatchRule>();
    public DbSet<ContractLine> ContractLines => Set<ContractLine>();
    public DbSet<ContractPriceChange> ContractPriceChanges => Set<ContractPriceChange>();
    public DbSet<PackPaper> PackPapers => Set<PackPaper>();
    public DbSet<PackFlute> PackFlutes => Set<PackFlute>();
    public DbSet<PackQuote> PackQuotes => Set<PackQuote>();
    public DbSet<PackPaperPrice> PackPaperPrices => Set<PackPaperPrice>();
    public DbSet<PackTool> PackTools => Set<PackTool>();
    public DbSet<QualityComplaint> QualityComplaints => Set<QualityComplaint>();
    public DbSet<QualityComplaintLot> QualityComplaintLots => Set<QualityComplaintLot>();
    public DbSet<PackToolUse> PackToolUses => Set<PackToolUse>();
    public DbSet<ApprovalRequest> ApprovalRequests => Set<ApprovalRequest>();
    public DbSet<ApprovalStep> ApprovalSteps => Set<ApprovalStep>();
    public DbSet<CodeRule> CodeRules => Set<CodeRule>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<ApiClient> ApiClients => Set<ApiClient>();
    public DbSet<AccountMapping> AccountMappings => Set<AccountMapping>();
    // Nhân sự, lương
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<Attendance> Attendances => Set<Attendance>();
    public DbSet<PayrollRun> PayrollRuns => Set<PayrollRun>();
    public DbSet<PayrollLine> PayrollLines => Set<PayrollLine>();
    // Tiền tệ, hợp đồng, công nợ, ngân hàng
    public DbSet<Currency> Currencies => Set<Currency>();
    public DbSet<ExchangeRate> ExchangeRates => Set<ExchangeRate>();
    public DbSet<Contract> Contracts => Set<Contract>();
    public DbSet<ServiceProject> ServiceProjects => Set<ServiceProject>();
    public DbSet<BoqItem> BoqItems => Set<BoqItem>();
    public DbSet<RecallCase> RecallCases => Set<RecallCase>();
    public DbSet<RecallLine> RecallLines => Set<RecallLine>();
    public DbSet<StorageZone> StorageZones => Set<StorageZone>();
    public DbSet<TempLog> TempLogs => Set<TempLog>();
    public DbSet<ItemStorage> ItemStorages => Set<ItemStorage>();
    public DbSet<YieldStandard> YieldStandards => Set<YieldStandard>();
    public DbSet<YieldRecord> YieldRecords => Set<YieldRecord>();
    public DbSet<RetailStore> RetailStores => Set<RetailStore>();
    public DbSet<PosShift> PosShifts => Set<PosShift>();
    public DbSet<PosSale> PosSales => Set<PosSale>();
    public DbSet<PosSaleLine> PosSaleLines => Set<PosSaleLine>();
    public DbSet<PosPayment> PosPayments => Set<PosPayment>();
    public DbSet<VehicleCost> VehicleCosts => Set<VehicleCost>();
    public DbSet<PodAttachment> PodAttachments => Set<PodAttachment>();
    public DbSet<CodRemittance> CodRemittances => Set<CodRemittance>();
    public DbSet<CodPayout> CodPayouts => Set<CodPayout>();
    public DbSet<SurchargeType> SurchargeTypes => Set<SurchargeType>();
    public DbSet<TransportCharge> TransportCharges => Set<TransportCharge>();
    public DbSet<FreightRateBreak> FreightRateBreaks => Set<FreightRateBreak>();
    public DbSet<FuelSurcharge> FuelSurcharges => Set<FuelSurcharge>();
    public DbSet<JobCharge> JobCharges => Set<JobCharge>();
    public DbSet<ThirdPartyOrder> ThirdPartyOrders => Set<ThirdPartyOrder>();
    public DbSet<ThirdPartyOrderLine> ThirdPartyOrderLines => Set<ThirdPartyOrderLine>();
    public DbSet<ThirdPartyService> ThirdPartyServices => Set<ThirdPartyService>();
    public DbSet<TransportNoticeSetting> TransportNoticeSettings => Set<TransportNoticeSetting>();
    public DbSet<CarrierRate> CarrierRates => Set<CarrierRate>();
    public DbSet<CarrierBill> CarrierBills => Set<CarrierBill>();
    public DbSet<ContainerUnit> ContainerUnits => Set<ContainerUnit>();
    public DbSet<CustomsDeclaration> CustomsDeclarations => Set<CustomsDeclaration>();
    public DbSet<ShipmentDocument> ShipmentDocuments => Set<ShipmentDocument>();
    public DbSet<VehiclePosition> VehiclePositions => Set<VehiclePosition>();
    public DbSet<PosRefund> PosRefunds => Set<PosRefund>();
    public DbSet<PosRefundLine> PosRefundLines => Set<PosRefundLine>();
    public DbSet<LoyaltyMember> LoyaltyMembers => Set<LoyaltyMember>();
    public DbSet<LoyaltyTxn> LoyaltyTxns => Set<LoyaltyTxn>();
    public DbSet<SalesRoute> SalesRoutes => Set<SalesRoute>();
    public DbSet<RouteCustomer> RouteCustomers => Set<RouteCustomer>();
    public DbSet<CustomerVisit> CustomerVisits => Set<CustomerVisit>();
    public DbSet<FreeGoodsPromo> FreeGoodsPromos => Set<FreeGoodsPromo>();
    public DbSet<SiteAcceptance> SiteAcceptances => Set<SiteAcceptance>();
    public DbSet<SiteAcceptanceLine> SiteAcceptanceLines => Set<SiteAcceptanceLine>();
    public DbSet<RetentionRelease> RetentionReleases => Set<RetentionRelease>();
    public DbSet<Subcontract> Subcontracts => Set<Subcontract>();
    public DbSet<SubcontractPayment> SubcontractPayments => Set<SubcontractPayment>();
    public DbSet<SiteCost> SiteCosts => Set<SiteCost>();
    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
    public DbSet<ProjectTime> ProjectTimes => Set<ProjectTime>();
    public DbSet<ProjectMilestone> ProjectMilestones => Set<ProjectMilestone>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<SubscriptionBill> SubscriptionBills => Set<SubscriptionBill>();
    public DbSet<DebtOffset> DebtOffsets => Set<DebtOffset>();
    public DbSet<DebtOffsetLine> DebtOffsetLines => Set<DebtOffsetLine>();
    public DbSet<BankStatement> BankStatements => Set<BankStatement>();
    public DbSet<BankStatementLine> BankStatementLines => Set<BankStatementLine>();
    // Tài sản, phân bổ, ngân sách, thuế
    public DbSet<AssetTransfer> AssetTransfers => Set<AssetTransfer>();
    public DbSet<ToolItem> ToolItems => Set<ToolItem>();
    public DbSet<ToolAllocationRun> ToolAllocationRuns => Set<ToolAllocationRun>();
    public DbSet<ToolAllocationLine> ToolAllocationLines => Set<ToolAllocationLine>();
    public DbSet<CreditContract> CreditContracts => Set<CreditContract>();
    public DbSet<FinanceFile> FinanceFiles => Set<FinanceFile>();
    public DbSet<FinanceTransaction> FinanceTransactions => Set<FinanceTransaction>();
    public DbSet<CashForecastItem> CashForecastItems => Set<CashForecastItem>();
    public DbSet<InvoiceSeriesDecl> InvoiceSeriesDecls => Set<InvoiceSeriesDecl>();
    public DbSet<InvoiceImportBatch> InvoiceImportBatches => Set<InvoiceImportBatch>();
    public DbSet<WarehouseRequest> WarehouseRequests => Set<WarehouseRequest>();
    public DbSet<WarehouseRequestLine> WarehouseRequestLines => Set<WarehouseRequestLine>();
    public DbSet<WarehouseTask> WarehouseTasks => Set<WarehouseTask>();
    public DbSet<PickWave> PickWaves => Set<PickWave>();
    public DbSet<PickWaveDoc> PickWaveDocs => Set<PickWaveDoc>();
    public DbSet<CrossDock> CrossDocks => Set<CrossDock>();
    public DbSet<PackUnit> PackUnits => Set<PackUnit>();
    public DbSet<PackLine> PackLines => Set<PackLine>();
    public DbSet<BinMoveLog> BinMoveLogs => Set<BinMoveLog>();
    public DbSet<AvgCostRun> AvgCostRuns => Set<AvgCostRun>();
    public DbSet<AvgCostLine> AvgCostLines => Set<AvgCostLine>();
    public DbSet<ShiftHandover> ShiftHandovers => Set<ShiftHandover>();
    public DbSet<ShiftHandoverLine> ShiftHandoverLines => Set<ShiftHandoverLine>();
    public DbSet<PurchasePriceList> PurchasePriceLists => Set<PurchasePriceList>();
    public DbSet<PurchasePriceLine> PurchasePriceLines => Set<PurchasePriceLine>();
    public DbSet<SalesType> SalesTypes => Set<SalesType>();
    public DbSet<SalesOrg> SalesOrgs => Set<SalesOrg>();
    public DbSet<SalesGroup> SalesGroups => Set<SalesGroup>();
    public DbSet<SalesGroupMember> SalesGroupMembers => Set<SalesGroupMember>();
    public DbSet<PriceConditionType> PriceConditionTypes => Set<PriceConditionType>();
    public DbSet<PriceDataSource> PriceDataSources => Set<PriceDataSource>();
    public DbSet<PriceFormula> PriceFormulas => Set<PriceFormula>();
    public DbSet<PricePolicy> PricePolicies => Set<PricePolicy>();
    public DbSet<PriceChangeLog> PriceChangeLogs => Set<PriceChangeLog>();
    public DbSet<MfgOrderType> MfgOrderTypes => Set<MfgOrderType>();
    public DbSet<WorkCenterType> WorkCenterTypes => Set<WorkCenterType>();
    public DbSet<OperationMaster> OperationMasters => Set<OperationMaster>();
    public DbSet<RoutingTemplate> RoutingTemplates => Set<RoutingTemplate>();
    public DbSet<RoutingTemplateLine> RoutingTemplateLines => Set<RoutingTemplateLine>();
    public DbSet<ProductSpec> ProductSpecs => Set<ProductSpec>();
    public DbSet<ProductSpecLine> ProductSpecLines => Set<ProductSpecLine>();
    public DbSet<FactoryDay> FactoryDays => Set<FactoryDay>();
    public DbSet<CostObject> CostObjects => Set<CostObject>();
    public DbSet<AllocationCoefficient> AllocationCoefficients => Set<AllocationCoefficient>();
    public DbSet<PlanningParam> PlanningParams => Set<PlanningParam>();
    public DbSet<WorkCrew> WorkCrews => Set<WorkCrew>();
    public DbSet<WorkCrewMember> WorkCrewMembers => Set<WorkCrewMember>();
    public DbSet<ProductionCombo> ProductionCombos => Set<ProductionCombo>();
    public DbSet<ProductionRequest> ProductionRequests => Set<ProductionRequest>();
    public DbSet<PlannedOrder> PlannedOrders => Set<PlannedOrder>();
    public DbSet<WipSnapshot> WipSnapshots => Set<WipSnapshot>();
    public DbSet<InterPlantTransfer> InterPlantTransfers => Set<InterPlantTransfer>();
    public DbSet<AssetCount> AssetCounts => Set<AssetCount>();
    public DbSet<AssetCountLine> AssetCountLines => Set<AssetCountLine>();
    public DbSet<RecurringJournal> RecurringJournals => Set<RecurringJournal>();
    public DbSet<RecurringJournalLine> RecurringJournalLines => Set<RecurringJournalLine>();
    public DbSet<Budget> Budgets => Set<Budget>();
    public DbSet<BudgetLine> BudgetLines => Set<BudgetLine>();
    public DbSet<VatDeclaration> VatDeclarations => Set<VatDeclaration>();
    public DbSet<CitDeclaration> CitDeclarations => Set<CitDeclaration>();
    public DbSet<TaxPortalInvoice> TaxPortalInvoices => Set<TaxPortalInvoice>();
    public DbSet<ScaleTicket> ScaleTickets => Set<ScaleTicket>();
    // Mua hàng, bán hàng, kho nâng cao
    public DbSet<PurchaseRequisition> PurchaseRequisitions => Set<PurchaseRequisition>();
    public DbSet<PurchaseRequisitionLine> PurchaseRequisitionLines => Set<PurchaseRequisitionLine>();
    public DbSet<Rfq> Rfqs => Set<Rfq>();
    public DbSet<RfqLine> RfqLines => Set<RfqLine>();
    public DbSet<RfqVendor> RfqVendors => Set<RfqVendor>();
    public DbSet<RfqQuote> RfqQuotes => Set<RfqQuote>();
    public DbSet<SupplierEvaluation> SupplierEvaluations => Set<SupplierEvaluation>();
    public DbSet<LandedCost> LandedCosts => Set<LandedCost>();
    public DbSet<LandedCostLine> LandedCostLines => Set<LandedCostLine>();
    public DbSet<ContractMilestone> ContractMilestones => Set<ContractMilestone>();
    public DbSet<PriceList> PriceLists => Set<PriceList>();
    public DbSet<PriceListLine> PriceListLines => Set<PriceListLine>();
    public DbSet<Promotion> Promotions => Set<Promotion>();
    public DbSet<SalesQuote> SalesQuotes => Set<SalesQuote>();
    public DbSet<SalesQuoteLine> SalesQuoteLines => Set<SalesQuoteLine>();
    public DbSet<Shipment> Shipments => Set<Shipment>();
    public DbSet<DeliveryVehicle> DeliveryVehicles => Set<DeliveryVehicle>();
    public DbSet<DeliveryTrip> DeliveryTrips => Set<DeliveryTrip>();
    public DbSet<FreightRate> FreightRates => Set<FreightRate>();
    public DbSet<TransportOrder> TransportOrders => Set<TransportOrder>();
    public DbSet<TransportEvent> TransportEvents => Set<TransportEvent>();
    public DbSet<VehicleProfile> VehicleProfiles => Set<VehicleProfile>();
    public DbSet<StorageContract> StorageContracts => Set<StorageContract>();
    public DbSet<StorageBill> StorageBills => Set<StorageBill>();
    public DbSet<ThirdPartyGoods> ThirdPartyGoods => Set<ThirdPartyGoods>();
    public DbSet<ThirdPartyMove> ThirdPartyMoves => Set<ThirdPartyMove>();
    public DbSet<ForwardingJob> ForwardingJobs => Set<ForwardingJob>();
    public DbSet<PackSample> PackSamples => Set<PackSample>();
    public DbSet<DebtFollowUp> DebtFollowUps => Set<DebtFollowUp>();
    public DbSet<ExpenseAdvance> ExpenseAdvances => Set<ExpenseAdvance>();
    public DbSet<ExpenseClaim> ExpenseClaims => Set<ExpenseClaim>();
    public DbSet<ExpenseClaimLine> ExpenseClaimLines => Set<ExpenseClaimLine>();
    public DbSet<RebateProgram> RebatePrograms => Set<RebateProgram>();
    public DbSet<RebateTier> RebateTiers => Set<RebateTier>();
    public DbSet<RebateAccrual> RebateAccruals => Set<RebateAccrual>();
    public DbSet<DebtConfirmation> DebtConfirmations => Set<DebtConfirmation>();
    public DbSet<CompanyLicense> CompanyLicenses => Set<CompanyLicense>();
    public DbSet<DockDoor> DockDoors => Set<DockDoor>();
    public DbSet<DockAppointment> DockAppointments => Set<DockAppointment>();
    public DbSet<SafetyTraining> SafetyTrainings => Set<SafetyTraining>();
    public DbSet<PpeIssue> PpeIssues => Set<PpeIssue>();
    public DbSet<FireInspection> FireInspections => Set<FireInspection>();
    public DbSet<FireEquipment> FireEquipments => Set<FireEquipment>();
    public DbSet<SafetyIncident> SafetyIncidents => Set<SafetyIncident>();
    public DbSet<CodSettlement> CodSettlements => Set<CodSettlement>();
    public DbSet<SalesTarget> SalesTargets => Set<SalesTarget>();
    public DbSet<CommissionTier> CommissionTiers => Set<CommissionTier>();
    public DbSet<ItemGroup> ItemGroups => Set<ItemGroup>();
    public DbSet<UomConversion> UomConversions => Set<UomConversion>();
    public DbSet<StockLot> StockLots => Set<StockLot>();
    public DbSet<StockLotMove> StockLotMoves => Set<StockLotMove>();
    public DbSet<BinLocation> BinLocations => Set<BinLocation>();
    public DbSet<StockBin> StockBins => Set<StockBin>();
    public DbSet<Stocktake> Stocktakes => Set<Stocktake>();
    public DbSet<StocktakeLine> StocktakeLines => Set<StocktakeLine>();
    public DbSet<Pallet> Pallets => Set<Pallet>();
    public DbSet<PalletItem> PalletItems => Set<PalletItem>();

    /// <summary>Mọi cột tiền / số lượng: decimal(18,2)</summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<decimal>().HavePrecision(18, 2);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<AppUser>().HasIndex(x => x.Username).IsUnique();
        modelBuilder.Entity<TransportOrder>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<ForwardingJob>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<PickWave>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<BoqItem>().HasIndex(x => new { x.ProjectId, x.Code }).IsUnique();
        modelBuilder.Entity<RecallCase>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<RecallCase>().HasIndex(x => new { x.ItemId, x.LotNo });
        modelBuilder.Entity<ItemStorage>().HasIndex(x => x.ItemId).IsUnique();
        modelBuilder.Entity<YieldStandard>().HasIndex(x => x.ItemId).IsUnique();
        modelBuilder.Entity<YieldRecord>().HasIndex(x => x.ProductionOrderId).IsUnique();
        modelBuilder.Entity<TempLog>().HasIndex(x => new { x.ZoneId, x.At });
        modelBuilder.Entity<SalesRoute>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<FreeGoodsPromo>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<CustomerVisit>().HasIndex(x => new { x.Date, x.UserId });
        modelBuilder.Entity<RetailStore>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<PosShift>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<PosShift>().HasIndex(x => new { x.StoreId, x.Status });
        modelBuilder.Entity<PosSale>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<PosSale>().HasIndex(x => new { x.StoreId, x.At });
        modelBuilder.Entity<LoyaltyMember>().HasIndex(x => x.Phone).IsUnique();
        modelBuilder.Entity<PosSale>().HasIndex(x => x.ClientRef).IsUnique().HasFilter("[ClientRef] IS NOT NULL");
        modelBuilder.Entity<PosRefund>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<CarrierBill>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<PodAttachment>().HasIndex(x => x.OrderId);
        modelBuilder.Entity<CodRemittance>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<CodPayout>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<SurchargeType>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<TransportCharge>().HasIndex(x => x.OrderId);
        modelBuilder.Entity<JobCharge>().HasIndex(x => x.JobId);
        modelBuilder.Entity<ThirdPartyOrder>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<TransportNoticeSetting>().HasIndex(x => x.CustomerId).IsUnique();
        modelBuilder.Entity<FreightRate>().HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<JobCharge>().HasOne(x => x.Partner).WithMany().HasForeignKey(x => x.PartnerId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ThirdPartyOrderLine>().HasOne(x => x.Goods).WithMany().HasForeignKey(x => x.GoodsId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ThirdPartyOrder>().HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ThirdPartyService>().HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<CodPayout>().HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<TransportNoticeSetting>().HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<VehicleCost>().HasIndex(x => new { x.VehicleId, x.Date });
        modelBuilder.Entity<VehicleCost>().HasOne(x => x.Trip).WithMany().HasForeignKey(x => x.TripId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ContainerUnit>().HasIndex(x => x.ContainerNo);
        modelBuilder.Entity<VehiclePosition>().HasIndex(x => new { x.TripId, x.At });
        modelBuilder.Entity<TransportOrder>().HasOne(x => x.Carrier).WithMany().HasForeignKey(x => x.CarrierId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<VehicleProfile>().HasOne(x => x.DriverEmployee).WithMany().HasForeignKey(x => x.DriverEmployeeId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PosRefund>().HasOne(x => x.Sale).WithMany().HasForeignKey(x => x.SaleId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PosRefund>().HasOne(x => x.Shift).WithMany().HasForeignKey(x => x.ShiftId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PosRefundLine>().HasOne(x => x.SaleLine).WithMany().HasForeignKey(x => x.SaleLineId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PosSale>().HasOne(x => x.Store).WithMany().HasForeignKey(x => x.StoreId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PosSale>().HasOne(x => x.Shift).WithMany().HasForeignKey(x => x.ShiftId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PosShift>().HasOne(x => x.Store).WithMany().HasForeignKey(x => x.StoreId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<LoyaltyTxn>().HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PosSaleLine>().HasOne(x => x.Item).WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<RouteCustomer>().HasIndex(x => new { x.RouteId, x.CustomerId, x.Weekday }).IsUnique();
        modelBuilder.Entity<SiteAcceptance>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<Subcontract>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<CrossDock>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<PackUnit>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<PickWaveDoc>().HasIndex(x => x.InventoryDocId);
        modelBuilder.Entity<VehicleProfile>().HasIndex(x => x.VehicleId).IsUnique();
        modelBuilder.Entity<StorageContract>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<ThirdPartyGoods>().HasIndex(x => new { x.OwnerId, x.Sku }).IsUnique();
        modelBuilder.Entity<ThirdPartyMove>().HasIndex(x => new { x.GoodsId, x.Date });
        modelBuilder.Entity<TransportEvent>().HasIndex(x => x.OrderId);
        modelBuilder.Entity<ServiceProject>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<ProjectMember>().HasIndex(x => new { x.ProjectId, x.EmployeeId }).IsUnique();
        modelBuilder.Entity<ProjectTime>().HasIndex(x => new { x.ProjectId, x.Date });
        modelBuilder.Entity<Subscription>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<SubscriptionBill>().HasIndex(x => new { x.SubscriptionId, x.PeriodIndex }).IsUnique();
        modelBuilder.Entity<Account>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<FiscalPeriod>().HasIndex(x => new { x.Year, x.Month }).IsUnique();
        modelBuilder.Entity<JournalEntry>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<JournalEntry>().HasIndex(x => new { x.Date, x.Status });
        modelBuilder.Entity<JournalLine>().HasIndex(x => new { x.AccountId, x.PartnerId });
        modelBuilder.Entity<Partner>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<Item>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<Warehouse>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<StockLevel>().HasIndex(x => new { x.ItemId, x.WarehouseId }).IsUnique();
        modelBuilder.Entity<StockMove>().HasIndex(x => new { x.ItemId, x.Date });
        modelBuilder.Entity<InventoryDoc>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<PurchaseOrder>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<SalesOrder>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<Invoice>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<Invoice>().HasIndex(x => new { x.Direction, x.PartnerId, x.Status });
        modelBuilder.Entity<CashAccount>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<CashVoucher>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<AssetCategory>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<FixedAsset>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<DepreciationRun>().HasIndex(x => new { x.Year, x.Month }).IsUnique();
        modelBuilder.Entity<Bom>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<ProductionOrder>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<WorkCenter>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<AlertRule>().HasIndex(x => x.Key).IsUnique();
        modelBuilder.Entity<Notification>().HasIndex(x => new { x.UserId, x.IsRead, x.CreatedAt });
        modelBuilder.Entity<Invoice>().HasOne(i => i.ReplacesInvoice).WithMany().HasForeignKey(i => i.ReplacesInvoiceId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<SalaryAdvance>().HasIndex(x => new { x.EmployeeId, x.Year, x.Month });
        modelBuilder.Entity<Appraisal>().HasIndex(x => new { x.AppraisalCycleId, x.EmployeeId }).IsUnique();
        modelBuilder.Entity<AppraisalScore>().HasOne(s => s.Criterion).WithMany().HasForeignKey(s => s.AppraisalCriterionId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<AppraisalCriterion>().HasOne(c => c.Cycle).WithMany(c => c.Criteria).HasForeignKey(c => c.AppraisalCycleId);
        modelBuilder.Entity<TrainingAttendee>().HasOne(a => a.Course).WithMany(c => c.Attendees).HasForeignKey(a => a.TrainingCourseId);
        modelBuilder.Entity<TrainingAttendee>().HasIndex(x => new { x.TrainingCourseId, x.EmployeeId }).IsUnique();
        modelBuilder.Entity<ServiceTicket>().HasIndex(x => new { x.Status, x.DueAt });
        modelBuilder.Entity<WorkCenter>().HasOne(w => w.Parent).WithMany().HasForeignKey(w => w.ParentId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ProductionOperation>().HasOne(o => o.Tool).WithMany().HasForeignKey(o => o.ToolId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<OperationCrew>().HasIndex(x => new { x.ProductionOperationId, x.EmployeeId }).IsUnique();
        modelBuilder.Entity<OperationCrew>().HasOne(x => x.Operation).WithMany(o => o.Crew).HasForeignKey(x => x.ProductionOperationId);
        modelBuilder.Entity<OperationCrew>().HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ResourceStatusLog>().HasIndex(x => new { x.WorkCenterId, x.EndedAt });
        modelBuilder.Entity<ResourceStandard>().HasIndex(x => new { x.WorkCenterId, x.ItemId });
        modelBuilder.Entity<ResourceStandard>().HasOne(x => x.Item).WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ChangeoverRule>().HasOne(x => x.FromGroup).WithMany().HasForeignKey(x => x.FromGroupId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ChangeoverRule>().HasOne(x => x.ToGroup).WithMany().HasForeignKey(x => x.ToGroupId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ChangeoverRule>().HasOne(x => x.WorkCenter).WithMany().HasForeignKey(x => x.WorkCenterId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ScheduleChange>().HasOne(x => x.Operation).WithMany().HasForeignKey(x => x.ProductionOperationId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ScheduleChange>().HasOne(x => x.Run).WithMany(r => r.Changes).HasForeignKey(x => x.ScheduleRunId);
        modelBuilder.Entity<WorkJob>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<WorkJob>().HasIndex(x => new { x.ProductionOrderId, x.Status });
        modelBuilder.Entity<WorkJob>().HasIndex(x => new { x.WorkCenterId, x.PlannedStart });
        modelBuilder.Entity<WorkJob>().HasOne(x => x.ProductionOrder).WithMany().HasForeignKey(x => x.ProductionOrderId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<WorkJob>().HasOne(x => x.Operation).WithMany().HasForeignKey(x => x.ProductionOperationId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<WorkJob>().HasOne(x => x.WorkCenter).WithMany().HasForeignKey(x => x.WorkCenterId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<WorkJob>().HasOne(x => x.Workshop).WithMany().HasForeignKey(x => x.WorkshopId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<WorkJob>().Property(x => x.PlannedQty).HasPrecision(18, 3);
        modelBuilder.Entity<WorkJob>().Property(x => x.GoodQty).HasPrecision(18, 3);
        modelBuilder.Entity<WorkJob>().Property(x => x.ScrapQty).HasPrecision(18, 3);
        modelBuilder.Entity<WorkJob>().Property(x => x.Minutes).HasPrecision(18, 2);
        modelBuilder.Entity<DowntimeReason>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<ResourceStatusLog>().HasOne(x => x.DowntimeReason).WithMany().HasForeignKey(x => x.DowntimeReasonId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<MesDevice>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<MesDevice>().HasOne(x => x.WorkCenter).WithMany().HasForeignKey(x => x.WorkCenterId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ProcessSpec>().HasOne(x => x.WorkCenter).WithMany().HasForeignKey(x => x.WorkCenterId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ProcessSpec>().HasOne(x => x.Item).WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ProcessReading>().HasIndex(x => new { x.WorkJobId, x.At });
        modelBuilder.Entity<ProcessReading>().HasIndex(x => x.ClientRef);
        modelBuilder.Entity<ProcessReading>().HasOne(x => x.ProductionOrder).WithMany().HasForeignKey(x => x.ProductionOrderId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ProcessReading>().HasOne(x => x.WorkJob).WithMany().HasForeignKey(x => x.WorkJobId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ProcessReading>().HasOne(x => x.WorkCenter).WithMany().HasForeignKey(x => x.WorkCenterId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ProcessReading>().HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ProcessReading>().Property(x => x.Value).HasPrecision(18, 4);
        modelBuilder.Entity<ScanLog>().HasIndex(x => x.At);
        modelBuilder.Entity<ScanLog>().HasOne(x => x.WorkJob).WithMany().HasForeignKey(x => x.WorkJobId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<MaterialRequest>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<MaterialRequest>().HasIndex(x => new { x.Status, x.Kind });
        modelBuilder.Entity<MaterialRequest>().HasOne(x => x.ProductionOrder).WithMany().HasForeignKey(x => x.ProductionOrderId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<MaterialRequest>().HasOne(x => x.WorkCenter).WithMany().HasForeignKey(x => x.WorkCenterId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<MaterialRequestLine>().HasOne(x => x.MaterialRequest).WithMany(r => r.Lines).HasForeignKey(x => x.MaterialRequestId);
        modelBuilder.Entity<MaterialRequestLine>().HasOne(x => x.Item).WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<MaterialRequestLine>().Property(x => x.Qty).HasPrecision(18, 3);
        modelBuilder.Entity<MaterialRequestLine>().Property(x => x.IssuedQty).HasPrecision(18, 3);
        modelBuilder.Entity<MaterialRequestLine>().Property(x => x.ReceivedQty).HasPrecision(18, 3);
        modelBuilder.Entity<ScrapReason>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<ProductionOutput>().HasOne(x => x.ScrapReason).WithMany().HasForeignKey(x => x.ScrapReasonId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<LotLink>().HasIndex(x => x.RmLotNo);
        modelBuilder.Entity<LotLink>().HasIndex(x => x.FgLotNo);
        modelBuilder.Entity<LotLink>().HasIndex(x => x.ProductionOrderId);
        modelBuilder.Entity<LotLink>().HasOne(x => x.ProductionOrder).WithMany().HasForeignKey(x => x.ProductionOrderId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<LotLink>().HasOne(x => x.WorkJob).WithMany().HasForeignKey(x => x.WorkJobId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<LotLink>().HasOne(x => x.Item).WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<LotLink>().Property(x => x.Qty).HasPrecision(18, 3);
        modelBuilder.Entity<LotCodeRule>().HasIndex(x => x.Kind).IsUnique();
        modelBuilder.Entity<LotCodeCounter>().HasIndex(x => x.Key).IsUnique();
        modelBuilder.Entity<LotHold>().HasIndex(x => new { x.LotNo, x.Active });
        modelBuilder.Entity<LotHold>().HasOne(x => x.Item).WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<CcpDeviation>().HasIndex(x => x.Open);
        modelBuilder.Entity<CcpDeviation>().HasOne(x => x.ProductionOrder).WithMany().HasForeignKey(x => x.ProductionOrderId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<CcpDeviation>().HasOne(x => x.WorkCenter).WithMany().HasForeignKey(x => x.WorkCenterId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<CcpDeviation>().Property(x => x.Value).HasPrecision(18, 4);
        modelBuilder.Entity<ProcessSpec>().HasOne(x => x.Bom).WithMany().HasForeignKey(x => x.BomId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<Sop>().HasIndex(x => x.Code);
        modelBuilder.Entity<Sop>().HasOne(x => x.Item).WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<Sop>().HasOne(x => x.WorkCenter).WithMany().HasForeignKey(x => x.WorkCenterId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<SopStep>().HasOne(x => x.Sop).WithMany(s => s.Steps).HasForeignKey(x => x.SopId);
        modelBuilder.Entity<SopAck>().HasIndex(x => new { x.WorkJobId, x.SopId });
        modelBuilder.Entity<SopAck>().HasOne(x => x.Sop).WithMany().HasForeignKey(x => x.SopId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<SopAck>().HasOne(x => x.WorkJob).WithMany().HasForeignKey(x => x.WorkJobId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<Skill>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<EmployeeSkill>().HasIndex(x => new { x.EmployeeId, x.SkillId }).IsUnique();
        modelBuilder.Entity<EmployeeSkill>().HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<EmployeeSkill>().HasOne(x => x.Skill).WithMany().HasForeignKey(x => x.SkillId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<SkillRequirement>().HasOne(x => x.Skill).WithMany().HasForeignKey(x => x.SkillId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<SkillRequirement>().HasOne(x => x.WorkCenter).WithMany().HasForeignKey(x => x.WorkCenterId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ShiftAssignment>().HasIndex(x => new { x.EmployeeId, x.Date, x.ShiftName }).IsUnique();
        modelBuilder.Entity<ShiftAssignment>().HasIndex(x => new { x.WorkCenterId, x.Date });
        modelBuilder.Entity<ShiftAssignment>().HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ShiftAssignment>().HasOne(x => x.WorkCenter).WithMany().HasForeignKey(x => x.WorkCenterId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<WorkTimeEntry>().HasIndex(x => new { x.EmployeeId, x.StartAt });
        modelBuilder.Entity<WorkTimeEntry>().HasIndex(x => new { x.WorkJobId, x.EndAt });
        modelBuilder.Entity<WorkTimeEntry>().HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<WorkTimeEntry>().HasOne(x => x.WorkJob).WithMany().HasForeignKey(x => x.WorkJobId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<WorkTimeEntry>().HasOne(x => x.WorkCenter).WithMany().HasForeignKey(x => x.WorkCenterId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<WorkTimeEntry>().Property(x => x.Minutes).HasPrecision(18, 2);
        modelBuilder.Entity<WorkTimeEntry>().Property(x => x.GoodQty).HasPrecision(18, 3);
        modelBuilder.Entity<WorkTimeEntry>().Property(x => x.ScrapQty).HasPrecision(18, 3);
        modelBuilder.Entity<PieceRateRule>().HasOne(x => x.Item).WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<PieceRateRule>().Property(x => x.Rate).HasPrecision(18, 2);
        modelBuilder.Entity<ControlledDoc>().HasIndex(x => new { x.Code, x.Version }).IsUnique();
        modelBuilder.Entity<ControlledDoc>().HasOne(x => x.Item).WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ControlledDoc>().HasOne(x => x.Sop).WithMany().HasForeignKey(x => x.SopId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ControlledDoc>().HasOne(x => x.Bom).WithMany().HasForeignKey(x => x.BomId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<EbrApproval>().HasIndex(x => x.ProductionOrderId);
        modelBuilder.Entity<EbrApproval>().HasOne(x => x.ProductionOrder).WithMany().HasForeignKey(x => x.ProductionOrderId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<AndonCall>().HasIndex(x => x.ResolvedAt);
        modelBuilder.Entity<AndonCall>().HasOne(x => x.WorkCenter).WithMany().HasForeignKey(x => x.WorkCenterId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<WorkshopAccess>().HasIndex(x => new { x.UserId, x.WorkCenterId }).IsUnique();
        modelBuilder.Entity<WorkshopAccess>().HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<WorkshopAccess>().HasOne(x => x.WorkCenter).WithMany().HasForeignKey(x => x.WorkCenterId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<ReportSchedule>().HasIndex(x => new { x.IsActive, x.NextRunAt });
        modelBuilder.Entity<EmailOutbox>().HasIndex(x => x.CreatedAt);
        modelBuilder.Entity<Lead>().HasIndex(x => x.Code);
        modelBuilder.Entity<Opportunity>().HasIndex(x => new { x.Stage, x.ExpectedClose });
        modelBuilder.Entity<CrmActivity>().HasIndex(x => new { x.Done, x.Date });
        modelBuilder.Entity<Shift>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<LeaveType>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<SalaryComponent>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<AttendanceDay>().HasIndex(x => new { x.EmployeeId, x.Date }).IsUnique();
        modelBuilder.Entity<TimeClockPunch>().HasIndex(x => new { x.EmployeeCode, x.PunchTime });
        modelBuilder.Entity<MaintenanceType>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<Equipment>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<MaintenanceOrder>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<MaintenanceOrder>().HasIndex(x => new { x.EquipmentId, x.Status });
        modelBuilder.Entity<MpsPlan>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<OutsourceOrder>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<ProductionOutput>().HasIndex(x => new { x.Date, x.WorkCenterId });
        modelBuilder.Entity<CatalogItem>().HasIndex(x => new { x.Type, x.Code }).IsUnique();
        modelBuilder.Entity<UserPreference>().HasIndex(x => new { x.UserId, x.Key }).IsUnique();
        modelBuilder.Entity<WordMergeField>().HasIndex(x => new { x.SourceType, x.Name }).IsUnique();
        modelBuilder.Entity<WordIssuedDocument>().HasIndex(x => new { x.SourceType, x.RecordId });
        modelBuilder.Entity<WordTemplateVersion>().HasIndex(x => new { x.TemplateId, x.Version });
        modelBuilder.Entity<WordAsset>().HasIndex(x => x.Name).IsUnique();
        modelBuilder.Entity<PostingRuleCondition>().HasIndex(x => new { x.Key, x.Scope, x.ScopeId }).IsUnique();
        modelBuilder.Entity<PostingRuleHistory>().HasIndex(x => x.At);
        modelBuilder.Entity<JournalLineCounter>().HasIndex(x => x.JournalLineId);
        modelBuilder.Entity<JournalLineCounter>().HasIndex(x => x.JournalEntryId);
        modelBuilder.Entity<ReceivableAdjustment>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<ReceivableAdjustment>().HasIndex(x => new { x.PartnerId, x.Date });
        modelBuilder.Entity<AssetCount>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<AssetCountLine>().HasIndex(x => new { x.AssetCountId, x.FixedAssetId }).IsUnique();
        modelBuilder.Entity<ToolAllocationLine>().HasIndex(x => new { x.ToolAllocationRunId, x.ToolItemId });
        modelBuilder.Entity<CreditContract>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<InvoiceSeriesDecl>().HasIndex(x => x.Series);
        modelBuilder.Entity<InvoiceImportBatch>().HasIndex(x => x.CreatedAt);
        modelBuilder.Entity<WarehouseRequest>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<WarehouseTask>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<WarehouseTask>().HasIndex(x => new { x.Kind, x.Status });
        modelBuilder.Entity<BinMoveLog>().HasIndex(x => new { x.ItemId, x.Date });
        modelBuilder.Entity<AvgCostRun>().HasIndex(x => new { x.Year, x.Month });
        modelBuilder.Entity<ShiftHandover>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<PurchasePriceList>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<SalesType>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<SalesOrg>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<SalesGroup>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<SalesGroupMember>().HasIndex(x => new { x.SalesGroupId, x.UserId }).IsUnique();
        modelBuilder.Entity<PriceConditionType>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<PriceDataSource>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<PriceFormula>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<PricePolicy>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<PriceChangeLog>().HasIndex(x => new { x.ItemId, x.ChangedAt });
        modelBuilder.Entity<MfgOrderType>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<WorkCenterType>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<OperationMaster>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<RoutingTemplate>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<ProductSpec>().HasIndex(x => x.ItemId);
        modelBuilder.Entity<FactoryDay>().HasIndex(x => x.Date).IsUnique();
        modelBuilder.Entity<CostObject>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<AllocationCoefficient>().HasIndex(x => new { x.CostObjectId, x.Year, x.Month });
        modelBuilder.Entity<PlanningParam>().HasIndex(x => x.ItemId);
        modelBuilder.Entity<WorkCrew>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<WorkCrewMember>().HasIndex(x => new { x.WorkCrewId, x.UserId }).IsUnique();
        modelBuilder.Entity<ProductionCombo>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<ProductionRequest>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<PlannedOrder>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<WipSnapshot>().HasIndex(x => new { x.Year, x.Month });
        modelBuilder.Entity<PurchasePriceLine>().HasIndex(x => new { x.ItemId, x.PurchasePriceListId });
        modelBuilder.Entity<FinanceFile>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<FinanceTransaction>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<FinanceTransaction>().HasIndex(x => new { x.FinanceFileId, x.Date });
        modelBuilder.Entity<DashboardRoleLayout>().HasIndex(x => x.Role).IsUnique();
        modelBuilder.Entity<PostingRule>().HasIndex(x => x.Key).IsUnique();
        modelBuilder.Entity<QcPlan>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<QcInspection>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<QcInspection>().HasIndex(x => new { x.Origin, x.OriginId });
        modelBuilder.Entity<QcNonconformance>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<PurchaseReturn>().HasIndex(x => x.NcrId);
        modelBuilder.Entity<PurchaseReturn>().HasIndex(x => x.PurchaseOrderLineId);
        modelBuilder.Entity<SalesCreditNote>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<SalesCreditNote>().HasIndex(x => x.InvoiceId);
        modelBuilder.Entity<SavedReport>().HasIndex(x => new { x.OwnerId, x.Name });
        modelBuilder.Entity<QcPlanLine>().HasOne(l => l.QcPlan).WithMany(p => p.Lines).HasForeignKey(l => l.QcPlanId);
        modelBuilder.Entity<QcInspectionLine>().HasOne(l => l.QcInspection).WithMany(p => p.Lines).HasForeignKey(l => l.QcInspectionId);
        modelBuilder.Entity<Company>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<Branch>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<AuditLog>().HasIndex(x => x.At);
        modelBuilder.Entity<AuditLog>().HasIndex(x => new { x.EntityType, x.EntityId });
        modelBuilder.Entity<ApprovalRequest>().HasIndex(x => new { x.DocType, x.DocId });
        modelBuilder.Entity<CodeRule>().HasIndex(x => x.Target).IsUnique();
        modelBuilder.Entity<ApiClient>().HasIndex(x => x.KeyPrefix).IsUnique();
        modelBuilder.Entity<Employee>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<Attendance>().HasIndex(x => new { x.EmployeeId, x.Year, x.Month }).IsUnique();
        modelBuilder.Entity<PayrollRun>().HasIndex(x => new { x.Year, x.Month, x.BranchId });
        modelBuilder.Entity<Currency>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<ExchangeRate>().HasIndex(x => new { x.CurrencyCode, x.Date }).IsUnique();
        modelBuilder.Entity<Contract>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<DebtOffset>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<ToolItem>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<ToolAllocationRun>().HasIndex(x => new { x.Year, x.Month }).IsUnique();
        modelBuilder.Entity<AccountMapping>().HasIndex(x => new { x.Standard, x.FromPrefix }).IsUnique();
        modelBuilder.Entity<ExchangeRate>().Property(x => x.Rate).HasPrecision(18, 4);
        modelBuilder.Entity<Invoice>().Property(x => x.ExchangeRate).HasPrecision(18, 4);
        modelBuilder.Entity<CashVoucher>().Property(x => x.ExchangeRate).HasPrecision(18, 4);
        modelBuilder.Entity<InvoiceLine>().Property(x => x.FcUnitPrice).HasPrecision(18, 4);
        modelBuilder.Entity<PurchaseRequisition>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<Rfq>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<LandedCost>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<SalesQuote>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<PriceList>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<ItemGroup>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<StockLot>().HasIndex(x => new { x.ItemId, x.WarehouseId, x.LotNo }).IsUnique();
        modelBuilder.Entity<StockLotMove>().HasIndex(x => new { x.ItemId, x.LotNo });
        modelBuilder.Entity<BinLocation>().HasIndex(x => new { x.WarehouseId, x.Code }).IsUnique();
        modelBuilder.Entity<StockBin>().HasIndex(x => new { x.ItemId, x.WarehouseId, x.BinId }).IsUnique();
        modelBuilder.Entity<Stocktake>().HasIndex(x => x.Number).IsUnique();
        modelBuilder.Entity<Pallet>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<SalesTarget>().HasIndex(x => new { x.UserId, x.Year, x.Month }).IsUnique();
        modelBuilder.Entity<UomConversion>().HasIndex(x => new { x.ItemId, x.Unit }).IsUnique();
        modelBuilder.Entity<UomConversion>().Property(x => x.Factor).HasPrecision(18, 6);
        modelBuilder.Entity<RecurringJournalLine>().Property(x => x.Percent).HasPrecision(9, 4);
        modelBuilder.Entity<ApprovalStep>().HasOne(s => s.ApprovalRequest).WithMany(r => r.Steps).HasForeignKey(s => s.ApprovalRequestId);
        modelBuilder.Entity<AppUser>().HasOne(u => u.Branch).WithMany().HasForeignKey(u => u.BranchId);

        // Phạm vi dữ liệu theo chi nhánh (chỉ áp dụng khi người dùng bị giới hạn chi nhánh hoặc đang chọn xem một chi nhánh)
        foreach (var t in BranchFiltered)
            typeof(ErpDbContext).GetMethod(nameof(SetBranchFilter), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .MakeGenericMethod(t).Invoke(this, new object[] { modelBuilder });
        modelBuilder.Entity<JournalLine>().HasQueryFilter(l => !BranchFilterOn || l.JournalEntry!.BranchId == null || ScopeBranchIds.Contains(l.JournalEntry.BranchId.Value));

        // Chứng từ đã phát sinh không xóa dây chuyền
        foreach (var fk in modelBuilder.Model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()))
            fk.DeleteBehavior = DeleteBehavior.Restrict;
    }
}
