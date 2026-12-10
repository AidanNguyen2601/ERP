using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record SiteProgress(ServiceProject Project, int BoqLines, decimal ContractValue, decimal Accepted, decimal Invoiced, decimal Retention, decimal BudgetCost, decimal ActualCost, decimal SubCertified)
{
    public decimal Pct => ContractValue == 0 ? 0 : Math.Round(Accepted * 100 / ContractValue, 1);
    /// <summary>Chi phí hoàn thành dự báo = chi phí thực tế ÷ % khối lượng đã nghiệm thu (chưa nghiệm thu thì lấy dự toán)</summary>
    public decimal Forecast => Accepted > 0 && ContractValue > 0 ? Math.Round(ActualCost * ContractValue / Accepted, 0) : BudgetCost;
    public decimal ForecastMargin => ContractValue - Forecast;
    public decimal ForecastMarginPct => ContractValue == 0 ? 0 : Math.Round(ForecastMargin * 100 / ContractValue, 1);
}

public record BoqProgress(BoqItem Item, decimal Accepted, decimal Cost) { public decimal Remaining => Item.Quantity - Accepted; public decimal Pct => Item.Quantity == 0 ? 0 : Math.Round(Accepted * 100 / Item.Quantity, 1); }

/// <summary>Xây dựng: dự toán BoQ, nghiệm thu khối lượng theo đợt kèm giữ lại bảo hành, thầu phụ, chi phí công trình, dự báo lãi lỗ</summary>
public class ConstructionService
{
    private readonly ErpDbContext _db; private readonly InvoiceService _invoices; private readonly CurrentUser _user;
    public ConstructionService(ErpDbContext db, InvoiceService invoices, CurrentUser user) { _db = db; _invoices = invoices; _user = user; }

    // ------------------------------------------------------------------ BoQ
    public async Task<BoqItem> SaveBoqAsync(BoqItem m)
    {
        if (!await _db.ServiceProjects.AnyAsync(p => p.Id == m.ProjectId)) throw new BusinessException("Không tìm thấy công trình.");
        m.Code = (m.Code ?? "").Trim(); m.Name = (m.Name ?? "").Trim();
        if (m.Code.Length == 0 || m.Name.Length == 0) throw new BusinessException("Nhập mã và tên hạng mục.");
        if (m.Quantity <= 0) throw new BusinessException("Khối lượng phải lớn hơn 0.");
        if (m.UnitPrice < 0 || m.CostPrice < 0) throw new BusinessException("Đơn giá không được âm.");
        if (await _db.BoqItems.AnyAsync(b => b.ProjectId == m.ProjectId && b.Code == m.Code && b.Id != m.Id)) throw new BusinessException($"Mã hạng mục {m.Code} đã có trong công trình.");
        if (m.Id == 0) { _db.BoqItems.Add(m); }
        else
        {
            var e = await _db.BoqItems.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy hạng mục.");
            var acc = (await AcceptedAsync(e.ProjectId)).GetValueOrDefault(e.Id);
            if (m.Quantity < acc) throw new BusinessException($"Khối lượng không được nhỏ hơn phần đã nghiệm thu ({acc:0.##}).");
            e.Code = m.Code; e.Name = m.Name; e.Unit = m.Unit; e.Quantity = m.Quantity; e.UnitPrice = m.UnitPrice; e.CostPrice = m.CostPrice; e.IsVariation = m.IsVariation; m = e;
        }
        await _db.SaveChangesAsync(); return m;
    }

    public async Task DeleteBoqAsync(int id)
    {
        if (await _db.SiteAcceptanceLines.AnyAsync(l => l.BoqItemId == id)) throw new BusinessException("Hạng mục đã có nghiệm thu, không xóa được.");
        foreach (var c in await _db.SiteCosts.Where(c => c.BoqItemId == id).ToListAsync()) c.BoqItemId = null;
        var b = await _db.BoqItems.FindAsync(id); if (b != null) _db.BoqItems.Remove(b);
        await _db.SaveChangesAsync();
    }

