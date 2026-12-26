using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services.Reporting;

// Nguồn dữ liệu báo cáo động cho các ngành / khối nghiệp vụ (logistics, bán lẻ, xây dựng, phân phối, thực phẩm, bảo trì, MES, bao bì, dịch vụ)

/// <summary>Đơn vận chuyển: cước bán, chi phí nhà xe, lãi gộp, COD, trạng thái giao</summary>
public class TransportDataset : Dataset
{
    public override string Key => "transport";
    public override string Title => "Đơn vận chuyển";
    public override string Group => "Logistics & vận tải";
    public override string Description => "Từng đơn vận chuyển: tuyến, khách hàng, nhà xe, cước bán, chi phí thuê xe, lãi gộp và tiền thu hộ (COD).";
    public override string Roles => AppRoles.FinanceView + "," + AppRoles.Warehouse + "," + AppRoles.Sales + "," + AppRoles.Logistics;
    public override string DateLabel => "Ngày đơn";
    public override IReadOnlyList<Field> Fields { get; } = Rb.With(
        new("date", "Ngày đơn", FieldKind.Date), new("number", "Số đơn", FieldKind.Text), new("customer", "Khách hàng", FieldKind.Text),
        new("route", "Tuyến", FieldKind.Text), new("origin", "Điểm đi", FieldKind.Text), new("destination", "Điểm đến", FieldKind.Text),
        new("carrier", "Nhà xe", FieldKind.Text), new("status", "Trạng thái", FieldKind.Text), new("delivered", "Đã giao", FieldKind.Text),
        new("orders", "Số đơn (đếm)", FieldKind.Number), new("weightKg", "Khối lượng (kg)", FieldKind.Qty), new("volumeCbm", "Thể tích (m³)", FieldKind.Qty),
        new("freight", "Cước bán", FieldKind.Money), new("buyCost", "Chi phí thuê xe", FieldKind.Money), new("margin", "Lãi gộp", FieldKind.Money),
        new("cod", "COD phải thu", FieldKind.Money), new("codCollected", "COD đã thu", FieldKind.Money));

    public override async Task<List<Row>> LoadAsync(ErpDbContext db, DateTime? from, DateTime? to)
    {
        var q = db.TransportOrders.AsNoTracking().Where(o => o.Status != TransportStatus.Cancelled);
        if (from.HasValue) q = q.Where(o => o.Date >= from.Value);
        if (to.HasValue) q = q.Where(o => o.Date <= to.Value);
        var list = await q.Select(o => new { o.Date, o.Number, Cust = o.Customer != null ? o.Customer.Name : null, o.Origin, o.Destination, Carrier = o.Carrier != null ? o.Carrier.Name : null,
            o.Status, o.WeightKg, o.VolumeCbm, o.Freight, o.BuyCost, o.CodAmount, o.CodCollected }).ToListAsync();
        return list.Select(o => Rb.Time(new Row
        {
            ["number"] = o.Number, ["customer"] = o.Cust ?? "(khách lẻ)", ["route"] = $"{o.Origin} → {o.Destination}", ["origin"] = o.Origin, ["destination"] = o.Destination,
            ["carrier"] = o.Carrier ?? "Xe công ty", ["status"] = o.Status.GetDisplayName(), ["delivered"] = Rb.YesNo(o.Status == TransportStatus.Delivered), ["orders"] = 1m,
            ["weightKg"] = o.WeightKg, ["volumeCbm"] = o.VolumeCbm, ["freight"] = o.Freight, ["buyCost"] = o.BuyCost, ["margin"] = o.Freight - o.BuyCost,
            ["cod"] = o.CodAmount, ["codCollected"] = o.CodCollected
        }, "date", o.Date)).ToList();
    }
}

