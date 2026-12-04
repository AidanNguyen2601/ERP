using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services.Reporting;

namespace ERP.Web.Services;

/// <summary>Báo cáo bán hàng: công nợ phải thu theo mặt hàng, doanh số theo người bán hàng / khách hàng, thực hiện đơn bán hàng</summary>
public class SalesReportService
{
    private readonly ErpDbContext _db;
    public SalesReportService(ErpDbContext db) => _db = db;

    private static string Range(AssetQuery q) => $"Từ ngày {q.From:dd/MM/yyyy} đến ngày {q.To:dd/MM/yyyy}";
    private static string[] Tokens(string? q) => (q ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private async Task<ReportTable> NewAsync(string action, string title, string exportName, AssetQuery q, TFilter filters)
    {
        var t = new ReportTable { Action = action, Title = title, ExportName = exportName, Query = q, Filters = filters, Nav = "_SalesNav" };
        if (filters.HasFlag(TFilter.Customer)) t.Customers = (await _db.Partners.Where(p => p.IsCustomer).OrderBy(p => p.Code).Select(p => new { p.Id, p.Code, p.Name }).ToListAsync()).Select(p => (p.Id.ToString(), $"{p.Code} – {p.Name}")).ToList();
        return t;
    }

    private async Task AddTypeGroupSelectsAsync(ReportTable t, AssetQuery q)
    {
        t.Selects.Add(new FilterSelect("type", "Loại bán hàng", (await _db.SalesTypes.OrderBy(x => x.Code).Select(x => new { x.Id, x.Code, x.Name }).ToListAsync()).Select(x => (x.Id.ToString(), $"{x.Code} – {x.Name}")).ToList(), q.Type, true));
        t.Selects.Add(new FilterSelect("groupBy", "Nhóm bán hàng", (await _db.SalesGroups.OrderBy(x => x.Code).Select(x => new { x.Id, x.Code, x.Name }).ToListAsync()).Select(x => (x.Id.ToString(), $"{x.Code} – {x.Name}")).ToList(), q.GroupBy, true));
    }

    // ------------------------------------------------------------------ công nợ phải thu theo mặt hàng
    public async Task<ReportTable> ReceivableByItemAsync(AssetQuery q)
    {
        var t = await NewAsync("ReceivableByItem", "BÁO CÁO CÔNG NỢ PHẢI THU THEO MẶT HÀNG", "Cong_no_phai_thu_theo_mat_hang", q, TFilter.At | TFilter.Customer | TFilter.ItemSearch);
        t.Sub.Add($"Tại ngày {q.At:dd/MM/yyyy} · số còn phải thu của hóa đơn bán phân bổ theo giá trị từng dòng hàng");
        t.Cols = new() { new("Mã hàng", FieldKind.Text), new("Tên hàng", FieldKind.Text), new("Khách hàng", FieldKind.Text), new("Số HĐ", FieldKind.Number), new("Giá trị hóa đơn", FieldKind.Money), new("Đã thu (phân bổ)", FieldKind.Money), new("Còn phải thu", FieldKind.Money), new("Trong đó quá hạn", FieldKind.Money) };
        var invs = _db.Invoices.AsNoTracking().Include(i => i.Partner).Include(i => i.Lines).ThenInclude(l => l.Item).Where(i => i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.Date <= q.At && i.PaidAmount < i.Total && i.Total > 0 && i.Series != "DK");
        if (q.CustomerId != null) invs = invs.Where(i => i.PartnerId == q.CustomerId);
        var tk = Tokens(q.ItemQuery);
        var parts = new List<(string Code, string Name, string Customer, int InvId, decimal Value, decimal Paid, decimal Open, decimal Overdue)>();
        foreach (var i in await invs.ToListAsync())
        {
            var outstanding = i.Total - i.PaidAmount; var overdue = i.DueDate.Date < q.At.Date;
            foreach (var l in i.Lines)
            {
                var lineTotal = l.Amount + l.VatAmount; var share = lineTotal / i.Total; var open = Math.Round(outstanding * share, 0);
                parts.Add((l.Item?.Code ?? "(dịch vụ / khác)", l.Item?.Name ?? l.Description, i.Partner?.Name ?? "?", i.Id, lineTotal, lineTotal - open, open, overdue ? open : 0));
            }
        }
        decimal tv = 0, tp = 0, to = 0, td = 0;
        foreach (var g in parts.Where(p => tk.Length == 0 || tk.Any(x => p.Code.Contains(x, StringComparison.OrdinalIgnoreCase) || p.Name.Contains(x, StringComparison.OrdinalIgnoreCase))).GroupBy(p => p.Code).OrderBy(g => g.Key))
        {
            t.Add(new object?[] { g.Key, g.First().Name, null, (decimal)g.Select(x => x.InvId).Distinct().Count(), g.Sum(x => x.Value), g.Sum(x => x.Paid), g.Sum(x => x.Open), g.Sum(x => x.Overdue) }, null, "grp");
            foreach (var c in g.GroupBy(x => x.Customer).OrderByDescending(c => c.Sum(x => x.Open)))
                t.Add(new object?[] { null, null, c.Key, (decimal)c.Select(x => x.InvId).Distinct().Count(), c.Sum(x => x.Value), c.Sum(x => x.Paid), c.Sum(x => x.Open), c.Sum(x => x.Overdue) });
            tv += g.Sum(x => x.Value); tp += g.Sum(x => x.Paid); to += g.Sum(x => x.Open); td += g.Sum(x => x.Overdue);
        }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, tv, tp, to, td };
        t.Note = "Công nợ do điều chỉnh số dư, bù trừ hoặc không theo hóa đơn không nằm trong báo cáo này; xem Báo cáo tổng hợp công nợ phải thu.";
        return t;
    }

