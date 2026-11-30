using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>MES – vật tư tại xưởng: yêu cầu và cấp phát NVL, trả NVL thừa, tự trừ NVL theo sản lượng, hao hụt và phế phẩm</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Warehouse + "," + AppRoles.Quality + "," + AppRoles.Maintenance)]
public class MaterialController : ErpControllerBase
{
    private readonly MaterialFlowService _flow; private readonly WasteService _waste;
    public MaterialController(ErpDbContext db, MaterialFlowService flow, WasteService waste) : base(db) { _flow = flow; _waste = waste; }
    private bool CanRequest => User.InAny(AppRoles.ProductionTeam);
    private bool CanIssue => User.InAny(AppRoles.WarehouseTeam);

    public async Task<IActionResult> Index(MaterialRequestStatus? status, MaterialRequestKind? kind)
    {
        ViewBag.CanRequest = CanRequest; ViewBag.Status = status; ViewBag.Kind = kind;
        var q = Db.MaterialRequests.Include(r => r.ProductionOrder).ThenInclude(p => p!.Item).Include(r => r.WorkCenter).Include(r => r.Lines).AsQueryable();
        if (status != null) q = q.Where(r => r.Status == status);
        if (kind != null) q = q.Where(r => r.Kind == kind);
        ViewBag.Open = await Db.MaterialRequests.CountAsync(r => r.Status == MaterialRequestStatus.Pending || r.Status == MaterialRequestStatus.Approved || r.Status == MaterialRequestStatus.Issued);
        return View(await q.OrderBy(r => r.Status == MaterialRequestStatus.Received || r.Status == MaterialRequestStatus.Rejected || r.Status == MaterialRequestStatus.Cancelled ? 1 : 0)
            .ThenByDescending(r => r.Priority).ThenByDescending(r => r.RequestedAt).Take(300).ToListAsync());
    }