/// <summary>Dòng hóa đơn bán lẻ tại quầy (POS): doanh thu thuần sau trả hàng, giá vốn, lãi gộp theo cửa hàng, mặt hàng</summary>
public class PosDataset : Dataset
{
    public override string Key => "pos";
    public override string Title => "Bán lẻ tại cửa hàng (POS)";
    public override string Group => "Bán lẻ";
    public override string Description => "Từng dòng hóa đơn bán lẻ: cửa hàng, ca, mặt hàng, số lượng, doanh thu thuần đã trừ hàng trả lại, giá vốn và lãi gộp.";
    public override string Roles => AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Warehouse + "," + AppRoles.Retail;
    public override string DateLabel => "Ngày bán";
    public override IReadOnlyList<Field> Fields { get; } = Rb.With(
        new("date", "Ngày bán", FieldKind.Date), new("store", "Cửa hàng", FieldKind.Text), new("receipt", "Số hóa đơn", FieldKind.Text), new("hour", "Khung giờ", FieldKind.Text),
        new("member", "Khách thành viên", FieldKind.Text), new("itemCode", "Mã hàng", FieldKind.Text), new("item", "Tên hàng", FieldKind.Text),
        new("qty", "Số lượng bán", FieldKind.Qty), new("returnedQty", "Số lượng trả lại", FieldKind.Qty), new("net", "Doanh thu thuần", FieldKind.Money),
        new("cost", "Giá vốn", FieldKind.Money), new("margin", "Lãi gộp", FieldKind.Money));

    public override async Task<List<Row>> LoadAsync(ErpDbContext db, DateTime? from, DateTime? to)
    {
        var q = db.PosSaleLines.AsNoTracking().AsQueryable();
        if (from.HasValue) q = q.Where(l => l.Sale!.At >= from.Value);
        if (to.HasValue) { var end = to.Value.Date.AddDays(1); q = q.Where(l => l.Sale!.At < end); }
        var list = await q.Select(l => new { l.Sale!.At, Store = l.Sale.Store!.Name, l.Sale.Number, Member = l.Sale.MemberId != null, ItemCode = l.Item!.Code, ItemName = l.Item.Name,
            l.Quantity, l.RefundedQty, l.NetAmount, l.RefundedNet, l.UnitCost }).ToListAsync();
        return list.Select(l =>
        {
            var qty = l.Quantity - l.RefundedQty; var net = l.NetAmount - l.RefundedNet; var cost = Math.Round(qty * l.UnitCost, 0);
            return Rb.Time(new Row
            {
                ["store"] = l.Store, ["receipt"] = l.Number, ["hour"] = $"{l.At.Hour:00}:00–{l.At.Hour + 1:00}:00", ["member"] = Rb.YesNo(l.Member), ["itemCode"] = l.ItemCode, ["item"] = l.ItemName,
                ["qty"] = l.Quantity, ["returnedQty"] = l.RefundedQty, ["net"] = net, ["cost"] = cost, ["margin"] = net - cost
            }, "date", l.At.Date);
        }).ToList();
    }
}

/// <summary>Nghiệm thu khối lượng công trình theo đợt: giá trị, tiền giữ lại bảo hành</summary>
public class SiteAcceptanceDataset : Dataset
{
    public override string Key => "site-acceptance";
    public override string Title => "Nghiệm thu công trình";
    public override string Group => "Xây dựng";
    public override string Description => "Các đợt nghiệm thu khối lượng: công trình, chủ đầu tư, giá trị nghiệm thu, tiền giữ lại bảo hành và trạng thái xuất hóa đơn.";
    public override string Roles => AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Purchasing + "," + AppRoles.Construction;
    public override string DateLabel => "Ngày nghiệm thu";
    public override IReadOnlyList<Field> Fields { get; } = Rb.With(
        new("date", "Ngày nghiệm thu", FieldKind.Date), new("number", "Số biên bản", FieldKind.Text), new("project", "Công trình", FieldKind.Text),
        new("customer", "Chủ đầu tư", FieldKind.Text), new("period", "Đợt", FieldKind.Text), new("status", "Trạng thái", FieldKind.Text),
        new("value", "Giá trị nghiệm thu", FieldKind.Money), new("retention", "Giữ lại bảo hành", FieldKind.Money), new("payable", "Giá trị được thanh toán", FieldKind.Money));