    // ------------------------------------------------------------------ doanh số theo người bán hàng
    private record InvRow(Invoice Inv, int? SalespersonId, int? SalesTypeId, int? SalesGroupId);

    private async Task<List<InvRow>> InvoicesAsync(AssetQuery q, bool applyFilters = true)
    {
        var invs = await _db.Invoices.AsNoTracking().Include(i => i.Partner).Where(i => i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.Date >= q.From && i.Date <= q.To && i.Series != "DK" && i.Series != AssetService.AssetInvoiceSeries && (q.CustomerId == null || i.PartnerId == q.CustomerId)).ToListAsync();
        var soIds = invs.Where(i => i.SalesOrderId != null).Select(i => i.SalesOrderId!.Value).Distinct().ToList();
        var sos = await _db.SalesOrders.AsNoTracking().Where(o => soIds.Contains(o.Id)).Select(o => new { o.Id, o.SalespersonId, o.SalesTypeId, o.SalesGroupId }).ToDictionaryAsync(o => o.Id);
        var rows = invs.Select(i => { var so = i.SalesOrderId != null ? sos.GetValueOrDefault(i.SalesOrderId.Value) : null; return new InvRow(i, so?.SalespersonId, so?.SalesTypeId, so?.SalesGroupId); }).ToList();
        if (applyFilters && int.TryParse(q.Type, out var ty)) rows = rows.Where(r => r.SalesTypeId == ty).ToList();
        if (applyFilters && int.TryParse(q.GroupBy, out var gr)) rows = rows.Where(r => r.SalesGroupId == gr).ToList();
        return rows;
    }