    /// <summary>Khối lượng đã nghiệm thu theo hạng mục (đợt nháp, đã duyệt và đã lập hóa đơn; không tính đợt đã hủy)</summary>
    public async Task<Dictionary<int, decimal>> AcceptedAsync(int projectId) =>
        await (from l in _db.SiteAcceptanceLines join a in _db.SiteAcceptances on l.SiteAcceptanceId equals a.Id
               where a.ProjectId == projectId && a.Status != AcceptanceStatus.Cancelled group l by l.BoqItemId into g select new { g.Key, Q = g.Sum(x => x.Quantity) })
        .ToDictionaryAsync(x => x.Key, x => x.Q);

    public async Task<List<BoqProgress>> BoqProgressAsync(int projectId)
    {
        var items = await _db.BoqItems.AsNoTracking().Where(b => b.ProjectId == projectId).OrderBy(b => b.IsVariation).ThenBy(b => b.Code).ToListAsync();
        var acc = await AcceptedAsync(projectId);
        var cost = await _db.SiteCosts.Where(c => c.ProjectId == projectId && c.BoqItemId != null).GroupBy(c => c.BoqItemId!.Value).Select(g => new { g.Key, S = g.Sum(x => x.Amount) }).ToDictionaryAsync(x => x.Key, x => x.S);
        return items.Select(i => new BoqProgress(i, acc.GetValueOrDefault(i.Id), cost.GetValueOrDefault(i.Id))).ToList();
    }

    // ------------------------------------------------------------------ nghiệm thu
    public async Task<SiteAcceptance> CreateAcceptanceAsync(int projectId, DateTime date, decimal retentionPct, IDictionary<int, decimal> qtyByBoq, string? note)
    {
        var p = await _db.ServiceProjects.FindAsync(projectId) ?? throw new BusinessException("Không tìm thấy công trình.");
        if (retentionPct is < 0 or > 20) throw new BusinessException("Tỷ lệ giữ lại bảo hành từ 0 đến 20%.");
        var lines = qtyByBoq.Where(x => x.Value != 0).ToList();
        if (lines.Count == 0) throw new BusinessException("Nhập khối lượng nghiệm thu cho ít nhất một hạng mục.");
        var boq = await _db.BoqItems.Where(b => b.ProjectId == projectId).ToDictionaryAsync(b => b.Id);
        var acc = await AcceptedAsync(projectId);
        var a = new SiteAcceptance { ProjectId = projectId, Date = date.Date, RetentionPct = retentionPct, Note = note, CreatedBy = _user.Name, BranchId = p.BranchId };
        foreach (var (id, q) in lines)
        {
            if (!boq.TryGetValue(id, out var b)) throw new BusinessException("Hạng mục không thuộc công trình.");
            if (q <= 0) throw new BusinessException($"Khối lượng nghiệm thu của {b.Code} phải lớn hơn 0.");
            var left = b.Quantity - acc.GetValueOrDefault(id);
            if (q > left) throw new BusinessException($"{b.Code}: chỉ còn {left:0.##} {b.Unit} chưa nghiệm thu (khối lượng hợp đồng {b.Quantity:0.##}). Cần thêm khối lượng thì bổ sung hạng mục phát sinh vào BoQ.");
            a.Lines.Add(new SiteAcceptanceLine { BoqItemId = id, Quantity = q, UnitPrice = b.UnitPrice });
        }
        a.PeriodNo = (await _db.SiteAcceptances.Where(x => x.ProjectId == projectId && x.Status != AcceptanceStatus.Cancelled).MaxAsync(x => (int?)x.PeriodNo) ?? 0) + 1;
        a.Number = await DocNumbers.NextAsync(_db.SiteAcceptances.Select(x => x.Number), "NT", date);
        _db.SiteAcceptances.Add(a); await _db.SaveChangesAsync(); return a;
    }

