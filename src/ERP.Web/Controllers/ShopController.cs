using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Màn hình nhập liệu tại xưởng cho công nhân (tablet / màn hình cảm ứng): làm việc được khi mất mạng, tự đồng bộ lại khi có mạng</summary>
[Authorize(Roles = AppRoles.ProductionTeam + "," + AppRoles.Maintenance)]
public class ShopController : ErpControllerBase
{
    private readonly ShopFloorService _shop; private readonly IAntiforgery _af; private readonly WorkshopScope _scope;
    public ShopController(ErpDbContext db, ShopFloorService shop, IAntiforgery af, WorkshopScope scope) : base(db) { _shop = shop; _af = af; _scope = scope; }

    public async Task<IActionResult> Index(int? workCenterId)
    {
        ViewBag.CanEdit = User.InAny(AppRoles.ProductionTeam);
        ViewBag.Centers = await Db.WorkCenters.AsNoTracking().Where(w => w.IsActive && (w.Kind == ResourceKind.Line || w.Kind == ResourceKind.Machine)).OrderBy(w => w.Code).ToListAsync();
        if (await _scope.AllowedCentersAsync() is { } al) ViewBag.Centers = ((List<WorkCenter>)ViewBag.Centers).Where(w => al.Contains(w.Id)).ToList();   // chỉ chuyền thuộc xưởng được phân quyền
        ViewBag.WorkCenterId = workCenterId;
        return View();
    }

    [HttpGet]
    public async Task<IActionResult> State(int workCenterId)
    {
        await _scope.EnsureAsync(workCenterId);
        var s = await _shop.StateAsync(workCenterId);
        string T(string vi) => Lang.T(HttpContext, vi);
        return Json(new
        {
            at = s.At.ToString("HH:mm:ss"),
            center = new { id = s.Center.Id, code = s.Center.Code, name = s.Center.Name },
            state = (int)s.State, stateName = T(s.State.GetDisplayName()), detail = T(s.Detail), since = s.Since?.ToString("dd/MM HH:mm"),
            todayGood = s.TodayGood, todayScrap = s.TodayScrap,
            jobs = s.Jobs.Select(j => new
            {
                id = j.Id, number = j.Number, status = (int)j.Status, statusName = T(j.Status.GetDisplayName()), order = j.ProductionOrder?.Number, item = j.ProductionOrder?.Item?.Name, unit = j.ProductionOrder?.Item?.Unit,
                op = j.Operation == null ? "" : $"{j.Operation.Seq}. {j.Operation.Name}", lot = j.LotNo, shift = j.Shift, plan = j.PlannedQty, good = j.GoodQty, scrap = j.ScrapQty,
                start = j.PlannedStart.ToString("dd/MM HH:mm"), end = j.PlannedEnd.ToString("HH:mm"), late = ProgressCore.IsLate(j, DateTime.Now) != null,
                sop = s.Sops.TryGetValue(j.Id, out var sv) ? new { id = sv.Id, code = sv.Code, title = sv.Title, version = sv.Version, requireAck = sv.RequireAck, acked = sv.Acked, steps = sv.Steps.Select(x => new { text = x.Text, critical = x.Critical }) } : null,
                crew = s.Crew.TryGetValue(j.Id, out var cr) ? cr : new List<string>()
            }),
            reasons = s.Reasons.Select(r => new { id = r.Id, code = r.Code, name = T(r.Name), category = (int)r.Category, categoryName = T(r.Category.GetDisplayName()) }),
            specs = s.Specs.Select(p => new { id = p.Id, parameter = p.Parameter, unit = p.Unit, min = p.MinValue, max = p.MaxValue }),
            scrapReasons = s.ScrapReasons.Select(r => new { id = r.Id, name = T(r.Name), category = T(r.Category.GetDisplayName()) })
        });
    }

    [HttpGet]
    public IActionResult Token() => Json(new { token = _af.GetAndStoreTokens(HttpContext).RequestToken });

    /// <summary>Nhận hàng đợi thao tác đã lưu trên thiết bị. Mỗi thao tác có mã (uid) nên gửi lại nhiều lần cũng không bị ghi trùng.</summary>
    [HttpPost, ValidateAntiForgeryToken, NoTransaction, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> Sync([FromBody] List<ShopAction> actions)
    {
        if (actions == null || actions.Count == 0) return Json(new List<ShopActionResult>());
        if (actions.Count > 500) return BadRequest(new { error = Lang.T(HttpContext, "Gửi tối đa 500 thao tác mỗi lần.") });
        foreach (var wc in actions.Where(a => a.WorkCenterId != null).Select(a => a.WorkCenterId).Distinct()) await _scope.EnsureAsync(wc);
        var jobIds = actions.Where(a => a.JobId != null).Select(a => a.JobId!.Value).Distinct().ToList();
        foreach (var wc in await Db.WorkJobs.Where(j => jobIds.Contains(j.Id)).Select(j => j.WorkCenterId).Distinct().ToListAsync()) await _scope.EnsureAsync(wc);
        var res = await _shop.SyncAsync(actions);
        foreach (var r in res.Where(x => !x.Ok).ToList()) { var i = res.IndexOf(r); res[i] = r with { Message = Lang.T(HttpContext, r.Message) }; }
        return Json(res);
    }
}
