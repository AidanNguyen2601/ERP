using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services.Reporting;

namespace ERP.Web.Services;

[Flags]
public enum TFilter { None = 0, Range = 1, Month = 2, Year = 4, At = 8, Category = 16, Department = 32, Warehouse = 64, ItemSearch = 128, Vendor = 256, Customer = 512 }

public record TCol(string Header, FieldKind Kind);
public record FilterSelect(string Name, string Label, List<(string Value, string Text)> Options, string? Selected, bool All = false);

/// <summary>Bảng báo cáo dùng chung cho các báo cáo tài sản: cột, dòng, dòng tổng, bộ lọc, liên kết từng dòng</summary>
public class ReportTable
{
    public string Action { get; set; } = "";
    /// <summary>Thanh điều hướng của phân hệ hiển thị trên báo cáo</summary>
    public string Nav { get; set; } = "_FaNav";
    public string Title { get; set; } = "";
    public List<string> Sub { get; set; } = new();
    public List<TCol> Cols { get; set; } = new();
    public List<object?[]> Rows { get; set; } = new();
    /// <summary>Liên kết của ô đầu tiên (null: không có)</summary>
    public List<string?> Links { get; set; } = new();
    /// <summary>"" thường · "grp" dòng nhóm · "sub" dòng cộng nhóm</summary>
    public List<string> Styles { get; set; } = new();
    public object?[]? Totals { get; set; }
    public TFilter Filters { get; set; }
    public List<FilterSelect> Selects { get; set; } = new();
    public string? Note { get; set; }
    /// <summary>Nút thao tác POST hiển thị dưới bảng (đường dẫn, nhãn, câu hỏi xác nhận, tham số ẩn)</summary>
    public List<(string Url, string Text, string Confirm, Dictionary<string, string> Args)> PostActions { get; set; } = new();
    public string ExportName { get; set; } = "Bao_cao";
    public AssetQuery Query { get; set; } = new();
    public List<(string Value, string Text)> Categories { get; set; } = new();
    public List<string> Departments { get; set; } = new();
    public List<(string Value, string Text)> Warehouses { get; set; } = new();
    public List<(string Value, string Text)> Vendors { get; set; } = new();
    public List<(string Value, string Text)> Customers { get; set; } = new();

    public void Add(object?[] row, string? link = null, string style = "") { Rows.Add(row); Links.Add(link); Styles.Add(style); }
}

public class AssetQuery
{
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public DateTime At { get; set; }
    public int? CategoryId { get; set; }
    public string? Department { get; set; }
    public string? Type { get; set; }
    public string? GroupBy { get; set; }
    public int? WarehouseId { get; set; }
    public int? VendorId { get; set; }
    public int? CustomerId { get; set; }
    public string? ItemQuery { get; set; }

    public static AssetQuery Create(DateTime? from, DateTime? to, int? year, int? month, DateTime? at, int? categoryId, string? department, string? type, string? groupBy, int? warehouseId = null, string? item = null, int? vendorId = null, int? customerId = null)
    {
        var today = DateTime.Today; var t = (to ?? today).Date;
        return new AssetQuery
        {
            To = t, From = (from ?? new DateTime(t.Year, 1, 1)).Date, Year = year ?? today.Year, Month = month is >= 1 and <= 12 ? month.Value : today.Month, At = (at ?? today).Date,
            CategoryId = categoryId, Department = string.IsNullOrWhiteSpace(department) ? null : department.Trim(), Type = type, GroupBy = groupBy, WarehouseId = warehouseId, VendorId = vendorId, CustomerId = customerId, ItemQuery = string.IsNullOrWhiteSpace(item) ? null : item.Trim()
        };
    }
}

/// <summary>Các báo cáo kế toán tài sản cố định và công cụ dụng cụ</summary>
public class AssetReportService
{
    private readonly ErpDbContext _db;
    public AssetReportService(ErpDbContext db) => _db = db;

    public static readonly (string Key, string Label)[] TxTypes =
    {
        ("increase", "Ghi tăng tài sản"), ("depreciation", "Trích khấu hao"), ("transfer", "Điều chuyển"), ("disposal", "Thanh lý"), ("proposal", "Đề nghị thanh lý"),
        ("count", "Kiểm kê"), ("tool-in", "Ghi tăng CCDC"), ("tool-alloc", "Phân bổ CCDC")
    };

    private static DateTime MonthEnd(int y, int m) => new DateTime(y, m, 1).AddMonths(1).AddDays(-1);

    private record Dep(DateTime End, decimal Amount);

