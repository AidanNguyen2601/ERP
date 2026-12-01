using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Dashboard dạng widget: mỗi người tự thêm / bớt / sắp xếp / đổi kích thước widget, đặt ngưỡng màu, lọc theo xưởng; bố cục lưu theo người dùng, Admin / Giám đốc đặt được bố cục mặc định cho từng vai trò</summary>
[Authorize, NoTransaction]
public class DashboardController : ErpControllerBase
{
    private readonly DashboardService _dash; private readonly WorkshopScope _scope;
    public DashboardController(ErpDbContext db, DashboardService dash, WorkshopScope scope) : base(db) { _dash = dash; _scope = scope; }

    private bool CanShare => User.InAny(AppRoles.Approvers);

    public async Task<IActionResult> Index()
    {
        var layout = await _dash.LoadAsync(User);
        ViewBag.Layout = layout;
        ViewBag.Catalog = DashboardService.Allowed(User).Select(d => new { key = d.Key, title = Lang.T(HttpContext, d.Title), category = Lang.T(HttpContext, d.Category), kind = d.Kind, w = d.DefaultW, opts = d.Opts, url = d.Url }).ToList();
        ViewBag.Presets = DashboardService.Presets.Select(p => new { key = p.Key, name = Lang.T(HttpContext, p.Name) }).ToList();
        var allowed = await _scope.AllowedCentersAsync();
        ViewBag.Workshops = await Db.WorkCenters.AsNoTracking().Where(w => w.IsActive && (w.Kind == ResourceKind.Workshop || w.Kind == ResourceKind.Line) && (allowed == null || allowed.Contains(w.Id)))
            .OrderBy(w => w.Kind).ThenBy(w => w.Code).Select(w => new { id = w.Id, label = (w.Kind == ResourceKind.Workshop ? "" : "· ") + w.Code + " – " + w.Name }).ToListAsync();
        ViewBag.CanShare = CanShare;
        if (CanShare)
        {
            var have = await _dash.RolesWithDefaultAsync();
            ViewBag.Roles = DashboardService.RoleList.Select(r => new { key = r, name = AppRoles.DisplayName(r), hasDefault = have.Contains(r) }).ToList();
        }
        return View();
    }

    private static decimal? Num(string? s) => decimal.TryParse((s ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    [HttpGet]
    public async Task<IActionResult> Widget(string key, int days = 30, int top = 5, string? warn = null, string? bad = null, string dir = "high", int workshop = 0, bool expand = false)
    {
        try
        {
            var cfg = new DashWidget { Key = key, Days = days, Top = top, Warn = Num(warn), Bad = Num(bad), Dir = dir == "low" ? "low" : "high", Workshop = Math.Max(0, workshop) };
            return Json(await _dash.DataAsync(key, cfg, s => Lang.T(HttpContext, s), expand));
        }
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

    /// <summary>Đặt bố cục hiện tại của người dùng làm mặc định cho một vai trò (tùy chọn: áp ngay cho mọi người dùng vai trò đó)</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SetRoleDefault(string role, bool apply = false)
    {
        if (!CanShare) return Forbid();
        try
        {
            var affected = await _dash.SetRoleDefaultAsync(role, await _dash.LoadAsync(User), apply, User);
            await Db.LogAsync("Đặt dashboard mặc định theo vai trò", "Dashboard", AppRoles.DisplayName(role), 0, apply ? $"áp ngay, ghi đè {affected} bố cục cá nhân" : "chỉ áp cho người chưa tự chỉnh");
            return Json(new { ok = true, affected });
        }
        catch (BusinessException ex) { return BadRequest(new { error = ex.Message }); }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ClearRoleDefault(string role)
    {
        if (!CanShare) return Forbid();
        await _dash.ClearRoleDefaultAsync(role);
        await Db.LogAsync("Bỏ dashboard mặc định theo vai trò", "Dashboard", AppRoles.DisplayName(role), 0, "");
        return Json(new { ok = true });
    }
}
