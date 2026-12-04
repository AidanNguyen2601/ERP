using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Khiếu nại chất lượng của khách hàng: tiếp nhận, truy vết lô, xác định nguyên nhân, xử lý và gắn chứng từ giảm trừ</summary>
[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Sales + "," + AppRoles.Production + "," + AppRoles.Quality)]
public class ComplaintsController : ErpControllerBase
{
    private readonly ComplaintService _svc;
    public ComplaintsController(ErpDbContext db, ComplaintService svc) : base(db) { _svc = svc; }
    private bool CanEdit => User.InAny(AppRoles.Admin + "," + AppRoles.Production + "," + AppRoles.Quality + "," + AppRoles.SalesTeam);

    public async Task<IActionResult> Index(string? q, ComplaintStatus? status, int? customerId)
    {
        var qry = Db.QualityComplaints.Include(c => c.Customer).Include(c => c.Item).Include(c => c.ProductionOrder).AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(c => c.Number.Contains(q) || (c.LotNo ?? "").Contains(q) || c.Description.Contains(q) || c.Customer!.Name.Contains(q));
        if (status != null) qry = qry.Where(c => c.Status == status);
        if (customerId != null) qry = qry.Where(c => c.CustomerId == customerId);
        ViewBag.Q = q; ViewBag.Status = status; ViewBag.CustomerId = customerId; ViewBag.CanEdit = CanEdit;
        ViewBag.Customers = await Db.Partners.Where(p => p.IsCustomer).OrderBy(p => p.Name).Select(p => new { p.Id, p.Name }).ToListAsync();
        return View(await qry.OrderByDescending(c => c.Date).ThenByDescending(c => c.Id).Take(500).ToListAsync());
    }

    private async Task FillAsync()
    {
        ViewBag.Customers = await Db.Partners.Where(p => p.IsCustomer).OrderBy(p => p.Name).Select(p => new { p.Id, p.Code, p.Name }).ToListAsync();
        ViewBag.Items = await Db.Items.Where(i => i.IsActive && i.Type == ItemType.FinishedGood).OrderBy(i => i.Code).Select(i => new { i.Id, i.Code, i.Name }).ToListAsync();
    }

