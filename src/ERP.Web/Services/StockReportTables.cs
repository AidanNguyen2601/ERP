using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services.Reporting;

namespace ERP.Web.Services;

/// <summary>Các báo cáo kho dạng bảng: nhập xuất tồn theo tháng / tổng kho / khu vực / kho chi tiết, lịch sử giao dịch, thẻ kho nhiều vật tư, bảng kê phiếu nhập xuất, hàng chậm luân chuyển</summary>
public class StockReportTables
{
    private readonly ErpDbContext _db; private readonly StockCenterService _center;
    public StockReportTables(ErpDbContext db, StockCenterService center) { _db = db; _center = center; }

    private record MoveRow(int Id, DateTime Date, int ItemId, string ItemCode, string ItemName, string Unit, int WhId, string WhCode, decimal Qty, decimal UnitCost, decimal Amount, int DocId, string DocNumber, InvDocType? DocType, string? Desc);

    private static string[] Tokens(string? q) => (q ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private static bool ItemMatch(MoveRow m, string[] t) => t.Length == 0 || t.Any(x => m.ItemCode.Contains(x, StringComparison.OrdinalIgnoreCase) || m.ItemName.Contains(x, StringComparison.OrdinalIgnoreCase));

    private async Task<List<MoveRow>> MovesAsync(DateTime to, int? wh, string? itemQuery)
    {
        var q = from m in _db.StockMoves.AsNoTracking() join i in _db.Items.AsNoTracking() on m.ItemId equals i.Id join w in _db.Warehouses.AsNoTracking() on m.WarehouseId equals w.Id
                join d in _db.InventoryDocs.AsNoTracking() on m.InventoryDocId equals d.Id into dj from d in dj.DefaultIfEmpty()
                where m.Date <= to && (wh == null || m.WarehouseId == wh)
                orderby m.Date, m.Id
                select new { m.Id, m.Date, ItemId = i.Id, ItemCode = i.Code, ItemName = i.Name, i.Unit, WhId = w.Id, WhCode = w.Code, m.Quantity, m.UnitCost, m.Amount, m.InventoryDocId, m.DocNumber, DocType = d == null ? (InvDocType?)null : d.Type, m.Description };
        var t = Tokens(itemQuery);
        return (await q.ToListAsync()).Select(m => new MoveRow(m.Id, m.Date, m.ItemId, m.ItemCode, m.ItemName, m.Unit, m.WhId, m.WhCode, m.Quantity, m.UnitCost, m.Amount, m.InventoryDocId, m.DocNumber, m.DocType, m.Description)).Where(m => ItemMatch(m, t)).ToList();
    }

    private async Task<ReportTable> NewAsync(string action, string title, string exportName, AssetQuery q, TFilter filters)
    {
        var t = new ReportTable { Action = action, Title = title, ExportName = exportName, Query = q, Filters = filters, Nav = "_StockNav" };
        if (filters.HasFlag(TFilter.Warehouse)) t.Warehouses = (await _db.Warehouses.OrderBy(w => w.Code).Select(w => new { w.Id, w.Code, w.Name }).ToListAsync()).Select(w => (w.Id.ToString(), $"{w.Code} – {w.Name}")).ToList();
        return t;
    }

    private static string WhLabel(ReportTable t, AssetQuery q) => q.WarehouseId == null ? "tất cả kho" : t.Warehouses.FirstOrDefault(w => w.Value == q.WarehouseId.ToString()).Text ?? "";

    private record Agg(decimal OQ, decimal OV, decimal IQ, decimal IV, decimal XQ, decimal XV)
    {
        public decimal CQ => OQ + IQ - XQ;
        public decimal CV => OV + IV - XV;
    }

    private static Agg Sum(IEnumerable<MoveRow> ms, DateTime from, DateTime to, bool withTransfers)
    {
        decimal oq = 0, ov = 0, iq = 0, iv = 0, xq = 0, xv = 0;
        foreach (var m in ms)
        {
            if (!withTransfers && m.DocType == InvDocType.Transfer) continue;
            if (m.Date < from) { oq += m.Qty; ov += m.Amount; }
            else if (m.Date <= to) { if (m.Qty > 0) { iq += m.Qty; iv += m.Amount; } else { xq += -m.Qty; xv += -m.Amount; } }
        }
        return new Agg(oq, ov, iq, iv, xq, xv);
    }

    private static object?[] AggCells(Agg a) => new object?[] { a.OQ, a.OV, a.IQ, a.IV, a.XQ, a.XV, a.CQ, a.CV };
    private static readonly TCol[] AggCols = { new("SL đầu kỳ", FieldKind.Qty), new("Giá trị đầu kỳ", FieldKind.Money), new("SL nhập", FieldKind.Qty), new("Giá trị nhập", FieldKind.Money), new("SL xuất", FieldKind.Qty), new("Giá trị xuất", FieldKind.Money), new("SL cuối kỳ", FieldKind.Qty), new("Giá trị cuối kỳ", FieldKind.Money) };

    // ------------------------------------------------------------------ tổng hợp nhập xuất tồn theo mặt hàng (tháng / khoảng ngày / tổng kho)
    public async Task<ReportTable> SummaryAsync(AssetQuery q, string action, string title, string exportName, bool byMonth)
    {
        var from = byMonth ? new DateTime(q.Year, q.Month, 1) : q.From; var to = byMonth ? from.AddMonths(1).AddDays(-1) : q.To;
        var t = await NewAsync(action, title, exportName, q, (byMonth ? TFilter.Month : TFilter.Range) | TFilter.Warehouse | TFilter.ItemSearch);
        t.Sub.Add($"Từ ngày {from:dd/MM/yyyy} đến ngày {to:dd/MM/yyyy} · {WhLabel(t, q)}");
        t.Cols = new List<TCol> { new("Mã hàng", FieldKind.Text), new("Tên hàng", FieldKind.Text), new("ĐVT", FieldKind.Text) }.Concat(AggCols).ToList();
        var ms = await MovesAsync(to, q.WarehouseId, q.ItemQuery); var withTransfers = q.WarehouseId != null; var tot = new decimal[8];
        foreach (var g in ms.GroupBy(m => m.ItemId).OrderBy(g => g.First().ItemCode))
        {
            var a = Sum(g, from, to, withTransfers); if (a.OQ == 0 && a.OV == 0 && a.IQ == 0 && a.XQ == 0 && a.IV == 0 && a.XV == 0 && a.CQ == 0) continue;
            var f = g.First(); var cells = AggCells(a); for (var i = 0; i < 8; i++) tot[i] += (decimal)cells[i]!;
            t.Add(new object?[] { f.ItemCode, f.ItemName, f.Unit }.Concat(cells).ToArray(), $"/Inventory/StockCard?itemId={f.ItemId}");
        }
        t.Totals = new object?[] { "Tổng cộng", null, null }.Concat(tot.Cast<object?>()).ToArray();
        if (!withTransfers) t.Note = "Báo cáo toàn công ty: chuyển kho giữa các kho không tính vào nhập / xuất. Chọn một kho để xem cả chuyển kho.";
        return t;
    }

    // ------------------------------------------------------------------ xuất nhập tồn tổng hợp (mặt hàng × kho)
    public async Task<ReportTable> MatrixAsync(AssetQuery q)
    {
        var t = await NewAsync("Matrix", "BÁO CÁO TỔNG HỢP XUẤT NHẬP TỒN THEO KHO", "Tong_hop_xuat_nhap_ton", q, TFilter.Range | TFilter.Warehouse | TFilter.ItemSearch);
        t.Sub.Add($"Từ ngày {q.From:dd/MM/yyyy} đến ngày {q.To:dd/MM/yyyy} · {WhLabel(t, q)}");
        t.Cols = new List<TCol> { new("Kho", FieldKind.Text), new("Mã hàng", FieldKind.Text), new("Tên hàng", FieldKind.Text), new("ĐVT", FieldKind.Text) }.Concat(AggCols).ToList();
        var ms = await MovesAsync(q.To, q.WarehouseId, q.ItemQuery); var tot = new decimal[8];
        foreach (var wg in ms.GroupBy(m => m.WhId).OrderBy(g => g.First().WhCode))
        {
            t.Add(new object?[] { "Kho " + wg.First().WhCode }, null, "grp"); var sub = new decimal[8];
            foreach (var g in wg.GroupBy(m => m.ItemId).OrderBy(g => g.First().ItemCode))
            {
                var a = Sum(g, q.From, q.To, true); if (a.OQ == 0 && a.OV == 0 && a.IQ == 0 && a.XQ == 0 && a.CQ == 0 && a.CV == 0) continue;
                var f = g.First(); var cells = AggCells(a); for (var i = 0; i < 8; i++) { sub[i] += (decimal)cells[i]!; tot[i] += (decimal)cells[i]!; }
                t.Add(new object?[] { f.WhCode, f.ItemCode, f.ItemName, f.Unit }.Concat(cells).ToArray(), $"/Inventory/StockCard?itemId={f.ItemId}&warehouseId={f.WhId}");
            }
            t.Add(new object?[] { "Cộng kho " + wg.First().WhCode, null, null, null }.Concat(sub.Cast<object?>()).ToArray(), null, "sub");
        }
        t.Totals = new object?[] { "Tổng cộng", null, null, null }.Concat(tot.Cast<object?>()).ToArray();
        return t;
    }

    // ------------------------------------------------------------------ nhập xuất tồn theo khu vực kho
    public async Task<ReportTable> AreaAsync(AssetQuery q)
    {
        var t = await NewAsync("Area", "BÁO CÁO SỐ LƯỢNG NHẬP XUẤT TỒN THEO KHU VỰC KHO", "NXT_theo_khu_vuc_kho", q, TFilter.Range | TFilter.Warehouse);
        t.Sub.Add($"Từ ngày {q.From:dd/MM/yyyy} đến ngày {q.To:dd/MM/yyyy}");
        t.Cols = new() { new("Khu vực kho", FieldKind.Text), new("Loại", FieldKind.Text), new("SL đầu kỳ", FieldKind.Qty), new("SL nhập", FieldKind.Qty), new("SL xuất", FieldKind.Qty), new("SL cuối kỳ", FieldKind.Qty), new("Đã gán vị trí", FieldKind.Qty), new("Chưa gán vị trí", FieldKind.Qty), new("Giá trị tồn", FieldKind.Money) };
        var ms = await MovesAsync(q.To, q.WarehouseId, null); var whs = await _db.Warehouses.OrderBy(w => w.Code).ToListAsync();
        var bins = await _db.StockBins.Include(b => b.Bin).Where(b => b.Quantity > 0).ToListAsync();
        decimal tq = 0, ti = 0, tx = 0, tc = 0, ta = 0, tu = 0, tv = 0;
        foreach (var w in whs.Where(w => q.WarehouseId == null || w.Id == q.WarehouseId))
        {
            var a = Sum(ms.Where(m => m.WhId == w.Id), q.From, q.To, true); var inBin = bins.Where(b => b.WarehouseId == w.Id).Sum(b => b.Quantity);
            if (a.OQ == 0 && a.IQ == 0 && a.XQ == 0 && a.CQ == 0 && inBin == 0) continue;
            t.Add(new object?[] { $"{w.Code} – {w.Name}", "Kho", a.OQ, a.IQ, a.XQ, a.CQ, inBin, a.CQ - inBin, a.CV }, null, "grp");
            tq += a.OQ; ti += a.IQ; tx += a.XQ; tc += a.CQ; ta += inBin; tu += a.CQ - inBin; tv += a.CV;
            foreach (var b in bins.Where(b => b.WarehouseId == w.Id).GroupBy(b => b.Bin!).OrderBy(g => g.Key.Code))
                t.Add(new object?[] { "   " + b.Key.Code + (string.IsNullOrWhiteSpace(b.Key.Name) ? "" : " – " + b.Key.Name), b.Key.Kind, null, null, null, b.Sum(x => x.Quantity), b.Sum(x => x.Quantity), null, null });
        }
        t.Totals = new object?[] { "Tổng cộng", null, tq, ti, tx, tc, ta, tu, tv };
        t.Note = "Số lượng theo vị trí là số hiện tại (không theo kỳ). Phần chưa gán vị trí = tồn kho − tổng các vị trí.";
        return t;
    }

    // ------------------------------------------------------------------ giá trị tồn kho theo kho chi tiết
    public async Task<ReportTable> ValueAsync(AssetQuery q)
    {
        var t = await NewAsync("Value", "BÁO CÁO GIÁ TRỊ TỒN KHO THEO KHO CHI TIẾT", "Gia_tri_ton_kho_theo_kho", q, TFilter.At | TFilter.Warehouse | TFilter.ItemSearch);
        t.Sub.Add($"Tại ngày {q.At:dd/MM/yyyy} · {WhLabel(t, q)}");
        t.Cols = new() { new("Kho", FieldKind.Text), new("Mã hàng", FieldKind.Text), new("Tên hàng", FieldKind.Text), new("ĐVT", FieldKind.Text), new("Số lượng tồn", FieldKind.Qty), new("Đơn giá bình quân", FieldKind.Money), new("Giá trị tồn", FieldKind.Money) };
        var ms = await MovesAsync(q.At, q.WarehouseId, q.ItemQuery); decimal tv = 0;
        foreach (var wg in ms.GroupBy(m => m.WhId).OrderBy(g => g.First().WhCode))
        {
            t.Add(new object?[] { "Kho " + wg.First().WhCode }, null, "grp"); decimal sq = 0, sv = 0;
            foreach (var g in wg.GroupBy(m => m.ItemId).OrderBy(g => g.First().ItemCode))
            {
                var qty = g.Sum(m => m.Qty); var val = g.Sum(m => m.Amount); if (qty == 0 && val == 0) continue;
                var f = g.First(); sq += qty; sv += val;
                t.Add(new object?[] { f.WhCode, f.ItemCode, f.ItemName, f.Unit, qty, qty == 0 ? 0m : Math.Round(val / qty, 2), val }, $"/Inventory/StockCard?itemId={f.ItemId}&warehouseId={f.WhId}");
            }
            t.Add(new object?[] { "Cộng kho " + wg.First().WhCode, null, null, null, sq, null, sv }, null, "sub"); tv += sv;
        }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, null, null, tv };
        return t;
    }