    public async Task ApproveAsync(int id)
    {
        var a = await _db.SiteAcceptances.FindAsync(id) ?? throw new BusinessException("Không tìm thấy biên bản nghiệm thu.");
        if (a.Status != AcceptanceStatus.Draft) throw new BusinessException("Chỉ duyệt được biên bản nháp.");
        a.Status = AcceptanceStatus.Approved; await _db.SaveChangesAsync();
    }

    public async Task CancelAsync(int id)
    {
        var a = await _db.SiteAcceptances.FindAsync(id) ?? throw new BusinessException("Không tìm thấy biên bản nghiệm thu.");
        if (a.Status == AcceptanceStatus.Invoiced) throw new BusinessException("Biên bản đã lập hóa đơn: hủy hoặc xóa hóa đơn trước.");
        if (a.Status == AcceptanceStatus.Cancelled) throw new BusinessException("Biên bản đã hủy.");
        a.Status = AcceptanceStatus.Cancelled; await _db.SaveChangesAsync();
    }

    private async Task<string> SeriesAsync() =>
        (await _db.InvoiceSeriesDecls.Where(s => s.Status == SeriesStatus.Active && s.ValidFrom <= DateTime.Today).OrderByDescending(s => s.IsDefault).ThenByDescending(s => s.ValidFrom).Select(s => s.Series).FirstOrDefaultAsync()) ?? "C26TAA";

    /// <summary>Lập hóa đơn nháp cho chủ đầu tư theo giá trị nghiệm thu của đợt (đủ giá trị; tiền giữ lại chỉ là phần chưa thu)</summary>
    public async Task<Invoice> InvoiceAsync(int id, DateTime date)
    {
        var a = await _db.SiteAcceptances.Include(x => x.Lines).ThenInclude(l => l.BoqItem).Include(x => x.Project).ThenInclude(p => p!.Customer).FirstOrDefaultAsync(x => x.Id == id) ?? throw new BusinessException("Không tìm thấy biên bản nghiệm thu.");
        if (a.Status != AcceptanceStatus.Approved) throw new BusinessException("Chỉ lập hóa đơn cho biên bản đã duyệt, chưa lập hóa đơn.");
        var p = a.Project!;
        var inv = new Invoice
        {
            Direction = InvoiceDirection.Sales, Number = await _invoices.NextNumberAsync(InvoiceDirection.Sales, date), Date = date, DueDate = date.AddDays(p.Customer?.PaymentTermDays ?? 30),
            PartnerId = p.CustomerId, BranchId = p.BranchId, Series = await SeriesAsync(), CreatedById = _user.Id,
            Note = $"Nghiệm thu đợt {a.PeriodNo} {a.Number} – {p.Code} {p.Name}" + (a.RetentionPct > 0 ? $" (giữ lại bảo hành {a.RetentionPct:0.##}% = {a.Retention:N0})" : "")
        };
        foreach (var l in a.Lines.OrderBy(l => l.BoqItem!.Code))
            inv.Lines.Add(new InvoiceLine { Description = $"{l.BoqItem!.Code} {l.BoqItem.Name} – đợt {a.PeriodNo}", Unit = l.BoqItem.Unit, Quantity = l.Quantity, UnitPrice = l.UnitPrice, VatRate = p.VatRate });
        InvoiceService.Recalc(inv); _db.Invoices.Add(inv); await _db.SaveChangesAsync();
        a.Status = AcceptanceStatus.Invoiced; a.InvoiceId = inv.Id; await _db.SaveChangesAsync();
        return inv;
    }

