using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record TripRow(DeliveryTrip Trip, int Shipments, decimal WeightKg, decimal Variance, decimal VariancePct, decimal CostPerKg);

/// <summary>Chuyến giao hàng: gợi ý gom vận đơn lên xe theo tuyến và tải trọng, xuất phát / hoàn thành chuyến, chia cước vào từng vận đơn và đối chiếu cước với nhà vận chuyển</summary>
public class TripService
{
    private readonly ErpDbContext _db; private readonly CurrentUser _user; private readonly SettingsService _set;
    public TripService(ErpDbContext db, CurrentUser user, SettingsService set) { _db = db; _user = user; _set = set; }

    public async Task<Dictionary<int, decimal>> WeightsAsync(IEnumerable<int> shipmentIds)
    {
        var ids = shipmentIds.ToList();
        var rows = await _db.Shipments.AsNoTracking().Where(s => ids.Contains(s.Id)).Select(s => new { s.Id, W = s.InventoryDoc!.Lines.Sum(l => l.Quantity * l.Item!.UnitWeightKg) }).ToListAsync();
        return rows.ToDictionary(r => r.Id, r => r.W);
    }

    public IQueryable<Shipment> Unassigned() => _db.Shipments.Where(s => s.TripId == null && s.Status == ShipmentStatus.Preparing);

    public async Task<List<TripGroup>> SuggestAsync()
    {
        var ships = await Unassigned().AsNoTracking().Select(s => new { s.Id, s.Address, Route = s.SalesOrder!.Customer!.DeliveryRoute }).ToListAsync();
        var w = await WeightsAsync(ships.Select(s => s.Id));
        var vehicles = await _db.DeliveryVehicles.AsNoTracking().Where(v => v.IsActive).Select(v => new TripVehicle(v.Id, v.CapacityKg)).ToListAsync();
        return TripPlanner.Plan(ships.Select(s => new TripItem(s.Id, string.IsNullOrWhiteSpace(s.Route) ? TripPlanner.RouteKey(s.Address) : s.Route.Trim(), w.GetValueOrDefault(s.Id))), vehicles);
    }

    public static decimal PlannedFreight(DeliveryVehicle? v, decimal km) => v == null ? 0 : Math.Round(v.RatePerTrip + v.RatePerKm * km, 0);

    public async Task<DeliveryTrip> CreateAsync(DateTime date, int? vehicleId, string? route, decimal km, IEnumerable<int> shipmentIds, bool allowOverload = false)
    {
        var ids = shipmentIds.Distinct().ToList(); if (ids.Count == 0) throw new BusinessException("Chọn ít nhất một vận đơn.");
        var ships = await _db.Shipments.Where(s => ids.Contains(s.Id)).ToListAsync();
        if (ships.Count != ids.Count) throw new BusinessException("Có vận đơn không tồn tại.");
        if (ships.Any(s => s.TripId != null || s.Status != ShipmentStatus.Preparing)) throw new BusinessException("Chỉ gom vận đơn đang chuẩn bị và chưa thuộc chuyến nào.");
        DeliveryVehicle? v = null;
        if (vehicleId != null)
        {
            v = await _db.DeliveryVehicles.FindAsync(vehicleId) ?? throw new BusinessException("Không tìm thấy xe.");
            if (!v.IsActive) throw new BusinessException("Xe đã ngừng dùng.");
            if (await _db.DeliveryTrips.AnyAsync(t => t.VehicleId == vehicleId && t.Date == date.Date && (t.Status == TripStatus.Planned || t.Status == TripStatus.OnRoad))) throw new BusinessException($"Xe {v.Plate} đã có chuyến trong ngày {date:dd/MM/yyyy}.");
            var weight = (await WeightsAsync(ids)).Values.Sum();
            if (weight > v.CapacityKg && !allowOverload) throw new BusinessException($"Tổng khối lượng {weight:0.#} kg vượt tải trọng {v.CapacityKg:0.#} kg của xe {v.Plate}.");
        }
        if (km < 0) throw new BusinessException("Quãng đường không âm.");
        var t = new DeliveryTrip { Date = date.Date, VehicleId = vehicleId, RouteName = route, DistanceKm = km, PlannedFreight = PlannedFreight(v, km), CreatedById = _user.Id, Number = await DocNumbers.NextAsync(_db.DeliveryTrips.Select(x => x.Number), "CG", date) };
        _db.DeliveryTrips.Add(t); await _db.SaveChangesAsync();
        foreach (var s in ships) s.TripId = t.Id;
        await _db.SaveChangesAsync(); return t;
    }

    private async Task<DeliveryTrip> GetAsync(int id) => await _db.DeliveryTrips.Include(t => t.Vehicle).Include(t => t.Shipments).FirstOrDefaultAsync(t => t.Id == id) ?? throw new BusinessException("Không tìm thấy chuyến.");