    private class Data
    {
        public List<FixedAsset> Assets = new();
        public Dictionary<int, List<Dep>> Lines = new();
        public decimal Initial(FixedAsset a) { var s = Lines.TryGetValue(a.Id, out var l) ? l.Sum(x => x.Amount) : 0; return a.AccumulatedDepreciation - s; }
        /// <summary>Hao mòn lũy kế tại cuối ngày: số dư đầu kỳ khai báo + khấu hao các kỳ đã trích đến ngày đó</summary>
        public decimal AccumAt(FixedAsset a, DateTime date) => Initial(a) + (Lines.GetValueOrDefault(a.Id)?.Where(l => l.End <= date).Sum(l => l.Amount) ?? 0);
        public decimal DepIn(FixedAsset a, DateTime from, DateTime to) => Lines.GetValueOrDefault(a.Id)?.Where(l => l.End >= from && l.End <= to).Sum(l => l.Amount) ?? 0;
        /// <summary>Tài sản còn trong sổ tại ngày (đã ghi tăng và chưa thanh lý)</summary>
        public static bool Alive(FixedAsset a, DateTime date) => a.AcquisitionDate.Date <= date && !(a.Status == AssetStatus.Disposed && a.DisposalDate != null && a.DisposalDate.Value.Date <= date);
    }

    private async Task<Data> LoadAsync(AssetQuery q)
    {
        var assets = _db.FixedAssets.Include(a => a.Category).AsNoTracking().AsQueryable();
        if (q.CategoryId != null) assets = assets.Where(a => a.CategoryId == q.CategoryId);
        if (q.Department != null) assets = assets.Where(a => a.Department == q.Department);
        var d = new Data { Assets = await assets.OrderBy(a => a.Code).ToListAsync() };
        var ids = d.Assets.Select(a => a.Id).ToList();
        var lines = await _db.DepreciationLines.AsNoTracking().Where(l => ids.Contains(l.FixedAssetId)).Select(l => new { l.FixedAssetId, l.Amount, l.DepreciationRun!.Year, l.DepreciationRun.Month }).ToListAsync();
        d.Lines = lines.GroupBy(l => l.FixedAssetId).ToDictionary(g => g.Key, g => g.Select(l => new Dep(MonthEnd(l.Year, l.Month), l.Amount)).ToList());
        return d;
    }

    private async Task<ReportTable> NewAsync(string action, string title, string exportName, AssetQuery q, TFilter filters)
    {
        var t = new ReportTable { Action = action, Title = title, ExportName = exportName, Query = q, Filters = filters };
        if (filters.HasFlag(TFilter.Category)) t.Categories = (await _db.AssetCategories.OrderBy(c => c.Code).Select(c => new { c.Id, c.Code, c.Name }).ToListAsync()).Select(c => (c.Id.ToString(), $"{c.Code} – {c.Name}")).ToList();
        if (filters.HasFlag(TFilter.Department)) t.Departments = await _db.FixedAssets.Where(a => a.Department != null && a.Department != "").Select(a => a.Department!).Distinct().OrderBy(x => x).ToListAsync();
        return t;
    }

    private static string AssetUrl(int id) => $"/Assets/Details/{id}";

