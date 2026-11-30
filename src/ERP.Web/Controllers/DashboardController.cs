using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Dashboard dạng widget: mỗi người tự thêm / bớt / sắp xếp / đổi kích thước widget, bố cục lưu theo người dùng</summary>
[Authorize, NoTransaction]
public class DashboardController : ErpControllerBase
{
    private readonly DashboardService _dash;
    public DashboardController(ErpDbContext db, DashboardService dash) : base(db) => _dash = dash;

    public async Task<IActionResult> Index()
    {
        var layout = await _dash.LoadAsync(User);
        ViewBag.Layout = layout;
        ViewBag.Catalog = DashboardService.Allowed(User).Select(d => new { key = d.Key, title = Lang.T(HttpContext, d.Title), category = Lang.T(HttpContext, d.Category), kind = d.Kind, w = d.DefaultW, opts = d.Opts, url = d.Url }).ToList();
        ViewBag.Presets = DashboardService.Presets.Select(p => new { key = p.Key, name = Lang.T(HttpContext, p.Name) }).ToList();
        return View();
    }

    [HttpGet]
    public async Task<IActionResult> Widget(string key, int days = 30, int top = 5)
    {
        try { return Json(await _dash.DataAsync(key, new DashWidget { Key = key, Days = days, Top = top }, s => Lang.T(HttpContext, s))); }
        catch (BusinessException ex) { return StatusCode(403, new { error = ex.Message }); }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Save([FromBody] DashLayout layout)
    {
        try { await _dash.SaveAsync(layout, User); return Json(new { ok = true, layout = await _dash.LoadAsync(User) }); }
        catch (BusinessException ex) { return BadRequest(new { error = ex.Message }); }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Preset(string key)
    {
        try { var l = DashboardService.ApplyPreset(key, User); await _dash.SaveAsync(l, User); return Json(new { ok = true, layout = await _dash.LoadAsync(User) }); }
        catch (BusinessException ex) { return BadRequest(new { error = ex.Message }); }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Reset()
    {
        await _dash.ResetAsync();
        return Json(new { ok = true, layout = await _dash.LoadAsync(User) });
    }
}
