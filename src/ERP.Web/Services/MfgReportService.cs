using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services.Reporting;

namespace ERP.Web.Services;

/// <summary>Báo cáo sản xuất: báo cáo sản xuất, so sánh kế hoạch – thực tế, cảnh báo, lịch năng lực, tải công suất, cổng kiểm tra đơn, giá thành kế hoạch, WIP</summary>
public class MfgReportService
{
    private readonly ErpDbContext _db; private readonly MfgCenterService _center; private readonly BomService _boms; private readonly AccountingService _acc;
    public MfgReportService(ErpDbContext db, MfgCenterService center, BomService boms, AccountingService acc) { _db = db; _center = center; _boms = boms; _acc = acc; }

    private static string Range(AssetQuery q) => $"Từ ngày {q.From:dd/MM/yyyy} đến ngày {q.To:dd/MM/yyyy}";
    private static ReportTable New(string action, string title, string exportName, AssetQuery q, TFilter filters) => new() { Action = action, Title = title, ExportName = exportName, Query = q, Filters = filters, Nav = "_MfgCenterNav" };
    private static readonly ProductionStatus[] Open = { ProductionStatus.Draft, ProductionStatus.PendingApproval, ProductionStatus.Approved, ProductionStatus.Released, ProductionStatus.InProgress };