    /// <summary>Hóa đơn bị xóa nháp / hủy: biên bản nghiệm thu quay về đã duyệt để lập lại</summary>
    public static async Task ReleaseInvoiceAsync(ErpDbContext db, int invoiceId)
    {
        foreach (var a in await db.SiteAcceptances.Where(x => x.InvoiceId == invoiceId).ToListAsync()) { a.Status = AcceptanceStatus.Approved; a.InvoiceId = null; }
        await db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ tiền giữ lại bảo hành
    public async Task<decimal> RetentionHeldAsync(int projectId)
    {
        var accs = await _db.SiteAcceptances.Include(a => a.Lines).Where(a => a.ProjectId == projectId && a.Status == AcceptanceStatus.Invoiced).ToListAsync();
        var released = await _db.RetentionReleases.Where(r => r.ProjectId == projectId).SumAsync(r => (decimal?)r.Amount) ?? 0;
        return accs.Sum(a => a.Retention) - released;
    }

    public async Task ReleaseRetentionAsync(int projectId, DateTime date, decimal amount, string? note)
    {
        if (amount <= 0) throw new BusinessException("Nhập số tiền hoàn trả lớn hơn 0.");
        var held = await RetentionHeldAsync(projectId);
        if (amount > held) throw new BusinessException($"Tiền giữ lại bảo hành hiện chỉ còn {held:N0}.");
        _db.RetentionReleases.Add(new RetentionRelease { ProjectId = projectId, Date = date.Date, Amount = amount, Note = note }); await _db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ thầu phụ
    public async Task<Subcontract> SaveSubcontractAsync(Subcontract m)
    {
        if (!await _db.ServiceProjects.AnyAsync(p => p.Id == m.ProjectId)) throw new BusinessException("Không tìm thấy công trình.");
        if (!await _db.Partners.AnyAsync(p => p.Id == m.VendorId && p.IsVendor)) throw new BusinessException("Chọn nhà thầu phụ (đối tác là nhà cung cấp).");
        if (m.Value <= 0) throw new BusinessException("Giá trị hợp đồng thầu phụ phải lớn hơn 0.");
        if (m.RetentionPct is < 0 or > 20) throw new BusinessException("Tỷ lệ giữ lại từ 0 đến 20%.");
        if (string.IsNullOrWhiteSpace(m.Scope)) throw new BusinessException("Nhập phạm vi công việc.");
        if (m.Id == 0)
        {
            m.Number = await DocNumbers.NextAsync(_db.Subcontracts.Select(x => x.Number), "TP", DateTime.Today);
            _db.Subcontracts.Add(m);
        }
        else
        {
            var e = await _db.Subcontracts.Include(x => x.Payments).FirstOrDefaultAsync(x => x.Id == m.Id) ?? throw new BusinessException("Không tìm thấy hợp đồng thầu phụ.");
            if (m.Value < e.Certified) throw new BusinessException("Giá trị hợp đồng không được nhỏ hơn phần đã xác nhận khối lượng.");
            e.Scope = m.Scope; e.Value = m.Value; e.Status = m.Status; e.Note = m.Note; e.VendorId = m.VendorId; m = e;
        }
        await _db.SaveChangesAsync(); return m;
    }

    public async Task AddSubPaymentAsync(int subId, DateTime date, string description, decimal certified)
    {
        var s = await _db.Subcontracts.Include(x => x.Payments).FirstOrDefaultAsync(x => x.Id == subId) ?? throw new BusinessException("Không tìm thấy hợp đồng thầu phụ.");
        if (certified <= 0) throw new BusinessException("Nhập giá trị khối lượng xác nhận lớn hơn 0.");
        if (certified > s.Value - s.Certified) throw new BusinessException($"Vượt giá trị hợp đồng: chỉ còn {s.Value - s.Certified:N0} chưa xác nhận.");
        s.Payments.Add(new SubcontractPayment { Date = date.Date, Description = string.IsNullOrWhiteSpace(description) ? "Xác nhận khối lượng" : description.Trim(), Certified = certified, Retention = Math.Round(certified * s.RetentionPct / 100m, 0) });
        await _db.SaveChangesAsync();
    }

    public async Task PaySubAsync(int paymentId, DateTime date, decimal amount)
    {
        var p = await _db.SubcontractPayments.FindAsync(paymentId) ?? throw new BusinessException("Không tìm thấy đợt thanh toán.");
        if (amount <= 0) throw new BusinessException("Nhập số tiền thanh toán lớn hơn 0.");
        if (p.Paid + amount > p.Certified - p.Retention) throw new BusinessException($"Chỉ còn phải trả {p.Certified - p.Retention - p.Paid:N0} cho đợt này (sau khi trừ tiền giữ lại).");
        p.Paid += amount; p.PaidDate = date.Date; await _db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ chi phí công trình
    public async Task AddCostAsync(SiteCost c)
    {
        if (!await _db.ServiceProjects.AnyAsync(p => p.Id == c.ProjectId)) throw new BusinessException("Không tìm thấy công trình.");
        if (c.Amount <= 0) throw new BusinessException("Nhập số tiền lớn hơn 0.");
        if (string.IsNullOrWhiteSpace(c.Description)) throw new BusinessException("Nhập nội dung chi phí.");
        if (c.BoqItemId != null && !await _db.BoqItems.AnyAsync(b => b.Id == c.BoqItemId && b.ProjectId == c.ProjectId)) throw new BusinessException("Hạng mục không thuộc công trình.");
        c.CreatedBy = _user.Name; _db.SiteCosts.Add(c); await _db.SaveChangesAsync();
    }

    public async Task DeleteCostAsync(int id) { var c = await _db.SiteCosts.FindAsync(id); if (c != null) { _db.SiteCosts.Remove(c); await _db.SaveChangesAsync(); } }

    // ------------------------------------------------------------------ báo cáo
    public async Task<List<SiteProgress>> ProgressAsync(int? projectId = null)
    {
        var projects = await _db.ServiceProjects.AsNoTracking().Include(p => p.Customer).Where(p => projectId == null || p.Id == projectId).OrderBy(p => p.Code).ToListAsync();
        var boq = await _db.BoqItems.AsNoTracking().ToListAsync();
        var lines = await (from l in _db.SiteAcceptanceLines.AsNoTracking() join a in _db.SiteAcceptances.AsNoTracking() on l.SiteAcceptanceId equals a.Id
                           where a.Status != AcceptanceStatus.Cancelled && a.Status != AcceptanceStatus.Draft select new { a.ProjectId, a.Status, l.Quantity, l.UnitPrice }).ToListAsync();
        var costs = await _db.SiteCosts.AsNoTracking().GroupBy(c => c.ProjectId).Select(g => new { g.Key, S = g.Sum(x => x.Amount) }).ToDictionaryAsync(x => x.Key, x => x.S);
        var subs = await _db.SubcontractPayments.AsNoTracking().GroupBy(p => p.Subcontract!.ProjectId).Select(g => new { g.Key, S = g.Sum(x => x.Certified) }).ToDictionaryAsync(x => x.Key, x => x.S);
        var res = new List<SiteProgress>();
        foreach (var p in projects)
        {
            var b = boq.Where(x => x.ProjectId == p.Id).ToList(); if (b.Count == 0 && projectId == null) continue;
            var ls = lines.Where(x => x.ProjectId == p.Id).ToList();
            var accepted = ls.Sum(x => Math.Round(x.Quantity * x.UnitPrice, 0)); var invoiced = ls.Where(x => x.Status == AcceptanceStatus.Invoiced).Sum(x => Math.Round(x.Quantity * x.UnitPrice, 0));
            var sub = subs.GetValueOrDefault(p.Id);
            res.Add(new SiteProgress(p, b.Count, b.Sum(x => x.Value), accepted, invoiced, await RetentionHeldAsync(p.Id), b.Sum(x => x.BudgetCost), costs.GetValueOrDefault(p.Id) + sub, sub));
        }
        return res;
    }
}
