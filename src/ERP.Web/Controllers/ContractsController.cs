using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Hợp đồng mua / bán: theo dõi giá trị, đơn hàng, hóa đơn, công nợ và tuổi nợ theo từng hợp đồng</summary>
[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Accountant + "," + AppRoles.Director + "," + AppRoles.Sales + "," + AppRoles.Purchasing + "," + AppRoles.FinanceView)]
public class ContractsController : ErpControllerBase
{
    private readonly CodeService _codes;
    public ContractsController(ErpDbContext db, CodeService codes) : base(db) => _codes = codes;

    public record Row(Contract Contract, decimal Ordered, decimal Invoiced, decimal Paid, decimal Outstanding, decimal Overdue);

    public async Task<IActionResult> Index(ContractType? type, ContractStatus? status, string? q)
    {
        var list = Db.Contracts.Include(c => c.Partner).AsQueryable();
        if (type != null) list = list.Where(c => c.Type == type);
        if (status != null) list = list.Where(c => c.Status == status);
        if (!string.IsNullOrWhiteSpace(q)) list = list.Where(c => c.Number.Contains(q) || c.Title.Contains(q) || c.Partner!.Name.Contains(q));
        var contracts = await list.OrderByDescending(c => c.SignDate).ToListAsync();
        var ids = contracts.Select(c => c.Id).ToList();
        var invs = await Db.Invoices.Where(i => i.ContractId != null && ids.Contains(i.ContractId.Value) && i.Status == InvoiceStatus.Issued).ToListAsync();
        var so = await Db.SalesOrders.Where(o => o.ContractId != null && ids.Contains(o.ContractId.Value) && o.Status != SoStatus.Cancelled).ToListAsync();
        var po = await Db.PurchaseOrders.Where(o => o.ContractId != null && ids.Contains(o.ContractId.Value) && o.Status != PoStatus.Cancelled).ToListAsync();
        var rows = contracts.Select(c =>
        {
            var ci = invs.Where(i => i.ContractId == c.Id).ToList();
            var ordered = c.Type == ContractType.Sale ? so.Where(o => o.ContractId == c.Id).Sum(o => o.Total) : po.Where(o => o.ContractId == c.Id).Sum(o => o.Total);
            return new Row(c, ordered, ci.Sum(i => i.Total), ci.Sum(i => i.PaidAmount), ci.Sum(i => i.Outstanding), ci.Where(i => i.DueDate < DateTime.Today).Sum(i => i.Outstanding));
        }).ToList();
        ViewBag.Type = type; ViewBag.Status = status; ViewBag.Q = q;
        return View(rows);
    }