    public async Task<IActionResult> Create(int? orderId, MaterialRequestKind kind = MaterialRequestKind.Issue)
    {
        if (!CanRequest) return Denied();
        var open = new[] { ProductionStatus.Released, ProductionStatus.InProgress };
        var orders = await Db.ProductionOrders.Include(p => p.Item).Where(p => open.Contains(p.Status)).OrderBy(p => p.DueDate).ToListAsync();
        ViewBag.Orders = orders; ViewBag.Kind = kind; ViewBag.OrderId = orderId;
        ViewBag.Centers = new SelectList(await Db.WorkCenters.Where(w => w.IsActive && (w.Kind == ResourceKind.Line || w.Kind == ResourceKind.Machine)).OrderBy(w => w.Code).Select(w => new { w.Id, N = w.Code + " – " + w.Name }).ToListAsync(), "Id", "N");
        if (orderId != null)
        {
            var po = await Db.ProductionOrders.Include(p => p.Item).Include(p => p.Lines).ThenInclude(l => l.Item).FirstOrDefaultAsync(p => p.Id == orderId);
            if (po == null) return NotFound();
            ViewBag.Order = po;
        }
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> Save(int orderId, MaterialRequestKind kind, int? workCenterId, DateTime? neededBy, OrderPriority priority, string? note, int[] itemId, decimal[] qty, string[]? lotNo)
    {
        var lines = itemId.Select((id, i) => new RequestLineInput(id, i < qty.Length ? qty[i] : 0, lotNo != null && i < lotNo.Length ? lotNo[i] : null)).ToList();
        var r = await _flow.CreateAsync(kind, orderId, workCenterId, neededBy, priority, note, lines);
        Success($"Đã lập phiếu {r.Number}.");
        return RedirectToAction(nameof(Details), new { id = r.Id });
    }

    public async Task<IActionResult> Details(int id)
    {
        var r = await Db.MaterialRequests.Include(x => x.ProductionOrder).ThenInclude(p => p!.Item).Include(x => x.WorkCenter).Include(x => x.Lines).ThenInclude(l => l.Item).FirstOrDefaultAsync(x => x.Id == id);
        if (r == null) return NotFound();
        ViewBag.CanRequest = CanRequest; ViewBag.CanIssue = CanIssue; ViewBag.Me = Me;
        ViewBag.IsAdmin = User.IsInRole(AppRoles.Admin);
        var wh = r.ProductionOrder?.MaterialWarehouseId;
        ViewBag.Stock = (await Db.StockLevels.Where(s => s.WarehouseId == wh && r.Lines.Select(l => l.ItemId).Contains(s.ItemId)).ToListAsync()).ToDictionary(s => s.ItemId, s => s.Quantity);
        ViewBag.Lots = await Db.StockLots.Where(l => l.WarehouseId == wh && l.Quantity > 0 && r.Lines.Select(x => x.ItemId).Contains(l.ItemId)).OrderBy(l => l.ExpiryDate ?? DateTime.MaxValue).ThenBy(l => l.ReceivedDate).ToListAsync();
        if (r.InventoryDocId != null) ViewBag.Doc = await Db.InventoryDocs.FindAsync(r.InventoryDocId);
        return View(r);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> Approve(int id) { await _flow.ApproveAsync(id); Success("Đã duyệt phiếu."); return RedirectToAction(nameof(Details), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(int id, string? reason)
    {
        if (!(CanRequest || CanIssue)) return Denied();
        await _flow.RejectAsync(id, reason); Success("Đã từ chối phiếu."); return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> Cancel(int id) { await _flow.CancelAsync(id); Success("Đã hủy phiếu."); return RedirectToAction(nameof(Details), new { id }); }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.WarehouseTeam)]
    public async Task<IActionResult> Issue(int id, int[] lineId, decimal[] qty)
    {
        var map = lineId.Select((l, i) => (l, q: i < qty.Length ? qty[i] : 0)).ToDictionary(x => x.l, x => x.q);
        var doc = await _flow.IssueAsync(id, map);
        Success($"Đã xuất kho {doc.Number}. Xưởng xác nhận khi nhận được hàng.");
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> Receive(int id, int[] lineId, decimal[] qty)
    {
        var map = lineId.Select((l, i) => (l, q: i < qty.Length ? qty[i] : 0)).ToDictionary(x => x.l, x => x.q);
        await _flow.ReceiveAsync(id, map);
        Success("Đã xác nhận nhận vật tư.");
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.WarehouseTeam)]
    public async Task<IActionResult> AcceptReturn(int id) { await _flow.AcceptReturnAsync(id); Success("Kho đã nhận NVL trả về."); return RedirectToAction(nameof(Details), new { id }); }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> Backflush(int orderId, bool on, string? returnUrl)
    {
        var po = await Db.ProductionOrders.FindAsync(orderId) ?? throw new BusinessException("Không tìm thấy lệnh sản xuất.");
        if (po.Status is ProductionStatus.Completed or ProductionStatus.Closed or ProductionStatus.Cancelled) throw new BusinessException("Lệnh đã kết thúc.");
        po.AutoBackflush = on; await Db.SaveChangesAsync();
        Success(on ? "Đã bật tự trừ NVL theo sản lượng cho lệnh." : "Đã tắt tự trừ NVL.");
        return !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToAction(nameof(Index));
    }

    // ------------------------------------------------------------------ hao hụt & phế phẩm
    public async Task<IActionResult> Waste(DateTime? from, DateTime? to, decimal? tolerance)
    {
        var f = from ?? DateTime.Today.AddDays(-30); var t = to ?? DateTime.Today;
        ViewBag.From = f; ViewBag.To = t;
        return View(await _waste.ReportAsync(f, t, tolerance ?? WasteService.DefaultTolerancePct));
    }

    public async Task<IActionResult> ScrapReasons()
    {
        ViewBag.CanEdit = CanRequest;
        return View(await Db.ScrapReasons.OrderBy(r => r.Category).ThenBy(r => r.Code).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> SaveScrapReason(string code, string name, ScrapCategory category)
    {
        code = (code ?? "").Trim().ToUpperInvariant(); name = (name ?? "").Trim();
        if (code.Length == 0 || name.Length == 0) throw new BusinessException("Nhập mã và tên nguyên nhân.");
        if (await Db.ScrapReasons.AnyAsync(r => r.Code == code)) throw new BusinessException("Mã nguyên nhân đã tồn tại.");
        Db.ScrapReasons.Add(new ScrapReason { Code = code, Name = name, Category = category });
        await Db.SaveChangesAsync();
        Success("Đã lưu nguyên nhân phế phẩm.");
        return RedirectToAction(nameof(ScrapReasons));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.ProductionTeam)]
    public async Task<IActionResult> ToggleScrapReason(int id)
    {
        var r = await Db.ScrapReasons.FindAsync(id) ?? throw new BusinessException("Không tìm thấy nguyên nhân.");
        r.IsActive = !r.IsActive; await Db.SaveChangesAsync();
        return RedirectToAction(nameof(ScrapReasons));
    }
}