    public async Task<IActionResult> Edit(int id = 0)
    {
        if (!CanEdit) return Denied();
        var c = id == 0 ? new QualityComplaint() : await Db.QualityComplaints.FindAsync(id);
        if (c == null) return NotFound();
        await FillAsync(); return View(c);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(QualityComplaint m)
    {
        if (!CanEdit) return Denied();
        try
        {
            if (!ModelState.IsValid) throw new BusinessException(string.Join("; ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).Where(e => !string.IsNullOrEmpty(e))));
            if (m.DefectQty > m.DeliveredQty && m.DeliveredQty > 0) throw new BusinessException("Số lượng lỗi lớn hơn số lượng đã giao.");
            var c = m.Id == 0 ? new QualityComplaint { Number = await _svc.NextNumberAsync(m.Date), CreatedById = Me } : await Db.QualityComplaints.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy khiếu nại.");
            if (c.Status is ComplaintStatus.Closed) throw new BusinessException("Khiếu nại đã đóng, không sửa được.");
            var lotChanged = c.Id == 0 || c.LotNo != m.LotNo?.Trim() || c.ItemId != m.ItemId;
            c.Date = m.Date; c.CustomerId = m.CustomerId; c.ItemId = m.ItemId; c.LotNo = string.IsNullOrWhiteSpace(m.LotNo) ? null : m.LotNo.Trim();
            c.DeliveredQty = m.DeliveredQty; c.DefectQty = m.DefectQty; c.DefectType = m.DefectType; c.Description = m.Description.Trim();
            if (c.Id == 0) Db.QualityComplaints.Add(c);
            await Db.SaveChangesAsync();
            string msg = $"Đã lưu khiếu nại {c.Number}.";
            if (lotChanged)
            {
                var found = await _svc.TraceAsync(c); await Db.SaveChangesAsync();
                msg += c.LotNo == null ? " Chưa nhập số lô nên chưa truy vết được." : found ? $" Đã truy vết về lệnh sản xuất {(await Db.ProductionOrders.Where(p => p.Id == c.ProductionOrderId).Select(p => p.Number).FirstAsync())}." : " Không tìm thấy lô này trong dữ liệu truy xuất.";
            }
            Success(msg);
            return RedirectToAction(nameof(Details), new { id = c.Id });
        }
        catch (BusinessException ex) { Error(ex.Message); await FillAsync(); return View(nameof(Edit), m); }
    }

    public async Task<IActionResult> Details(int id)
    {
        var c = await Db.QualityComplaints.Include(x => x.Customer).Include(x => x.Item).Include(x => x.ProductionOrder).Include(x => x.CreditNote).Include(x => x.Lots).FirstOrDefaultAsync(x => x.Id == id);
        if (c == null) return NotFound();
        ViewBag.CanEdit = CanEdit;
        ViewBag.Notes = await Db.SalesCreditNotes.AsNoTracking().Where(n => n.CustomerId == c.CustomerId && n.Status == DocStatus.Posted).OrderByDescending(n => n.Date).Take(50).ToListAsync();
        ViewBag.SameLot = c.LotNo == null ? new List<QualityComplaint>() : await Db.QualityComplaints.AsNoTracking().Include(x => x.Customer).Where(x => x.LotNo == c.LotNo && x.Id != c.Id).ToListAsync();
        return View(c);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Retrace(int id)
    {
        if (!CanEdit) return Denied();
        var c = await Db.QualityComplaints.FindAsync(id); if (c == null) return NotFound();
        var found = await _svc.TraceAsync(c); await Db.SaveChangesAsync();
        if (found) Success("Đã truy vết lại."); else Error("Không tìm thấy lô trong dữ liệu truy xuất.");
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Investigate(int id, ComplaintCause cause, string? rootCause, string? correctiveAction, ComplaintResolution resolution, decimal lossAmount, int? creditNoteId)
    {
        if (!CanEdit) return Denied();
        var c = await Db.QualityComplaints.FindAsync(id); if (c == null) return NotFound();
        if (c.Status == ComplaintStatus.Closed) { Error("Khiếu nại đã đóng."); return RedirectToAction(nameof(Details), new { id }); }
        c.Cause = cause; c.RootCause = rootCause?.Trim(); c.CorrectiveAction = correctiveAction?.Trim(); c.Resolution = resolution; c.LossAmount = Math.Max(0, lossAmount); c.CreditNoteId = creditNoteId;
        if (c.Status == ComplaintStatus.New) c.Status = ComplaintStatus.Investigating;
        await Db.SaveChangesAsync(); Success("Đã lưu kết quả điều tra."); return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SetStatus(int id, ComplaintStatus status)
    {
        if (!CanEdit) return Denied();
        var c = await Db.QualityComplaints.FindAsync(id); if (c == null) return NotFound();
        try
        {
            if (status is ComplaintStatus.Resolved or ComplaintStatus.Closed) await _svc.ValidateResolvedAsync(c);
            if (status == ComplaintStatus.Rejected && string.IsNullOrWhiteSpace(c.RootCause)) throw new BusinessException("Ghi lý do từ chối vào nguyên nhân gốc trước.");
            if (status == ComplaintStatus.Closed && c.Status != ComplaintStatus.Resolved) throw new BusinessException("Chỉ đóng được khiếu nại đã xử lý.");
            c.Status = status; if (status == ComplaintStatus.Resolved) c.ResolvedAt = DateTime.Now;
            await Db.SaveChangesAsync(); Success($"{c.Number}: {status.GetDisplayName()}.");
        }
        catch (BusinessException ex) { Error(ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }
}
