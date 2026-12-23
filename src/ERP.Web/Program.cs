using Microsoft.AspNetCore.DataProtection;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// ---------- Database (SQL Server) ----------
builder.Services.AddDbContext<ErpDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("ErpConnection"), o => o.UseCompatibilityLevel(120)));

// ---------- Authentication: cookie + role ----------
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.LoginPath = "/Account/Login";
        o.LogoutPath = "/Account/Logout";
        o.AccessDeniedPath = "/Account/AccessDenied";
        o.ExpireTimeSpan = TimeSpan.FromHours(8);
        o.SlidingExpiration = true;
    })
    // Token cho ứng dụng di động (/api/mobile)
    .AddBearerToken(Microsoft.AspNetCore.Authentication.BearerToken.BearerTokenDefaults.AuthenticationScheme, o => o.BearerTokenExpiration = TimeSpan.FromHours(12));
builder.Services.AddScoped<ERP.Web.Controllers.Api.MobileSessionFilter>();

// Mặc định mọi trang đều yêu cầu đăng nhập (trừ [AllowAnonymous]); lỗi nghiệp vụ hiển thị thành thông báo
builder.Services.AddControllersWithViews(o =>
{
    var policy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
    o.Filters.Add(new AuthorizeFilter(policy));
    o.Filters.Add<ERP.Web.Services.PermissionFilter>();
    o.Filters.Add<ERP.Web.Infrastructure.BusinessExceptionFilter>();
    o.Filters.Add<ERP.Web.Infrastructure.TransactionFilter>();
    o.Filters.Add<ERP.Web.Services.NoticeFilter>();
});

// Lưu khóa mã hóa cookie ra thư mục (volume Docker) để restart container không bị đăng xuất
var keysPath = builder.Configuration["DataProtection:KeysPath"];
if (!string.IsNullOrWhiteSpace(keysPath))
{
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(keysPath))
        .SetApplicationName("ERP");
}

