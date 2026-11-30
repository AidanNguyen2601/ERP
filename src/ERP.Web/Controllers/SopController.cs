using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>MES – hướng dẫn công việc chuẩn (SOP) theo công đoạn, hiển thị cho công nhân tại xưởng</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Quality + "," + AppRoles.Maintenance)]
public class SopController : ErpControllerBase
{
    private readonly SopService _sops;
    public SopController(ErpDbContext db, SopService sops) : base(db) => _sops = sops;
    private bool CanEdit => User.InAny(AppRoles.Admin + "," + AppRoles.Production + "," + AppRoles.Quality);

    public async Task<IActionResult> Index()
    {
        ViewBag.CanEdit = CanEdit;
        return View(await Db.Sops.Include(s => s.Item).Include(s => s.WorkCenter).Include(s => s.Steps).OrderBy(s => s.Code).ThenByDescending(s => s.Version).ToListAsync());
    }

    private async Task FillAsync()
    {
        ViewBag.Items = new SelectList(await Db.Items.Where(i => i.IsActive && (i.Type == ItemType.FinishedGood || i.Type == ItemType.SemiFinished)).OrderBy(i => i.Code).Select(i => new { i.Id, N = i.Code + " – " + i.Name }).ToListAsync(), "Id", "N");
        ViewBag.Centers = new SelectList(await Db.WorkCenters.Where(w => w.IsActive && (w.Kind == ResourceKind.Line || w.Kind == ResourceKind.Machine)).OrderBy(w => w.Code).Select(w => new { w.Id, N = w.Code + " – " + w.Name }).ToListAsync(), "Id", "N");
        ViewBag.Ops = await Db.ProductionOperations.Select(o => o.Name).Concat(Db.BomOperations.Select(o => o.Name)).Distinct().OrderBy(x => x).ToListAsync();
    }

    public async Task<IActionResult> Edit(int? id, int? copyFrom)
    {
        if (!CanEdit) return Denied();
        Sop s;
        if (id != null) s = await Db.Sops.Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == id) ?? throw new BusinessException("Không tìm thấy SOP.");
        else if (copyFrom != null)
        {
            var o = await Db.Sops.Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == copyFrom) ?? throw new BusinessException("Không tìm thấy SOP.");
            var max = await Db.Sops.Where(x => x.Code == o.Code).MaxAsync(x => x.Version);
            s = new Sop { Code = o.Code, Title = o.Title, Version = max + 1, ItemId = o.ItemId, WorkCenterId = o.WorkCenterId, OperationName = o.OperationName, RequireAck = o.RequireAck, EffectiveFrom = DateTime.Today, Steps = o.Steps.Select(t => new SopStep { Seq = t.Seq, Text = t.Text, IsCritical = t.IsCritical }).ToList() };
        }
        else s = new Sop { EffectiveFrom = DateTime.Today };
        ViewBag.Id = id; ViewBag.StepsText = string.Join("\n", s.Steps.OrderBy(t => t.Seq).Select(t => (t.IsCritical ? "!" : "") + t.Text));
        await FillAsync();
        return View(s);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(int? id, Sop model, string stepsText, bool retireOld)
    {
        if (!CanEdit) return Denied();
        var s = await _sops.SaveAsync(id, model, stepsText);
        if (retireOld && id == null)
        {
            foreach (var o in await Db.Sops.Where(x => x.Code == s.Code && x.Id != s.Id && x.IsActive).ToListAsync()) { o.EffectiveTo ??= (s.EffectiveFrom ?? DateTime.Today).AddDays(-1); o.IsActive = o.EffectiveTo >= DateTime.Today; }
            await Db.SaveChangesAsync();
        }
        Success($"Đã lưu SOP {s.Code} phiên bản {s.Version}.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int id)
    {
        if (!CanEdit) return Denied();
        var s = await Db.Sops.FindAsync(id) ?? throw new BusinessException("Không tìm thấy SOP.");
        s.IsActive = !s.IsActive; await Db.SaveChangesAsync();
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Acks() => View(await Db.SopAcks.Include(a => a.Sop).Include(a => a.WorkJob).OrderByDescending(a => a.At).Take(300).ToListAsync());
}
