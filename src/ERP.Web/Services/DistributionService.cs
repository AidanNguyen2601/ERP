using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record PlannedLine(int ItemId, string ItemCode, string ItemName, string Unit, decimal Quantity, decimal UnitPrice, decimal DiscountPct, int VatRate, string? Promo)
{
    public decimal Amount => Math.Round(Quantity * UnitPrice * (100 - DiscountPct) / 100m, 0);
}
public record OrderResult(SalesOrder Order, List<PlannedLine> Lines, string? Warning);
public record CoverageRow(string Rep, int Planned, int Visited, int Ordered, int Closed, decimal OrderValue) { public decimal Coverage => Planned == 0 ? 0 : Math.Round(Visited * 100m / Planned, 1); public decimal Strike => Visited == 0 ? 0 : Math.Round(Ordered * 100m / Visited, 1); }
public record RouteSalesRow(SalesRoute Route, int Customers, int Visits, int Orders, decimal Revenue);
public record RouteDebtRow(SalesRoute Route, Partner Customer, decimal Balance, decimal OpenOrders);

/// <summary>Phân phối: tuyến bán hàng và lịch viếng thăm, lên đơn tại cửa hàng kèm khuyến mại tự động, độ phủ và hiệu quả theo tuyến, công nợ theo tuyến</summary>
public class DistributionService
{
    private readonly ErpDbContext _db; private readonly SalesService _sales; private readonly PricingService _pricing; private readonly CurrentUser _user;
    public DistributionService(ErpDbContext db, SalesService sales, PricingService pricing, CurrentUser user) { _db = db; _sales = sales; _pricing = pricing; _user = user; }