    public async Task<DeliveryTrip> AddShipmentAsync(int tripId, int shipmentId, bool allowOverload = false)
    {
        var t = await GetAsync(tripId); if (t.Status != TripStatus.Planned) throw new BusinessException("Chỉ thêm vận đơn vào chuyến chưa xuất phát.");
        var s = await _db.Shipments.FindAsync(shipmentId) ?? throw new BusinessException("Không tìm thấy vận đơn.");
        if (s.TripId != null || s.Status != ShipmentStatus.Preparing) throw new BusinessException("Vận đơn đã thuộc chuyến khác hoặc không còn ở trạng thái chuẩn bị.");
        if (t.Vehicle != null && !allowOverload)
        {
            var w = (await WeightsAsync(t.Shipments.Select(x => x.Id).Append(shipmentId))).Values.Sum();
            if (w > t.Vehicle.CapacityKg) throw new BusinessException($"Thêm vận đơn này thì tổng {w:0.#} kg vượt tải trọng {t.Vehicle.CapacityKg:0.#} kg.");
        }
        s.TripId = t.Id; await _db.SaveChangesAsync(); return t;
    }

    public async Task RemoveShipmentAsync(int tripId, int shipmentId)
    {
        var t = await GetAsync(tripId); if (t.Status != TripStatus.Planned) throw new BusinessException("Chuyến đã xuất phát, không bỏ vận đơn được.");
        var s = t.Shipments.FirstOrDefault(x => x.Id == shipmentId) ?? throw new BusinessException("Vận đơn không thuộc chuyến này.");
        s.TripId = null; await _db.SaveChangesAsync();
    }

    public async Task<DeliveryTrip> DepartAsync(int id)
    {
        var t = await GetAsync(id); if (t.Status != TripStatus.Planned) throw new BusinessException("Chuyến đã xuất phát hoặc kết thúc.");
        if (t.Shipments.Count == 0) throw new BusinessException("Chuyến chưa có vận đơn.");
        foreach (var s in t.Shipments)
        {
            if (s.Status != ShipmentStatus.Preparing) continue;
            s.Status = ShipmentStatus.InTransit; s.ShippedAt ??= DateTime.Now;
            if (t.Vehicle != null) { s.VehicleNo = t.Vehicle.Plate; s.Driver = t.Vehicle.Driver; s.Carrier ??= t.Vehicle.Carrier?.Name; }
        }
        t.Status = TripStatus.OnRoad; t.DepartedAt = DateTime.Now; await _db.SaveChangesAsync(); return t;
    }

    /// <summary>Hoàn thành chuyến: mọi vận đơn phải đã giao hoặc giao thất bại; cước thực tế được chia vào từng vận đơn theo khối lượng</summary>
    public async Task<DeliveryTrip> CompleteAsync(int id, decimal actualFreight, string? statementRef)
    {
        var t = await GetAsync(id); if (t.Status != TripStatus.OnRoad) throw new BusinessException("Chỉ hoàn thành chuyến đang chạy.");
        var open = t.Shipments.Count(s => s.Status is ShipmentStatus.Preparing or ShipmentStatus.InTransit);
        if (open > 0) throw new BusinessException($"Còn {open} vận đơn chưa ghi giao thành công hoặc thất bại (Giao hàng & vận chuyển).");
        if (actualFreight < 0) throw new BusinessException("Cước không âm.");
        t.ActualFreight = Math.Round(actualFreight, 0); t.StatementRef = string.IsNullOrWhiteSpace(statementRef) ? null : statementRef.Trim();
        var w = await WeightsAsync(t.Shipments.Select(s => s.Id)); var totalW = w.Values.Sum();
        decimal given = 0; var list = t.Shipments.OrderBy(s => s.Id).ToList();
        for (var i = 0; i < list.Count; i++)
        {
            var share = i == list.Count - 1 ? t.ActualFreight - given : Math.Round(t.ActualFreight * (totalW > 0 ? w.GetValueOrDefault(list[i].Id) / totalW : 1m / list.Count), 0);
            list[i].Freight = share; given += share;
        }
        t.Status = TripStatus.Done; t.CompletedAt = DateTime.Now; await _db.SaveChangesAsync(); return t;
    }

    public async Task<DeliveryTrip> CancelAsync(int id)
    {
        var t = await GetAsync(id); if (t.Status != TripStatus.Planned) throw new BusinessException("Chỉ hủy chuyến chưa xuất phát.");
        foreach (var s in t.Shipments) s.TripId = null;
        t.Status = TripStatus.Cancelled; await _db.SaveChangesAsync(); return t;
    }

    public async Task<List<TripRow>> RowsAsync(DateTime from, DateTime to)
    {
        var trips = await _db.DeliveryTrips.AsNoTracking().Include(t => t.Vehicle).ThenInclude(v => v!.Carrier).Include(t => t.Shipments).Where(t => t.Date >= from.Date && t.Date <= to.Date && t.Status != TripStatus.Cancelled).OrderByDescending(t => t.Date).ThenByDescending(t => t.Id).ToListAsync();
        var w = await WeightsAsync(trips.SelectMany(t => t.Shipments.Select(s => s.Id)));
        return trips.Select(t =>
        {
            var kg = t.Shipments.Sum(s => w.GetValueOrDefault(s.Id)); var diff = t.Status == TripStatus.Done ? t.ActualFreight - t.PlannedFreight : 0;
            return new TripRow(t, t.Shipments.Count, kg, diff, t.PlannedFreight == 0 || t.Status != TripStatus.Done ? 0 : Math.Round(diff / t.PlannedFreight * 100m, 1), t.Status == TripStatus.Done && kg > 0 ? Math.Round(t.ActualFreight / kg, 0) : 0);
        }).ToList();
    }
}