    // ------------------------------------------------------------------ báo cáo sản xuất
    public async Task<ReportTable> ProductionAsync(AssetQuery q)
    {
        var t = New("Production", "BÁO CÁO SẢN XUẤT", "Bao_cao_san_xuat", q, TFilter.Range | TFilter.ItemSearch); t.Sub.Add(Range(q) + " · lệnh có ngày bắt đầu trong kỳ");
        t.Selects.Add(new FilterSelect("type", "Trạng thái", Enum.GetValues<ProductionStatus>().Select(x => (((int)x).ToString(), x.GetDisplayName())).ToList(), q.Type, true));
        t.Cols = new() { new("Số lệnh SX", FieldKind.Text), new("Thành phẩm", FieldKind.Text), new("Bắt đầu", FieldKind.Date), new("Hạn hoàn thành", FieldKind.Date), new("Hoàn thành", FieldKind.Date), new("SL kế hoạch", FieldKind.Qty), new("SL hoàn thành", FieldKind.Qty), new("Phế phẩm", FieldKind.Qty), new("% hoàn thành", FieldKind.Percent), new("Tỷ lệ phế (%)", FieldKind.Percent), new("Trễ hạn (ngày)", FieldKind.Number), new("Tổng chi phí", FieldKind.Money), new("Giá thành đơn vị", FieldKind.Money), new("Trạng thái", FieldKind.Text) };
        var orders = _db.ProductionOrders.AsNoTracking().Include(p => p.Item).Where(p => p.StartDate >= q.From && p.StartDate <= q.To && p.Status != ProductionStatus.Cancelled);
        if (int.TryParse(q.Type, out var st)) orders = orders.Where(p => (int)p.Status == st);
        var tk = (q.ItemQuery ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); var list = (await orders.OrderBy(p => p.StartDate).ThenBy(p => p.Number).ToListAsync()).Where(p => tk.Length == 0 || tk.Any(x => p.Item!.Code.Contains(x, StringComparison.OrdinalIgnoreCase) || p.Item.Name.Contains(x, StringComparison.OrdinalIgnoreCase))).ToList();
        var ids = list.Select(p => p.Id).ToList(); var scrap = (await _db.ProductionOutputs.AsNoTracking().Where(o => ids.Contains(o.ProductionOrderId)).GroupBy(o => o.ProductionOrderId).Select(g => new { g.Key, S = g.Sum(x => x.ScrapQty), G = g.Sum(x => x.GoodQty) }).ToListAsync()).ToDictionary(x => x.Key);
        decimal tq = 0, tc = 0, ts = 0, tcost = 0;
        foreach (var p in list)
        {
            var s = scrap.GetValueOrDefault(p.Id); var done = p.CompletedQty > 0 ? p.CompletedQty : s?.G ?? 0; var sc = s?.S ?? 0; var late = p.Status is ProductionStatus.Completed or ProductionStatus.Closed ? Math.Max(0, ((p.CompletedDate ?? p.DueDate) - p.DueDate).Days) : Math.Max(0, (DateTime.Today - p.DueDate).Days);
            tq += p.Quantity; tc += done; ts += sc; tcost += p.TotalCost;
            t.Add(new object?[] { p.Number, p.Item?.Code + " – " + p.Item?.Name, p.StartDate, p.DueDate, p.CompletedDate, p.Quantity, done, sc, p.Quantity == 0 ? 0m : Math.Round(done * 100 / p.Quantity, 1), done + sc == 0 ? 0m : Math.Round(sc * 100 / (done + sc), 1), (decimal)late, p.TotalCost, p.UnitCost, p.Status.GetDisplayName() }, $"/Production/Details/{p.Id}");
        }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, null, tq, tc, ts, tq == 0 ? 0m : Math.Round(tc * 100 / tq, 1), tc + ts == 0 ? 0m : Math.Round(ts * 100 / (tc + ts), 1), null, tcost, null, null };
        return t;
    }

    // ------------------------------------------------------------------ so sánh kế hoạch – thực tế
    public async Task<ReportTable> PlanVsActualAsync(AssetQuery q)
    {
        var t = New("PlanVsActual", "BÁO CÁO SO SÁNH KẾ HOẠCH VÀ THỰC TẾ SẢN XUẤT", "So_sanh_ke_hoach_thuc_te", q, TFilter.Range); t.Sub.Add(Range(q));
        t.Cols = new() { new("Số lệnh SX", FieldKind.Text), new("Thành phẩm", FieldKind.Text), new("Bắt đầu KH", FieldKind.Date), new("Bắt đầu TT", FieldKind.Date), new("Kết thúc KH", FieldKind.Date), new("Kết thúc TT", FieldKind.Date), new("Chênh lệch kết thúc (ngày)", FieldKind.Number), new("SL kế hoạch", FieldKind.Qty), new("SL thực tế", FieldKind.Qty), new("Phút KH", FieldKind.Qty), new("Phút TT", FieldKind.Qty), new("Chênh lệch thời gian (%)", FieldKind.Percent) };
        var orders = await _db.ProductionOrders.AsNoTracking().Include(p => p.Item).Include(p => p.Operations).Where(p => p.StartDate >= q.From && p.StartDate <= q.To && p.Status != ProductionStatus.Cancelled && p.Status != ProductionStatus.Draft).OrderBy(p => p.StartDate).ThenBy(p => p.Number).ToListAsync();
        foreach (var p in orders)
        {
            var ops = p.Operations; var ps = ops.Where(o => o.PlannedStart != null).Select(o => o.PlannedStart).Min() ?? p.StartDate; var pe = ops.Where(o => o.PlannedEnd != null).Select(o => o.PlannedEnd).Max() ?? p.DueDate;
            var asx = ops.Where(o => o.StartedAt != null).Select(o => o.StartedAt).Min(); var aex = p.CompletedDate ?? ops.Where(o => o.FinishedAt != null).Select(o => o.FinishedAt).Max();
            var pm = ops.Sum(o => o.PlannedMinutes); var am = ops.Sum(o => o.ActualMinutes);
            t.Add(new object?[] { p.Number, p.Item?.Code + " – " + p.Item?.Name, ps, asx, pe, aex, aex == null ? null : (decimal)(aex.Value.Date - pe.Date).Days, p.Quantity, p.CompletedQty, pm, am, pm == 0 || am == 0 ? null : Math.Round((am - pm) * 100 / pm, 1) }, $"/Production/Details/{p.Id}");
        }
        t.Note = "Kế hoạch lấy theo lịch công đoạn (nếu đã lập lịch) hoặc ngày bắt đầu / hạn hoàn thành của lệnh; thực tế theo công đoạn đã chạy. Chênh lệch dương = trễ hơn kế hoạch.";
        return t;
    }

    // ------------------------------------------------------------------ cảnh báo sản xuất
    public async Task<ReportTable> AlertsAsync(AssetQuery q)
    {
        var t = New("Alerts", "CẢNH BÁO SẢN XUẤT", "Canh_bao_san_xuat", q, TFilter.None); t.Sub.Add($"Tại thời điểm {DateTime.Now:dd/MM/yyyy HH:mm}");
        t.Cols = new() { new("Mức độ", FieldKind.Text), new("Loại cảnh báo", FieldKind.Text), new("Đối tượng", FieldKind.Text), new("Nội dung", FieldKind.Text), new("Ngày liên quan", FieldKind.Date) };
        var today = DateTime.Today; var rows = new List<(int Sev, string Kind, string Obj, string Text, DateTime? Date, string? Url)>();
        foreach (var p in await _db.ProductionOrders.AsNoTracking().Include(x => x.Item).Where(x => Open.Contains(x.Status) && x.DueDate < today).ToListAsync())
            rows.Add((1, "Lệnh sản xuất quá hạn", p.Number, $"{p.Item?.Code}: trễ {(today - p.DueDate).Days} ngày, đã hoàn thành {p.CompletedQty:0.##}/{p.Quantity:0.##}", p.DueDate, $"/Production/Details/{p.Id}"));
        var stock = (await _db.StockLevels.GroupBy(s => s.ItemId).Select(g => new { g.Key, Q = g.Sum(x => x.Quantity) }).ToListAsync()).ToDictionary(x => x.Key, x => x.Q);
        var lines = await _db.ProductionOrderLines.AsNoTracking().Include(l => l.Item).Include(l => l.ProductionOrder).Where(l => (l.ProductionOrder!.Status == ProductionStatus.Approved || l.ProductionOrder.Status == ProductionStatus.Released) && l.RequiredQty > l.IssuedQty).ToListAsync();
        foreach (var g in lines.GroupBy(l => l.ItemId)) { var need = g.Sum(l => l.RequiredQty - l.IssuedQty); var have = stock.GetValueOrDefault(g.Key); if (need > have) rows.Add((1, "Thiếu nguyên vật liệu", g.First().Item?.Code ?? "?", $"Cần {need:0.##}, tồn {have:0.##}, thiếu {need - have:0.##} cho {string.Join(", ", g.Select(l => l.ProductionOrder!.Number).Distinct().Take(4))}", g.Min(l => l.ProductionOrder!.StartDate), "/Production/Mrp")); }
        foreach (var l in await _db.ResourceStatusLogs.AsNoTracking().Include(x => x.WorkCenter).Where(x => x.EndedAt == null && x.State == ResourceState.Down).ToListAsync())
            rows.Add((1, "Nguồn lực đang dừng", l.WorkCenter?.Name ?? "?", $"Dừng từ {l.StartedAt:dd/MM HH:mm}{(string.IsNullOrWhiteSpace(l.Reason) ? "" : " – " + l.Reason)}", l.StartedAt, "/Mes/Status"));
        var unconf = await _db.ProductionOutputs.AsNoTracking().Where(o => !o.Confirmed && o.Date < today).CountAsync(); if (unconf > 0) rows.Add((2, "Sản lượng chưa xác nhận", "Xác nhận sản xuất", $"{unconf} dòng sản lượng từ trước hôm nay chưa được xác nhận", null, "/MfgWorkflow/Confirmations"));
        foreach (var r in await _db.ProductionRequests.AsNoTracking().Include(x => x.Item).Where(x => x.Status == ProdRequestStatus.Pending && x.Date < today.AddDays(-2)).ToListAsync()) rows.Add((2, "Yêu cầu sản xuất chờ duyệt lâu", r.Number, $"{r.Item?.Code} SL {r.Quantity:0.##} chờ duyệt từ {r.Date:dd/MM}", r.Date, "/MfgWorkflow/Requests"));
        foreach (var r in await _db.ProductionRequests.AsNoTracking().Include(x => x.Item).Where(x => x.Status == ProdRequestStatus.Approved && x.RequiredDate < today.AddDays(3)).ToListAsync()) rows.Add((2, "Yêu cầu đã duyệt chưa lập lệnh", r.Number, $"{r.Item?.Code} cần trước {r.RequiredDate:dd/MM}", r.RequiredDate, "/MfgWorkflow/Requests"));
        foreach (var p in await _db.PlannedOrders.AsNoTracking().Include(x => x.Item).Where(x => (x.Status == PlannedOrderStatus.Planned || x.Status == PlannedOrderStatus.Firmed) && x.StartDate <= today).ToListAsync()) rows.Add((2, "Lệnh kế hoạch đến hạn phát lệnh", p.Number, $"{p.Kind.GetDisplayName()} {p.Item?.Code} SL {p.Quantity:0.##}", p.StartDate, "/MfgWorkflow/PlannedOrders"));
        foreach (var r in rows.OrderBy(r => r.Sev).ThenBy(r => r.Date)) t.Add(new object?[] { r.Sev == 1 ? "Nghiêm trọng" : "Lưu ý", r.Kind, r.Obj, r.Text, r.Date }, r.Url);
        t.Totals = new object?[] { $"{rows.Count} cảnh báo", null, null, null, null };
        return t;
    }

    // ------------------------------------------------------------------ lịch năng lực + tải công suất
    private async Task<List<(WorkCenter C, decimal DayHours)>> CentersAsync() => (await _db.WorkCenters.AsNoTracking().Where(w => w.IsActive && (w.Kind == ResourceKind.Line || w.Kind == ResourceKind.Machine)).OrderBy(w => w.Code).ToListAsync()).Select(c => (c, c.HoursPerDay * c.Efficiency / 100m * Math.Max(1, c.Workers) / Math.Max(1, c.Workers))).ToList();

    public async Task<ReportTable> CapacityCalendarAsync(AssetQuery q)
    {
        var t = New("CapacityCalendar", "LỊCH NĂNG LỰC SẢN XUẤT", "Lich_nang_luc", q, TFilter.Range); t.Sub.Add(Range(q));
        t.Cols = new() { new("Trạm / chuyền", FieldKind.Text), new("Số ngày làm việc", FieldKind.Number), new("Giờ làm / ngày", FieldKind.Qty), new("Hiệu suất (%)", FieldKind.Percent), new("Giờ hữu dụng / ngày", FieldKind.Qty), new("Giờ năng lực trong kỳ", FieldKind.Qty), new("Năng suất (SP/giờ)", FieldKind.Qty), new("Năng lực (SP) trong kỳ", FieldKind.Qty), new("Giờ dừng / bảo trì", FieldKind.Qty), new("Giờ năng lực còn lại", FieldKind.Qty) };
        var cal = await _center.WorkingHoursAsync(q.From, q.To); var workDays = cal.Count(d => d.Value > 0); var calHours = cal.Values.Sum();
        var logs = await _db.ResourceStatusLogs.AsNoTracking().Where(l => (l.State == ResourceState.Down || l.State == ResourceState.Maintenance) && l.StartedAt <= q.To.AddDays(1) && (l.EndedAt == null || l.EndedAt >= q.From)).ToListAsync();
        decimal th = 0, tu = 0, tdown = 0, tleft = 0;
        foreach (var (c, _) in await CentersAsync())
        {
            var hours = workDays == 0 ? 0 : calHours * c.Efficiency / 100m; var down = logs.Where(l => l.WorkCenterId == c.Id).Sum(l => (decimal)((l.EndedAt ?? DateTime.Now) < q.To.AddDays(1) ? (l.EndedAt ?? DateTime.Now) : q.To.AddDays(1)).Subtract(l.StartedAt > q.From ? l.StartedAt : q.From).TotalHours.Clamp0());
            var left = Math.Max(0, hours - down); th += hours; tu += hours * c.UnitsPerHour; tdown += down; tleft += left;
            t.Add(new object?[] { $"{c.Code} – {c.Name}", (decimal)workDays, c.HoursPerDay, c.Efficiency, c.DailyHours, hours, c.UnitsPerHour, hours * c.UnitsPerHour, down, left });
        }
        t.Totals = new object?[] { "Tổng cộng", (decimal)workDays, null, null, null, th, null, tu, tdown, tleft };
        t.Note = "Ngày làm việc theo Lịch làm việc nhà máy (ngày nghỉ, làm thêm đã khai báo). Giờ năng lực = số giờ làm việc trong kỳ × hiệu suất.";
        return t;
    }

    public async Task<ReportTable> CapacityLoadAsync(AssetQuery q)
    {
        var t = New("CapacityLoad", "BÁO CÁO TẢI CÔNG SUẤT", "Tai_cong_suat", q, TFilter.Range); t.Sub.Add(Range(q) + " · công đoạn chưa hoàn thành được xếp lịch trong kỳ");
        t.Cols = new() { new("Trạm / chuyền", FieldKind.Text), new("Số công đoạn", FieldKind.Number), new("Giờ tải kế hoạch", FieldKind.Qty), new("Giờ năng lực", FieldKind.Qty), new("Tải (%)", FieldKind.Percent), new("Giờ còn trống", FieldKind.Qty), new("Tình trạng", FieldKind.Text) };
        var cal = await _center.WorkingHoursAsync(q.From, q.To); var calHours = cal.Values.Sum();
        var ops = await _db.ProductionOperations.AsNoTracking().Include(o => o.ProductionOrder).Where(o => o.WorkCenterId != null && o.Status != OperationStatus.Done && o.ProductionOrder!.Status != ProductionStatus.Cancelled && o.ProductionOrder.Status != ProductionStatus.Completed && o.ProductionOrder.Status != ProductionStatus.Closed).ToListAsync();
        ops = ops.Where(o => { var d = (o.PlannedStart ?? o.ProductionOrder!.StartDate).Date; return d >= q.From.Date && d <= q.To.Date; }).ToList();
        decimal tl = 0, tc = 0;
        foreach (var (c, _) in await CentersAsync())
        {
            var mine = ops.Where(o => o.WorkCenterId == c.Id).ToList(); var load = mine.Sum(o => Math.Max(0, o.PlannedMinutes - o.ActualMinutes)) / 60m; var cap = calHours * c.Efficiency / 100m; var pct = cap == 0 ? (load > 0 ? 999m : 0m) : Math.Round(load * 100 / cap, 1); tl += load; tc += cap;
            t.Add(new object?[] { $"{c.Code} – {c.Name}", (decimal)mine.Count, Math.Round(load, 1), Math.Round(cap, 1), pct, Math.Max(0, Math.Round(cap - load, 1)), pct > 100 ? "Quá tải" : pct >= 85 ? "Gần đầy tải" : "Còn năng lực" });
        }
        t.Totals = new object?[] { "Tổng cộng", (decimal)ops.Count, Math.Round(tl, 1), Math.Round(tc, 1), tc == 0 ? 0m : Math.Round(tl * 100 / tc, 1), Math.Max(0, Math.Round(tc - tl, 1)), null };
        return t;
    }

    // ------------------------------------------------------------------ cổng kiểm tra đơn
    public async Task<ReportTable> OrderCheckAsync(AssetQuery q)
    {
        var t = New("OrderCheck", "CỔNG KIỂM TRA ĐƠN HÀNG", "Cong_kiem_tra_don", q, TFilter.None);
        var sos = await _db.SalesOrders.AsNoTracking().Include(o => o.Customer).Where(o => o.Status == SoStatus.Draft || o.Status == SoStatus.Confirmed || o.Status == SoStatus.PartiallyDelivered).OrderByDescending(o => o.Date).Take(100).ToListAsync();
        t.Selects.Add(new FilterSelect("type", "Đơn bán hàng", sos.Select(o => (o.Id.ToString(), $"{o.Number} – {o.Customer?.Name}")).ToList(), q.Type, false));
        t.Cols = new() { new("Mặt hàng", FieldKind.Text), new("Loại", FieldKind.Text), new("SL cần", FieldKind.Qty), new("Tồn kho", FieldKind.Qty), new("Hàng đang về / đang sản xuất", FieldKind.Qty), new("Còn thiếu", FieldKind.Qty), new("Kết luận", FieldKind.Text) };
        if (!int.TryParse(q.Type, out var soId)) { t.Sub.Add("Chọn đơn bán hàng để kiểm tra khả năng đáp ứng (nguyên vật liệu, tồn kho, năng lực)."); return t; }
        var so = await _db.SalesOrders.AsNoTracking().Include(o => o.Lines).ThenInclude(l => l.Item).Include(o => o.Customer).FirstOrDefaultAsync(o => o.Id == soId); if (so == null) return t;
        t.Sub.Add($"Đơn {so.Number} – {so.Customer?.Name} · giao dự kiến {so.DeliveryDate:dd/MM/yyyy}");
        var stock = (await _db.StockLevels.GroupBy(s => s.ItemId).Select(g => new { g.Key, Q = g.Sum(x => x.Quantity) }).ToListAsync()).ToDictionary(x => x.Key, x => x.Q);
        var making = (await _db.ProductionOrders.Where(p => Open.Contains(p.Status) && p.Status != ProductionStatus.Draft).GroupBy(p => p.ItemId).Select(g => new { g.Key, Q = g.Sum(x => x.Quantity - x.CompletedQty) }).ToListAsync()).ToDictionary(x => x.Key, x => x.Q);
        var incoming = (await _db.PurchaseOrderLines.Where(l => l.PurchaseOrder!.Status == PoStatus.Approved || l.PurchaseOrder.Status == PoStatus.PartiallyReceived).GroupBy(l => l.ItemId).Select(g => new { g.Key, Q = g.Sum(x => x.Quantity - x.ReceivedQty) }).ToListAsync()).ToDictionary(x => x.Key, x => x.Q);
        var allOk = true; decimal minutes = 0;
        foreach (var l in so.Lines)
        {
            var need = l.Quantity - l.DeliveredQty; if (need <= 0) continue; var it = l.Item!; var have = stock.GetValueOrDefault(l.ItemId); var inc = incoming.GetValueOrDefault(l.ItemId) + making.GetValueOrDefault(l.ItemId); var miss = Math.Max(0, need - have - inc);
            t.Add(new object?[] { $"{it.Code} – {it.Name}", it.Type.GetDisplayName(), need, have, inc, miss, miss == 0 ? "Đủ hàng" : "Cần sản xuất / mua thêm" }, null, "grp");
            if (miss > 0 && it.Type is ItemType.FinishedGood or ItemType.SemiFinished)
            {
                var bom = await _db.Boms.Include(b => b.Operations).Where(b => b.FinishedItemId == l.ItemId && b.IsActive).OrderByDescending(b => b.VersionNo).FirstOrDefaultAsync();
                if (bom == null) { t.Add(new object?[] { "   (chưa có định mức BOM)", null, null, null, null, miss, "Không thể sản xuất" }); allOk = false; continue; }
                minutes += bom.Operations.Sum(o => o.SetupMinutes + o.RunMinutesPerUnit * miss);
                var (mats, semis) = await _boms.ExplodeAsync(l.ItemId, miss, DateTime.Today);
                foreach (var m in mats.Concat(semis.Where(s => s.Key != l.ItemId)))
                {
                    var mi = await _db.Items.FindAsync(m.Key); var mh = stock.GetValueOrDefault(m.Key); var mc = incoming.GetValueOrDefault(m.Key); var mm = Math.Max(0, m.Value - mh - mc); if (mm > 0) allOk = false;
                    t.Add(new object?[] { "   " + mi?.Code + " – " + mi?.Name, mi?.Type.GetDisplayName(), m.Value, mh, mc, mm, mm == 0 ? "Đủ" : "Thiếu nguyên vật liệu" });
                }
            }
            else if (miss > 0) allOk = false;
        }
        var capHours = (await CentersAsync()).Sum(c => c.C.DailyHours); var days = capHours <= 0 ? 0 : (int)Math.Ceiling((double)(minutes / 60m / capHours));
        var eta = DateTime.Today.AddDays(days);
        t.Note = $"Kết luận: {(allOk ? "đáp ứng được về vật tư" : "CHƯA đủ vật tư – cần mua / sản xuất bổ sung")}. Khối lượng sản xuất cần thêm ≈ {minutes / 60m:0.#} giờ máy; với năng lực {capHours:0.#} giờ/ngày của các chuyền, dự kiến hoàn thành sau ≈ {days} ngày (khoảng {eta:dd/MM/yyyy}){(eta > so.DeliveryDate ? " – TRỄ so với ngày giao dự kiến" : "")}.";
        return t;
    }

    // ------------------------------------------------------------------ giá thành kế hoạch
    public async Task<ReportTable> PlannedCostAsync(AssetQuery q)
    {
        var t = New("PlannedCost", "BÁO CÁO GIÁ THÀNH KẾ HOẠCH", "Gia_thanh_ke_hoach", q, TFilter.ItemSearch); t.Sub.Add("Theo định mức (BOM) đang áp dụng, NVL tính theo giá vốn bình quân hiện tại");
        t.Cols = new() { new("Mã thành phẩm", FieldKind.Text), new("Tên thành phẩm", FieldKind.Text), new("BOM (phiên bản)", FieldKind.Text), new("Sản lượng định mức", FieldKind.Qty), new("NVL / đơn vị", FieldKind.Money), new("Nhân công / đơn vị", FieldKind.Money), new("SXC / đơn vị", FieldKind.Money), new("Giá thành kế hoạch / đơn vị", FieldKind.Money), new("Giá thành thực tế gần nhất", FieldKind.Money), new("Chênh lệch (%)", FieldKind.Percent) };
        var tk = (q.ItemQuery ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var boms = await _db.Boms.AsNoTracking().Include(b => b.FinishedItem).Include(b => b.Lines).ThenInclude(l => l.Item).Where(b => b.IsActive && b.FinishedItemId != null).OrderBy(b => b.FinishedItem!.Code).ToListAsync();
        var since = DateTime.Today.AddMonths(-6); var actual = (await _db.ProductionOrders.AsNoTracking().Where(p => p.CompletedQty > 0 && p.CompletedDate >= since && (p.Status == ProductionStatus.Completed || p.Status == ProductionStatus.Closed)).Select(p => new { p.ItemId, p.CompletedQty, p.MaterialCost, p.LaborCost, p.OverheadCost, p.CompletedDate }).ToListAsync()).GroupBy(p => p.ItemId).ToDictionary(g => g.Key, g => g.Sum(x => x.MaterialCost + x.LaborCost + x.OverheadCost) / Math.Max(1, g.Sum(x => x.CompletedQty)));
        foreach (var b in boms.Where(b => tk.Length == 0 || tk.Any(x => b.FinishedItem!.Code.Contains(x, StringComparison.OrdinalIgnoreCase) || b.FinishedItem.Name.Contains(x, StringComparison.OrdinalIgnoreCase))))
        {
            var o = Math.Max(0.001m, b.OutputQuantity); var mat = Math.Round(b.Lines.Sum(l => l.Quantity * (1 + l.ScrapPct / 100) * (l.Item?.AvgCost ?? 0)) / o, 0); var plan = mat + b.LaborCostPerUnit + b.OverheadPerUnit; decimal? act = actual.TryGetValue(b.FinishedItemId!.Value, out var a) ? Math.Round(a, 0) : null;
            t.Add(new object?[] { b.FinishedItem?.Code, b.FinishedItem?.Name, $"{b.Code} v{b.VersionNo}", b.OutputQuantity, mat, b.LaborCostPerUnit, b.OverheadPerUnit, plan, act, act == null || plan == 0 ? null : Math.Round((act.Value - plan) * 100 / plan, 1) }, $"/Boms/Details/{b.Id}");
        }
        return t;
    }

    // ------------------------------------------------------------------ chốt WIP
    public async Task<ReportTable> WipAsync(AssetQuery q)
    {
        var t = New("Wip", "BẢNG TÍNH WIP (SẢN PHẨM DỞ DANG) CUỐI THÁNG", "WIP_cuoi_thang", q, TFilter.Month); t.Sub.Add($"Tháng {q.Month:00}/{q.Year}");
        t.Cols = new() { new("Số lệnh SX", FieldKind.Text), new("Thành phẩm", FieldKind.Text), new("SL kế hoạch", FieldKind.Qty), new("SL hoàn thành", FieldKind.Qty), new("Chi phí NVL", FieldKind.Money), new("Chi phí nhân công", FieldKind.Money), new("Chi phí SXC", FieldKind.Money), new("WIP", FieldKind.Money) };
        var snaps = await _db.WipSnapshots.AsNoTracking().Include(w => w.ProductionOrder).ThenInclude(p => p!.Item).Where(w => w.Year == q.Year && w.Month == q.Month).OrderBy(w => w.ProductionOrder!.Number).ToListAsync();
        foreach (var s in snaps) t.Add(new object?[] { s.ProductionOrder?.Number, s.ProductionOrder?.Item?.Code + " – " + s.ProductionOrder?.Item?.Name, s.Quantity, s.CompletedQty, s.Material, s.Labor, s.Overhead, s.Total }, $"/Production/Details/{s.ProductionOrderId}");
        var end = new DateTime(q.Year, q.Month, 1).AddMonths(1).AddDays(-1); var gl = await _acc.BalanceAsync("154", end); var total = snaps.Sum(s => s.Total);
        t.Totals = new object?[] { "Tổng WIP theo lệnh", null, null, null, snaps.Sum(s => s.Material), snaps.Sum(s => s.Labor), snaps.Sum(s => s.Overhead), total };
        t.Note = snaps.Count == 0 ? "Chưa chốt WIP tháng này – dùng nút “Chốt WIP” để lưu số liệu các lệnh đang sản xuất." : $"Số dư TK 154 trên sổ cái cuối tháng: {gl.ToMoney()} đ · chênh lệch so với WIP theo lệnh: {(gl - total).ToMoney()} đ (phần chênh có thể do chi phí chưa phân bổ cho lệnh hoặc lệnh đã hoàn thành sau ngày chốt).";
        var args = new Dictionary<string, string> { ["year"] = q.Year.ToString(), ["month"] = q.Month.ToString() };
        t.PostActions.Add(("/MfgWorkflow/RunWip", "Chốt WIP tháng này", "Chốt (hoặc chốt lại) WIP tháng này?", args));
        if (snaps.Count > 0) t.PostActions.Add(("/MfgWorkflow/CarryOverWip", "Kết chuyển WIP vào sổ cái", "Hạch toán bút toán điều chỉnh TK 154 theo WIP đã chốt? Chỉ làm được một lần mỗi tháng.", args));
        return t;
    }
    /// <summary>Đối chiếu hao hụt vật tư gia công ngoài (phiếu đã nhận đủ): thực dùng so với định mức, phần vượt mức cho phép và giá trị có thể đòi</summary>
    public async Task<ReportTable> OutsourceReconAsync(AssetQuery q)
    {
        var t = New("OutsourceRecon", "ĐỐI CHIẾU HAO HỤT VẬT TƯ GIA CÔNG NGOÀI", "Hao_hut_gia_cong", q, TFilter.Range | TFilter.Vendor); t.Sub.Add(Range(q) + " · phiếu đã nhận đủ hàng");
        t.Vendors = (await _db.Partners.Where(p => p.IsVendor).OrderBy(p => p.Code).Select(p => new { p.Id, p.Code, p.Name }).ToListAsync()).Select(p => (p.Id.ToString(), $"{p.Code} – {p.Name}")).ToList();
        t.Cols = new() { new("Số phiếu", FieldKind.Text), new("Đơn vị gia công", FieldKind.Text), new("Công đoạn", FieldKind.Text), new("Vật tư", FieldKind.Text), new("Thực dùng", FieldKind.Qty), new("Nhu cầu theo định mức", FieldKind.Qty), new("Hao hụt", FieldKind.Qty), new("Hao hụt (%)", FieldKind.Percent), new("Cho phép (%)", FieldKind.Percent), new("Vượt mức", FieldKind.Qty), new("Giá trị vượt", FieldKind.Money) };
        var from = q.From.Date; var to = q.To.Date;
        var orders = await _db.OutsourceOrders.AsNoTracking().Include(o => o.Vendor).Include(o => o.Bom).ThenInclude(b => b!.Lines).Include(o => o.Materials).ThenInclude(m => m.Item)
            .Where(o => o.Status == OutsourceStatus.Received && o.Date >= from && o.Date <= to && (q.VendorId == null || o.VendorId == q.VendorId)).AsSplitQuery().OrderBy(o => o.Vendor!.Name).ThenBy(o => o.Number).ToListAsync();
        decimal excessTotal = 0;
        foreach (var o in orders)
            foreach (var r in OutsourceService.Reconcile(o))
            {
                t.Add(new object?[] { o.Number, o.Vendor?.Name, o.Stage == OutsourceStage.None ? "" : o.Stage.GetDisplayName(), r.Material.Item?.Code + " – " + r.Material.Item?.Name, r.NetUse, r.NetRequirement, r.Loss, r.LossPct, o.AllowedWastePct, r.ExcessQty, r.ExcessValue },
                    $"/Outsource/Details/{o.Id}", r.ExcessQty > 0 ? "bad" : "");
                excessTotal += r.ExcessValue;
            }
        t.Totals = new object?[] { "Tổng giá trị hao hụt vượt mức", null, null, null, null, null, null, null, null, null, excessTotal };
        t.Note = "Hao hụt = vật tư thực dùng (giao − trả lại) − nhu cầu theo định mức chưa tính hao hụt. Dòng đỏ là hao hụt vượt mức cho phép của phiếu: giá trị này có thể thương lượng khấu trừ vào phí gia công.";
        return t;
    }

    // ------------------------------------------------------------------ ghép khổ cuộn máy sóng
    /// <summary>Nhu cầu chạy máy sóng từ các đơn bán đang mở của báo giá bao bì (trừ tồn thành phẩm và lệnh sản xuất đang mở)</summary>
    public async Task<List<RollDemand>> RollDemandsAsync()
    {
        var quotes = await _db.PackQuotes.AsNoTracking().Include(q => q.Flute).Include(q => q.LinerPaper).Include(q => q.MediumPaper)
            .Where(q => q.ItemId != null && q.SalesOrderId != null && q.SheetWidthMm > 0 && q.SheetLengthMm > 0).ToListAsync();
        if (quotes.Count == 0) return new();
        var soIds = quotes.Select(q => q.SalesOrderId!.Value).Distinct().ToList(); var itemIds = quotes.Select(q => q.ItemId!.Value).Distinct().ToList();
        var open = new[] { SoStatus.Confirmed, SoStatus.PartiallyDelivered };
        var sos = await _db.SalesOrders.AsNoTracking().Include(o => o.Lines).Where(o => soIds.Contains(o.Id) && open.Contains(o.Status)).ToDictionaryAsync(o => o.Id);
        var stock = (await _db.StockLevels.AsNoTracking().Where(s => itemIds.Contains(s.ItemId)).GroupBy(s => s.ItemId).Select(g => new { g.Key, Q = g.Sum(x => x.Quantity) }).ToListAsync()).ToDictionary(x => x.Key, x => x.Q);
        var live = new[] { ProductionStatus.Draft, ProductionStatus.PendingApproval, ProductionStatus.Approved, ProductionStatus.Released, ProductionStatus.InProgress };
        var inMake = (await _db.ProductionOrders.AsNoTracking().Where(p => itemIds.Contains(p.ItemId) && live.Contains(p.Status)).GroupBy(p => p.ItemId).Select(g => new { g.Key, Q = g.Sum(x => x.Quantity - x.CompletedQty) }).ToListAsync()).ToDictionary(x => x.Key, x => x.Q);
        var res = new List<RollDemand>();
        foreach (var q in quotes)
        {
            if (!sos.TryGetValue(q.SalesOrderId!.Value, out var so)) continue;
            var need = so.Lines.Where(l => l.ItemId == q.ItemId).Sum(l => l.Quantity - l.DeliveredQty) - stock.GetValueOrDefault(q.ItemId!.Value) - inMake.GetValueOrDefault(q.ItemId!.Value);
            if (need <= 0) continue;
            var sheets = Math.Ceiling(need * (1 + q.EffectiveWastePct / 100m));
            var board = $"{q.Flute?.Code} · mặt {q.LinerPaper?.Code} · sóng {q.MediumPaper?.Code}";
            res.Add(new RollDemand(q.Id, board, $"{so.Number} – {q.ProductName}", q.SheetWidthMm, q.SheetLengthMm, sheets, so.DeliveryDate));
        }
        return res;
    }

    public async Task<ReportTable> RollPlanAsync(AssetQuery q)
    {
        var t = New("RollPlan", "GHÉP ĐƠN THEO KHỔ CUỘN MÁY SÓNG (GỢI Ý)", "Ghep_kho_cuon", q, TFilter.None);
        var set = new SettingsService(_db);
        var rolls = (await set.GetAsync("Pack.RollWidths", "1000,1100,1200,1300,1400,1500,1600,1700,1800,1900,2000,2100,2200")).Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => decimal.TryParse(s, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0).Where(v => v > 0).ToList();
        var edge = await set.DecAsync("Pack.EdgeTrimMm", 20); var maxUps = (int)await set.DecAsync("Pack.MaxUps", 6); var tol = await set.DecAsync("Pack.OverrunTolPct", 10);
        t.Cols = new() { new("Lượt", FieldKind.Text), new("Loại giấy", FieldKind.Text), new("Khổ cuộn (mm)", FieldKind.Qty), new("Chiều dài chạy (m)", FieldKind.Qty), new("Các đơn ghép (số tấm song song)", FieldKind.Text), new("Số tấm", FieldKind.Qty), new("Khổ dùng (mm)", FieldKind.Qty), new("Xén (%)", FieldKind.Percent), new("Xén (m²)", FieldKind.Qty), new("Hạn giao sớm nhất", FieldKind.Date) };
        var plan = RollPlanner.Plan(await RollDemandsAsync(), rolls, edge, maxUps, tol);
        var i = 0;
        foreach (var r in plan.Runs)
        {
            i++;
            t.Add(new object?[] { "L" + i, r.Board, r.RollMm, r.RunMeters, string.Join("; ", r.Lines.Select(l => $"{l.Demand.Label} ×{l.Ups}")), r.Lines.Sum(l => l.Sheets), r.UsedMm, r.TrimPct, r.TrimM2, r.Lines.Min(l => l.Demand.Due ?? DateTime.MaxValue) == DateTime.MaxValue ? null : r.Lines.Min(l => l.Demand.Due) },
                null, r.Lines.Count > 1 ? "" : "");
        }
        t.Totals = new object?[] { "Cộng", null, null, plan.Runs.Sum(r => r.RunMeters), null, plan.Runs.Sum(r => r.Lines.Sum(l => l.Sheets)), null, null, plan.TrimM2, null };
        t.Sub.Add($"Phần xén theo gợi ý {plan.TrimM2:N0} m², nếu mỗi đơn chạy riêng {plan.BaselineTrimM2:N0} m², tiết kiệm {plan.SavedM2:N0} m²");
        if (plan.Unfit.Any()) t.Sub.Add("Không xếp được (khổ tấm lớn hơn khổ cuộn lớn nhất): " + string.Join("; ", plan.Unfit.Select(d => d.Label)));
        t.Note = $"Gợi ý, không tự đổi lệnh sản xuất. Nhu cầu lấy từ đơn bán đang mở của báo giá bao bì, đã trừ tồn thành phẩm và lệnh sản xuất đang mở. Khổ cuộn {string.Join(", ", rolls)} mm, biên xén {edge:0} mm, tối đa {maxUps} tấm song song, cho phép dư {tol:0}% so với nhu cầu của đơn lấp thêm (chỉnh ở Cài đặt: Pack.RollWidths, Pack.EdgeTrimMm, Pack.MaxUps, Pack.OverrunTolPct).";
        return t;
    }

    // ------------------------------------------------------------------ khiếu nại chất lượng
    public async Task<ReportTable> ComplaintsAsync(AssetQuery q)
    {
        var t = New("Complaints", "THỐNG KÊ KHIẾU NẠI CHẤT LƯỢNG", "Khieu_nai_chat_luong", q, TFilter.Range); t.Sub.Add(Range(q));
        t.Cols = new() { new("Loại lỗi", FieldKind.Text), new("Số khiếu nại", FieldKind.Qty), new("Số lượng lỗi", FieldKind.Qty), new("Số lượng giao", FieldKind.Qty), new("Tỷ lệ lỗi (%)", FieldKind.Percent), new("Thiệt hại", FieldKind.Money), new("Nguyên nhân chính", FieldKind.Text) };
        var from = q.From.Date; var to = q.To.Date;
        var rows = await _db.QualityComplaints.AsNoTracking().Where(c => c.Date >= from && c.Date <= to && c.Status != ComplaintStatus.Rejected).ToListAsync();
        foreach (var g in rows.GroupBy(c => c.DefectType).OrderByDescending(g => g.Count()))
        {
            var delivered = g.Sum(c => c.DeliveredQty); var defect = g.Sum(c => c.DefectQty);
            var cause = g.Where(c => c.Cause != ComplaintCause.Unknown).GroupBy(c => c.Cause).OrderByDescending(x => x.Count()).Select(x => x.Key.GetDisplayName()).FirstOrDefault() ?? "Chưa xác định";
            t.Add(new object?[] { g.Key.GetDisplayName(), (decimal)g.Count(), defect, delivered, delivered > 0 ? Math.Round(defect / delivered * 100m, 2) : 0m, g.Sum(c => c.LossAmount), cause });
        }
        t.Totals = new object?[] { "Cộng", (decimal)rows.Count, rows.Sum(c => c.DefectQty), rows.Sum(c => c.DeliveredQty), null, rows.Sum(c => c.LossAmount), null };
        t.Note = "Không tính khiếu nại đã từ chối. Thiệt hại là giá trị ghi ở từng khiếu nại (hàng trả lại, giao bù, giảm giá).";
        return t;
    }

    public async Task<ReportTable> ComplaintLotsAsync(AssetQuery q)
    {
        var t = New("ComplaintLots", "LÔ NGUYÊN VẬT LIỆU GẮN VỚI KHIẾU NẠI", "Lo_nvl_khieu_nai", q, TFilter.Range); t.Sub.Add(Range(q));
        t.Cols = new() { new("Vật tư", FieldKind.Text), new("Số lô", FieldKind.Text), new("Nhà cung cấp", FieldKind.Text), new("Số khiếu nại", FieldKind.Qty), new("Số lượng lỗi", FieldKind.Qty), new("Thiệt hại", FieldKind.Money) };
        var hits = await new ComplaintService(_db, new TraceService(_db)).LotHitsAsync(q.From.Date, q.To.Date);
        foreach (var h in hits) t.Add(new object?[] { h.ItemCode + " – " + h.ItemName, h.LotNo, h.Supplier, (decimal)h.Complaints, h.DefectQty, h.LossAmount }, null, h.Complaints >= 2 ? "bad" : "");
        t.Totals = new object?[] { "Cộng", null, null, null, hits.Sum(h => h.DefectQty), hits.Sum(h => h.LossAmount) };
        t.Note = "Lô giấy lấy từ truy vết lô thành phẩm bị khiếu nại. Dòng đỏ là lô có từ hai khiếu nại trở lên: căn cứ để kiểm tra lại hoặc khiếu nại nhà cung cấp. Một lô thành phẩm dùng nhiều lô giấy nên các lô dùng chung sẽ cùng xuất hiện.";
        return t;
    }

    // ------------------------------------------------------------------ giá thành thực tế so với báo giá bao bì
    /// <summary>Một lệnh sản xuất đã xong so với báo giá bao bì của đơn bán tương ứng (đơn giá trên một thùng)</summary>
    public record QuoteActual(string Order, int OrderId, string Customer, string Item, string Quote, decimal Qty, decimal QuotedMaterial, decimal QuotedConversion, decimal QuotedTooling, decimal ActualMaterial, decimal ActualConversion, decimal Price, bool HasQuote = true)
    {
        public decimal QuotedCost => QuotedMaterial + QuotedConversion + QuotedTooling;
        public decimal ActualCost => ActualMaterial + ActualConversion + QuotedTooling;
        public decimal Variance => HasQuote ? ActualCost - QuotedCost : 0;
        public decimal VariancePct => !HasQuote || QuotedCost == 0 ? 0 : Math.Round(Variance / QuotedCost * 100m, 1);
        public decimal MarginPct => Price == 0 ? 0 : Math.Round((Price - ActualCost) / Price * 100m, 1);
        public decimal QuotedMarginPct => !HasQuote || Price == 0 ? 0 : Math.Round((Price - QuotedCost) / Price * 100m, 1);
        public decimal ProfitTotal => Math.Round((Price - ActualCost) * Qty, 0);
    }

    public async Task<List<QuoteActual>> QuoteActualsAsync(DateTime from, DateTime to)
    {
        var pos = await _db.ProductionOrders.AsNoTracking().Include(p => p.Item).Where(p => p.SalesOrderId != null && p.CompletedQty > 0 && p.CompletedDate != null && p.CompletedDate >= from && p.CompletedDate <= to).OrderBy(p => p.CompletedDate).ToListAsync();
        var soIds = pos.Select(p => p.SalesOrderId!.Value).Distinct().ToList();
        var quotes = await _db.PackQuotes.AsNoTracking().Include(x => x.Customer).Where(x => x.SalesOrderId != null && soIds.Contains(x.SalesOrderId.Value)).ToListAsync();
        var prices = await _db.SalesOrderLines.AsNoTracking().Where(l => soIds.Contains(l.SalesOrderId)).Select(l => new { l.SalesOrderId, l.ItemId, l.UnitPrice }).ToListAsync();
        var soCust = await _db.SalesOrders.AsNoTracking().Where(s => soIds.Contains(s.Id)).Select(s => new { s.Id, N = s.Customer!.Name }).ToDictionaryAsync(s => s.Id, s => s.N);
        var res = new List<QuoteActual>();
        foreach (var p in pos)
        {
            var qt = quotes.FirstOrDefault(x => x.SalesOrderId == p.SalesOrderId && x.ItemId == p.ItemId);
            if (qt == null)
            {
                var pl = prices.FirstOrDefault(x => x.SalesOrderId == p.SalesOrderId && x.ItemId == p.ItemId); if (pl == null) continue;
                res.Add(new QuoteActual(p.Number, p.Id, soCust.GetValueOrDefault(p.SalesOrderId!.Value, ""), p.Item?.Code ?? "", "", p.CompletedQty, 0, 0, 0, Math.Round(p.MaterialCost / p.CompletedQty, 2), Math.Round((p.LaborCost + p.OverheadCost) / p.CompletedQty, 2), pl.UnitPrice, false));
                continue;
            }
            var price = prices.FirstOrDefault(x => x.SalesOrderId == p.SalesOrderId && x.ItemId == p.ItemId)?.UnitPrice ?? qt.UnitPrice;
            res.Add(new QuoteActual(p.Number, p.Id, qt.Customer?.Name ?? "", p.Item?.Code ?? "", qt.Number, p.CompletedQty, qt.MaterialCost + qt.InkCost, qt.ConversionCost, qt.ToolingPerUnit,
                Math.Round(p.MaterialCost / p.CompletedQty, 2), Math.Round((p.LaborCost + p.OverheadCost) / p.CompletedQty, 2), price));
        }
        return res;
    }

    public async Task<ReportTable> QuoteActualAsync(AssetQuery q)
    {
        var t = New("QuoteActual", "GIÁ THÀNH THỰC TẾ SO VỚI BÁO GIÁ", "Gia_thanh_thuc_te_so_bao_gia", q, TFilter.Range); t.Sub.Add(Range(q) + " · lệnh sản xuất hoàn thành trong kỳ");
        t.Cols = new() { new("Lệnh SX", FieldKind.Text), new("Khách hàng", FieldKind.Text), new("Sản phẩm", FieldKind.Text), new("Báo giá", FieldKind.Text), new("SL hoàn thành", FieldKind.Qty), new("Giá thành báo giá", FieldKind.Money), new("Giá thành thực tế", FieldKind.Money), new("Chênh lệch", FieldKind.Money), new("Chênh lệch (%)", FieldKind.Percent), new("Đơn giá bán", FieldKind.Money), new("Lãi gộp báo giá (%)", FieldKind.Percent), new("Lãi gộp thực tế (%)", FieldKind.Percent), new("Lãi (lỗ) thực tế", FieldKind.Money) };
        var rows = await QuoteActualsAsync(q.From.Date, q.To.Date.AddDays(1).AddTicks(-1));
        foreach (var r in rows) t.Add(new object?[] { r.Order, r.Customer, r.Item, r.HasQuote ? r.Quote : "(không có báo giá)", r.Qty, r.HasQuote ? r.QuotedCost : null, r.ActualCost, r.HasQuote ? r.Variance : null, r.HasQuote ? r.VariancePct : null, r.Price, r.HasQuote ? r.QuotedMarginPct : null, r.MarginPct, r.ProfitTotal }, $"/Production/Details/{r.OrderId}", r.MarginPct < 0 ? "bad" : "");
        t.Totals = new object?[] { "Cộng", null, null, null, rows.Sum(r => r.Qty), null, null, null, null, null, null, null, rows.Sum(r => r.ProfitTotal) };
        t.Note = "Lệnh có đơn bán: nếu đơn sinh từ báo giá bao bì thì so với giá thành báo giá, không thì chỉ cho lãi lỗ thực tế (cột báo giá để trống). Giá thành thực tế = nguyên vật liệu + nhân công + chung theo lệnh, chia số lượng hoàn thành, cộng khuôn/bản in phân bổ như báo giá. Dòng đỏ là lệnh bán lỗ: kiểm tra quy cách đó đã chào thấp hơn giá vốn thực tế.";
        return t;
    }

    public async Task<ReportTable> QuoteActualByCustomerAsync(AssetQuery q)
    {
        var t = New("QuoteActualByCustomer", "LÃI LỖ THỰC TẾ BAO BÌ THEO KHÁCH HÀNG", "Lai_lo_bao_bi_theo_khach", q, TFilter.Range); t.Sub.Add(Range(q));
        t.Cols = new() { new("Khách hàng", FieldKind.Text), new("Số lệnh", FieldKind.Qty), new("Doanh thu", FieldKind.Money), new("Giá vốn thực tế", FieldKind.Money), new("Lãi (lỗ)", FieldKind.Money), new("Lãi gộp (%)", FieldKind.Percent), new("Chênh lệch so báo giá", FieldKind.Money) };
        var rows = await QuoteActualsAsync(q.From.Date, q.To.Date.AddDays(1).AddTicks(-1));
        foreach (var g in rows.GroupBy(r => r.Customer).OrderBy(g => g.Sum(r => r.ProfitTotal)))
        {
            var rev = g.Sum(r => r.Price * r.Qty); var cost = g.Sum(r => r.ActualCost * r.Qty);
            t.Add(new object?[] { g.Key, (decimal)g.Count(), Math.Round(rev, 0), Math.Round(cost, 0), Math.Round(rev - cost, 0), rev == 0 ? 0m : Math.Round((rev - cost) / rev * 100m, 1), Math.Round(g.Sum(r => r.Variance * r.Qty), 0) }, null, rev < cost ? "bad" : "");
        }
        t.Note = "Sắp từ khách lỗ nhiều nhất. Chênh lệch so báo giá dương nghĩa là thực tế đắt hơn dự toán.";
        return t;
    }

}

internal static class DecimalExt
 { public static double Clamp0(this double v) => v < 0 ? 0 : v; }