    // ------------------------------------------------------------------ lịch sử giao dịch hàng hóa
    public async Task<ReportTable> HistoryAsync(AssetQuery q)
    {
        var t = await NewAsync("History", "BÁO CÁO LỊCH SỬ GIAO DỊCH HÀNG HÓA", "Lich_su_giao_dich_hang_hoa", q, TFilter.Range | TFilter.Warehouse | TFilter.ItemSearch);
        t.Sub.Add($"Từ ngày {q.From:dd/MM/yyyy} đến ngày {q.To:dd/MM/yyyy} · {WhLabel(t, q)}");
        t.Selects.Add(new FilterSelect("type", "Loại phiếu", Enum.GetValues<InvDocType>().Select(x => (((int)x).ToString(), x.GetDisplayName())).ToList(), q.Type));
        t.Cols = new() { new("Số chứng từ", FieldKind.Text), new("Ngày", FieldKind.Date), new("Loại phiếu", FieldKind.Text), new("Kho", FieldKind.Text), new("Mã hàng", FieldKind.Text), new("Tên hàng", FieldKind.Text), new("ĐVT", FieldKind.Text), new("SL nhập", FieldKind.Qty), new("SL xuất", FieldKind.Qty), new("Đơn giá", FieldKind.Money), new("Thành tiền", FieldKind.Money), new("Tồn sau giao dịch", FieldKind.Qty) };
        var ms = await MovesAsync(q.To, q.WarehouseId, q.ItemQuery); var run = new Dictionary<(int, int), decimal>(); decimal si = 0, sx = 0, sv = 0; var type = int.TryParse(q.Type, out var ti) ? (InvDocType?)ti : null; var rows = 0;
        foreach (var m in ms)
        {
            var key = (m.ItemId, m.WhId); run[key] = run.GetValueOrDefault(key) + m.Qty;
            if (m.Date < q.From || type != null && m.DocType != type) continue;
            if (rows++ >= 5000) { t.Note = "Chỉ hiện 5.000 giao dịch đầu tiên – thu hẹp bộ lọc."; break; }
            if (m.Qty > 0) si += m.Qty; else sx += -m.Qty; sv += m.Amount;
            t.Add(new object?[] { m.DocNumber, m.Date, m.DocType?.GetDisplayName(), m.WhCode, m.ItemCode, m.ItemName, m.Unit, m.Qty > 0 ? m.Qty : null, m.Qty < 0 ? -m.Qty : null, m.UnitCost, m.Amount, run[key] }, $"/Inventory/Details/{m.DocId}");
        }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, null, null, null, si, sx, null, sv, null };
        return t;
    }

    // ------------------------------------------------------------------ thẻ kho / sổ chi tiết nhiều vật tư
    public async Task<ReportTable> MultiCardAsync(AssetQuery q)
    {
        var t = await NewAsync("MultiCard", "THẺ KHO / SỔ CHI TIẾT VẬT TƯ HÀNG HÓA", "The_kho_nhieu_vat_tu", q, TFilter.Range | TFilter.Warehouse | TFilter.ItemSearch);
        t.Sub.Add($"Từ ngày {q.From:dd/MM/yyyy} đến ngày {q.To:dd/MM/yyyy} · {WhLabel(t, q)}" + (q.ItemQuery == null ? " · nhập các mã hàng cách nhau bằng dấu phẩy" : ""));
        t.Cols = new() { new("Ngày", FieldKind.Date), new("Số chứng từ", FieldKind.Text), new("Diễn giải", FieldKind.Text), new("Kho", FieldKind.Text), new("SL nhập", FieldKind.Qty), new("SL xuất", FieldKind.Qty), new("SL tồn", FieldKind.Qty), new("Đơn giá", FieldKind.Money), new("Giá trị nhập / (xuất)", FieldKind.Money) };
        var ms = await MovesAsync(q.To, q.WarehouseId, q.ItemQuery);
        if (q.ItemQuery == null && ms.Select(m => m.ItemId).Distinct().Count() > 40) { t.Note = "Có quá nhiều mặt hàng – nhập mã hàng cần xem (cách nhau bằng dấu phẩy) hoặc chọn kho."; return t; }
        foreach (var g in ms.GroupBy(m => m.ItemId).OrderBy(g => g.First().ItemCode))
        {
            var f = g.First(); var open = g.Where(m => m.Date < q.From).Sum(m => m.Qty); var inPeriod = g.Where(m => m.Date >= q.From).ToList();
            if (open == 0 && inPeriod.Count == 0) continue;
            t.Add(new object?[] { $"{f.ItemCode} – {f.ItemName} ({f.Unit})" }, $"/Inventory/StockCard?itemId={f.ItemId}", "grp");
            t.Add(new object?[] { null, null, "Tồn đầu kỳ", null, null, null, open, null, g.Where(m => m.Date < q.From).Sum(m => m.Amount) });
            var bal = open; decimal qi = 0, qx = 0;
            foreach (var m in inPeriod) { bal += m.Qty; if (m.Qty > 0) qi += m.Qty; else qx += -m.Qty; t.Add(new object?[] { m.Date, m.DocNumber, m.Desc ?? m.DocType?.GetDisplayName(), m.WhCode, m.Qty > 0 ? m.Qty : null, m.Qty < 0 ? -m.Qty : null, bal, m.UnitCost, m.Amount }, $"/Inventory/Details/{m.DocId}"); }
            t.Add(new object?[] { null, null, "Cộng phát sinh / tồn cuối kỳ", null, qi, qx, bal, null, inPeriod.Sum(m => m.Amount) }, null, "sub");
        }
        return t;
    }

    // ------------------------------------------------------------------ bảng kê phiếu nhập / xuất
    public async Task<ReportTable> DocListAsync(AssetQuery q, InvDocType type)
    {
        var receipt = type == InvDocType.Receipt;
        var t = await NewAsync(receipt ? "ReceiptList" : "IssueList", receipt ? "BẢNG KÊ PHIẾU NHẬP KHO" : "BẢNG KÊ PHIẾU XUẤT KHO", receipt ? "Bang_ke_phieu_nhap" : "Bang_ke_phieu_xuat", q, TFilter.Range | TFilter.Warehouse | TFilter.ItemSearch);
        t.Sub.Add($"Từ ngày {q.From:dd/MM/yyyy} đến ngày {q.To:dd/MM/yyyy} · {WhLabel(t, q)}");
        t.Cols = new() { new("Số phiếu", FieldKind.Text), new("Ngày", FieldKind.Date), new("Kho", FieldKind.Text), new(receipt ? "Nhà cung cấp / đối tượng" : "Khách hàng / đối tượng", FieldKind.Text), new("Nguồn", FieldKind.Text), new("Mã hàng", FieldKind.Text), new("Tên hàng", FieldKind.Text), new("ĐVT", FieldKind.Text), new("Số lô", FieldKind.Text), new("Số lượng", FieldKind.Qty), new("Đơn giá", FieldKind.Money), new("Thành tiền", FieldKind.Money) };
        var docs = _db.InventoryDocs.AsNoTracking().Include(d => d.Warehouse).Include(d => d.Partner).Include(d => d.Lines).ThenInclude(l => l.Item).Where(d => d.Type == type && d.Status == DocStatus.Posted && d.Date >= q.From && d.Date <= q.To);
        if (q.WarehouseId != null) docs = docs.Where(d => d.WarehouseId == q.WarehouseId);
        var tk = Tokens(q.ItemQuery); decimal tq = 0, ta = 0;
        foreach (var d in await docs.OrderBy(d => d.Date).ThenBy(d => d.Number).ToListAsync())
            foreach (var l in d.Lines.Where(l => tk.Length == 0 || tk.Any(x => l.Item!.Code.Contains(x, StringComparison.OrdinalIgnoreCase) || l.Item.Name.Contains(x, StringComparison.OrdinalIgnoreCase))))
            { tq += l.Quantity; ta += l.Amount; t.Add(new object?[] { d.Number, d.Date, d.Warehouse?.Code, d.Partner?.Name, d.Origin.GetDisplayName(), l.Item?.Code, l.Item?.Name, l.Item?.Unit, l.LotNo, l.Quantity, l.UnitCost, l.Amount }, $"/Inventory/Details/{d.Id}"); }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, null, null, null, null, null, tq, null, ta };
        return t;
    }

    // ------------------------------------------------------------------ hàng hóa / vật tư chậm luân chuyển
    public async Task<ReportTable> SlowAsync(AssetQuery q)
    {
        var days = int.TryParse(q.Type, out var dd) && dd > 0 ? dd : await _center.SlowDaysAsync();
        var t = await NewAsync("Slow", "BÁO CÁO HÀNG HÓA / VẬT TƯ CHẬM LUÂN CHUYỂN", "Hang_cham_luan_chuyen", q, TFilter.At | TFilter.Warehouse | TFilter.ItemSearch);
        t.Sub.Add($"Tại ngày {q.At:dd/MM/yyyy} · không xuất kho từ {days} ngày trở lên · {WhLabel(t, q)}");
        t.Selects.Add(new FilterSelect("days", "Chậm từ (ngày)", new[] { 30, 60, 90, 180, 365 }.Select(x => (x.ToString(), x.ToString())).ToList(), days.ToString()));
        t.Cols = new() { new("Mã hàng", FieldKind.Text), new("Tên hàng", FieldKind.Text), new("ĐVT", FieldKind.Text), new("Kho", FieldKind.Text), new("SL tồn", FieldKind.Qty), new("Giá trị tồn", FieldKind.Money), new("Ngày nhập gần nhất", FieldKind.Date), new("Ngày xuất gần nhất", FieldKind.Date), new("Số ngày không xuất", FieldKind.Number) };
        var ms = await MovesAsync(q.At, q.WarehouseId, q.ItemQuery); decimal tq = 0, tv = 0;
        var rows = new List<(MoveRow F, decimal Qty, decimal Val, DateTime? In, DateTime? Out, int Idle)>();
        foreach (var g in ms.GroupBy(m => (m.ItemId, m.WhId)))
        {
            var qty = g.Sum(m => m.Qty); if (qty <= 0) continue;
            var real = g.Where(m => m.DocType != InvDocType.Transfer).ToList();
            var lastIn = real.Where(m => m.Qty > 0).Select(m => (DateTime?)m.Date).Max(); var lastOut = real.Where(m => m.Qty < 0).Select(m => (DateTime?)m.Date).Max();
            var idle = (int)(q.At - (lastOut ?? lastIn ?? g.Min(m => m.Date)).Date).TotalDays;
            if (idle >= days) rows.Add((g.First(), qty, g.Sum(m => m.Amount), lastIn, lastOut, idle));
        }
        foreach (var r in rows.OrderByDescending(r => r.Idle).ThenByDescending(r => r.Val))
        { tq += r.Qty; tv += r.Val; t.Add(new object?[] { r.F.ItemCode, r.F.ItemName, r.F.Unit, r.F.WhCode, r.Qty, r.Val, r.In, r.Out, (decimal)r.Idle }, $"/Inventory/StockCard?itemId={r.F.ItemId}&warehouseId={r.F.WhId}"); }
        t.Totals = new object?[] { $"Tổng cộng ({rows.Count} dòng)", null, null, null, tq, tv, null, null, null };
        return t;
    }

    // ------------------------------------------------------------------ giá trung bình tháng
    public async Task<ReportTable> AvgCostAsync(int runId)
    {
        var run = await _db.AvgCostRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId);
        var t = new ReportTable { Action = "AvgCostJob", Title = "BẢNG GIÁ TRUNG BÌNH THÁNG", ExportName = "Gia_trung_binh_thang", Nav = "_StockNav", Query = new AssetQuery() };
        if (run == null) return t;
        t.Sub.Add($"Tháng {run.Month:00}/{run.Year} · chạy lúc {run.CreatedAt:dd/MM/yyyy HH:mm} bởi {run.CreatedBy}");
        t.Cols = new() { new("Mã hàng", FieldKind.Text), new("Tên hàng", FieldKind.Text), new("SL đầu kỳ", FieldKind.Qty), new("Giá trị đầu kỳ", FieldKind.Money), new("SL nhập", FieldKind.Qty), new("Giá trị nhập", FieldKind.Money), new("Giá bình quân tháng", FieldKind.Money), new("SL xuất", FieldKind.Qty), new("Giá trị xuất đã ghi sổ", FieldKind.Money), new("Giá trị xuất theo giá BQ tháng", FieldKind.Money), new("Chênh lệch", FieldKind.Money) };
        foreach (var l in await _db.AvgCostLines.AsNoTracking().Include(l => l.Item).Where(l => l.AvgCostRunId == runId).OrderBy(l => l.Item!.Code).ToListAsync())
            t.Add(new object?[] { l.Item?.Code, l.Item?.Name, l.OpeningQty, l.OpeningValue, l.InQty, l.InValue, l.AvgCost, l.IssueQty, l.IssueBooked, l.IssueAtAvg, l.Variance });
        t.Totals = new object?[] { "Tổng cộng", null, null, null, null, null, null, null, run.IssueBooked, run.IssueAtAvg, run.Variance };
        t.Note = "Giá bình quân tháng = (giá trị tồn đầu + giá trị nhập trong tháng) ÷ (SL tồn đầu + SL nhập). Hệ thống ghi giá xuất theo bình quân di động; cột chênh lệch cho biết mức chênh so với giá bình quân cả tháng. Kết quả chỉ để đối chiếu, không tự điều chỉnh sổ kế toán.";
        return t;
    }
}
