using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using ERP.Web.Services.Reporting;

namespace ERP.Web.Controllers;

/// <summary>Bán hàng: lệnh giao hàng và các báo cáo công nợ phải thu theo mặt hàng, doanh số theo người bán hàng / khách hàng, thực hiện đơn bán hàng</summary>
[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Sales + "," + AppRoles.Warehouse)]
public class SalesCenterController : ErpControllerBase
{
    private readonly SalesReportService _rpt;
    public SalesCenterController(ErpDbContext db, SalesReportService rpt) : base(db) => _rpt = rpt;
    private string Company => HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<ErpSettings>>().Value.CompanyName;

    private IActionResult Show(ReportTable t, bool export)
    {
        t.Nav = "_SalesNav";
        if (!export) return View("~/Views/AssetReports/Table.cshtml", t);
        var sub = new List<string> { Company }; sub.AddRange(t.Sub);
        return File(ReportExport.Xlsx(t.ExportName, t.Title, sub, t.Cols.Select(c => new ReportExport.Col(c.Header, c.Kind)).ToList(), t.Rows, t.Totals),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{t.ExportName}_{DateTime.Now:yyyyMMdd}.xlsx");
    }

    private static AssetQuery Q(DateTime? from, DateTime? to, DateTime? at, string? type, string? groupBy, int? customerId, string? item) =>
        AssetQuery.Create(from ?? new DateTime((to ?? DateTime.Today).Year, (to ?? DateTime.Today).Month, 1), to, null, null, at, null, null, type, groupBy, null, item, null, customerId);

    [Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Sales)]
    public async Task<IActionResult> ReceivableByItem(DateTime? at, int? customerId, string? item, bool export = false) => Show(await _rpt.ReceivableByItemAsync(Q(null, null, at, null, null, customerId, item)), export);
    [Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Sales)]
    public async Task<IActionResult> BySalesperson(DateTime? from, DateTime? to, int? customerId, string? type, string? groupBy, bool export = false) => Show(await _rpt.BySalespersonAsync(Q(from, to, null, type, groupBy, customerId, null)), export);
    [Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Sales)]
    public async Task<IActionResult> ByCustomer(DateTime? from, DateTime? to, int? customerId, string? type, string? groupBy, bool export = false) => Show(await _rpt.ByCustomerAsync(Q(from, to, null, type, groupBy, customerId, null)), export);
    [Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Sales)]
    public async Task<IActionResult> Execution(DateTime? from, DateTime? to, int? customerId, string? type, bool export = false) => Show(await _rpt.ExecutionAsync(Q(from ?? DateTime.Today.AddMonths(-3), to, null, type, null, customerId, null)), export);

    // ------------------------------------------------------------------ lệnh giao hàng
    public async Task<IActionResult> Deliveries(DateTime? from, DateTime? to, int? customerId)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? t.AddMonths(-1)).Date;
        // đơn bán đã xác nhận còn hàng phải giao
        var pend = Db.SalesOrders.AsNoTracking().Include(o => o.Customer).Include(o => o.Warehouse).Include(o => o.Lines).Where(o => o.Status == SoStatus.Confirmed || o.Status == SoStatus.PartiallyDelivered);
        if (customerId != null) pend = pend.Where(o => o.CustomerId == customerId);
        ViewBag.Pending = await pend.OrderBy(o => o.DeliveryDate).Take(100).ToListAsync();
        var docs = Db.InventoryDocs.AsNoTracking().Include(d => d.Warehouse).Include(d => d.Partner).Include(d => d.Lines).Where(d => d.Type == InvDocType.Issue && d.Origin == DocOrigin.Sales && d.Date >= f && d.Date <= t);
        if (customerId != null) docs = docs.Where(d => d.PartnerId == customerId);
        var list = await docs.OrderByDescending(d => d.Date).ThenByDescending(d => d.Id).Take(300).ToListAsync();
        var ids = list.Select(d => d.Id).ToList();
        ViewBag.Shipments = (await Db.Shipments.AsNoTracking().Where(s => ids.Contains(s.InventoryDocId)).ToListAsync()).GroupBy(s => s.InventoryDocId).ToDictionary(g => g.Key, g => g.First());
        ViewBag.From = f; ViewBag.To = t; ViewBag.CustomerId = customerId; ViewBag.Customers = await CustomersAsync(customerId);
        ViewBag.CanDeliver = User.InAny(AppRoles.WarehouseTeam + "," + AppRoles.SalesTeam); ViewBag.CanShip = User.InAny(AppRoles.WarehouseTeam + "," + AppRoles.SalesTeam + "," + AppRoles.Accountant);
        return View(list);
    }
}
