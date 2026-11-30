using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>MES – chất lượng: lịch kiểm tra trong quá trình (IPQC), giữ lô và biệt trữ, điểm kiểm soát tới hạn (CCP / HACCP), kiểm soát quá trình bằng thống kê (SPC)</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Quality + "," + AppRoles.Maintenance + "," + AppRoles.Warehouse)]
public class QcMesController : ErpControllerBase
{
    private readonly IpqcService _ipqc; private readonly LotHoldService _holds; private readonly CcpService _ccp; private readonly SpcService _spc;
    public QcMesController(ErpDbContext db, IpqcService ipqc, LotHoldService holds, CcpService ccp, SpcService spc) : base(db) { _ipqc = ipqc; _holds = holds; _ccp = ccp; _spc = spc; }
    private bool CanQc => User.InAny(AppRoles.QcInspectors);
    private bool CanManage => User.InAny(AppRoles.QcManagers);

    // ------------------------------------------------------------------ IPQC
    public async Task<IActionResult> Ipqc()
    {
        ViewBag.CanQc = CanQc;
        ViewBag.PlansWithFreq = await Db.QcPlans.CountAsync(p => p.IsActive && p.Stage == QcStage.InProcess && p.FrequencyMinutes > 0);
        return View(await _ipqc.DueAsync());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.QcInspectors)]
    public async Task<IActionResult> CreateIpqc(int jobId, int planId)
    {
        var i = await _ipqc.CreateAsync(jobId, planId);
        Success($"Đã lập phiếu kiểm {i.Number}. Nhập kết quả đo và kết luận.");
        return RedirectToAction("Edit", "QcInspections", new { id = i.Id });
    }

    // ------------------------------------------------------------------ giữ lô & biệt trữ
    public async Task<IActionResult> Holds(bool all = false)
    {
        ViewBag.CanQc = CanQc; ViewBag.CanManage = CanManage; ViewBag.All = all;
        ViewBag.Items = new SelectList(await Db.Items.Where(i => i.IsActive && i.TrackMode == TrackMode.Lot).OrderBy(i => i.Code).Select(i => new { i.Id, N = i.Code + " – " + i.Name }).ToListAsync(), "Id", "N");
        var q = Db.LotHolds.Include(h => h.Item).AsQueryable();
        if (!all) q = q.Where(h => h.Active);
        return View(await q.OrderByDescending(h => h.HeldAt).Take(300).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.QcInspectors)]
    public async Task<IActionResult> Hold(int? itemId, string lotNo, string reason)
    {
        await _holds.HoldAsync(itemId, lotNo, reason, LotHoldSource.Manual);
        Success($"Đã giữ lô {lotNo.Trim()}: lô không được xuất kho cho tới khi giải phóng.");
        return RedirectToAction(nameof(Holds));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.QcManagers)]
    public async Task<IActionResult> Release(int id, string? note)
    {
        await _holds.ReleaseAsync(id, note);
        Success("Đã giải phóng lô.");
        return RedirectToAction(nameof(Holds));
    }

    // ------------------------------------------------------------------ CCP / HACCP
    public async Task<IActionResult> Ccp()
    {
        ViewBag.CanQc = CanQc; ViewBag.CanManage = CanManage;
        ViewBag.Specs = await Db.ProcessSpecs.Include(s => s.WorkCenter).Include(s => s.Item).Where(s => s.IsCcp).OrderBy(s => s.Parameter).ToListAsync();
        ViewBag.Monitoring = await _ccp.MonitoringAsync();
        ViewBag.Centers = new SelectList(await Db.WorkCenters.Where(w => w.IsActive && (w.Kind == ResourceKind.Line || w.Kind == ResourceKind.Machine)).OrderBy(w => w.Code).Select(w => new { w.Id, N = w.Code + " – " + w.Name }).ToListAsync(), "Id", "N");
        return View(await Db.CcpDeviations.Include(d => d.WorkCenter).Include(d => d.ProductionOrder).OrderByDescending(d => d.Open).ThenByDescending(d => d.OpenedAt).Take(100).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.QcManagers)]
    public async Task<IActionResult> SaveCcp(string parameter, string? unit, int? workCenterId, decimal? minValue, decimal? maxValue, decimal? target, string? hazard, string? correctiveAction, int monitorEveryMinutes)
    {
        parameter = (parameter ?? "").Trim();
        if (parameter.Length == 0) throw new BusinessException("Nhập tên thông số của điểm kiểm soát.");
        if (minValue == null && maxValue == null) throw new BusinessException("Nhập giới hạn tới hạn (dưới và / hoặc trên).");
        if (minValue != null && maxValue != null && minValue > maxValue) throw new BusinessException("Giới hạn dưới phải nhỏ hơn giới hạn trên.");
        if (string.IsNullOrWhiteSpace(hazard)) throw new BusinessException("Ghi mối nguy mà điểm kiểm soát này ngăn ngừa.");
        Db.ProcessSpecs.Add(new ProcessSpec { Parameter = parameter, Unit = unit, WorkCenterId = workCenterId, MinValue = minValue, MaxValue = maxValue, Target = target, IsCcp = true, Hazard = hazard.Trim(), CorrectiveAction = correctiveAction, MonitorEveryMinutes = Math.Max(0, monitorEveryMinutes) });
        await Db.SaveChangesAsync();
        Success("Đã khai báo điểm kiểm soát tới hạn.");
        return RedirectToAction(nameof(Ccp));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.QcManagers)]
    public async Task<IActionResult> CloseCcp(int id, CcpDecision decision, string? action)
    {
        await _ccp.CloseAsync(id, decision, action);
        Success("Đã đóng sai lệch CCP.");
        return RedirectToAction(nameof(Ccp));
    }

    // ------------------------------------------------------------------ SPC
    public async Task<IActionResult> Spc(string? parameter, string source = "process", int? workCenterId = null, DateTime? from = null, DateTime? to = null)
    {
        var f = from ?? DateTime.Today.AddDays(-30); var t = to ?? DateTime.Today;
        ViewBag.Parameters = await _spc.ParametersAsync(); ViewBag.Parameter = parameter; ViewBag.Source = source; ViewBag.WorkCenterId = workCenterId; ViewBag.From = f; ViewBag.To = t;
        ViewBag.Centers = new SelectList(await Db.WorkCenters.Where(w => w.IsActive && (w.Kind == ResourceKind.Line || w.Kind == ResourceKind.Machine)).OrderBy(w => w.Code).Select(w => new { w.Id, N = w.Code + " – " + w.Name }).ToListAsync(), "Id", "N", workCenterId);
        return View(string.IsNullOrWhiteSpace(parameter) ? null : await _spc.AnalyzeAsync(parameter.Trim(), source, workCenterId, f, t));
    }
}