    public override async Task<List<Row>> LoadAsync(ErpDbContext db, DateTime? from, DateTime? to)
    {
        var q = db.SiteAcceptances.AsNoTracking().Include(a => a.Lines).Include(a => a.Project).ThenInclude(p => p!.Customer).Where(a => a.Status != AcceptanceStatus.Cancelled);
        if (from.HasValue) q = q.Where(a => a.Date >= from.Value);
        if (to.HasValue) q = q.Where(a => a.Date <= to.Value);
        var list = await q.ToListAsync();
        return list.Select(a => Rb.Time(new Row
        {
            ["number"] = a.Number, ["project"] = a.Project == null ? null : $"{a.Project.Code} {a.Project.Name}", ["customer"] = a.Project?.Customer?.Name, ["period"] = $"Đợt {a.PeriodNo}",
            ["status"] = a.Status.GetDisplayName(), ["value"] = a.Value, ["retention"] = a.Retention, ["payable"] = a.Value - a.Retention
        }, "date", a.Date)).ToList();
    }
}

/// <summary>Viếng thăm khách hàng theo tuyến bán hàng: tỷ lệ có đơn, doanh số từ viếng thăm</summary>
public class VisitDataset : Dataset
{
    public override string Key => "visits";
    public override string Title => "Viếng thăm khách hàng theo tuyến";
    public override string Group => "Phân phối";
    public override string Description => "Từng lượt viếng thăm: tuyến, nhân viên, khách hàng, kết quả (có đơn / không đơn) và giá trị đơn hàng phát sinh.";
    public override string Roles => AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Distribution;
    public override string DateLabel => "Ngày viếng thăm";
    public override IReadOnlyList<Field> Fields { get; } = Rb.With(
        new("date", "Ngày viếng thăm", FieldKind.Date), new("route", "Tuyến", FieldKind.Text), new("rep", "Nhân viên", FieldKind.Text), new("customer", "Khách hàng", FieldKind.Text),
        new("result", "Kết quả", FieldKind.Text), new("visits", "Số lượt", FieldKind.Number), new("ordered", "Lượt có đơn", FieldKind.Number),
        new("minutes", "Thời gian tại điểm (phút)", FieldKind.Number), new("orderValue", "Giá trị đơn hàng", FieldKind.Money));

    public override async Task<List<Row>> LoadAsync(ErpDbContext db, DateTime? from, DateTime? to)
    {
        var q = db.CustomerVisits.AsNoTracking().AsQueryable();
        if (from.HasValue) q = q.Where(v => v.Date >= from.Value);
        if (to.HasValue) q = q.Where(v => v.Date <= to.Value);
        var list = await q.Select(v => new { v.Date, Route = v.Route != null ? v.Route.Name : null, Rep = v.User != null ? v.User.FullName : null, Cust = v.Customer!.Name, v.Result,
            v.CheckInAt, v.CheckOutAt, Order = v.SalesOrder != null ? (decimal?)v.SalesOrder.Lines.Sum(l => l.Quantity * l.UnitPrice) : null }).ToListAsync();
        return list.Select(v => Rb.Time(new Row
        {
            ["route"] = v.Route ?? "(ngoài tuyến)", ["rep"] = v.Rep, ["customer"] = v.Cust, ["result"] = v.Result.GetDisplayName(), ["visits"] = 1m,
            ["ordered"] = v.Result == VisitResult.Ordered ? 1m : 0m,
            ["minutes"] = v.CheckInAt != null && v.CheckOutAt != null ? (decimal)Math.Round((v.CheckOutAt.Value - v.CheckInAt.Value).TotalMinutes) : 0m,
            ["orderValue"] = v.Order ?? 0m
        }, "date", v.Date)).ToList();
    }
}

/// <summary>Sai lệch điểm kiểm soát tới hạn (CCP – HACCP) và quyết định xử lý lô</summary>
public class CcpDataset : Dataset
{
    public override string Key => "ccp";
    public override string Title => "Sai lệch điểm kiểm soát tới hạn (CCP)";
    public override string Group => "Thực phẩm & đồ uống";
    public override string Description => "Các lần thông số CCP vượt giới hạn: công đoạn, lô, thông số, mối nguy, quyết định xử lý và thời gian khắc phục.";
    public override string Roles => AppRoles.FinanceView + "," + AppRoles.QcInspectors + "," + AppRoles.Food;
    public override string DateLabel => "Ngày phát hiện";
    public override IReadOnlyList<Field> Fields { get; } = Rb.With(
        new("date", "Ngày phát hiện", FieldKind.Date), new("workCenter", "Công đoạn", FieldKind.Text), new("order", "Lệnh sản xuất", FieldKind.Text), new("lot", "Số lô", FieldKind.Text),
        new("parameter", "Thông số", FieldKind.Text), new("hazard", "Mối nguy", FieldKind.Text), new("decision", "Quyết định", FieldKind.Text), new("open", "Còn mở", FieldKind.Text),
        new("deviations", "Số lần sai lệch", FieldKind.Number), new("hoursToClose", "Giờ xử lý", FieldKind.Number));