// ---------- Services ----------
builder.Services.Configure<ERP.Web.Services.ErpSettings>(builder.Configuration.GetSection("Erp"));
builder.Services.AddSingleton<Microsoft.Extensions.Options.IOptions<ERP.Web.Services.ErpSettings>, ERP.Web.Services.CompanyAwareOptions>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ERP.Web.Services.CurrentUser>();
builder.Services.AddScoped<ERP.Web.Services.AccountingService>();
builder.Services.AddScoped<ERP.Web.Services.InventoryService>();
builder.Services.AddScoped<ERP.Web.Services.InvoiceService>();
builder.Services.AddScoped<ERP.Web.Services.PurchaseService>();
builder.Services.AddScoped<ERP.Web.Services.SalesService>();
builder.Services.AddScoped<ERP.Web.Services.CashService>();
builder.Services.AddScoped<ERP.Web.Services.AssetService>();
builder.Services.AddScoped<ERP.Web.Services.ProductionService>();
builder.Services.AddScoped<ERP.Web.Services.BomService>();
builder.Services.AddScoped<ERP.Web.Services.ManufacturingService>();
builder.Services.AddScoped<ERP.Web.Services.MpsService>();
builder.Services.AddScoped<ERP.Web.Services.OutsourceService>();
builder.Services.AddScoped<ERP.Web.Services.MaintenanceService>();
builder.Services.AddScoped<ERP.Web.Services.HrService>();
builder.Services.AddScoped<ERP.Web.Services.AlertService>();
builder.Services.AddScoped<ERP.Web.Services.MailService>();
builder.Services.AddScoped<ERP.Web.Services.BackupService>();
builder.Services.AddScoped<ERP.Web.Services.NotificationService>();
builder.Services.AddScoped<ERP.Web.Services.ChannelService>();
builder.Services.AddScoped<ERP.Web.Services.ComplianceService>();
builder.Services.AddScoped<ERP.Web.Services.TalentService>();
builder.Services.AddScoped<ERP.Web.Services.StockPlanningService>();
builder.Services.AddScoped<ERP.Web.Services.StockAvailabilityService>();
builder.Services.AddScoped<ERP.Web.Services.CapacityScheduler>();
builder.Services.AddScoped<ERP.Web.Services.ResourceStateService>();
builder.Services.AddScoped<ERP.Web.Services.AllocationService>();
builder.Services.AddScoped<ERP.Web.Services.ProductivityService>();
builder.Services.AddScoped<ERP.Web.Services.MesEvents>();
builder.Services.AddScoped<ERP.Web.Services.DispatchService>();
builder.Services.AddScoped<ERP.Web.Services.ShopFloorService>();
builder.Services.AddScoped<ERP.Web.Services.DeviceIngestService>();
builder.Services.AddScoped<ERP.Web.Services.LotCodeService>();
builder.Services.AddScoped<ERP.Web.Services.TraceService>();
builder.Services.AddScoped<ERP.Web.Services.PalletService>();
builder.Services.AddScoped<ERP.Web.Services.MaterialFlowService>();
builder.Services.AddScoped<ERP.Web.Services.WasteService>();
builder.Services.AddScoped<ERP.Web.Services.LotHoldService>();
builder.Services.AddScoped<ERP.Web.Services.IpqcService>();
builder.Services.AddScoped<ERP.Web.Services.CcpService>();
builder.Services.AddScoped<ERP.Web.Services.SpcService>();
builder.Services.AddScoped<ERP.Web.Services.SopService>();
builder.Services.AddScoped<ERP.Web.Services.SkillService>();
builder.Services.AddScoped<ERP.Web.Services.RosterService>();
builder.Services.AddScoped<ERP.Web.Services.LaborService>();
builder.Services.AddScoped<ERP.Web.Services.MesMaintenanceService>();
builder.Services.AddScoped<ERP.Web.Services.DocControlService>();
builder.Services.AddScoped<ERP.Web.Services.EbrService>();
builder.Services.AddScoped<ERP.Web.Services.AnalyticsService>();
builder.Services.AddScoped<ERP.Web.Services.AndonService>();
builder.Services.AddScoped<ERP.Web.Services.DashboardService>();
builder.Services.AddScoped<ERP.Web.Services.PostingPreviewService>();
builder.Services.AddScoped<ERP.Web.Services.GlReportsService>();
builder.Services.AddScoped<ERP.Web.Services.ReceivableService>();
builder.Services.AddScoped<ERP.Web.Services.AssetReportService>();
builder.Services.AddScoped<ERP.Web.Services.TreasuryService>();
builder.Services.AddScoped<ERP.Web.Services.InvoiceCenterService>();
builder.Services.AddScoped<ERP.Web.Services.StockCenterService>();
builder.Services.AddScoped<ERP.Web.Services.StockReportTables>();
builder.Services.AddScoped<ERP.Web.Services.PurchaseReportService>();
builder.Services.AddScoped<ERP.Web.Services.SalesReportService>();
builder.Services.AddScoped<ERP.Web.Services.MfgCenterService>();
builder.Services.AddScoped<ERP.Web.Services.MfgReportService>();
builder.Services.AddScoped<ERP.Web.Services.JournalLookupService>();
builder.Services.AddScoped<ERP.Web.Services.IntegrationService>();
builder.Services.AddScoped<ERP.Web.Services.ActualCostService>();
builder.Services.AddScoped<ERP.Web.Services.WorkshopScope>();
builder.Services.AddScoped<ERP.Web.Services.ServiceDesk>();
builder.Services.AddMemoryCache();
builder.Services.AddScoped<ERP.Web.Services.PermissionService>();
builder.Services.AddHttpClient("channels");
builder.Services.AddHttpClient("einvoice");
builder.Services.AddScoped<ERP.Web.Services.ReportScheduleService>();
builder.Services.AddHostedService<ERP.Web.Services.BiBackgroundService>();
builder.Services.AddScoped<ERP.Web.Services.PeriodService>();
builder.Services.AddScoped<ERP.Web.Services.DemandForecastService>();
builder.Services.AddScoped<ERP.Web.Services.FxPositionReport>();
builder.Services.AddScoped<ERP.Web.Services.ContractTermsService>();
builder.Services.AddScoped<ERP.Web.Services.SecurityService>();
builder.Services.AddScoped<ERP.Web.Services.LoginService>();
builder.Services.AddScoped<ERP.Web.Services.ApprovalActionService>();
builder.Services.AddScoped<ERP.Web.Services.MonthEndService>();
builder.Services.AddScoped<ERP.Web.Services.OpeningBalanceService>();
builder.Services.AddScoped<ERP.Web.Services.PackagingService>();
builder.Services.AddScoped<ERP.Web.Services.PackToolService>();
builder.Services.AddScoped<ERP.Web.Services.ComplaintService>();
builder.Services.AddScoped<ERP.Web.Services.ReplenishmentService>();
builder.Services.AddScoped<ERP.Web.Services.ConsignmentService>();
builder.Services.AddScoped<ERP.Web.Services.ExpenseService>();
builder.Services.AddScoped<ERP.Web.Services.RebateService>();
builder.Services.AddScoped<ERP.Web.Services.DebtConfirmService>();
builder.Services.AddScoped<ERP.Web.Services.AbcXyzService>();
builder.Services.AddScoped<ERP.Web.Services.SafetyService>();
builder.Services.AddScoped<ERP.Web.Services.LicenseService>();
builder.Services.AddScoped<ERP.Web.Services.DockService>();
builder.Services.AddScoped<ERP.Web.Services.TripService>();
builder.Services.AddScoped<ERP.Web.Services.PackSampleService>();
builder.Services.AddScoped<ERP.Web.Services.TodayService>();
builder.Services.AddScoped<ERP.Web.Services.CollectionService>();
builder.Services.AddScoped<ERP.Web.Services.CodService>();
builder.Services.AddScoped<ERP.Web.Services.ContractEscalationService>();
builder.Services.AddScoped<ERP.Web.Services.PackagingPriceWatch>();
builder.Services.AddScoped<ERP.Web.Services.ReportService>();
builder.Services.AddScoped<ERP.Web.Services.WordMergeService>();
builder.Services.AddSingleton<ERP.Web.Services.IDocxPdfConverter, ERP.Web.Services.LibreOfficeConverter>();
builder.Services.AddScoped<ERP.Web.Services.PreferenceService>();
builder.Services.AddScoped<ERP.Web.Services.CatalogService>();
builder.Services.AddScoped<ERP.Web.Services.PurchaseReturnService>();
builder.Services.AddScoped<ERP.Web.Services.StandardReportService>();
builder.Services.AddScoped<ERP.Web.Services.SettingsService>();
builder.Services.AddScoped<ERP.Web.Services.WorkflowService>();
builder.Services.AddScoped<ERP.Web.Services.PayrollService>();
builder.Services.AddScoped<ERP.Web.Services.FxService>();
builder.Services.AddScoped<ERP.Web.Services.EInvoiceService>();
builder.Services.AddScoped<ERP.Web.Services.BudgetService>();
builder.Services.AddScoped<ERP.Web.Services.RecurringService>();
builder.Services.AddScoped<ERP.Web.Services.ProjectService>();
builder.Services.AddScoped<ERP.Web.Services.LogisticsService>();
builder.Services.AddScoped<ERP.Web.Services.WarehousePlusService>();
builder.Services.AddScoped<ERP.Web.Services.ConstructionService>();
builder.Services.AddScoped<ERP.Web.Services.DistributionService>();
builder.Services.AddScoped<ERP.Web.Services.RetailService>();
builder.Services.AddScoped<ERP.Web.Services.LogisticsPlusService>();
builder.Services.AddScoped<ERP.Web.Services.LogisticsOpsService>();
builder.Services.AddScoped<ERP.Web.Services.TransportNoticeService>();
builder.Services.AddScoped<ERP.Web.Services.FoodSafetyService>();
builder.Services.AddScoped<ERP.Web.Services.ToolService>();
builder.Services.AddScoped<ERP.Web.Services.OffsetService>();
builder.Services.AddScoped<ERP.Web.Services.BankService>();
builder.Services.AddScoped<ERP.Web.Services.CostingService>();
builder.Services.AddScoped<ERP.Web.Services.TaxService>();
builder.Services.AddScoped<ERP.Web.Services.ConsolidationService>();
builder.Services.AddScoped<ERP.Web.Services.RequisitionService>();
builder.Services.AddScoped<ERP.Web.Services.SupplierService>();
builder.Services.AddScoped<ERP.Web.Services.ThreeWayMatchService>();
builder.Services.AddScoped<ERP.Web.Services.LandedCostService>();
builder.Services.AddScoped<ERP.Web.Services.PricingService>();
builder.Services.AddScoped<ERP.Web.Services.QuoteService>();
builder.Services.AddScoped<ERP.Web.Services.CommissionService>();
builder.Services.AddScoped<ERP.Web.Services.StockReportService>();
builder.Services.AddScoped<ERP.Web.Services.StocktakeService>();
builder.Services.AddScoped<ERP.Web.Services.StandardMappingService>();
builder.Services.AddScoped<ERP.Web.Services.UserNotices>();
builder.Services.AddScoped<ERP.Web.Services.CodeService>();
builder.Services.AddScoped<ERP.Web.Services.DuplicateService>();
builder.Services.AddScoped<ERP.Web.Services.SalesCreditService>();
builder.Services.AddScoped<ERP.Web.Services.QualityService>();
builder.Services.AddScoped<ERP.Web.Services.ReconciliationService>();
// Lời gọi fetch() từ JavaScript gửi token chống giả mạo qua header
builder.Services.AddAntiforgery(o => o.HeaderName = "RequestVerificationToken");
builder.Services.AddScoped<IPasswordHasher<AppUser>, PasswordHasher<AppUser>>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseMiddleware<ERP.Web.Infrastructure.TranslationMiddleware>();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
// Phạm vi chi nhánh + người thao tác cho nhật ký: gán vào DbContext của request
app.Use(async (ctx, next) =>
{
    if (ctx.User.Identity?.IsAuthenticated == true) ERP.Web.Services.BranchScope.Apply(ctx, ctx.RequestServices.GetRequiredService<ERP.Web.Data.ErpDbContext>());
    await next();
});

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

// Tạo database + dữ liệu mẫu ở lần chạy đầu.
// Thử lại nhiều lần vì khi chạy bằng Docker, SQL Server có thể khởi động chậm hơn web app.
if (app.Configuration.GetValue("Database:SeedOnStartup", true))
{
    var retries = app.Configuration.GetValue("Database:StartupRetries", 12);
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            await DbSeeder.SeedAsync(app.Services);
            break;
        }
        catch (Exception ex) when (attempt < retries)
        {
            app.Logger.LogWarning("Chưa kết nối được database (lần {Attempt}/{Max}): {Message}. Thử lại sau 5 giây...",
                attempt, retries, ex.Message);
            await Task.Delay(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex)
        {
            app.Logger.LogError(ex, "Không khởi tạo được database. Kiểm tra ConnectionStrings:ErpConnection");
            throw;
        }
    }
}

app.Run();

public partial class Program { }