    // ------------------------------------------------------------------ Danh sách giao dịch tài sản
    public async Task<ReportTable> TransactionsAsync(AssetQuery q)
    {
        var t = await NewAsync("Transactions", "DANH SÁCH GIAO DỊCH TÀI SẢN", "Giao_dich_tai_san", q, TFilter.Range);
        t.Sub.Add($"Từ ngày {q.From:dd/MM/yyyy} đến ngày {q.To:dd/MM/yyyy}");
        t.Selects.Add(new FilterSelect("type", "Loại giao dịch", TxTypes.Select(x => (x.Key, x.Label)).ToList(), q.Type));
        t.Cols = new() { new("Số chứng từ", FieldKind.Text), new("Ngày", FieldKind.Date), new("Loại giao dịch", FieldKind.Text), new("Mã tài sản", FieldKind.Text), new("Tên tài sản", FieldKind.Text), new("Diễn giải", FieldKind.Text), new("Số tiền", FieldKind.Money) };
        var rows = new List<(DateTime Date, string Type, object?[] Row, string? Link)>();
        bool Want(string k) => string.IsNullOrEmpty(q.Type) || q.Type == k;
        string Lbl(string k) => TxTypes.First(x => x.Key == k).Label;
        var assets = await _db.FixedAssets.AsNoTracking().ToListAsync(); var byId = assets.ToDictionary(a => a.Id);
        if (Want("increase")) foreach (var a in assets.Where(a => a.AcquisitionDate.Date >= q.From && a.AcquisitionDate.Date <= q.To)) rows.Add((a.AcquisitionDate, "increase", new object?[] { a.Code, a.AcquisitionDate, Lbl("increase"), a.Code, a.Name, $"Ghi tăng nguyên giá, khấu hao {a.UsefulLifeMonths} tháng", a.OriginalCost }, AssetUrl(a.Id)));
        if (Want("disposal")) foreach (var a in assets.Where(a => a.Status == AssetStatus.Disposed && a.DisposalDate != null && a.DisposalDate.Value.Date >= q.From && a.DisposalDate.Value.Date <= q.To)) rows.Add((a.DisposalDate!.Value, "disposal", new object?[] { a.Code, a.DisposalDate, Lbl("disposal"), a.Code, a.Name, $"Thanh lý – giá trị còn lại {a.NetBookValue.ToMoney()}, thu thanh lý {(a.DisposalValue ?? 0).ToMoney()}", a.OriginalCost }, AssetUrl(a.Id)));
        if (Want("proposal")) foreach (var a in assets.Where(a => a.DisposalProposed && a.DisposalProposalDate != null && a.DisposalProposalDate.Value.Date >= q.From && a.DisposalProposalDate.Value.Date <= q.To)) rows.Add((a.DisposalProposalDate!.Value, "proposal", new object?[] { "ĐNTL-" + a.Code, a.DisposalProposalDate, Lbl("proposal"), a.Code, a.Name, a.DisposalProposalReason, a.NetBookValue }, "/AssetReports/Disposals"));
        if (Want("depreciation"))
            foreach (var r in await _db.DepreciationRuns.AsNoTracking().ToListAsync()) { var d = MonthEnd(r.Year, r.Month); if (d >= q.From && d <= q.To) rows.Add((d, "depreciation", new object?[] { $"KH{r.Month:00}{r.Year % 100:00}", d, Lbl("depreciation"), null, null, $"Trích khấu hao tháng {r.Month:00}/{r.Year}", r.Total }, $"/AssetReports/Depreciation?year={r.Year}&month={r.Month}")); }
        if (Want("transfer"))
            foreach (var x in await _db.AssetTransfers.AsNoTracking().Where(x => x.Date >= q.From && x.Date <= q.To).ToListAsync()) { var a = byId.GetValueOrDefault(x.FixedAssetId); rows.Add((x.Date, "transfer", new object?[] { $"ĐC-{x.Id:00000}", x.Date, Lbl("transfer"), a?.Code, a?.Name, $"{x.FromDepartment ?? "—"} → {x.ToDepartment ?? "—"}{(string.IsNullOrWhiteSpace(x.Note) ? "" : " – " + x.Note)}", a?.OriginalCost }, "/Tools/Transfers")); }
        if (Want("count"))
            foreach (var c in await _db.AssetCounts.AsNoTracking().Include(c => c.Lines).Where(c => c.Date >= q.From && c.Date <= q.To).ToListAsync()) rows.Add((c.Date, "count", new object?[] { c.Number, c.Date, Lbl("count"), null, null, $"{c.Title} ({c.Lines.Count} tài sản, {c.Lines.Count(l => l.Result != AssetCountResult.Found)} chênh lệch) – {c.Status.GetDisplayName()}", c.Lines.Sum(l => l.BookNetValue) }, $"/AssetCounts/Details/{c.Id}"));
        if (Want("tool-in")) foreach (var x in await _db.ToolItems.AsNoTracking().Where(x => x.StartDate >= q.From && x.StartDate <= q.To).ToListAsync()) rows.Add((x.StartDate, "tool-in", new object?[] { x.Code, x.StartDate, Lbl("tool-in"), x.Code, x.Name, $"Ghi tăng CCDC SL {x.Quantity:N0}, phân bổ {x.Months} tháng", x.Cost }, "/Tools"));
        if (Want("tool-alloc"))
            foreach (var r in await _db.ToolAllocationRuns.AsNoTracking().ToListAsync()) { var d = MonthEnd(r.Year, r.Month); if (d >= q.From && d <= q.To) rows.Add((d, "tool-alloc", new object?[] { $"PBCC{r.Month:00}{r.Year % 100:00}", d, Lbl("tool-alloc"), null, null, $"Phân bổ CCDC tháng {r.Month:00}/{r.Year}", r.Total }, $"/AssetReports/ToolCalc?year={r.Year}&month={r.Month}")); }
        foreach (var r in rows.OrderByDescending(r => r.Date).ThenBy(r => r.Row[0]?.ToString())) t.Add(r.Row, r.Link);
        return t;
    }

    // ------------------------------------------------------------------ Bảng tính khấu hao tài sản cố định
    public record DepRow(FixedAsset Asset, decimal Opening, decimal Amount, decimal Closing);

    public async Task<List<DepRow>> DepreciationRowsAsync(AssetQuery q)
    {
        var d = await LoadAsync(q); var start = new DateTime(q.Year, q.Month, 1); var end = MonthEnd(q.Year, q.Month);
        var posted = await _db.DepreciationRuns.AnyAsync(r => r.Year == q.Year && r.Month == q.Month);
        var rows = new List<DepRow>();
        foreach (var a in d.Assets)
        {
            if (!Data.Alive(a, end) || (a.Status == AssetStatus.Disposed && a.DisposalDate != null && a.DisposalDate.Value.Date < start)) continue;
            var opening = d.AccumAt(a, start.AddDays(-1)); decimal amt;
            if (posted) amt = d.DepIn(a, start, end);
            else amt = a.DepreciationStartDate.Date <= end && a.Status != AssetStatus.Disposed ? Math.Max(0, Math.Min(a.MonthlyDepreciation, a.OriginalCost - opening)) : 0;
            rows.Add(new DepRow(a, opening, amt, opening + amt));
        }
        return rows;
    }

    private async Task<(bool Posted, string Label)> DepStateAsync(AssetQuery q)
    {
        var posted = await _db.DepreciationRuns.AnyAsync(r => r.Year == q.Year && r.Month == q.Month);
        return (posted, posted ? "Đã trích khấu hao và ghi sổ" : "Dự kiến – chưa trích khấu hao kỳ này");
    }