    public override async Task<List<Row>> LoadAsync(ErpDbContext db, DateTime? from, DateTime? to)
    {
        var q = db.CcpDeviations.AsNoTracking().AsQueryable();
        if (from.HasValue) q = q.Where(d => d.OpenedAt >= from.Value);
        if (to.HasValue) { var end = to.Value.Date.AddDays(1); q = q.Where(d => d.OpenedAt < end); }
        var list = await q.Select(d => new { d.OpenedAt, Wc = d.WorkCenter != null ? d.WorkCenter.Name : null, Po = d.ProductionOrder != null ? d.ProductionOrder.Number : null, d.LotNo,
            d.Parameter, d.Hazard, d.Decision, d.Open, d.ClosedAt }).ToListAsync();
        return list.Select(d => Rb.Time(new Row
        {
            ["workCenter"] = d.Wc, ["order"] = d.Po, ["lot"] = d.LotNo, ["parameter"] = d.Parameter, ["hazard"] = d.Hazard, ["decision"] = d.Decision?.GetDisplayName() ?? "Chưa quyết định",
            ["open"] = Rb.YesNo(d.Open), ["deviations"] = 1m, ["hoursToClose"] = d.ClosedAt == null ? 0m : (decimal)Math.Round((d.ClosedAt.Value - d.OpenedAt).TotalHours, 1)
        }, "date", d.OpenedAt.Date)).ToList();
    }
}

/// <summary>Phiếu bảo trì / sửa chữa: thời gian dừng máy, chi phí nhân công, vật tư, thuê ngoài</summary>
public class MaintenanceDataset : Dataset
{
    public override string Key => "maintenance";
    public override string Title => "Phiếu bảo trì, sửa chữa thiết bị";
    public override string Group => "Bảo trì thiết bị";
    public override string Description => "Từng phiếu bảo trì: thiết bị, loại công việc, thời gian dừng máy, giờ công và chi phí nhân công, phụ tùng, thuê ngoài.";
    public override string Roles => AppRoles.FinanceView + "," + AppRoles.MaintenanceTeam;
    public override string DateLabel => "Ngày báo";
    public override IReadOnlyList<Field> Fields { get; } = Rb.With(
        new("date", "Ngày báo", FieldKind.Date), new("number", "Số phiếu", FieldKind.Text), new("equipment", "Thiết bị", FieldKind.Text), new("kind", "Loại công việc", FieldKind.Text),
        new("status", "Trạng thái", FieldKind.Text), new("technician", "Kỹ thuật viên", FieldKind.Text), new("orders", "Số phiếu (đếm)", FieldKind.Number),
        new("downtime", "Giờ dừng máy", FieldKind.Number), new("laborHours", "Giờ công", FieldKind.Number), new("laborCost", "Chi phí nhân công", FieldKind.Money),
        new("partsCost", "Chi phí phụ tùng", FieldKind.Money), new("outsideCost", "Chi phí thuê ngoài", FieldKind.Money), new("totalCost", "Tổng chi phí", FieldKind.Money));

