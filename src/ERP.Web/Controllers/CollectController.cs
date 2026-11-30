using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>MES – thu thập dữ liệu: thiết bị kết nối, danh mục nguyên nhân dừng, thông số quy trình, nhật ký quét mã</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Maintenance + "," + AppRoles.Quality)]
public class CollectController : ErpControllerBase
{
    private readonly DeviceIngestService _ingest; private readonly ShopFloorService _shop;
    public CollectController(ErpDbContext db, DeviceIngestService ingest, ShopFloorService shop) : base(db) { _ingest = ingest; _shop = shop; }
    private bool CanEdit => User.InAny(AppRoles.ProductionTeam);

    private async Task<SelectList> CentersAsync(int? sel = null) =>
        new(await Db.WorkCenters.Where(w => w.IsActive && (w.Kind == ResourceKind.Line || w.Kind == ResourceKind.Machine)).OrderBy(w => w.Code).Select(w => new { w.Id, N = w.Code + " – " + w.Name }).ToListAsync(), "Id", "N", sel);

    // ------------------------------------------------------------------ thiết bị kết nối
    public async Task<IActionResult> Devices()
    {
        ViewBag.CanEdit = CanEdit; ViewBag.Centers = await CentersAsync();
        return View(await Db.MesDevices.Include(d => d.WorkCenter).OrderBy(d => d.Code).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> SaveDevice(int? id, string code, string name, DeviceKind kind, int? workCenterId, string? protocol, int offlineAfterSeconds, string? note)
    {
        code = (code ?? "").Trim(); name = (name ?? "").Trim();
        if (code.Length == 0 || name.Length == 0) throw new BusinessException("Nhập mã và tên thiết bị.");
        if (offlineAfterSeconds < 10) offlineAfterSeconds = 300;
        if (await Db.MesDevices.AnyAsync(d => d.Code == code && d.Id != (id ?? 0))) throw new BusinessException("Mã thiết bị đã tồn tại.");
        var d = id == null ? new MesDevice() : await Db.MesDevices.FindAsync(id) ?? throw new BusinessException("Không tìm thấy thiết bị.");
        d.Code = code; d.Name = name; d.Kind = kind; d.WorkCenterId = workCenterId; d.Protocol = protocol; d.OfflineAfterSeconds = offlineAfterSeconds; d.Note = note;
        if (id == null) Db.MesDevices.Add(d);
        await Db.SaveChangesAsync();
        Success("Đã lưu thiết bị.");
        return RedirectToAction(nameof(Devices));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> ToggleDevice(int id)
    {
        var d = await Db.MesDevices.FindAsync(id) ?? throw new BusinessException("Không tìm thấy thiết bị.");
        d.IsActive = !d.IsActive; await Db.SaveChangesAsync();
        return RedirectToAction(nameof(Devices));
    }

    /// <summary>Gửi một nhịp kết nối thử để kiểm tra thiết bị hiển thị Trực tuyến</summary>
    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> TestDevice(int id)
    {
        var d = await Db.MesDevices.FindAsync(id) ?? throw new BusinessException("Không tìm thấy thiết bị.");
        var r = await _ingest.IngestAsync(d.Code, new List<DeviceReading> { new("heartbeat", 1, null, DateTime.Now, null, null) });
        Success(r.Accepted > 0 ? "Thiết bị phản hồi: đã ghi nhận nhịp kết nối." : "Không ghi nhận được nhịp kết nối.");
        return RedirectToAction(nameof(Devices));
    }

    // ------------------------------------------------------------------ danh mục nguyên nhân dừng
    public async Task<IActionResult> Reasons()
    {
        ViewBag.CanEdit = CanEdit;
        var from = DateTime.Today.AddDays(-30);
        var logs = await Db.ResourceStatusLogs.Include(l => l.DowntimeReason).Where(l => l.StartedAt >= from && l.State != ResourceState.Waiting).ToListAsync();
        ViewBag.ByReason = logs.GroupBy(l => l.DowntimeReason?.Name ?? l.Reason ?? "(không ghi)").Select(g => new { Name = g.Key, Cat = g.First().DowntimeReason?.Category, Count = g.Count(), Minutes = g.Sum(l => l.Minutes) }).OrderByDescending(x => x.Minutes).Take(12).ToList();
        ViewBag.ByCategory = logs.GroupBy(l => l.DowntimeReason?.Category).Select(g => new { Cat = g.Key, Count = g.Count(), Minutes = g.Sum(l => l.Minutes) }).OrderByDescending(x => x.Minutes).ToList();
        return View(await Db.DowntimeReasons.OrderBy(r => r.SortOrder).ThenBy(r => r.Code).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> SaveReason(int? id, string code, string name, DowntimeCategory category, int sortOrder)
    {
        code = (code ?? "").Trim().ToUpperInvariant(); name = (name ?? "").Trim();
        if (code.Length == 0 || name.Length == 0) throw new BusinessException("Nhập mã và tên nguyên nhân.");
        if (await Db.DowntimeReasons.AnyAsync(r => r.Code == code && r.Id != (id ?? 0))) throw new BusinessException("Mã nguyên nhân đã tồn tại.");
        var r = id == null ? new DowntimeReason() : await Db.DowntimeReasons.FindAsync(id) ?? throw new BusinessException("Không tìm thấy nguyên nhân.");
        r.Code = code; r.Name = name; r.Category = category; r.SortOrder = sortOrder;
        if (id == null) Db.DowntimeReasons.Add(r);
        await Db.SaveChangesAsync();
        Success("Đã lưu nguyên nhân dừng.");
        return RedirectToAction(nameof(Reasons));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> ToggleReason(int id)
    {
        var r = await Db.DowntimeReasons.FindAsync(id) ?? throw new BusinessException("Không tìm thấy nguyên nhân.");
        r.IsActive = !r.IsActive; await Db.SaveChangesAsync();
        return RedirectToAction(nameof(Reasons));
    }

    // ------------------------------------------------------------------ thông số quy trình
    public async Task<IActionResult> Parameters(int? workCenterId, string? parameter, bool oos = false)
    {
        ViewBag.CanEdit = CanEdit; ViewBag.Centers = await CentersAsync(workCenterId); ViewBag.WorkCenterId = workCenterId; ViewBag.Parameter = parameter; ViewBag.Oos = oos;
        ViewBag.Items = new SelectList(await Db.Items.Where(i => i.IsActive && i.Type == ItemType.FinishedGood).OrderBy(i => i.Code).Select(i => new { i.Id, N = i.Code + " – " + i.Name }).ToListAsync(), "Id", "N");
        ViewBag.Boms = new SelectList(await Db.Boms.Where(b => b.IsActive).OrderBy(b => b.Code).Select(b => new { b.Id, N = b.Code + " (phiên bản " + b.VersionNo + ")" }).ToListAsync(), "Id", "N");
        ViewBag.Specs = await Db.ProcessSpecs.Include(s => s.WorkCenter).Include(s => s.Item).OrderBy(s => s.Parameter).ToListAsync();
        var q = Db.ProcessReadings.Include(r => r.WorkCenter).Include(r => r.ProductionOrder).AsQueryable();
        if (workCenterId != null) q = q.Where(r => r.WorkCenterId == workCenterId);
        if (!string.IsNullOrWhiteSpace(parameter)) q = q.Where(r => r.Parameter == parameter);
        if (oos) q = q.Where(r => r.OutOfSpec);
        return View(await q.OrderByDescending(r => r.At).Take(200).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> SaveSpec(string parameter, string? unit, int? workCenterId, int? itemId, decimal? minValue, decimal? maxValue, decimal? target, int? bomId)
    {
        parameter = (parameter ?? "").Trim();
        if (parameter.Length == 0) throw new BusinessException("Nhập tên thông số.");
        if (minValue == null && maxValue == null) throw new BusinessException("Nhập ít nhất một giới hạn.");
        if (minValue != null && maxValue != null && minValue > maxValue) throw new BusinessException("Giới hạn dưới phải nhỏ hơn giới hạn trên.");
        Db.ProcessSpecs.Add(new ProcessSpec { Parameter = parameter, Unit = unit, WorkCenterId = workCenterId, ItemId = itemId, MinValue = minValue, MaxValue = maxValue, Target = target, BomId = bomId });
        await Db.SaveChangesAsync();
        Success("Đã lưu giới hạn thông số.");
        return RedirectToAction(nameof(Parameters));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> DeleteSpec(int id)
    {
        await Db.ProcessSpecs.Where(s => s.Id == id).ExecuteDeleteAsync();
        return RedirectToAction(nameof(Parameters));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> AddReading(int workCenterId, int? jobId, string parameter, decimal value)
    {
        await _shop.RecordParameterAsync(jobId, workCenterId, parameter, value, null, null);
        Success("Đã ghi nhận thông số.");
        return RedirectToAction(nameof(Parameters), new { workCenterId });
    }

    // ------------------------------------------------------------------ nhật ký quét mã
    public async Task<IActionResult> Scans(bool failed = false)
    {
        ViewBag.Failed = failed;
        var q = Db.ScanLogs.Include(s => s.WorkJob).AsQueryable();
        if (failed) q = q.Where(s => !s.Ok);
        return View(await q.OrderByDescending(s => s.At).Take(200).ToListAsync());
    }
}
