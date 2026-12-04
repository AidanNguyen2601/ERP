using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services.Reporting;

namespace ERP.Web.Services;

/// <summary>Bảng giá mua: tra giá đã thỏa thuận với nhà cung cấp theo mặt hàng, số lượng và ngày</summary>
public static class PurchasePricing
{
    /// <summary>Giá mua tốt nhất áp dụng: ưu tiên bảng giá của đúng nhà cung cấp, bậc số lượng cao nhất đạt được, rồi giá thấp nhất</summary>
    public static async Task<decimal?> BestAsync(ErpDbContext db, int? vendorId, int itemId, decimal qty, DateTime date)
    {
        var lines = await db.PurchasePriceLines.AsNoTracking().Include(l => l.PurchasePriceList)
            .Where(l => l.ItemId == itemId && l.MinQty <= qty && l.PurchasePriceList!.IsActive && l.PurchasePriceList.ValidFrom <= date && (l.PurchasePriceList.ValidTo == null || l.PurchasePriceList.ValidTo >= date)
                && (l.PurchasePriceList.VendorId == null || l.PurchasePriceList.VendorId == vendorId)).ToListAsync();
        return lines.OrderByDescending(l => vendorId != null && l.PurchasePriceList!.VendorId == vendorId).ThenByDescending(l => l.MinQty).ThenBy(l => l.Price).Select(l => (decimal?)l.Price).FirstOrDefault();
    }
}

/// <summary>Các báo cáo mua hàng: yêu cầu mua hàng, nhật ký mua hàng, nhập hàng về kho, thực hiện đơn mua, chi tiết phải trả, sổ chi tiết, mua theo mặt hàng – nhà cung cấp, thống kê giao dịch, lịch sử giá</summary>
public class PurchaseReportService
{
    private readonly ErpDbContext _db; private readonly SettingsService _set;
    public PurchaseReportService(ErpDbContext db, SettingsService set) { _db = db; _set = set; }

    private static string[] Tokens(string? q) => (q ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private static bool Match(string[] t, string? code, string? name) => t.Length == 0 || t.Any(x => (code ?? "").Contains(x, StringComparison.OrdinalIgnoreCase) || (name ?? "").Contains(x, StringComparison.OrdinalIgnoreCase));

    private async Task<ReportTable> NewAsync(string action, string title, string exportName, AssetQuery q, TFilter filters)
    {
        var t = new ReportTable { Action = action, Title = title, ExportName = exportName, Query = q, Filters = filters, Nav = "_PurchNav" };
        if (filters.HasFlag(TFilter.Warehouse)) t.Warehouses = (await _db.Warehouses.OrderBy(w => w.Code).Select(w => new { w.Id, w.Code, w.Name }).ToListAsync()).Select(w => (w.Id.ToString(), $"{w.Code} – {w.Name}")).ToList();
        if (filters.HasFlag(TFilter.Vendor)) t.Vendors = (await _db.Partners.Where(p => p.IsVendor).OrderBy(p => p.Code).Select(p => new { p.Id, p.Code, p.Name }).ToListAsync()).Select(p => (p.Id.ToString(), $"{p.Code} – {p.Name}")).ToList();
        if (filters.HasFlag(TFilter.Department)) t.Departments = await _db.PurchaseRequisitions.Where(r => r.Department != null && r.Department != "").Select(r => r.Department!).Distinct().OrderBy(x => x).ToListAsync();
        return t;
    }

    private static string Range(AssetQuery q) => $"Từ ngày {q.From:dd/MM/yyyy} đến ngày {q.To:dd/MM/yyyy}";

    // ------------------------------------------------------------------ báo cáo yêu cầu mua hàng
    public async Task<ReportTable> RequisitionsAsync(AssetQuery q)
    {
        var t = await NewAsync("Requisitions", "BÁO CÁO YÊU CẦU MUA HÀNG", "Bao_cao_yeu_cau_mua_hang", q, TFilter.Range | TFilter.Department | TFilter.ItemSearch);
        t.Sub.Add(Range(q));
        t.Selects.Add(new FilterSelect("type", "Trạng thái", Enum.GetValues<RequestStatus>().Select(x => (((int)x).ToString(), x.GetDisplayName())).ToList(), q.Type, true));
        t.Cols = new() { new("Số đề nghị", FieldKind.Text), new("Ngày", FieldKind.Date), new("Cần trước", FieldKind.Date), new("Bộ phận", FieldKind.Text), new("Người đề nghị", FieldKind.Text), new("Trạng thái", FieldKind.Text), new("Mã hàng", FieldKind.Text), new("Tên hàng", FieldKind.Text), new("ĐVT", FieldKind.Text),
            new("SL đề nghị", FieldKind.Qty), new("SL đã đặt", FieldKind.Qty), new("SL còn lại", FieldKind.Qty), new("Đơn giá dự kiến", FieldKind.Money), new("Thành tiền dự kiến", FieldKind.Money) };
        var prs = _db.PurchaseRequisitions.AsNoTracking().Include(r => r.Requester).Include(r => r.Lines).ThenInclude(l => l.Item).Where(r => r.Date >= q.From && r.Date <= q.To);
        if (q.Department != null) prs = prs.Where(r => r.Department == q.Department);
        if (int.TryParse(q.Type, out var st)) prs = prs.Where(r => (int)r.Status == st);
        var tk = Tokens(q.ItemQuery); decimal tq = 0, to = 0, ta = 0;
        foreach (var r in await prs.OrderBy(r => r.Date).ThenBy(r => r.Number).ToListAsync())
            foreach (var l in r.Lines.Where(l => Match(tk, l.Item?.Code, l.Item?.Name)))
            { var amt = l.Quantity * l.EstimatedPrice; tq += l.Quantity; to += l.OrderedQty; ta += amt; t.Add(new object?[] { r.Number, r.Date, r.RequiredDate, r.Department, r.Requester?.FullName, r.Status.GetDisplayName(), l.Item?.Code, l.Item?.Name, l.Item?.Unit, l.Quantity, l.OrderedQty, Math.Max(0, l.Quantity - l.OrderedQty), l.EstimatedPrice, amt }, $"/Requisitions/Details/{r.Id}"); }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, null, null, null, null, null, tq, to, Math.Max(0, tq - to), null, ta };
        return t;
    }