    public async Task<ReportTable> DepreciationAsync(AssetQuery q)
    {
        var t = await NewAsync("Depreciation", "BẢNG TÍNH KHẤU HAO TÀI SẢN CỐ ĐỊNH", "Bang_tinh_khau_hao_TSCD", q, TFilter.Month | TFilter.Category | TFilter.Department);
        var (_, label) = await DepStateAsync(q);
        t.Sub.Add($"Tháng {q.Month:00}/{q.Year} – {label}");
        t.Cols = new() { new("Mã tài sản", FieldKind.Text), new("Tên tài sản", FieldKind.Text), new("Nhóm", FieldKind.Text), new("Bộ phận", FieldKind.Text), new("Ngày bắt đầu KH", FieldKind.Date), new("Nguyên giá", FieldKind.Money), new("Số tháng KH", FieldKind.Number), new("Mức KH tháng", FieldKind.Money), new("Hao mòn đầu kỳ", FieldKind.Money), new("KH trong kỳ", FieldKind.Money), new("Hao mòn cuối kỳ", FieldKind.Money), new("Giá trị còn lại", FieldKind.Money) };
        var rows = await DepreciationRowsAsync(q);
        foreach (var r in rows) t.Add(new object?[] { r.Asset.Code, r.Asset.Name, r.Asset.Category?.Name, r.Asset.Department, r.Asset.DepreciationStartDate, r.Asset.OriginalCost, (decimal)r.Asset.UsefulLifeMonths, r.Asset.MonthlyDepreciation, r.Opening, r.Amount, r.Closing, r.Asset.OriginalCost - r.Closing }, AssetUrl(r.Asset.Id));
        t.Totals = new object?[] { "Tổng cộng", null, null, null, null, rows.Sum(r => r.Asset.OriginalCost), null, rows.Sum(r => r.Asset.MonthlyDepreciation), rows.Sum(r => r.Opening), rows.Sum(r => r.Amount), rows.Sum(r => r.Closing), rows.Sum(r => r.Asset.OriginalCost - r.Closing) };
        return t;
    }