    public async Task<ReportTable> BySalespersonAsync(AssetQuery q)
    {
        var t = await NewAsync("BySalesperson", "BÁO CÁO DOANH SỐ THEO NGƯỜI BÁN HÀNG", "Doanh_so_theo_nguoi_ban_hang", q, TFilter.Range | TFilter.Customer);
        t.Sub.Add(Range(q)); await AddTypeGroupSelectsAsync(t, q);
        t.Cols = new() { new("Người bán hàng", FieldKind.Text), new("Nhóm bán hàng", FieldKind.Text), new("Số đơn bán", FieldKind.Number), new("Giá trị đơn (chưa thuế)", FieldKind.Money), new("Doanh thu xuất hóa đơn", FieldKind.Money), new("Thuế GTGT", FieldKind.Money), new("Hàng bán trả lại / giảm giá", FieldKind.Money), new("Doanh thu thuần", FieldKind.Money), new("Đã thu", FieldKind.Money), new("Chỉ tiêu", FieldKind.Money), new("% đạt chỉ tiêu", FieldKind.Percent) };
        var rows = await InvoicesAsync(q); var invIds = rows.Select(r => r.Inv.Id).ToList();
        var credits = (await _db.SalesCreditNotes.AsNoTracking().Where(n => n.Status == DocStatus.Posted && invIds.Contains(n.InvoiceId)).Select(n => new { n.InvoiceId, n.Subtotal }).ToListAsync()).GroupBy(n => n.InvoiceId).ToDictionary(g => g.Key, g => g.Sum(n => n.Subtotal));
        var orders = _db.SalesOrders.AsNoTracking().Where(o => o.Date >= q.From && o.Date <= q.To && o.Status != SoStatus.Draft && o.Status != SoStatus.Cancelled && (q.CustomerId == null || o.CustomerId == q.CustomerId));
        if (int.TryParse(q.Type, out var ty)) orders = orders.Where(o => o.SalesTypeId == ty);
        if (int.TryParse(q.GroupBy, out var gr)) orders = orders.Where(o => o.SalesGroupId == gr);
        var ords = await orders.Select(o => new { o.SalespersonId, o.Subtotal, o.SalesGroupId }).ToListAsync();
        var users = await _db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.FullName);
        var groups = await _db.SalesGroups.AsNoTracking().ToDictionaryAsync(g => g.Id, g => g.Name);
        var months = new List<(int Y, int M)>(); for (var d = new DateTime(q.From.Year, q.From.Month, 1); d <= q.To; d = d.AddMonths(1)) months.Add((d.Year, d.Month));
        var targets = (await _db.SalesTargets.AsNoTracking().ToListAsync()).Where(x => months.Contains((x.Year, x.Month))).GroupBy(x => x.UserId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
        var keys = rows.Select(r => r.SalespersonId).Concat(ords.Select(o => o.SalespersonId)).Distinct().ToList();
        decimal tsum = 0, tinv = 0, tvat = 0, tret = 0, tnet = 0, tpaid = 0, ttg = 0; int tcnt = 0;
        foreach (var k in keys.OrderBy(k => k == null).ThenBy(k => k == null ? "" : users.GetValueOrDefault(k.Value)))
        {
            var mine = rows.Where(r => r.SalespersonId == k).ToList(); var my = ords.Where(o => o.SalespersonId == k).ToList();
            var rev = mine.Sum(r => r.Inv.Subtotal); var vat = mine.Sum(r => r.Inv.VatAmount); var ret = mine.Sum(r => credits.GetValueOrDefault(r.Inv.Id)); var paid = mine.Sum(r => r.Inv.Total == 0 ? 0 : Math.Min(r.Inv.PaidAmount, r.Inv.Total) * r.Inv.Subtotal / r.Inv.Total);
            var grp = mine.Select(r => r.SalesGroupId).Concat(my.Select(o => o.SalesGroupId)).Where(g => g != null).Select(g => groups.GetValueOrDefault(g!.Value)).Distinct().ToList();
            var tg = k != null ? targets.GetValueOrDefault(k.Value) : 0;
            tcnt += my.Count; tsum += my.Sum(o => o.Subtotal); tinv += rev; tvat += vat; tret += ret; tnet += rev - ret; tpaid += paid; ttg += tg;
            t.Add(new object?[] { k == null ? "(chưa gán người bán hàng)" : users.GetValueOrDefault(k.Value) ?? "?", string.Join(", ", grp), (decimal)my.Count, my.Sum(o => o.Subtotal), rev, vat, ret, rev - ret, paid, tg == 0 ? null : tg, tg == 0 ? null : Math.Round((rev - ret) * 100 / tg, 1) });
        }
        t.Totals = new object?[] { "Tổng cộng", null, (decimal)tcnt, tsum, tinv, tvat, tret, tnet, tpaid, ttg == 0 ? null : ttg, ttg == 0 ? null : Math.Round(tnet * 100 / ttg, 1) };
        t.Note = "Người bán hàng của hóa đơn lấy theo đơn bán hàng gốc; hóa đơn lập trực tiếp không có người bán hàng. Chỉ tiêu theo tháng khai báo ở Hoa hồng & KPI bán hàng. “Đã thu” tính theo tỷ lệ tiền hàng.";
        return t;
    }