    // ------------------------------------------------------------------ nhật ký mua hàng
    public async Task<ReportTable> JournalAsync(AssetQuery q)
    {
        var t = await NewAsync("Journal", "NHẬT KÝ MUA HÀNG", "Nhat_ky_mua_hang", q, TFilter.Range | TFilter.Vendor);
        t.Sub.Add(Range(q));
        t.Cols = new() { new("Ngày ghi sổ", FieldKind.Date), new("Số chứng từ", FieldKind.Text), new("Ký hiệu", FieldKind.Text), new("Số hóa đơn", FieldKind.Text), new("Nhà cung cấp", FieldKind.Text), new("MST", FieldKind.Text), new("Diễn giải", FieldKind.Text), new("Tiền hàng", FieldKind.Money), new("Thuế GTGT", FieldKind.Money), new("Phải trả NCC (331)", FieldKind.Money), new("Đã thanh toán", FieldKind.Money), new("Còn nợ", FieldKind.Money) };
        var invs = _db.Invoices.AsNoTracking().Include(i => i.Partner).Where(i => i.Direction == InvoiceDirection.Purchase && i.Status == InvoiceStatus.Issued && i.Date >= q.From && i.Date <= q.To && i.Series != AssetService.AssetInvoiceSeries);
        if (q.VendorId != null) invs = invs.Where(i => i.PartnerId == q.VendorId);
        decimal ts = 0, tv = 0, tt = 0, tp = 0;
        foreach (var i in await invs.OrderBy(i => i.Date).ThenBy(i => i.Number).ToListAsync())
        { ts += i.Subtotal; tv += i.VatAmount; tt += i.Total; tp += i.PaidAmount; t.Add(new object?[] { i.Date, i.Number, i.Series, i.InvoiceNo, i.Partner?.Name, i.Partner?.TaxCode, i.Note ?? "Mua hàng hóa, dịch vụ", i.Subtotal, i.VatAmount, i.Total, i.PaidAmount, i.Total - i.PaidAmount }, $"/Invoices/Details/{i.Id}"); }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, null, null, null, ts, tv, tt, tp, tt - tp };
        return t;
    }

    // ------------------------------------------------------------------ nhập hàng về kho
    public async Task<ReportTable> ReceiptsAsync(AssetQuery q)
    {
        var t = await NewAsync("Receipts", "BÁO CÁO NHẬP HÀNG VỀ KHO", "Bao_cao_nhap_hang_ve_kho", q, TFilter.Range | TFilter.Warehouse | TFilter.Vendor | TFilter.ItemSearch);
        t.Sub.Add(Range(q));
        t.Cols = new() { new("Số phiếu nhập", FieldKind.Text), new("Ngày", FieldKind.Date), new("Đơn mua", FieldKind.Text), new("Nhà cung cấp", FieldKind.Text), new("Kho", FieldKind.Text), new("Mã hàng", FieldKind.Text), new("Tên hàng", FieldKind.Text), new("ĐVT", FieldKind.Text), new("Số lô", FieldKind.Text), new("Số lượng", FieldKind.Qty), new("Đơn giá", FieldKind.Money), new("Thành tiền", FieldKind.Money) };
        var docs = _db.InventoryDocs.AsNoTracking().Include(d => d.Warehouse).Include(d => d.Partner).Include(d => d.Lines).ThenInclude(l => l.Item).Where(d => d.Type == InvDocType.Receipt && d.Origin == DocOrigin.Purchase && d.Status == DocStatus.Posted && d.Date >= q.From && d.Date <= q.To);
        if (q.WarehouseId != null) docs = docs.Where(d => d.WarehouseId == q.WarehouseId);
        if (q.VendorId != null) docs = docs.Where(d => d.PartnerId == q.VendorId);
        var tk = Tokens(q.ItemQuery); decimal tq = 0, ta = 0;
        foreach (var d in await docs.OrderBy(d => d.Date).ThenBy(d => d.Number).ToListAsync())
            foreach (var l in d.Lines.Where(l => Match(tk, l.Item?.Code, l.Item?.Name)))
            { tq += l.Quantity; ta += l.Amount; t.Add(new object?[] { d.Number, d.Date, d.OriginRef, d.Partner?.Name, d.Warehouse?.Code, l.Item?.Code, l.Item?.Name, l.Item?.Unit, l.LotNo, l.Quantity, l.UnitCost, l.Amount }, $"/Inventory/Details/{d.Id}"); }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, null, null, null, null, null, tq, null, ta };
        return t;
    }

    // ------------------------------------------------------------------ thực hiện đơn mua hàng
    public async Task<ReportTable> ExecutionAsync(AssetQuery q)
    {
        var t = await NewAsync("Execution", "BÁO CÁO THỰC HIỆN ĐƠN MUA HÀNG", "Thuc_hien_don_mua_hang", q, TFilter.Range | TFilter.Vendor);
        t.Sub.Add(Range(q));
        t.Selects.Add(new FilterSelect("type", "Trạng thái", Enum.GetValues<PoStatus>().Select(x => (((int)x).ToString(), x.GetDisplayName())).ToList(), q.Type, true));
        t.Cols = new() { new("Số đơn mua", FieldKind.Text), new("Ngày đặt", FieldKind.Date), new("Nhà cung cấp", FieldKind.Text), new("Kho nhận", FieldKind.Text), new("Giao dự kiến", FieldKind.Date), new("SL đặt", FieldKind.Qty), new("SL đã nhận", FieldKind.Qty), new("SL còn phải nhận", FieldKind.Qty), new("% đã nhận", FieldKind.Percent), new("SL đã lập hóa đơn", FieldKind.Qty), new("Giá trị đơn", FieldKind.Money), new("Giá trị đã nhận", FieldKind.Money), new("Trễ hạn (ngày)", FieldKind.Number), new("Trạng thái", FieldKind.Text) };
        var pos = _db.PurchaseOrders.AsNoTracking().Include(p => p.Vendor).Include(p => p.Warehouse).Include(p => p.Lines).Where(p => p.Date >= q.From && p.Date <= q.To && p.Status != PoStatus.Cancelled);
        if (q.VendorId != null) pos = pos.Where(p => p.VendorId == q.VendorId);
        if (int.TryParse(q.Type, out var st)) pos = pos.Where(p => (int)p.Status == st);
        decimal tq = 0, tr = 0, ti = 0, tv = 0, tg = 0;
        foreach (var p in await pos.OrderBy(p => p.Date).ThenBy(p => p.Number).ToListAsync())
        {
            var oq = p.Lines.Sum(l => l.Quantity); var rq = p.Lines.Sum(l => Math.Min(l.ReceivedQty, l.Quantity)); var iq = p.Lines.Sum(l => l.InvoicedQty); var rv = p.Lines.Sum(l => Math.Round(Math.Min(l.ReceivedQty, l.Quantity) * l.UnitPrice, 0));
            var open = rq < oq && p.Status is PoStatus.Approved or PoStatus.PartiallyReceived; var late = open && p.ExpectedDate < DateTime.Today ? (decimal)(DateTime.Today - p.ExpectedDate.Date).Days : 0;
            tq += oq; tr += rq; ti += iq; tv += p.Subtotal; tg += rv;
            t.Add(new object?[] { p.Number, p.Date, p.Vendor?.Name, p.Warehouse?.Code, p.ExpectedDate, oq, rq, Math.Max(0, oq - rq), oq == 0 ? 0m : Math.Round(rq * 100 / oq, 1), iq, p.Subtotal, rv, late, p.Status.GetDisplayName() }, $"/PurchaseOrders/Details/{p.Id}");
        }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, null, tq, tr, Math.Max(0, tq - tr), tq == 0 ? 0m : Math.Round(tr * 100 / tq, 1), ti, tv, tg, null, null };
        return t;
    }

    // ------------------------------------------------------------------ chi tiết phải trả mua hàng
    public async Task<ReportTable> PayableDetailAsync(AssetQuery q)
    {
        var t = await NewAsync("PayableDetail", "BÁO CÁO CHI TIẾT PHẢI TRẢ MUA HÀNG", "Chi_tiet_phai_tra_mua_hang", q, TFilter.At | TFilter.Vendor);
        t.Sub.Add($"Tại ngày {q.At:dd/MM/yyyy} · hóa đơn mua còn phải trả");
        t.Cols = new() { new("Nhà cung cấp", FieldKind.Text), new("Số chứng từ", FieldKind.Text), new("Ký hiệu - Số HĐ", FieldKind.Text), new("Ngày HĐ", FieldKind.Date), new("Hạn thanh toán", FieldKind.Date), new("Tổng tiền", FieldKind.Money), new("Đã thanh toán", FieldKind.Money), new("Còn phải trả", FieldKind.Money), new("Số ngày quá hạn", FieldKind.Number), new("Đơn mua", FieldKind.Text) };
        var invs = _db.Invoices.AsNoTracking().Include(i => i.Partner).Include(i => i.PurchaseOrder).Where(i => i.Direction == InvoiceDirection.Purchase && i.Status == InvoiceStatus.Issued && i.Date <= q.At && i.PaidAmount < i.Total);
        if (q.VendorId != null) invs = invs.Where(i => i.PartnerId == q.VendorId);
        decimal tt = 0, tp = 0, to = 0;
        foreach (var g in (await invs.OrderBy(i => i.Partner!.Code).ThenBy(i => i.DueDate).ToListAsync()).GroupBy(i => i.Partner?.Name ?? "?"))
        {
            t.Add(new object?[] { g.Key }, null, "grp"); decimal st = 0, sp = 0, so = 0;
            foreach (var i in g)
            {
                var od = Math.Max(0, (q.At - i.DueDate.Date).Days); st += i.Total; sp += i.PaidAmount; so += i.Total - i.PaidAmount;
                t.Add(new object?[] { i.Partner?.Name, i.Number, $"{i.Series} {i.InvoiceNo}".Trim(), i.Date, i.DueDate, i.Total, i.PaidAmount, i.Total - i.PaidAmount, (decimal)od, i.PurchaseOrder?.Number }, $"/Invoices/Details/{i.Id}");
            }
            t.Add(new object?[] { "Cộng " + g.Key, null, null, null, null, st, sp, so, null, null }, null, "sub"); tt += st; tp += sp; to += so;
        }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, null, tt, tp, to, null, null };
        return t;
    }

    // ------------------------------------------------------------------ sổ chi tiết mua hàng
    private async Task<List<(Invoice Inv, InvoiceLine Line)>> InvoiceLinesAsync(AssetQuery q)
    {
        var invs = _db.Invoices.AsNoTracking().Include(i => i.Partner).Include(i => i.Lines).ThenInclude(l => l.Item).Where(i => i.Direction == InvoiceDirection.Purchase && i.Status == InvoiceStatus.Issued && i.Date >= q.From && i.Date <= q.To && i.Series != AssetService.AssetInvoiceSeries);
        if (q.VendorId != null) invs = invs.Where(i => i.PartnerId == q.VendorId);
        var tk = Tokens(q.ItemQuery);
        return (await invs.OrderBy(i => i.Date).ThenBy(i => i.Number).ToListAsync()).SelectMany(i => i.Lines.Select(l => (Inv: i, Line: l))).Where(x => Match(tk, x.Line.Item?.Code, x.Line.Item?.Name ?? x.Line.Description)).ToList();
    }

    public async Task<ReportTable> LedgerAsync(AssetQuery q)
    {
        var t = await NewAsync("Ledger", "SỔ CHI TIẾT MUA HÀNG", "So_chi_tiet_mua_hang", q, TFilter.Range | TFilter.Vendor | TFilter.ItemSearch);
        t.Sub.Add(Range(q));
        t.Cols = new() { new("Ngày", FieldKind.Date), new("Số chứng từ", FieldKind.Text), new("Số hóa đơn", FieldKind.Text), new("Nhà cung cấp", FieldKind.Text), new("Mã hàng", FieldKind.Text), new("Tên hàng / diễn giải", FieldKind.Text), new("ĐVT", FieldKind.Text), new("Số lượng", FieldKind.Qty), new("Đơn giá", FieldKind.Money), new("Thành tiền", FieldKind.Money), new("Thuế GTGT", FieldKind.Money), new("Tổng cộng", FieldKind.Money) };
        decimal tq = 0, ta = 0, tv = 0;
        foreach (var g in (await InvoiceLinesAsync(q)).GroupBy(x => x.Line.Item?.Code ?? "(dịch vụ / chi phí)").OrderBy(g => g.Key))
        {
            t.Add(new object?[] { g.Key == "(dịch vụ / chi phí)" ? g.Key : $"{g.Key} – {g.First().Line.Item?.Name}" }, null, "grp"); decimal sq = 0, sa = 0, sv = 0;
            foreach (var (i, l) in g)
            { sq += l.Quantity; sa += l.Amount; sv += l.VatAmount; t.Add(new object?[] { i.Date, i.Number, $"{i.Series} {i.InvoiceNo}".Trim(), i.Partner?.Name, l.Item?.Code, string.IsNullOrWhiteSpace(l.Description) ? l.Item?.Name : l.Description, l.Unit ?? l.Item?.Unit, l.Quantity, l.UnitPrice, l.Amount, l.VatAmount, l.Amount + l.VatAmount }, $"/Invoices/Details/{i.Id}"); }
            t.Add(new object?[] { "Cộng " + g.Key, null, null, null, null, null, null, sq, null, sa, sv, sa + sv }, null, "sub"); tq += sq; ta += sa; tv += sv;
        }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, null, null, null, tq, null, ta, tv, ta + tv };
        return t;
    }

    // ------------------------------------------------------------------ mua hàng theo mặt hàng và nhà cung cấp
    public async Task<ReportTable> ByItemVendorAsync(AssetQuery q)
    {
        var t = await NewAsync("ByItemVendor", "BÁO CÁO MUA HÀNG THEO MẶT HÀNG VÀ NHÀ CUNG CẤP", "Mua_hang_theo_mat_hang_va_NCC", q, TFilter.Range | TFilter.Vendor | TFilter.ItemSearch);
        t.Sub.Add(Range(q));
        t.Cols = new() { new("Mã hàng", FieldKind.Text), new("Tên hàng", FieldKind.Text), new("Nhà cung cấp", FieldKind.Text), new("ĐVT", FieldKind.Text), new("Số lượng", FieldKind.Qty), new("Giá trị mua", FieldKind.Money), new("Thuế GTGT", FieldKind.Money), new("Đơn giá bình quân", FieldKind.Money), new("Số hóa đơn", FieldKind.Number), new("Mua gần nhất", FieldKind.Date) };
        decimal tq = 0, ta = 0, tv = 0;
        foreach (var g in (await InvoiceLinesAsync(q)).GroupBy(x => x.Line.Item?.Code ?? "(dịch vụ / chi phí)").OrderBy(g => g.Key))
        {
            decimal sq = 0, sa = 0, sv = 0;
            foreach (var v in g.GroupBy(x => x.Inv.Partner?.Name ?? "?").OrderByDescending(v => v.Sum(x => x.Line.Amount)))
            {
                var qty = v.Sum(x => x.Line.Quantity); var amt = v.Sum(x => x.Line.Amount); var vat = v.Sum(x => x.Line.VatAmount); sq += qty; sa += amt; sv += vat;
                t.Add(new object?[] { g.Key, g.First().Line.Item?.Name ?? g.First().Line.Description, v.Key, g.First().Line.Item?.Unit, qty, amt, vat, qty == 0 ? 0m : Math.Round(amt / qty, 2), (decimal)v.Select(x => x.Inv.Id).Distinct().Count(), v.Max(x => x.Inv.Date) });
            }
            if (g.GroupBy(x => x.Inv.Partner?.Name).Count() > 1) t.Add(new object?[] { "Cộng " + g.Key, null, null, null, sq, sa, sv, sq == 0 ? 0m : Math.Round(sa / sq, 2), null, null }, null, "sub");
            tq += sq; ta += sa; tv += sv;
        }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, tq, ta, tv, null, null, null };
        return t;
    }

    // ------------------------------------------------------------------ thống kê giao dịch mua hàng
    public async Task<ReportTable> StatisticsAsync(AssetQuery q)
    {
        var t = await NewAsync("Statistics", "THỐNG KÊ GIAO DỊCH MUA HÀNG", "Thong_ke_giao_dich_mua_hang", q, TFilter.Year | TFilter.Vendor);
        t.Sub.Add($"Năm {q.Year}");
        t.Cols = new() { new("Tháng", FieldKind.Text), new("Đề nghị mua", FieldKind.Number), new("Đơn mua", FieldKind.Number), new("Giá trị đơn mua", FieldKind.Money), new("Phiếu nhập kho", FieldKind.Number), new("Giá trị nhập kho", FieldKind.Money), new("Hóa đơn mua", FieldKind.Number), new("Giá trị hóa đơn (chưa thuế)", FieldKind.Money), new("Thuế GTGT đầu vào", FieldKind.Money), new("Đã thanh toán NCC", FieldKind.Money) };
        var y0 = new DateTime(q.Year, 1, 1); var y1 = new DateTime(q.Year, 12, 31);
        var prs = await _db.PurchaseRequisitions.AsNoTracking().Where(r => r.Date >= y0 && r.Date <= y1 && r.Status != RequestStatus.Cancelled).Select(r => r.Date).ToListAsync();
        var pq = _db.PurchaseOrders.AsNoTracking().Where(p => p.Date >= y0 && p.Date <= y1 && p.Status != PoStatus.Cancelled && p.Status != PoStatus.Draft); if (q.VendorId != null) pq = pq.Where(p => p.VendorId == q.VendorId);
        var pos = await pq.Select(p => new { p.Date, p.Subtotal }).ToListAsync();
        var rq = _db.InventoryDocs.AsNoTracking().Include(d => d.Lines).Where(d => d.Type == InvDocType.Receipt && d.Origin == DocOrigin.Purchase && d.Status == DocStatus.Posted && d.Date >= y0 && d.Date <= y1); if (q.VendorId != null) rq = rq.Where(d => d.PartnerId == q.VendorId);
        var rcs = (await rq.ToListAsync()).Select(d => new { d.Date, Amt = d.Lines.Sum(l => l.Amount) }).ToList();
        var iq = _db.Invoices.AsNoTracking().Where(i => i.Direction == InvoiceDirection.Purchase && i.Status == InvoiceStatus.Issued && i.Date >= y0 && i.Date <= y1 && i.Series != AssetService.AssetInvoiceSeries); if (q.VendorId != null) iq = iq.Where(i => i.PartnerId == q.VendorId);
        var ivs = await iq.Select(i => new { i.Date, i.Subtotal, i.VatAmount }).ToListAsync();
        var cq = _db.CashVouchers.AsNoTracking().Where(v => v.Type == CashVoucherType.Payment && v.Purpose == CashPurpose.VendorPayment && v.Status == DocStatus.Posted && v.Date >= y0 && v.Date <= y1); if (q.VendorId != null) cq = cq.Where(v => v.PartnerId == q.VendorId);
        var pays = await cq.Select(v => new { v.Date, v.Amount }).ToListAsync();
        var tot = new decimal[9];
        for (var m = 1; m <= 12; m++)
        {
            var row = new decimal[] { prs.Count(d => d.Month == m), pos.Count(p => p.Date.Month == m), pos.Where(p => p.Date.Month == m).Sum(p => p.Subtotal), rcs.Count(r => r.Date.Month == m), rcs.Where(r => r.Date.Month == m).Sum(r => r.Amt),
                ivs.Count(i => i.Date.Month == m), ivs.Where(i => i.Date.Month == m).Sum(i => i.Subtotal), ivs.Where(i => i.Date.Month == m).Sum(i => i.VatAmount), pays.Where(p => p.Date.Month == m).Sum(p => p.Amount) };
            for (var i = 0; i < 9; i++) tot[i] += row[i];
            t.Add(new object?[] { $"Tháng {m:00}" }.Concat(row.Cast<object?>()).ToArray());
        }
        t.Totals = new object?[] { "Cả năm" }.Concat(tot.Cast<object?>()).ToArray();
        t.Note = "Đề nghị mua tính theo ngày lập; đơn mua không gồm đơn nháp và đơn hủy; hóa đơn không gồm công nợ mua tài sản cố định.";
        return t;
    }

    // ------------------------------------------------------------------ lịch sử giá mua
    public async Task<ReportTable> PriceHistoryAsync(AssetQuery q)
    {
        var t = await NewAsync("PriceHistory", "LỊCH SỬ GIÁ MUA", "Lich_su_gia_mua", q, TFilter.Range | TFilter.Vendor | TFilter.ItemSearch);
        t.Sub.Add(Range(q));
        t.Cols = new() { new("Ngày", FieldKind.Date), new("Nguồn", FieldKind.Text), new("Chứng từ", FieldKind.Text), new("Nhà cung cấp", FieldKind.Text), new("Mã hàng", FieldKind.Text), new("Tên hàng", FieldKind.Text), new("Số lượng", FieldKind.Qty), new("Đơn giá", FieldKind.Money), new("Thay đổi so với lần trước (%)", FieldKind.Percent) };
        var tk = Tokens(q.ItemQuery);
        var events = new List<(DateTime Date, string Source, string Doc, string? Url, int? VendorId, string? Vendor, int ItemId, string? Code, string? Name, decimal Qty, decimal Price)>();
        var pol = _db.PurchaseOrderLines.AsNoTracking().Include(l => l.Item).Include(l => l.PurchaseOrder).ThenInclude(p => p!.Vendor).Where(l => l.PurchaseOrder!.Status != PoStatus.Cancelled && l.PurchaseOrder.Status != PoStatus.Draft && l.PurchaseOrder.Date <= q.To);
        if (q.VendorId != null) pol = pol.Where(l => l.PurchaseOrder!.VendorId == q.VendorId);
        foreach (var l in await pol.ToListAsync()) events.Add((l.PurchaseOrder!.Date, "Đơn mua", l.PurchaseOrder.Number, $"/PurchaseOrders/Details/{l.PurchaseOrderId}", l.PurchaseOrder.VendorId, l.PurchaseOrder.Vendor?.Name, l.ItemId, l.Item?.Code, l.Item?.Name, l.Quantity, l.UnitPrice));
        var ppl = _db.PurchasePriceLines.AsNoTracking().Include(l => l.Item).Include(l => l.PurchasePriceList).ThenInclude(p => p!.Vendor).Where(l => l.PurchasePriceList!.ValidFrom <= q.To);
        if (q.VendorId != null) ppl = ppl.Where(l => l.PurchasePriceList!.VendorId == q.VendorId);
        foreach (var l in await ppl.ToListAsync()) events.Add((l.PurchasePriceList!.ValidFrom, "Bảng giá mua", l.PurchasePriceList.Code, $"/PurchasePricing/Edit/{l.PurchasePriceListId}", l.PurchasePriceList.VendorId, l.PurchasePriceList.Vendor?.Name, l.ItemId, l.Item?.Code, l.Item?.Name, l.MinQty, l.Price));
        var last = new Dictionary<(int, int?), decimal>();
        foreach (var e in events.Where(e => Match(tk, e.Code, e.Name)).OrderBy(e => e.Date).ThenBy(e => e.Doc))
        {
            var key = (e.ItemId, e.VendorId); decimal? chg = last.TryGetValue(key, out var prev) && prev > 0 ? Math.Round((e.Price - prev) * 100 / prev, 1) : null; last[key] = e.Price;
            if (e.Date < q.From) continue;
            t.Add(new object?[] { e.Date, e.Source, e.Doc, e.Vendor ?? "(mọi nhà cung cấp)", e.Code, e.Name, e.Qty, e.Price, chg }, e.Url);
        }
        t.Rows.Reverse(); t.Links.Reverse(); t.Styles.Reverse();
        t.Note = "Gồm đơn giá các đơn mua đã gửi duyệt trở lên và các dòng bảng giá mua (tính từ ngày hiệu lực). Thay đổi so với lần mua / báo giá trước của cùng mặt hàng và nhà cung cấp. Mới nhất ở trên.";
        return t;
    }

    // ------------------------------------------------------------------ chênh lệch giá PR / PO
    public async Task<ReportTable> VarianceAsync(AssetQuery q)
    {
        var tol = await _set.DecAsync("Purchase.PriceVarianceTolerancePct", 10);
        var t = await NewAsync("Variance", "BÁO CÁO CHÊNH LỆCH GIÁ ĐỀ NGHỊ MUA / ĐƠN MUA", "Chenh_lech_gia_PR_PO", q, TFilter.Range | TFilter.Vendor | TFilter.ItemSearch);
        t.Sub.Add($"{Range(q)} · dung sai {tol:0.##}%");
        t.Cols = new() { new("Số đơn mua", FieldKind.Text), new("Ngày", FieldKind.Date), new("Đề nghị mua", FieldKind.Text), new("Nhà cung cấp", FieldKind.Text), new("Mã hàng", FieldKind.Text), new("Tên hàng", FieldKind.Text), new("SL", FieldKind.Qty), new("Giá dự kiến (PR)", FieldKind.Money), new("Giá đặt (PO)", FieldKind.Money), new("Chênh lệch giá", FieldKind.Money), new("Chênh lệch (%)", FieldKind.Percent), new("Chênh lệch thành tiền", FieldKind.Money), new("Vượt dung sai", FieldKind.Text) };
        var lines = _db.PurchaseOrderLines.AsNoTracking().Include(l => l.Item).Include(l => l.PurchaseOrder).ThenInclude(p => p!.Vendor).Where(l => l.EstimatedPrice > 0 && l.PurchaseOrder!.Date >= q.From && l.PurchaseOrder.Date <= q.To && l.PurchaseOrder.Status != PoStatus.Cancelled);
        if (q.VendorId != null) lines = lines.Where(l => l.PurchaseOrder!.VendorId == q.VendorId);
        var prNo = await _db.PurchaseRequisitions.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Number); var tk = Tokens(q.ItemQuery); decimal tot = 0;
        foreach (var l in (await lines.OrderBy(l => l.PurchaseOrder!.Date).ThenBy(l => l.PurchaseOrder!.Number).ToListAsync()).Where(l => Match(tk, l.Item?.Code, l.Item?.Name)))
        {
            var diff = l.UnitPrice - l.EstimatedPrice; var pct = Math.Round(diff * 100 / l.EstimatedPrice, 1); var amt = diff * l.Quantity; tot += amt;
            t.Add(new object?[] { l.PurchaseOrder!.Number, l.PurchaseOrder.Date, l.PurchaseOrder.RequisitionId != null ? prNo.GetValueOrDefault(l.PurchaseOrder.RequisitionId.Value) : null, l.PurchaseOrder.Vendor?.Name, l.Item?.Code, l.Item?.Name, l.Quantity, l.EstimatedPrice, l.UnitPrice, diff, pct, amt, pct > tol ? "Vượt" : "" }, $"/PurchaseOrders/Details/{l.PurchaseOrderId}");
        }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, null, null, null, null, null, null, null, tot, null };
        return t;
    }
}
