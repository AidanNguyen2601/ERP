using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using ERP.Web.Services.Reporting;

namespace ERP.Web.Controllers;

/// <summary>Báo cáo vị thế ngoại tệ</summary>
[Authorize(Roles = AppRoles.FinanceView)]
public class FxPositionController : ErpControllerBase
{
    private readonly FxPositionReport _rpt;
    public FxPositionController(ErpDbContext db, FxPositionReport rpt) : base(db) => _rpt = rpt;

    public async Task<IActionResult> Index(DateTime? at, bool export = false)
    {
        var d = (at ?? DateTime.Today).Date;
        var t = await _rpt.BuildAsync(AssetQuery.Create(new DateTime(d.Year, d.Month, 1), d, null, null, d, null, null, null, null, null, null));
        if (!export) return View("~/Views/AssetReports/Table.cshtml", t);
        var company = HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<ErpSettings>>().Value.CompanyName;
        var sub = new List<string> { company }; sub.AddRange(t.Sub);
        return File(ReportExport.Xlsx(t.ExportName, t.Title, sub, t.Cols.Select(c => new ReportExport.Col(c.Header, c.Kind)).ToList(), t.Rows, t.Totals), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{t.ExportName}_{DateTime.Now:yyyyMMdd}.xlsx");
    }
}