    public override async Task<List<Row>> LoadAsync(ErpDbContext db, DateTime? from, DateTime? to)
    {
        var q = db.MaintenanceOrders.AsNoTracking().Where(o => o.Status != MaintenanceStatus.Cancelled);
        if (from.HasValue) q = q.Where(o => o.ReportedAt >= from.Value);
        if (to.HasValue) { var end = to.Value.Date.AddDays(1); q = q.Where(o => o.ReportedAt < end); }
        var list = await q.Select(o => new { o.ReportedAt, o.Number, Eq = o.Equipment != null ? o.Equipment.Code + " " + o.Equipment.Name : null, o.Kind, o.Status, o.Technician,
            o.DowntimeHours, o.LaborHours, o.LaborCost, o.PartsCost, o.OutsideCost }).ToListAsync();
        return list.Select(o => Rb.Time(new Row
        {
            ["number"] = o.Number, ["equipment"] = o.Eq, ["kind"] = o.Kind.GetDisplayName(), ["status"] = o.Status.GetDisplayName(), ["technician"] = o.Technician, ["orders"] = 1m,
            ["downtime"] = o.DowntimeHours, ["laborHours"] = o.LaborHours, ["laborCost"] = o.LaborCost, ["partsCost"] = o.PartsCost, ["outsideCost"] = o.OutsideCost,
            ["totalCost"] = o.LaborCost + o.PartsCost + o.OutsideCost
        }, "date", o.ReportedAt.Date)).ToList();
    }
}

/// <summary>Phiếu công việc tại xưởng (MES): sản lượng đạt, phế phẩm, thời gian theo trạm / ca</summary>
public class WorkJobDataset : Dataset
{
    public override string Key => "mes-jobs";
    public override string Title => "Phiếu công việc tại xưởng (MES)";
    public override string Group => "Sản xuất";
    public override string Description => "Từng phiếu giao việc: lệnh sản xuất, trạm, ca, sản lượng kế hoạch, đạt, phế phẩm, tỷ lệ phế phẩm và số phút thực hiện.";
    public override string Roles => AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Quality;
    public override string DateLabel => "Ngày kế hoạch";
    public override IReadOnlyList<Field> Fields { get; } = Rb.With(
        new("date", "Ngày kế hoạch", FieldKind.Date), new("number", "Số phiếu", FieldKind.Text), new("order", "Lệnh sản xuất", FieldKind.Text), new("item", "Sản phẩm", FieldKind.Text),
        new("workCenter", "Trạm / chuyền", FieldKind.Text), new("shift", "Ca", FieldKind.Text), new("status", "Trạng thái", FieldKind.Text),
        new("plannedQty", "SL kế hoạch", FieldKind.Qty), new("goodQty", "SL đạt", FieldKind.Qty), new("scrapQty", "SL phế phẩm", FieldKind.Qty),
        new("scrapPct", "Tỷ lệ phế phẩm (%)", FieldKind.Percent), new("minutes", "Số phút", FieldKind.Number));

    public override async Task<List<Row>> LoadAsync(ErpDbContext db, DateTime? from, DateTime? to)
    {
        var q = db.WorkJobs.AsNoTracking().Where(j => j.Status != WorkJobStatus.Cancelled);
        if (from.HasValue) q = q.Where(j => j.PlannedDate >= from.Value);
        if (to.HasValue) q = q.Where(j => j.PlannedDate <= to.Value);
        var list = await q.Select(j => new { j.PlannedDate, j.Number, Po = j.ProductionOrder!.Number, Item = j.ProductionOrder.Item != null ? j.ProductionOrder.Item.Name : null,
            Wc = j.WorkCenter != null ? j.WorkCenter.Name : null, j.Shift, j.Status, j.PlannedQty, j.GoodQty, j.ScrapQty, j.Minutes }).ToListAsync();
        return list.Select(j => Rb.Time(new Row
        {
            ["number"] = j.Number, ["order"] = j.Po, ["item"] = j.Item, ["workCenter"] = j.Wc, ["shift"] = j.Shift, ["status"] = j.Status.GetDisplayName(),
            ["plannedQty"] = j.PlannedQty, ["goodQty"] = j.GoodQty, ["scrapQty"] = j.ScrapQty,
            ["scrapPct"] = j.GoodQty + j.ScrapQty == 0 ? 0m : Math.Round(j.ScrapQty * 100m / (j.GoodQty + j.ScrapQty), 2), ["minutes"] = j.Minutes
        }, "date", j.PlannedDate)).ToList();
    }
}