    public async Task<ReportTable> DepreciationByGroupAsync(AssetQuery q)
    {
        var byCat = q.GroupBy == "category";
        var t = await NewAsync("DepreciationByGroup", "BẢNG TÍNH KHẤU HAO TSCĐ THEO " + (byCat ? "NHÓM TÀI SẢN" : "BỘ PHẬN SỬ DỤNG"), "Bang_tinh_khau_hao_theo_nhom", q, TFilter.Month | TFilter.Category | TFilter.Department);
        var (_, label) = await DepStateAsync(q);
        t.Sub.Add($"Tháng {q.Month:00}/{q.Year} – {label}");
        t.Selects.Add(new FilterSelect("groupBy", "Nhóm theo", new() { ("department", "Bộ phận sử dụng"), ("category", "Nhóm tài sản") }, byCat ? "category" : "department"));
        t.Cols = new() { new(byCat ? "Nhóm tài sản" : "Bộ phận sử dụng", FieldKind.Text), new("Số tài sản", FieldKind.Number), new("Nguyên giá", FieldKind.Money), new("Hao mòn đầu kỳ", FieldKind.Money), new("KH trong kỳ", FieldKind.Money), new("Hao mòn cuối kỳ", FieldKind.Money), new("Giá trị còn lại", FieldKind.Money), new("TK chi phí khấu hao", FieldKind.Text) };
        var rows = await DepreciationRowsAsync(q);
        var exp = await _db.AssetCategories.Include(c => c.ExpenseAccount).AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.ExpenseAccount != null ? c.ExpenseAccount.Code : "");
        foreach (var g in rows.GroupBy(r => byCat ? r.Asset.Category?.Name ?? "(chưa phân nhóm)" : string.IsNullOrWhiteSpace(r.Asset.Department) ? "(chưa gán bộ phận)" : r.Asset.Department!).OrderBy(g => g.Key))
            t.Add(new object?[] { g.Key, (decimal)g.Count(), g.Sum(r => r.Asset.OriginalCost), g.Sum(r => r.Opening), g.Sum(r => r.Amount), g.Sum(r => r.Closing), g.Sum(r => r.Asset.OriginalCost - r.Closing),
                string.Join(", ", g.Select(r => exp.GetValueOrDefault(r.Asset.CategoryId ?? 0) ?? "").Where(x => x != "").Distinct()) });
        t.Totals = new object?[] { "Tổng cộng", (decimal)rows.Count, rows.Sum(r => r.Asset.OriginalCost), rows.Sum(r => r.Opening), rows.Sum(r => r.Amount), rows.Sum(r => r.Closing), rows.Sum(r => r.Asset.OriginalCost - r.Closing), null };
        return t;
    }

    // ------------------------------------------------------------------ Sổ tài sản
    public async Task<ReportTable> LedgerAsync(AssetQuery q)
    {
        var t = await NewAsync("Ledger", "SỔ TÀI SẢN CỐ ĐỊNH", "So_tai_san_co_dinh", q, TFilter.Range | TFilter.Category | TFilter.Department);
        t.Sub.Add($"Từ ngày {q.From:dd/MM/yyyy} đến ngày {q.To:dd/MM/yyyy}");
        t.Cols = new() { new("Mã tài sản", FieldKind.Text), new("Tên tài sản", FieldKind.Text), new("Nhóm", FieldKind.Text), new("Bộ phận", FieldKind.Text), new("Số serial / biển số", FieldKind.Text), new("Ngày mua", FieldKind.Date), new("Ngày đưa vào SD", FieldKind.Date), new("Nguyên giá", FieldKind.Money), new("Tỷ lệ KH năm (%)", FieldKind.Percent),
            new("Hao mòn đầu kỳ", FieldKind.Money), new("KH trong kỳ", FieldKind.Money), new("Hao mòn cuối kỳ", FieldKind.Money), new("Giá trị còn lại", FieldKind.Money), new("Ghi giảm", FieldKind.Text) };
        var d = await LoadAsync(q); var before = q.From.AddDays(-1);
        var list = d.Assets.Where(a => a.AcquisitionDate.Date <= q.To && !(a.Status == AssetStatus.Disposed && a.DisposalDate != null && a.DisposalDate.Value.Date < q.From)).ToList();
        decimal c = 0, o = 0, dp = 0, e = 0;
        foreach (var a in list)
        {
            var open = d.AccumAt(a, before); var dep = d.DepIn(a, q.From, q.To); var close = open + dep; var gone = a.Status == AssetStatus.Disposed && a.DisposalDate != null && a.DisposalDate.Value.Date <= q.To;
            c += a.OriginalCost; o += open; dp += dep; e += close;
            t.Add(new object?[] { a.Code, a.Name, a.Category?.Name, a.Department, a.SerialNo, a.AcquisitionDate, a.DepreciationStartDate, a.OriginalCost, Math.Round(1200m / Math.Max(1, a.UsefulLifeMonths), 2), open, dep, close, a.OriginalCost - close, gone ? $"Thanh lý {a.DisposalDate:dd/MM/yyyy}" : "" }, AssetUrl(a.Id));
        }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, null, null, null, c, null, o, dp, e, c - e, null };
        return t;
    }

    // ------------------------------------------------------------------ Bảng tổng hợp thông tin tài sản
    public async Task<ReportTable> InfoAsync(AssetQuery q)
    {
        var t = await NewAsync("Info", "BẢNG TỔNG HỢP THÔNG TIN TÀI SẢN", "Tong_hop_thong_tin_tai_san", q, TFilter.At | TFilter.Category | TFilter.Department);
        t.Sub.Add($"Tại ngày {q.At:dd/MM/yyyy}");
        t.Cols = new() { new("Mã tài sản", FieldKind.Text), new("Tên tài sản", FieldKind.Text), new("Bộ phận", FieldKind.Text), new("Số serial / biển số", FieldKind.Text), new("Ngày mua", FieldKind.Date), new("Thời gian KH (tháng)", FieldKind.Number), new("Nguyên giá", FieldKind.Money), new("Hao mòn lũy kế", FieldKind.Money), new("Giá trị còn lại", FieldKind.Money), new("Tình trạng", FieldKind.Text) };
        var d = await LoadAsync(q); decimal tc = 0, ta = 0; int n = 0;
        foreach (var g in d.Assets.Where(a => Data.Alive(a, q.At)).GroupBy(a => a.Category?.Name ?? "(chưa phân nhóm)").OrderBy(g => g.Key))
        {
            t.Add(new object?[] { "Nhóm: " + g.Key, null, null, null, null, null, null, null, null, null }, null, "grp");
            foreach (var a in g)
            {
                var acc = d.AccumAt(a, q.At); var st = a.DisposalProposed ? "Đề nghị thanh lý" : acc >= a.OriginalCost ? "Đã khấu hao hết" : "Đang sử dụng";
                t.Add(new object?[] { a.Code, a.Name, a.Department, a.SerialNo, a.AcquisitionDate, (decimal)a.UsefulLifeMonths, a.OriginalCost, acc, a.OriginalCost - acc, st }, AssetUrl(a.Id));
            }
            var gc = g.Sum(a => a.OriginalCost); var ga = g.Sum(a => d.AccumAt(a, q.At)); tc += gc; ta += ga; n += g.Count();
            t.Add(new object?[] { $"Cộng nhóm ({g.Count()} tài sản)", null, null, null, null, null, gc, ga, gc - ga, null }, null, "sub");
        }
        t.Totals = new object?[] { $"Tổng cộng ({n} tài sản)", null, null, null, null, null, tc, ta, tc - ta, null };
        return t;
    }

    // ------------------------------------------------------------------ Báo cáo tăng giảm tài sản cố định
    public async Task<ReportTable> MovementAsync(AssetQuery q)
    {
        var t = await NewAsync("Movement", "BÁO CÁO TĂNG GIẢM TÀI SẢN CỐ ĐỊNH", "Bao_cao_tang_giam_TSCD", q, TFilter.Range | TFilter.Category | TFilter.Department);
        t.Sub.Add($"Từ ngày {q.From:dd/MM/yyyy} đến ngày {q.To:dd/MM/yyyy}");
        t.Cols = new() { new("Mã tài sản", FieldKind.Text), new("Tên tài sản", FieldKind.Text), new("Nhóm", FieldKind.Text), new("Bộ phận", FieldKind.Text), new("Ngày", FieldKind.Date), new("Nguyên giá", FieldKind.Money), new("Hao mòn lũy kế", FieldKind.Money), new("Giá trị còn lại", FieldKind.Money), new("Giá trị thu hồi / ghi chú", FieldKind.Text) };
        var d = await LoadAsync(q);
        var inc = d.Assets.Where(a => a.AcquisitionDate.Date >= q.From && a.AcquisitionDate.Date <= q.To).OrderBy(a => a.AcquisitionDate).ToList();
        var dec = d.Assets.Where(a => a.Status == AssetStatus.Disposed && a.DisposalDate != null && a.DisposalDate.Value.Date >= q.From && a.DisposalDate.Value.Date <= q.To).OrderBy(a => a.DisposalDate).ToList();
        t.Add(new object?[] { "I. TĂNG TRONG KỲ", null, null, null, null, null, null, null, null }, null, "grp");
        foreach (var a in inc) { var acc = d.Initial(a); t.Add(new object?[] { a.Code, a.Name, a.Category?.Name, a.Department, a.AcquisitionDate, a.OriginalCost, acc, a.OriginalCost - acc, "Ghi tăng" + (acc > 0 ? " (có hao mòn đầu kỳ)" : "") }, AssetUrl(a.Id)); }
        t.Add(new object?[] { "Cộng tăng", null, null, null, null, inc.Sum(a => a.OriginalCost), inc.Sum(d.Initial), inc.Sum(a => a.OriginalCost - d.Initial(a)), null }, null, "sub");
        t.Add(new object?[] { "II. GIẢM TRONG KỲ", null, null, null, null, null, null, null, null }, null, "grp");
        foreach (var a in dec) t.Add(new object?[] { a.Code, a.Name, a.Category?.Name, a.Department, a.DisposalDate, a.OriginalCost, a.AccumulatedDepreciation, a.NetBookValue, $"Thu thanh lý {(a.DisposalValue ?? 0).ToMoney()}" }, AssetUrl(a.Id));
        t.Add(new object?[] { "Cộng giảm", null, null, null, null, dec.Sum(a => a.OriginalCost), dec.Sum(a => a.AccumulatedDepreciation), dec.Sum(a => a.NetBookValue), null }, null, "sub");
        t.Totals = new object?[] { "Tăng – giảm trong kỳ", null, null, null, null, inc.Sum(a => a.OriginalCost) - dec.Sum(a => a.OriginalCost), inc.Sum(d.Initial) - dec.Sum(a => a.AccumulatedDepreciation), inc.Sum(a => a.OriginalCost - d.Initial(a)) - dec.Sum(a => a.NetBookValue), null };
        return t;
    }

    // ------------------------------------------------------------------ Báo cáo tổng hợp tài sản cố định
    public async Task<ReportTable> OverviewAsync(AssetQuery q)
    {
        var t = await NewAsync("Overview", "BÁO CÁO TỔNG HỢP TÀI SẢN CỐ ĐỊNH", "Bao_cao_tong_hop_TSCD", q, TFilter.Range | TFilter.Department);
        t.Sub.Add($"Từ ngày {q.From:dd/MM/yyyy} đến ngày {q.To:dd/MM/yyyy}");
        t.Cols = new() { new("Nhóm tài sản", FieldKind.Text), new("Nguyên giá đầu kỳ", FieldKind.Money), new("Nguyên giá tăng", FieldKind.Money), new("Nguyên giá giảm", FieldKind.Money), new("Nguyên giá cuối kỳ", FieldKind.Money),
            new("Hao mòn đầu kỳ", FieldKind.Money), new("Khấu hao trong kỳ", FieldKind.Money), new("Hao mòn giảm", FieldKind.Money), new("Hao mòn cuối kỳ", FieldKind.Money), new("GTCL đầu kỳ", FieldKind.Money), new("GTCL cuối kỳ", FieldKind.Money) };
        var d = await LoadAsync(q); var before = q.From.AddDays(-1);
        var tot = new decimal[10];
        foreach (var g in d.Assets.GroupBy(a => a.Category?.Name ?? "(chưa phân nhóm)").OrderBy(g => g.Key))
        {
            decimal cOpen = 0, cInc = 0, cDec = 0, aOpen = 0, dep = 0, aDec = 0;
            foreach (var a in g)
            {
                var aliveBefore = Data.Alive(a, before); var inPeriod = a.AcquisitionDate.Date >= q.From && a.AcquisitionDate.Date <= q.To;
                var goneInPeriod = a.Status == AssetStatus.Disposed && a.DisposalDate != null && a.DisposalDate.Value.Date >= q.From && a.DisposalDate.Value.Date <= q.To;
                if (aliveBefore) { cOpen += a.OriginalCost; aOpen += d.AccumAt(a, before); }
                if (inPeriod) cInc += a.OriginalCost;
                if (goneInPeriod) { cDec += a.OriginalCost; aDec += a.AccumulatedDepreciation; }
                dep += d.DepIn(a, q.From, q.To) + (inPeriod ? d.Initial(a) : 0);   // hao mòn của tài sản ghi tăng có sẵn hao mòn tính vào tăng trong kỳ
            }
            var cClose = cOpen + cInc - cDec; var aClose = aOpen + dep - aDec;
            var row = new[] { cOpen, cInc, cDec, cClose, aOpen, dep, aDec, aClose, cOpen - aOpen, cClose - aClose };
            for (var i = 0; i < 10; i++) tot[i] += row[i];
            t.Add(new object?[] { g.Key }.Concat(row.Cast<object?>()).ToArray());
        }
        t.Totals = new object?[] { "Tổng cộng" }.Concat(tot.Cast<object?>()).ToArray();
        t.Note = "Hao mòn tăng gồm khấu hao đã trích trong kỳ và hao mòn sẵn có của tài sản ghi tăng trong kỳ.";
        return t;
    }

    // ------------------------------------------------------------------ Bảng kê chi tiết đề nghị thanh lý TSCĐ
    public async Task<ReportTable> DisposalsAsync(AssetQuery q)
    {
        var t = await NewAsync("Disposals", "BẢNG KÊ CHI TIẾT ĐỀ NGHỊ THANH LÝ TÀI SẢN CỐ ĐỊNH", "De_nghi_thanh_ly_TSCD", q, TFilter.Range | TFilter.Department);
        t.Sub.Add($"Ngày đề nghị từ {q.From:dd/MM/yyyy} đến {q.To:dd/MM/yyyy}");
        t.Cols = new() { new("Mã tài sản", FieldKind.Text), new("Tên tài sản", FieldKind.Text), new("Bộ phận", FieldKind.Text), new("Ngày đề nghị", FieldKind.Date), new("Lý do đề nghị", FieldKind.Text), new("Nguyên giá", FieldKind.Money), new("Hao mòn lũy kế", FieldKind.Money), new("Giá trị còn lại", FieldKind.Money), new("Tình trạng xử lý", FieldKind.Text) };
        var items = _db.FixedAssets.AsNoTracking().Where(a => a.DisposalProposed && a.DisposalProposalDate >= q.From && a.DisposalProposalDate <= q.To);
        if (q.Department != null) items = items.Where(a => a.Department == q.Department);
        var list = await items.OrderBy(a => a.DisposalProposalDate).ThenBy(a => a.Code).ToListAsync();
        foreach (var a in list) t.Add(new object?[] { a.Code, a.Name, a.Department, a.DisposalProposalDate, a.DisposalProposalReason, a.OriginalCost, a.AccumulatedDepreciation, a.NetBookValue, a.Status == AssetStatus.Disposed ? $"Đã thanh lý {a.DisposalDate:dd/MM/yyyy}" : "Chờ thanh lý" }, AssetUrl(a.Id));
        t.Totals = new object?[] { $"Tổng cộng ({list.Count} tài sản)", null, null, null, null, list.Sum(a => a.OriginalCost), list.Sum(a => a.AccumulatedDepreciation), list.Sum(a => a.NetBookValue), null };
        return t;
    }

    // ------------------------------------------------------------------ Công cụ dụng cụ: dựng lại chi tiết kỳ cũ từ bút toán
    private async Task EnsureToolLinesAsync()
    {
        var withLines = await _db.ToolAllocationLines.Select(l => l.ToolAllocationRunId).Distinct().ToListAsync();
        var missing = await _db.ToolAllocationRuns.Where(r => !withLines.Contains(r.Id) && r.JournalEntryId != null).ToListAsync();
        if (missing.Count == 0) return;
        var codes = await _db.ToolItems.ToDictionaryAsync(t => t.Code, t => t.Id);
        foreach (var r in missing)
        {
            var jl = await _db.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == r.JournalEntryId && l.Debit > 0 && l.Description != null).Select(l => new { l.Description, l.Debit }).ToListAsync();
            foreach (var g in jl.GroupBy(l => l.Description!)) if (codes.TryGetValue(g.Key, out var tid)) _db.ToolAllocationLines.Add(new ToolAllocationLine { ToolAllocationRunId = r.Id, ToolItemId = tid, Amount = g.Sum(x => x.Debit) });
        }
        await _db.SaveChangesAsync();
    }

    private record ToolMonth(int Y, int M, int ToolId, decimal Amount);

    private async Task<List<ToolMonth>> ToolLinesAsync()
    {
        await EnsureToolLinesAsync();
        return await _db.ToolAllocationLines.AsNoTracking().Join(_db.ToolAllocationRuns, l => l.ToolAllocationRunId, r => r.Id, (l, r) => new ToolMonth(r.Year, r.Month, l.ToolItemId, l.Amount)).ToListAsync();
    }

    public async Task<ReportTable> ToolCalcAsync(AssetQuery q)
    {
        var t = await NewAsync("ToolCalc", "BẢNG TÍNH PHÂN BỔ CÔNG CỤ DỤNG CỤ", "Bang_tinh_phan_bo_CCDC", q, TFilter.Month | TFilter.Department);
        var posted = await _db.ToolAllocationRuns.AnyAsync(r => r.Year == q.Year && r.Month == q.Month);
        t.Sub.Add($"Tháng {q.Month:00}/{q.Year} – {(posted ? "Đã phân bổ và ghi sổ" : "Dự kiến – chưa phân bổ kỳ này")}");
        t.Cols = new() { new("Mã CCDC", FieldKind.Text), new("Tên công cụ dụng cụ", FieldKind.Text), new("Bộ phận", FieldKind.Text), new("Số lượng", FieldKind.Qty), new("Tổng giá trị", FieldKind.Money), new("Số tháng PB", FieldKind.Number), new("Mức PB tháng", FieldKind.Money), new("Đã phân bổ đầu kỳ", FieldKind.Money), new("PB trong kỳ", FieldKind.Money), new("Đã phân bổ cuối kỳ", FieldKind.Money), new("Còn lại", FieldKind.Money), new("TK chi phí", FieldKind.Text) };
        var lines = await ToolLinesAsync(); var end = MonthEnd(q.Year, q.Month); var key = q.Year * 12 + q.Month;
        var tools = _db.ToolItems.Include(x => x.ExpenseAccount).AsNoTracking().Where(x => x.StartDate <= end);
        if (q.Department != null) tools = tools.Where(x => x.Department == q.Department);
        var list = await tools.OrderBy(x => x.Code).ToListAsync(); decimal tc = 0, to = 0, ta = 0, tcl = 0, tm = 0;
        foreach (var x in list)
        {
            var my = lines.Where(l => l.ToolId == x.Id);
            var laterOrThis = my.Where(l => l.Y * 12 + l.M >= key).Sum(l => l.Amount);
            var opening = x.Allocated - laterOrThis; var amt = my.Where(l => l.Y * 12 + l.M == key).Sum(l => l.Amount);
            if (!posted && x.Status == ToolStatus.InUse) amt = Math.Max(0, Math.Min(x.Monthly, x.Cost - opening));
            if (opening >= x.Cost && amt == 0 && !my.Any(l => l.Y * 12 + l.M == key)) continue;   // đã phân bổ hết từ trước
            var close = opening + amt; tc += x.Cost; to += opening; ta += amt; tcl += close; tm += x.Monthly;
            t.Add(new object?[] { x.Code, x.Name, x.Department, x.Quantity, x.Cost, (decimal)x.Months, x.Monthly, opening, amt, close, x.Cost - close, x.ExpenseAccount?.Code }, "/Tools");
        }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, tc, null, tm, to, ta, tcl, tc - tcl, null };
        return t;
    }

    public async Task<ReportTable> ToolDetailAsync(AssetQuery q)
    {
        var t = await NewAsync("ToolDetail", "BẢNG CHI TIẾT PHÂN BỔ CÔNG CỤ DỤNG CỤ", "Chi_tiet_phan_bo_CCDC", q, TFilter.Year | TFilter.Department);
        t.Sub.Add($"Năm {q.Year}");
        t.Cols = new List<TCol> { new("Mã CCDC", FieldKind.Text), new("Tên công cụ dụng cụ", FieldKind.Text), new("Bộ phận", FieldKind.Text), new("Tổng giá trị", FieldKind.Money), new("Đã PB đầu năm", FieldKind.Money) }
            .Concat(Enumerable.Range(1, 12).Select(m => new TCol($"Tháng {m}", FieldKind.Money))).Concat(new[] { new TCol("Cộng năm", FieldKind.Money), new TCol("Còn lại cuối năm", FieldKind.Money) }).ToList();
        var lines = await ToolLinesAsync();
        var tools = _db.ToolItems.AsNoTracking().Where(x => x.StartDate <= new DateTime(q.Year, 12, 31));
        if (q.Department != null) tools = tools.Where(x => x.Department == q.Department);
        var sums = new decimal[16];
        foreach (var x in await tools.OrderBy(x => x.Code).ToListAsync())
        {
            var my = lines.Where(l => l.ToolId == x.Id).ToList();
            var open = x.Allocated - my.Where(l => l.Y >= q.Year).Sum(l => l.Amount);
            var months = Enumerable.Range(1, 12).Select(m => my.Where(l => l.Y == q.Year && l.M == m).Sum(l => l.Amount)).ToArray(); var year = months.Sum();
            if (open >= x.Cost && year == 0) continue;
            var row = new decimal[] { x.Cost, open }.Concat(months).Concat(new[] { year, x.Cost - open - year }).ToArray();
            for (var i = 0; i < row.Length; i++) sums[i] += row[i];
            t.Add(new object?[] { x.Code, x.Name, x.Department }.Concat(row.Cast<object?>()).ToArray(), "/Tools");
        }
        t.Totals = new object?[] { "Tổng cộng", null, null }.Concat(sums.Cast<object?>()).ToArray();
        return t;
    }
}