    // ------------------------------------------------------------------ doanh số theo khách hàng
    public async Task<ReportTable> ByCustomerAsync(AssetQuery q)
    {
        var t = await NewAsync("ByCustomer", "BÁO CÁO DOANH SỐ THEO KHÁCH HÀNG", "Doanh_so_theo_khach_hang", q, TFilter.Range | TFilter.Customer);
        t.Sub.Add(Range(q)); await AddTypeGroupSelectsAsync(t, q);
        t.Cols = new() { new("Mã KH", FieldKind.Text), new("Khách hàng", FieldKind.Text), new("Nhóm KH", FieldKind.Text), new("Số đơn bán", FieldKind.Number), new("Số hóa đơn", FieldKind.Number), new("Doanh thu xuất hóa đơn", FieldKind.Money), new("Thuế GTGT", FieldKind.Money), new("Hàng bán trả lại / giảm giá", FieldKind.Money), new("Doanh thu thuần", FieldKind.Money), new("Đã thu", FieldKind.Money), new("Còn phải thu", FieldKind.Money), new("Tỷ trọng (%)", FieldKind.Percent) };
        var rows = await InvoicesAsync(q); var invIds = rows.Select(r => r.Inv.Id).ToList();
        var credits = (await _db.SalesCreditNotes.AsNoTracking().Where(n => n.Status == DocStatus.Posted && invIds.Contains(n.InvoiceId)).Select(n => new { n.InvoiceId, n.Subtotal }).ToListAsync()).GroupBy(n => n.InvoiceId).ToDictionary(g => g.Key, g => g.Sum(n => n.Subtotal));
        var orders = _db.SalesOrders.AsNoTracking().Where(o => o.Date >= q.From && o.Date <= q.To && o.Status != SoStatus.Draft && o.Status != SoStatus.Cancelled && (q.CustomerId == null || o.CustomerId == q.CustomerId));
        if (int.TryParse(q.Type, out var ty)) orders = orders.Where(o => o.SalesTypeId == ty);
        if (int.TryParse(q.GroupBy, out var gr)) orders = orders.Where(o => o.SalesGroupId == gr);
        var ordCount = (await orders.GroupBy(o => o.CustomerId).Select(g => new { Id = g.Key, N = g.Count() }).ToListAsync()).ToDictionary(x => x.Id ?? 0, x => x.N);
        var partners = await _db.Partners.AsNoTracking().Where(p => p.IsCustomer).ToDictionaryAsync(p => p.Id);
        var net = rows.Sum(r => r.Inv.Subtotal - credits.GetValueOrDefault(r.Inv.Id));
        decimal ts = 0, tv = 0, tr = 0, tn = 0, tp = 0, to = 0; int to2 = 0, ti = 0;
        var ids = rows.Select(r => r.Inv.PartnerId ?? 0).Concat(ordCount.Keys).Distinct().ToList();
        foreach (var id in ids.OrderByDescending(id => rows.Where(r => (r.Inv.PartnerId ?? 0) == id).Sum(r => r.Inv.Subtotal)))
        {
            var mine = rows.Where(r => (r.Inv.PartnerId ?? 0) == id).ToList(); var p = partners.GetValueOrDefault(id);
            var rev = mine.Sum(r => r.Inv.Subtotal); var vat = mine.Sum(r => r.Inv.VatAmount); var ret = mine.Sum(r => credits.GetValueOrDefault(r.Inv.Id)); var paid = mine.Sum(r => Math.Min(r.Inv.PaidAmount, r.Inv.Total)); var open = mine.Sum(r => r.Inv.Total - Math.Min(r.Inv.PaidAmount, r.Inv.Total));
            var cnt = ordCount.GetValueOrDefault(id); to2 += cnt; ti += mine.Count; ts += rev; tv += vat; tr += ret; tn += rev - ret; tp += paid; to += open;
            t.Add(new object?[] { p?.Code, p?.Name ?? "(không rõ)", p?.PartnerGroup, (decimal)cnt, (decimal)mine.Count, rev, vat, ret, rev - ret, paid, open, net == 0 ? 0m : Math.Round((rev - ret) * 100 / net, 1) }, id > 0 ? $"/Debts/Statement/{id}?kind=ar" : null);
        }
        t.Totals = new object?[] { "Tổng cộng", null, null, (decimal)to2, (decimal)ti, ts, tv, tr, tn, tp, to, net == 0 ? 0m : 100m };
        return t;
    }