    public async Task<IActionResult> Details(int id)
    {
        var c = await Db.Contracts.Include(x => x.Partner).FirstOrDefaultAsync(x => x.Id == id);
        if (c == null) return NotFound();
        ViewBag.Invoices = await Db.Invoices.Where(i => i.ContractId == id && i.Status != InvoiceStatus.Draft).OrderBy(i => i.Date).ToListAsync();
        ViewBag.SalesOrders = c.Type == ContractType.Sale ? await Db.SalesOrders.Where(o => o.ContractId == id).OrderBy(o => o.Date).ToListAsync() : new List<SalesOrder>();
        ViewBag.PurchaseOrders = c.Type == ContractType.Purchase ? await Db.PurchaseOrders.Where(o => o.ContractId == id).OrderBy(o => o.Date).ToListAsync() : new List<PurchaseOrder>();
        var invIds = ((List<Invoice>)ViewBag.Invoices).Select(i => i.Id).ToList();
        ViewBag.Terms = await Db.ContractLines.Include(t => t.Item).Include(t => t.PackQuote).Where(t => t.ContractId == id).OrderBy(t => t.Item!.Code).ToListAsync();
        ViewBag.TermUsed = await HttpContext.RequestServices.GetRequiredService<ContractTermsService>().UsedAsync(id, c.Type == ContractType.Purchase);
        ViewBag.PackQuotes = c.Type == ContractType.Sale ? await Db.PackQuotes.AsNoTracking().Where(q => q.CustomerId == c.PartnerId && q.ItemId != null).OrderByDescending(q => q.Id).ToListAsync() : new List<PackQuote>();
        ViewBag.TermItems = await Db.Items.Where(i => i.IsActive).OrderBy(i => i.Code).Select(i => new { i.Id, i.Code, i.Name }).ToListAsync();
        ViewBag.Milestones = await Db.ContractMilestones.Where(x => x.ContractId == id).OrderBy(x => x.DueDate).ToListAsync();
        ViewBag.Payments = await Db.PaymentAllocations.Include(a => a.CashVoucher).Include(a => a.Invoice).Where(a => invIds.Contains(a.InvoiceId) && a.CashVoucher!.Status == DocStatus.Posted).OrderBy(a => a.CashVoucher!.Date).ToListAsync();
        return View(c);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveTerm(int id, int itemId, decimal unitPrice, decimal maxQty, string? note)
    {
        if (!CanEdit) return Denied();
        if (!await Db.Items.AnyAsync(i => i.Id == itemId)) { Error("Chọn mặt hàng."); return RedirectToAction(nameof(Details), new { id }); }
        if (unitPrice < 0 || maxQty < 0) { Error("Đơn giá và hạn mức không âm."); return RedirectToAction(nameof(Details), new { id }); }
        var t = await Db.ContractLines.FirstOrDefaultAsync(x => x.ContractId == id && x.ItemId == itemId);
        if (t == null) { t = new ContractLine { ContractId = id, ItemId = itemId }; Db.ContractLines.Add(t); }
        t.UnitPrice = unitPrice; t.MaxQty = maxQty; t.Note = note;
        await Db.SaveChangesAsync(); Success("Đã lưu giá khung.");
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> LinkQuote(int contractId, int lineId, int? quoteId)
    {
        if (!CanEdit) return Denied();
        await HttpContext.RequestServices.GetRequiredService<ContractEscalationService>().LinkQuoteAsync(lineId, quoteId);
        Success(quoteId == null ? "Đã bỏ căn cứ giá bao bì." : "Đã gắn báo giá bao bì làm căn cứ trượt giá.");
        return RedirectToAction(nameof(Details), new { id = contractId });
    }

    /// <summary>Đề xuất điều chỉnh giá khung khi giá giấy đổi</summary>
    [Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Sales)]
    public async Task<IActionResult> Escalation(bool all = false)
    {
        var svc = HttpContext.RequestServices.GetRequiredService<ContractEscalationService>();
        ViewBag.All = all; ViewBag.Threshold = await svc.ThresholdAsync(); ViewBag.CanApprove = User.InAny(AppRoles.Approvers);
        ViewBag.History = await Db.ContractPriceChanges.Include(h => h.ContractLine).ThenInclude(l => l!.Contract).Include(h => h.ContractLine).ThenInclude(l => l!.Item).OrderByDescending(h => h.Id).Take(30).ToListAsync();
        return View(await svc.ProposalsAsync(all));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ApplyEscalation(int lineId)
    {
        if (!User.InAny(AppRoles.Approvers)) return Denied();
        var ch = await HttpContext.RequestServices.GetRequiredService<ContractEscalationService>().ApplyAsync(lineId);
        Success($"Đã điều chỉnh giá khung {ch.OldPrice.ToMoney()} → {ch.NewPrice.ToMoney()}. Đơn đã đặt giữ giá cũ.");
        return RedirectToAction(nameof(Escalation));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteTerm(int id, int contractId)
    {
        if (!CanEdit) return Denied();
        var t = await Db.ContractLines.FirstOrDefaultAsync(x => x.Id == id && x.ContractId == contractId);
        if (t != null) { Db.ContractLines.Remove(t); await Db.SaveChangesAsync(); Success("Đã xóa dòng giá khung."); }
        return RedirectToAction(nameof(Details), new { id = contractId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AddMilestone(int id, MilestoneKind kind, string name, DateTime dueDate, decimal amount, string? note)
    {
        if (!CanEdit) return Denied();
        if (string.IsNullOrWhiteSpace(name)) { Error("Nhập tên đợt."); return RedirectToAction(nameof(Details), new { id }); }
        Db.ContractMilestones.Add(new ContractMilestone { ContractId = id, Kind = kind, Name = name.Trim(), DueDate = dueDate.Date, Amount = Math.Max(0, amount), Note = note });
        await Db.SaveChangesAsync();
        Success("Đã thêm đợt hợp đồng.");
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleMilestone(int id, int contractId)
    {
        if (!CanEdit) return Denied();
        var m = await Db.ContractMilestones.FindAsync(id); if (m == null) return NotFound();
        m.Done = !m.Done; m.DoneDate = m.Done ? DateTime.Today : null;
        await Db.SaveChangesAsync();
        return RedirectToAction(nameof(Details), new { id = contractId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteMilestone(int id, int contractId)
    {
        if (!CanEdit) return Denied();
        var m = await Db.ContractMilestones.FindAsync(id);
        if (m != null) { Db.ContractMilestones.Remove(m); await Db.SaveChangesAsync(); }
        return RedirectToAction(nameof(Details), new { id = contractId });
    }

    private bool CanEdit => User.InAny(AppRoles.Admin + "," + AppRoles.Accountant + "," + AppRoles.Director + "," + AppRoles.Sales + "," + AppRoles.Purchasing);

    public async Task<IActionResult> Edit(int? id, ContractType type = ContractType.Sale)
    {
        if (!CanEdit) return Denied();
        var c = id == null ? new Contract { Type = type, Number = await _codes.NextAsync("contract." + type) ?? "" } : await Db.Contracts.FindAsync(id);
        if (c == null) return NotFound();
        ViewBag.Partners = c.Type == ContractType.Sale ? await CustomersAsync(c.PartnerId) : await VendorsAsync(c.PartnerId);
        return View(c);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(Contract m)
    {
        if (!CanEdit) return Denied();
        m.Number = (m.Number ?? "").Trim().ToUpperInvariant();
        if (m.Number == "") m.Number = await _codes.NextAsync("contract." + m.Type) ?? "";
        ModelState.Remove(nameof(m.Number)); ModelState.Remove(nameof(m.Partner));
        if (m.Number == "") ModelState.AddModelError(nameof(m.Number), "Nhập số hợp đồng");
        if (await Db.Contracts.AnyAsync(x => x.Number == m.Number && x.Id != m.Id)) ModelState.AddModelError(nameof(m.Number), "Số hợp đồng đã tồn tại");
        if (m.PartnerId == null) ModelState.AddModelError(nameof(m.PartnerId), "Chọn đối tác");
        if (m.EndDate < m.SignDate) ModelState.AddModelError(nameof(m.EndDate), "Ngày kết thúc phải sau ngày ký");
        if (!ModelState.IsValid)
        {
            ViewBag.Partners = m.Type == ContractType.Sale ? await CustomersAsync(m.PartnerId) : await VendorsAsync(m.PartnerId);
            return View(m);
        }
        if (m.Id == 0) Db.Contracts.Add(m);
        else
        {
            var c = await Db.Contracts.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy hợp đồng.");
            c.Number = m.Number; c.PartnerId = m.PartnerId; c.Title = m.Title; c.SignDate = m.SignDate; c.EndDate = m.EndDate; c.Value = m.Value;
            c.PaymentTermDays = m.PaymentTermDays; c.PaymentTerms = m.PaymentTerms; c.Status = m.Status; c.Note = m.Note;
        }
        await Db.SaveChangesAsync();
        Success($"Đã lưu hợp đồng {m.Number}.");
        return RedirectToAction(nameof(Index), new { type = m.Type });
    }
}