/// <summary>Báo giá bao bì theo quy cách: tỷ lệ thắng, giá trị chào, biên lợi nhuận</summary>
public class PackQuoteDataset : Dataset
{
    public override string Key => "pack-quotes";
    public override string Title => "Báo giá bao bì";
    public override string Group => "Bao bì & carton";
    public override string Description => "Từng báo giá bao bì: khách hàng, sản phẩm, số lượng, giá thành, giá chào, giá trị chào và kết quả (thắng / thua).";
    public override string Roles => AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Production;
    public override string DateLabel => "Ngày báo giá";
    public override IReadOnlyList<Field> Fields { get; } = Rb.With(
        new("date", "Ngày báo giá", FieldKind.Date), new("number", "Số báo giá", FieldKind.Text), new("customer", "Khách hàng", FieldKind.Text), new("product", "Sản phẩm", FieldKind.Text),
        new("status", "Kết quả", FieldKind.Text), new("won", "Thắng", FieldKind.Text), new("quotes", "Số báo giá (đếm)", FieldKind.Number), new("qty", "Số lượng", FieldKind.Qty),
        new("unitCost", "Giá thành / sp", FieldKind.Money), new("unitPrice", "Giá chào / sp", FieldKind.Money), new("value", "Giá trị chào", FieldKind.Money),
        new("profit", "Lợi nhuận dự kiến", FieldKind.Money), new("weightKg", "Khối lượng giấy (kg)", FieldKind.Qty));

    public override async Task<List<Row>> LoadAsync(ErpDbContext db, DateTime? from, DateTime? to)
    {
        var q = db.PackQuotes.AsNoTracking().AsQueryable();
        if (from.HasValue) q = q.Where(x => x.Date >= from.Value);
        if (to.HasValue) q = q.Where(x => x.Date <= to.Value);
        var list = await q.Select(x => new { x.Date, x.Number, Cust = x.Customer != null ? x.Customer.Name : null, x.ProductName, x.Status, x.Quantity, x.UnitCost, x.UnitPrice, x.WeightKg }).ToListAsync();
        return list.Select(x => Rb.Time(new Row
        {
            ["number"] = x.Number, ["customer"] = x.Cust, ["product"] = x.ProductName, ["status"] = x.Status.GetDisplayName(),
            ["won"] = Rb.YesNo(x.Status is PackQuoteStatus.Won or PackQuoteStatus.Converted), ["quotes"] = 1m, ["qty"] = x.Quantity, ["unitCost"] = x.UnitCost, ["unitPrice"] = x.UnitPrice,
            ["value"] = Math.Round(x.Quantity * x.UnitPrice, 0), ["profit"] = Math.Round(x.Quantity * (x.UnitPrice - x.UnitCost), 0), ["weightKg"] = Math.Round(x.Quantity * x.WeightKg, 1)
        }, "date", x.Date)).ToList();
    }
}

/// <summary>Phiếu hỗ trợ khách hàng: số phiếu theo loại / mức ưu tiên, đúng hạn SLA, thời gian xử lý</summary>
public class TicketDataset : Dataset
{
    public override string Key => "tickets";
    public override string Title => "Phiếu hỗ trợ khách hàng";
    public override string Group => "Dịch vụ & dự án";
    public override string Description => "Từng phiếu hỗ trợ: khách hàng, loại yêu cầu, mức ưu tiên, người xử lý, trạng thái, đúng hạn SLA và số giờ xử lý.";
    public override string Roles => AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Services;
    public override string DateLabel => "Ngày tiếp nhận";
    public override IReadOnlyList<Field> Fields { get; } = Rb.With(
        new("date", "Ngày tiếp nhận", FieldKind.Date), new("number", "Số phiếu", FieldKind.Text), new("customer", "Khách hàng", FieldKind.Text), new("category", "Loại yêu cầu", FieldKind.Text),
        new("priority", "Mức ưu tiên", FieldKind.Text), new("assignee", "Người xử lý", FieldKind.Text), new("status", "Trạng thái", FieldKind.Text), new("onTime", "Đúng hạn SLA", FieldKind.Text),
        new("tickets", "Số phiếu (đếm)", FieldKind.Number), new("late", "Phiếu trễ hạn", FieldKind.Number), new("hours", "Giờ xử lý", FieldKind.Number));