    // ------------------------------------------------------------------ thực hiện đơn bán hàng
    public async Task<ReportTable> ExecutionAsync(AssetQuery q)
    {
        var t = await NewAsync("Execution", "BÁO CÁO THỰC HIỆN ĐƠN BÁN HÀNG", "Thuc_hien_don_ban_hang", q, TFilter.Range | TFilter.Customer);
        t.Sub.Add(Range(q));
        t.Selects.Add(new FilterSelect("type", "Trạng thái", Enum.GetValues<SoStatus>().Select(x => (((int)x).ToString(), x.GetDisplayName())).ToList(), q.Type, true));
        t.Cols = new() { new("Số đơn bán", FieldKind.Text), new("Ngày", FieldKind.Date), new("Khách hàng", FieldKind.Text), new("Giao dự kiến", FieldKind.Date), new("SL đặt", FieldKind.Qty), new("SL đã giao", FieldKind.Qty), new("SL còn phải giao", FieldKind.Qty), new("% đã giao", FieldKind.Percent), new("SL đã xuất hóa đơn", FieldKind.Qty), new("Giá trị đơn (chưa thuế)", FieldKind.Money), new("Giá trị đã giao", FieldKind.Money), new("Trễ giao (ngày)", FieldKind.Number), new("Trạng thái", FieldKind.Text) };
        var sos = _db.SalesOrders.AsNoTracking().Include(o => o.Customer).Include(o => o.Lines).Where(o => o.Date >= q.From && o.Date <= q.To && o.Status != SoStatus.Cancelled);
        if (q.CustomerId != null) sos = sos.Where(o => o.CustomerId == q.CustomerId);
        if (int.TryParse(q.Type, out var st)) sos = sos.Where(o => (int)o.Status == st);
        decimal tq = 0, td = 0, ti = 0, tv = 0, tg = 0;
        foreach (var o in await sos.OrderBy(o => o.Date).ThenBy(o => o.Number).ToListAsync())
        {
            var oq = o.Lines.Sum(l => l.Quantity); var dq = o.Lines.Sum(l => Math.Min(l.DeliveredQty, l.Quantity)); var iq = o.Lines.Sum(l => l.InvoicedQty); var dv = o.Lines.Sum(l => Math.Round(Math.Min(l.DeliveredQty, l.Quantity) * l.UnitPrice * (100 - l.DiscountPct) / 100, 0));
            var open = dq < oq && o.Status is SoStatus.Confirmed or SoStatus.PartiallyDelivered; var late = open && o.DeliveryDate < DateTime.Today ? (decimal)(DateTime.Today - o.DeliveryDate.Date).Days : 0;
            tq += oq; td += dq; ti += iq; tv += o.Subtotal; tg += dv;
            t.Add(new object?[] { o.Number, o.Date, o.Customer?.Name, o.DeliveryDate, oq, dq, Math.Max(0, oq - dq), oq == 0 ? 0m : Math.Round(dq * 100 / oq, 1), iq, o.Subtotal, dv, late, o.Status.GetDisplayName() }, $"/SalesOrders/Details/{o.Id}");
        }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, tq, td, Math.Max(0, tq - td), tq == 0 ? 0m : Math.Round(td * 100 / tq, 1), ti, tv, tg, null, null };
        return t;
    }
}