    // ------------------------------------------------------------------ tuyến
    public async Task<SalesRoute> SaveRouteAsync(SalesRoute m)
    {
        m.Code = (m.Code ?? "").Trim().ToUpperInvariant(); m.Name = (m.Name ?? "").Trim();
        if (m.Code.Length == 0 || m.Name.Length == 0) throw new BusinessException("Nhập mã và tên tuyến.");
        if (await _db.SalesRoutes.AnyAsync(r => r.Code == m.Code && r.Id != m.Id)) throw new BusinessException($"Mã tuyến {m.Code} đã tồn tại.");
        if (m.RepUserId != null && !await _db.Users.AnyAsync(u => u.Id == m.RepUserId && u.IsActive)) throw new BusinessException("Nhân viên bán hàng không hợp lệ.");
        if (m.Id == 0) _db.SalesRoutes.Add(m);
        else { var e = await _db.SalesRoutes.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy tuyến."); e.Code = m.Code; e.Name = m.Name; e.RepUserId = m.RepUserId; e.IsActive = m.IsActive; m = e; }
        await _db.SaveChangesAsync(); return m;
    }

    public async Task AddRouteCustomerAsync(int routeId, int customerId, DayOfWeek weekday, int sequence)
    {
        if (!await _db.SalesRoutes.AnyAsync(r => r.Id == routeId)) throw new BusinessException("Không tìm thấy tuyến.");
        if (!await _db.Partners.AnyAsync(p => p.Id == customerId && p.IsCustomer)) throw new BusinessException("Chọn khách hàng.");
        if (await _db.RouteCustomers.AnyAsync(c => c.RouteId == routeId && c.CustomerId == customerId && c.Weekday == weekday)) throw new BusinessException("Khách này đã có trong tuyến vào thứ đã chọn.");
        _db.RouteCustomers.Add(new RouteCustomer { RouteId = routeId, CustomerId = customerId, Weekday = weekday, Sequence = sequence <= 0 ? 1 : sequence }); await _db.SaveChangesAsync();
    }

    public async Task RemoveRouteCustomerAsync(int id) { var c = await _db.RouteCustomers.FindAsync(id); if (c != null) { _db.RouteCustomers.Remove(c); await _db.SaveChangesAsync(); } }

    // ------------------------------------------------------------------ lịch viếng thăm
    /// <summary>Tạo lượt viếng thăm của ngày từ các tuyến đang dùng (mỗi khách, mỗi tuyến một lượt; chạy lại không nhân đôi)</summary>
    public async Task<int> PlanVisitsAsync(DateTime date)
    {
        date = date.Date; var made = 0;
        var rcs = await _db.RouteCustomers.Include(c => c.Route).Where(c => c.Weekday == date.DayOfWeek && c.Route!.IsActive).OrderBy(c => c.RouteId).ThenBy(c => c.Sequence).ToListAsync();
        var existing = (await _db.CustomerVisits.Where(v => v.Date == date && v.RouteId != null).Select(v => new { v.RouteId, v.CustomerId }).ToListAsync()).Select(x => (x.RouteId!.Value, x.CustomerId)).ToHashSet();
        foreach (var c in rcs)
        {
            if (existing.Contains((c.RouteId, c.CustomerId))) continue;
            _db.CustomerVisits.Add(new CustomerVisit { Date = date, RouteId = c.RouteId, CustomerId = c.CustomerId, UserId = c.Route!.RepUserId, Sequence = c.Sequence, BranchId = c.Route.BranchId }); made++;
        }
        if (made > 0) await _db.SaveChangesAsync();
        return made;
    }

    private async Task<CustomerVisit> LoadAsync(int id, bool manager)
    {
        var v = await _db.CustomerVisits.Include(x => x.Customer).FirstOrDefaultAsync(x => x.Id == id) ?? throw new BusinessException("Không tìm thấy lượt viếng thăm.");
        if (!manager && v.UserId != null && v.UserId != _user.Id) throw new BusinessException("Lượt viếng thăm này thuộc nhân viên khác.");
        return v;
    }

    public async Task CheckInAsync(int id, decimal? lat, decimal? lng, bool manager = false)
    {
        var v = await LoadAsync(id, manager);
        if (v.Result is not (VisitResult.Planned or VisitResult.InProgress)) throw new BusinessException("Lượt viếng thăm đã kết thúc.");
        v.Result = VisitResult.InProgress; v.CheckInAt ??= DateTime.Now; v.Latitude = lat ?? v.Latitude; v.Longitude = lng ?? v.Longitude;
        await _db.SaveChangesAsync();
    }

    public async Task CompleteAsync(int id, VisitResult result, string? note, bool manager = false)
    {
        var v = await LoadAsync(id, manager);
        if (result is not (VisitResult.NoOrder or VisitResult.Closed)) throw new BusinessException("Kết quả chỉ chọn Không đặt hàng hoặc Cửa hàng đóng cửa; muốn có đơn hãy lên đơn hàng.");
        if (v.Result is VisitResult.Ordered) throw new BusinessException("Lượt viếng thăm đã lên đơn.");
        if (result == VisitResult.NoOrder && string.IsNullOrWhiteSpace(note)) throw new BusinessException("Ghi lý do khách không đặt hàng.");
        v.Result = result; v.Note = note; v.CheckInAt ??= DateTime.Now; v.CheckOutAt = DateTime.Now;
        await _db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ khuyến mại mua X tặng Y
    public async Task<FreeGoodsPromo> SaveFreeGoodsAsync(FreeGoodsPromo m)
    {
        m.Code = (m.Code ?? "").Trim().ToUpperInvariant(); m.Name = (m.Name ?? "").Trim();
        if (m.Code.Length == 0 || m.Name.Length == 0) throw new BusinessException("Nhập mã và tên chương trình.");
        if (m.ToDate.Date < m.FromDate.Date) throw new BusinessException("Ngày kết thúc phải sau ngày bắt đầu.");
        if (m.MinQty <= 0 || m.FreeQty <= 0) throw new BusinessException("Số lượng mua tối thiểu và số lượng tặng phải lớn hơn 0.");
        if (!await _db.Items.AnyAsync(i => i.Id == m.ItemId) || !await _db.Items.AnyAsync(i => i.Id == m.FreeItemId)) throw new BusinessException("Chọn hàng mua và hàng tặng.");
        if (await _db.FreeGoodsPromos.AnyAsync(p => p.Code == m.Code && p.Id != m.Id)) throw new BusinessException($"Mã chương trình {m.Code} đã tồn tại.");
        if (m.Id == 0) _db.FreeGoodsPromos.Add(m);
        else
        {
            var e = await _db.FreeGoodsPromos.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy chương trình.");
            e.Code = m.Code; e.Name = m.Name; e.FromDate = m.FromDate; e.ToDate = m.ToDate; e.ItemId = m.ItemId; e.MinQty = m.MinQty; e.FreeItemId = m.FreeItemId; e.FreeQty = m.FreeQty; e.IsActive = m.IsActive; m = e;
        }
        await _db.SaveChangesAsync(); return m;
    }

    /// <summary>Tính các dòng đơn: giá và chiết khấu theo bảng giá / khuyến mại giảm % sẵn có của khách (PricingService), thêm hàng tặng theo quy tắc mua X tặng Y</summary>
    public async Task<List<PlannedLine>> PriceAsync(IEnumerable<(int ItemId, decimal Qty)> wanted, int customerId, DateTime date)
    {
        var want = wanted.Where(w => w.Qty != 0).GroupBy(w => w.ItemId).Select(g => (ItemId: g.Key, Qty: g.Sum(x => x.Qty))).ToList();
        if (want.Count == 0) throw new BusinessException("Chọn ít nhất một mặt hàng.");
        if (want.Any(w => w.Qty < 0)) throw new BusinessException("Số lượng không được âm.");
        var rules = (await _db.FreeGoodsPromos.AsNoTracking().ToListAsync()).Where(p => p.RunningOn(date)).ToList();
        var ids = want.Select(w => w.ItemId).Concat(rules.Select(r => r.FreeItemId)).Distinct().ToList();
        var items = await _db.Items.AsNoTracking().Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id);
        var lines = new List<PlannedLine>(); var free = new Dictionary<int, (decimal Qty, string Promo)>();
        foreach (var (itemId, qty) in want)
        {
            if (!items.TryGetValue(itemId, out var it) || !it.IsActive) throw new BusinessException("Mặt hàng không hợp lệ hoặc đã ngừng kinh doanh.");
            var pr = await _pricing.GetAsync(itemId, customerId, qty, date);
            if (pr.Price <= 0) throw new BusinessException($"{it.Code} chưa có giá bán.");
            lines.Add(new PlannedLine(itemId, it.Code, it.Name, it.Unit, qty, pr.Price, pr.DiscountPct, it.VatRate, pr.DiscountPct > 0 ? $"{pr.Source}: giảm {pr.DiscountPct:0.##}%" : null));
            foreach (var r in rules.Where(r => r.ItemId == itemId && qty >= r.MinQty))
            {
                var give = Math.Floor(qty / r.MinQty) * r.FreeQty; if (give <= 0) continue;
                var cur = free.GetValueOrDefault(r.FreeItemId); free[r.FreeItemId] = (cur.Qty + give, $"{r.Code}: mua {r.MinQty:0.##} tặng {r.FreeQty:0.##}");
            }
        }
        foreach (var (fid, f) in free)
        {
            var fi = items[fid]; lines.Add(new PlannedLine(fid, fi.Code, fi.Name, fi.Unit, f.Qty, 0, 0, fi.VatRate, "Hàng tặng – " + f.Promo));
        }
        return lines;
    }

    // ------------------------------------------------------------------ lên đơn tại cửa hàng
    public async Task<OrderResult> CreateOrderAsync(int visitId, IEnumerable<(int ItemId, decimal Qty)> wanted, int? warehouseId = null, bool manager = false)
    {
        var v = await LoadAsync(visitId, manager);
        if (v.SalesOrderId != null) throw new BusinessException("Lượt viếng thăm này đã có đơn hàng.");
        if (v.Result is VisitResult.NoOrder or VisitResult.Closed) throw new BusinessException("Lượt viếng thăm đã kết thúc không đặt hàng.");
        var date = DateTime.Today; var lines = await PriceAsync(wanted, v.CustomerId, date);
        var wh = warehouseId ?? await _db.Warehouses.Where(w => w.IsActive && w.ConsignmentPartnerId == null).OrderBy(w => w.Id).Select(w => (int?)w.Id).FirstOrDefaultAsync() ?? throw new BusinessException("Chưa có kho xuất hàng.");
        var so = new SalesOrder { Number = await DocNumbers.NextAsync(_db.SalesOrders.Select(x => x.Number), "DBH", date), Date = date, CustomerId = v.CustomerId, WarehouseId = wh, DeliveryDate = date.AddDays(1), Status = SoStatus.Draft, CreatedById = _user.Id,
            Note = $"Đơn lên tại tuyến – lượt viếng thăm {v.Date:dd/MM/yyyy}" };
        foreach (var l in lines) so.Lines.Add(new SalesOrderLine { ItemId = l.ItemId, Quantity = l.Quantity, UnitPrice = l.UnitPrice, DiscountPct = l.DiscountPct, VatRate = l.VatRate });
        SalesService.Recalc(so); _db.SalesOrders.Add(so); await _db.SaveChangesAsync();
        v.SalesOrderId = so.Id; v.Result = VisitResult.Ordered; v.CheckInAt ??= DateTime.Now; v.CheckOutAt = DateTime.Now; await _db.SaveChangesAsync();
        string? warn = null;
        var limit = v.Customer?.CreditLimit ?? 0;
        if (limit > 0) { var (bal, open) = await _sales.ExposureAsync(v.CustomerId, so.Id); if (bal + open + so.Total > limit) warn = $"Vượt hạn mức công nợ ({limit:N0}): đơn cần được duyệt khi xác nhận."; }
        return new OrderResult(so, lines, warn);
    }

    // ------------------------------------------------------------------ báo cáo
    public async Task<List<CoverageRow>> CoverageAsync(DateTime from, DateTime to)
    {
        var visits = await _db.CustomerVisits.AsNoTracking().Include(v => v.User).Include(v => v.SalesOrder).Where(v => v.Date >= from.Date && v.Date <= to.Date).ToListAsync();
        return visits.GroupBy(v => v.User?.FullName ?? "(chưa phân công)").OrderBy(g => g.Key)
            .Select(g => new CoverageRow(g.Key, g.Count(), g.Count(v => v.Result != VisitResult.Planned), g.Count(v => v.Result == VisitResult.Ordered), g.Count(v => v.Result == VisitResult.Closed), g.Sum(v => v.SalesOrder?.Total ?? 0))).ToList();
    }

    public async Task<List<RouteSalesRow>> RouteSalesAsync(DateTime from, DateTime to)
    {
        var routes = await _db.SalesRoutes.AsNoTracking().Include(r => r.RepUser).Include(r => r.Customers).OrderBy(r => r.Code).ToListAsync();
        var visits = await _db.CustomerVisits.AsNoTracking().Include(v => v.SalesOrder).Where(v => v.Date >= from.Date && v.Date <= to.Date && v.RouteId != null).ToListAsync();
        return routes.Select(r => { var vs = visits.Where(v => v.RouteId == r.Id).ToList(); return new RouteSalesRow(r, r.Customers.Select(c => c.CustomerId).Distinct().Count(), vs.Count, vs.Count(v => v.SalesOrderId != null), vs.Sum(v => v.SalesOrder?.Total ?? 0)); }).ToList();
    }

    public async Task<List<RouteDebtRow>> RouteDebtAsync()
    {
        var rcs = await _db.RouteCustomers.AsNoTracking().Include(c => c.Route).Include(c => c.Customer).Where(c => c.Route!.IsActive).ToListAsync();
        var rows = new List<RouteDebtRow>();
        foreach (var g in rcs.GroupBy(c => (c.RouteId, c.CustomerId)))
        {
            var c = g.First(); var (bal, open) = await _sales.ExposureAsync(c.CustomerId, 0);
            if (bal != 0 || open != 0) rows.Add(new RouteDebtRow(c.Route!, c.Customer!, bal, open));
        }
        return rows.OrderBy(r => r.Route.Code).ThenByDescending(r => r.Balance).ToList();
    }
}