    public override async Task<List<Row>> LoadAsync(ErpDbContext db, DateTime? from, DateTime? to)
    {
        var q = db.ServiceTickets.AsNoTracking().AsQueryable();
        if (from.HasValue) q = q.Where(t => t.CreatedAt >= from.Value);
        if (to.HasValue) { var end = to.Value.Date.AddDays(1); q = q.Where(t => t.CreatedAt < end); }
        var list = await q.Select(t => new { t.CreatedAt, t.Number, Cust = t.Partner != null ? t.Partner.Name : null, t.Category, t.Priority, Assignee = t.Assignee != null ? t.Assignee.FullName : null,
            t.Status, t.DueAt, t.ResolvedAt }).ToListAsync();
        var now = DateTime.Now;
        return list.Select(t =>
        {
            var late = (t.ResolvedAt ?? now) > t.DueAt;
            return Rb.Time(new Row
            {
                ["number"] = t.Number, ["customer"] = t.Cust, ["category"] = t.Category.GetDisplayName(), ["priority"] = t.Priority.GetDisplayName(), ["assignee"] = t.Assignee ?? "(chưa giao)",
                ["status"] = t.Status.GetDisplayName(), ["onTime"] = Rb.YesNo(!late), ["tickets"] = 1m, ["late"] = late ? 1m : 0m,
                ["hours"] = t.ResolvedAt == null ? 0m : (decimal)Math.Round((t.ResolvedAt.Value - t.CreatedAt).TotalHours, 1)
            }, "date", t.CreatedAt.Date);
        }).ToList();
    }
}

/// <summary>Giờ công dự án dịch vụ: giờ tính phí / không tính phí, doanh thu và chi phí nhân công</summary>
public class ProjectTimeDataset : Dataset
{
    public override string Key => "project-time";
    public override string Title => "Giờ công dự án";
    public override string Group => "Dịch vụ & dự án";
    public override string Description => "Từng dòng chấm công dự án: dự án, khách hàng, nhân viên, số giờ, giờ tính phí, doanh thu theo đơn giá và chi phí nhân công.";
    public override string Roles => AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Services;
    public override string DateLabel => "Ngày làm việc";
    public override IReadOnlyList<Field> Fields { get; } = Rb.With(
        new("date", "Ngày làm việc", FieldKind.Date), new("project", "Dự án", FieldKind.Text), new("customer", "Khách hàng", FieldKind.Text), new("employee", "Nhân viên", FieldKind.Text),
        new("billable", "Tính phí", FieldKind.Text), new("status", "Trạng thái", FieldKind.Text), new("hours", "Số giờ", FieldKind.Number), new("billableHours", "Giờ tính phí", FieldKind.Number),
        new("revenue", "Doanh thu theo giờ", FieldKind.Money), new("cost", "Chi phí nhân công", FieldKind.Money), new("margin", "Lãi gộp", FieldKind.Money));

    public override async Task<List<Row>> LoadAsync(ErpDbContext db, DateTime? from, DateTime? to)
    {
        var q = db.ProjectTimes.AsNoTracking().Where(t => t.Status != TimeStatus.Rejected);
        if (from.HasValue) q = q.Where(t => t.Date >= from.Value);
        if (to.HasValue) q = q.Where(t => t.Date <= to.Value);
        var list = await q.Select(t => new { t.Date, Proj = t.Project!.Code + " " + t.Project.Name, Cust = t.Project.Customer != null ? t.Project.Customer.Name : null,
            Emp = t.Employee != null ? t.Employee.FullName : null, t.Billable, t.Status, t.Hours, t.BillRate, t.CostRate }).ToListAsync();
        return list.Select(t =>
        {
            var rev = t.Billable ? Math.Round(t.Hours * t.BillRate, 0) : 0m; var cost = Math.Round(t.Hours * t.CostRate, 0);
            return Rb.Time(new Row
            {
                ["project"] = t.Proj, ["customer"] = t.Cust, ["employee"] = t.Emp, ["billable"] = Rb.YesNo(t.Billable), ["status"] = t.Status.GetDisplayName(),
                ["hours"] = t.Hours, ["billableHours"] = t.Billable ? t.Hours : 0m, ["revenue"] = rev, ["cost"] = cost, ["margin"] = rev - cost
            }, "date", t.Date);
        }).ToList();
    }
}
