using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.ViewModels;

namespace ERP.Web.Services;

public record DriverPayRow(string Driver, Employee? Employee, int Trips, decimal Km, decimal Pay);
public record VehicleProfitRow(DeliveryVehicle Vehicle, int Trips, decimal Km, decimal Revenue, decimal Costs, decimal DriverPay, decimal HiredCost, decimal Liters, Dictionary<VehicleCostKind, decimal> ByKind)
{
    public decimal TotalCost => Costs + DriverPay + HiredCost;
    public decimal Margin => Revenue - TotalCost;
    public decimal? LitersPer100Km => Km > 0 && Liters > 0 ? Math.Round(Liters * 100 / Km, 1) : null;
}
public record CarrierDue(Partner Carrier, List<TransportOrder> Orders, List<DeliveryTrip> Trips) { public decimal Amount => Orders.Sum(o => o.BuyCost) + Trips.Sum(t => t.ActualFreight); }
public record ModeMarginRow(string Mode, int Orders, decimal Revenue, decimal Cost) { public decimal Margin => Revenue - Cost; public decimal MarginPct => Revenue == 0 ? 0 : Math.Round(Margin * 100 / Revenue, 1); }
public record ContainerCharge(string Kind, DateTime? From, DateTime To, int Days, int Free, int Over, decimal Amount, bool Running) { public int DaysLeft => Free - Days; }
public record ContainerRow(ContainerUnit Unit, ContainerCharge? Dem, ContainerCharge? Det) { public decimal Total => (Dem?.Amount ?? 0) + (Det?.Amount ?? 0); }
public record TripSuggestion(string Region, DeliveryVehicle Vehicle, List<TransportOrder> Orders) { public decimal Kg => Orders.Sum(o => o.WeightKg); public decimal Cbm => Orders.Sum(o => o.VolumeCbm); }
public record TripLoad(DeliveryTrip Trip, List<TransportOrder> Orders, decimal MaxCbm, VehiclePosition? Last) { public decimal Kg => Orders.Sum(o => o.WeightKg); public decimal Cbm => Orders.Sum(o => o.VolumeCbm); }

/// <summary>
/// Logistics nâng cao:
/// – chi phí xe (nhiên liệu, cầu đường, sửa chữa…), tạm ứng và quyết toán chuyến của tài xế (qua phân hệ chi phí nhân viên), lương chuyến, lãi lỗ theo xe;
/// – thuê xe ngoài: giá cước mua theo tuyến, giao đơn cho nhà xe, bảng kê cước phải trả → hóa đơn mua nháp, so lãi xe nhà / xe thuê;
/// – container (mốc, phí lưu cont DEM / lưu vỏ DET), tờ khai hải quan, chứng từ lô hàng;
/// – điều phối xe theo ngày, gợi ý gom đơn theo vùng, vị trí GPS từ ứng dụng tài xế, mã tra cứu hành trình cho khách.
/// </summary>
public class LogisticsPlusService
{
    private readonly ErpDbContext _db; private readonly CashService _cash; private readonly ExpenseService _expense; private readonly LogisticsService _logi;
    private readonly InvoiceService _invoices; private readonly CurrentUser _user;
    public LogisticsPlusService(ErpDbContext db, CashService cash, ExpenseService expense, LogisticsService logi, InvoiceService invoices, CurrentUser user)
    { _db = db; _cash = cash; _expense = expense; _logi = logi; _invoices = invoices; _user = user; }

    private const string Code32 = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    public static string NewTrackingCode() => new string(RandomNumberGenerator.GetBytes(10).Select(b => Code32[b % Code32.Length]).ToArray());

    // ================================================================== chi phí xe & tài xế
    public static string DefaultAccount(VehicleCostKind k) => k switch { VehicleCostKind.Fuel => "6272", VehicleCostKind.Other => "6278", _ => "6277" };

    public async Task<VehicleCost> SaveCostAsync(VehicleCost m, int? cashAccountId)
    {
        var v = await _db.DeliveryVehicles.FindAsync(m.VehicleId) ?? throw new BusinessException("Chọn xe.");
        if (m.Amount <= 0) throw new BusinessException("Số tiền phải lớn hơn 0.");
        if (m.Liters < 0 || m.OdometerKm < 0) throw new BusinessException("Số lít / số km không được âm.");
        if (m.Kind == VehicleCostKind.Fuel && m.Liters <= 0) throw new BusinessException("Nhập số lít nhiên liệu.");
        if (m.TripId != null)
        {
            var t = await _db.DeliveryTrips.FindAsync(m.TripId) ?? throw new BusinessException("Không tìm thấy chuyến.");
            if (t.VehicleId != m.VehicleId) throw new BusinessException($"Chuyến {t.Number} không chạy bằng xe {v.Plate}.");
            if (t.Status == TripStatus.Cancelled) throw new BusinessException("Chuyến đã hủy.");
        }
        if (m.PaidBy == CostPaidBy.Driver && m.TripId == null) throw new BusinessException("Chi phí tài xế ứng trước phải gắn với chuyến để quyết toán.");
        m.AccountCode = string.IsNullOrWhiteSpace(m.AccountCode) ? DefaultAccount(m.Kind) : m.AccountCode.Trim();
        var acc = await _db.Accounts.FirstOrDefaultAsync(a => a.Code == m.AccountCode && a.IsActive) ?? throw new BusinessException($"Tài khoản {m.AccountCode} không tồn tại.");
        m.Amount = Math.Round(m.Amount, 0); m.Date = m.Date.Date; m.Id = 0; m.CashVoucherId = null; m.ClaimId = null;
        if (m.PaidBy == CostPaidBy.Company)
        {
            if (cashAccountId == null) throw new BusinessException("Chọn quỹ chi tiền.");
            var cv = await _cash.CreateAsync(new CashVoucherForm
            {
                Type = CashVoucherType.Payment, Date = m.Date, CashAccountId = cashAccountId, Purpose = CashPurpose.Other, CounterAccountId = acc.Id, Amount = m.Amount,
                Description = $"{m.Kind.GetDisplayName()} xe {v.Plate}" + (string.IsNullOrWhiteSpace(m.Note) ? "" : " – " + m.Note.Trim()), PayerPayee = v.Driver
            });
            m.CashVoucherId = cv.Id;
        }
        _db.VehicleCosts.Add(m); await _db.SaveChangesAsync(); return m;
    }

    public async Task DeleteCostAsync(int id)
    {
        var c = await _db.VehicleCosts.FindAsync(id) ?? throw new BusinessException("Không tìm thấy chi phí.");
        if (c.ClaimId != null) throw new BusinessException("Chi phí đã đưa vào bản kê quyết toán chuyến: hủy bản kê trước.");
        if (c.CashVoucherId != null)
        {
            var v = await _db.CashVouchers.Include(x => x.Allocations).FirstAsync(x => x.Id == c.CashVoucherId);
            if (v.Status == DocStatus.Posted) await _cash.CancelAsync(v, "Xóa chi phí xe");
        }
        _db.VehicleCosts.Remove(c); await _db.SaveChangesAsync();
    }

    private async Task<(DeliveryTrip Trip, Employee Driver)> TripDriverAsync(int tripId)
    {
        var t = await _db.DeliveryTrips.Include(x => x.Vehicle).FirstOrDefaultAsync(x => x.Id == tripId) ?? throw new BusinessException("Không tìm thấy chuyến.");
        var empId = await _db.VehicleProfiles.Where(p => p.VehicleId == t.VehicleId).Select(p => p.DriverEmployeeId).FirstOrDefaultAsync()
            ?? throw new BusinessException($"Xe {t.Vehicle?.Plate} chưa gắn tài xế là nhân viên (khai báo ở Đội xe).");
        var emp = await _db.Employees.FindAsync(empId) ?? throw new BusinessException("Không tìm thấy nhân viên tài xế.");
        return (t, emp);
    }

    /// <summary>Tạm ứng tiền đi đường cho tài xế của chuyến (phiếu chi, Nợ 141)</summary>
    public async Task<ExpenseAdvance> AdvanceAsync(int tripId, decimal amount, int cashAccountId)
    {
        var (t, emp) = await TripDriverAsync(tripId);
        if (t.Status == TripStatus.Cancelled) throw new BusinessException("Chuyến đã hủy.");
        return await _expense.AdvanceAsync(emp.Id, DateTime.Today, amount, $"Tạm ứng chuyến {t.Number}", cashAccountId);
    }

    /// <summary>Quyết toán chuyến: các khoản tài xế đã ứng trả của chuyến thành bản kê chi phí gửi duyệt; kế toán duyệt và thanh toán ở mục Chi phí & hoàn ứng (cấn trừ tạm ứng)</summary>
    public async Task<ExpenseClaim> SettleTripAsync(int tripId)
    {
        var (t, emp) = await TripDriverAsync(tripId);
        var costs = await _db.VehicleCosts.Where(c => c.TripId == tripId && c.PaidBy == CostPaidBy.Driver && c.ClaimId == null).OrderBy(c => c.Date).ToListAsync();
        if (costs.Count == 0) throw new BusinessException("Chuyến không còn khoản chi nào của tài xế chưa quyết toán.");
        var lines = costs.Select(c => new ExpenseClaimLine { Date = c.Date, Description = $"{c.Kind.GetDisplayName()} – chuyến {t.Number}" + (string.IsNullOrWhiteSpace(c.Note) ? "" : $" ({c.Note})"), AccountCode = c.AccountCode, ReceiptNo = c.ReceiptNo, Amount = c.Amount }).ToList();
        var claim = await _expense.SaveDraftAsync(new ExpenseClaim { EmployeeId = emp.Id, Title = $"Quyết toán chuyến {t.Number} – xe {t.Vehicle?.Plate}", Date = DateTime.Today }, lines);
        await _expense.SubmitAsync(claim.Id);
        foreach (var c in costs) c.ClaimId = claim.Id;
        await _db.SaveChangesAsync();
        return claim;
    }

    private static decimal TripPay(VehicleProfile? p, DeliveryTrip t) => p == null ? 0 : Math.Round(p.TripPayFixed + p.TripPayPerKm * t.DistanceKm, 0);

    public async Task<List<DriverPayRow>> DriverPayAsync(DateTime from, DateTime to)
    {
        var trips = await _db.DeliveryTrips.AsNoTracking().Include(t => t.Vehicle).Where(t => t.Status == TripStatus.Done && t.Date >= from.Date && t.Date <= to.Date && t.Vehicle != null && !t.Vehicle.IsHired).ToListAsync();
        var profs = await _db.VehicleProfiles.AsNoTracking().Include(p => p.DriverEmployee).ToDictionaryAsync(p => p.VehicleId);
        return trips.GroupBy(t => profs.GetValueOrDefault(t.VehicleId!.Value)?.DriverEmployee?.FullName ?? t.Vehicle!.Driver ?? "(chưa gắn tài xế)")
            .Select(g => new DriverPayRow(g.Key, profs.GetValueOrDefault(g.First().VehicleId!.Value)?.DriverEmployee, g.Count(), g.Sum(t => t.DistanceKm), g.Sum(t => TripPay(profs.GetValueOrDefault(t.VehicleId!.Value), t))))
            .OrderBy(r => r.Driver).ToList();
    }

    /// <summary>Lãi lỗ theo xe: cước các đơn đã giao trên chuyến hoàn thành − chi phí xe − lương chuyến − cước xe thuê</summary>
    public async Task<List<VehicleProfitRow>> VehicleProfitAsync(DateTime from, DateTime to)
    {
        var trips = await _db.DeliveryTrips.AsNoTracking().Include(t => t.Vehicle).Where(t => t.Status == TripStatus.Done && t.Date >= from.Date && t.Date <= to.Date && t.VehicleId != null).ToListAsync();
        var ids = trips.Select(t => t.Id).ToList();
        var rev = (await _db.TransportOrders.AsNoTracking().Where(o => o.TripId != null && ids.Contains(o.TripId.Value) && o.Status == TransportStatus.Delivered).Select(o => new { o.TripId, Freight = o.Freight + o.ChargesTotal }).ToListAsync())
            .GroupBy(x => x.TripId!.Value).ToDictionary(g => g.Key, g => g.Sum(x => x.Freight));
        var costs = await _db.VehicleCosts.AsNoTracking().Where(c => c.Date >= from.Date && c.Date <= to.Date).ToListAsync();
        var profs = await _db.VehicleProfiles.AsNoTracking().ToDictionaryAsync(p => p.VehicleId);
        var vehicles = await _db.DeliveryVehicles.AsNoTracking().Where(v => v.IsActive || trips.Select(t => t.VehicleId).Contains(v.Id)).OrderBy(v => v.Plate).ToListAsync();
        return vehicles.Select(v =>
        {
            var vt = trips.Where(t => t.VehicleId == v.Id).ToList(); var vc = costs.Where(c => c.VehicleId == v.Id).ToList();
            var byKind = vc.GroupBy(c => c.Kind).ToDictionary(g => g.Key, g => g.Sum(c => c.Amount));
            return new VehicleProfitRow(v, vt.Count, vt.Sum(t => t.DistanceKm), vt.Sum(t => rev.GetValueOrDefault(t.Id)), vc.Sum(c => c.Amount),
                v.IsHired ? 0 : vt.Sum(t => TripPay(profs.GetValueOrDefault(v.Id), t)), v.IsHired ? vt.Sum(t => t.ActualFreight) : 0, vc.Sum(c => c.Liters), byKind);
        }).Where(r => r.Trips > 0 || r.Costs > 0).ToList();
    }

    // ================================================================== thuê xe ngoài
    public async Task<CarrierRate> SaveCarrierRateAsync(CarrierRate m)
    {
        if (!await _db.Partners.AnyAsync(p => p.Id == m.CarrierId && p.IsVendor)) throw new BusinessException("Chọn nhà xe (nhà cung cấp).");
        m.Origin = (m.Origin ?? "").Trim(); m.Destination = (m.Destination ?? "").Trim();
        if (m.Origin.Length == 0 || m.Destination.Length == 0) throw new BusinessException("Nhập điểm đi và điểm đến.");
        if (m.PerTrip <= 0 && m.PerKg <= 0 && m.MinCharge <= 0) throw new BusinessException("Nhập giá chuyến, giá kg hoặc cước tối thiểu.");
        if (m.Id == 0) _db.CarrierRates.Add(m);
        else
        {
            var e = await _db.CarrierRates.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy giá cước.");
            e.CarrierId = m.CarrierId; e.Origin = m.Origin; e.Destination = m.Destination; e.PerTrip = m.PerTrip; e.PerKg = m.PerKg; e.MinCharge = m.MinCharge; e.VatRate = m.VatRate; e.IsActive = m.IsActive; m = e;
        }
        await _db.SaveChangesAsync(); return m;
    }

    public static decimal BuyQuote(CarrierRate r, decimal kg) => Math.Round(Math.Max(r.PerTrip + r.PerKg * kg, r.MinCharge), 0);

    private static bool Matches(string rate, string place) => place.Contains(rate, StringComparison.OrdinalIgnoreCase) || rate.Contains(place, StringComparison.OrdinalIgnoreCase);

    /// <summary>Giá mua rẻ nhất của các nhà xe cho tuyến của đơn</summary>
    public async Task<List<(CarrierRate Rate, decimal Cost)>> CarrierQuotesAsync(TransportOrder o)
    {
        var rates = await _db.CarrierRates.AsNoTracking().Include(r => r.Carrier).Where(r => r.IsActive).ToListAsync();
        return rates.Where(r => Matches(r.Origin, o.Origin) && Matches(r.Destination, o.Destination)).Select(r => (r, BuyQuote(r, o.WeightKg))).OrderBy(x => x.Item2).ToList();
    }

    /// <summary>Giao đơn cho nhà xe thuê ngoài: cước mua lấy theo bảng giá nhà xe nếu không nhập</summary>
    public async Task<TransportOrder> SubcontractAsync(int orderId, int carrierId, decimal? buyCost)
    {
        var o = await _db.TransportOrders.FirstOrDefaultAsync(x => x.Id == orderId) ?? throw new BusinessException("Không tìm thấy đơn vận chuyển.");
        if (o.Status != TransportStatus.Booked) throw new BusinessException("Chỉ giao nhà xe đơn mới nhận, chưa xếp xe.");
        var c = await _db.Partners.FirstOrDefaultAsync(p => p.Id == carrierId && p.IsVendor) ?? throw new BusinessException("Chọn nhà xe (nhà cung cấp).");
        var cost = buyCost ?? 0;
        if (cost <= 0)
        {
            var q = (await CarrierQuotesAsync(o)).FirstOrDefault(x => x.Rate.CarrierId == carrierId);
            if (q.Rate == null) throw new BusinessException($"{c.Name} chưa có giá cước cho tuyến {o.Origin} → {o.Destination}: nhập cước trả nhà xe.");
            cost = q.Cost;
        }
        o.CarrierId = c.Id; o.BuyCost = Math.Round(cost, 0); o.Status = TransportStatus.Assigned; o.TrackingCode ??= NewTrackingCode();
        _db.TransportEvents.Add(new TransportEvent { OrderId = o.Id, Status = TransportStatus.Assigned, Note = $"Giao nhà xe {c.Name}, cước {o.BuyCost:N0}", ByUserId = _user.Id });
        await _db.SaveChangesAsync(); return o;
    }

    public async Task<List<CarrierDue>> CarrierDueAsync(DateTime to)
    {
        var end = to.Date.AddDays(1);
        var orders = await _db.TransportOrders.Include(o => o.Carrier).Where(o => o.CarrierId != null && o.Status == TransportStatus.Delivered && o.CarrierBillId == null && o.PodAt < end).ToListAsync();
        var trips = await _db.DeliveryTrips.Include(t => t.Vehicle).ThenInclude(v => v!.Carrier).Where(t => t.Status == TripStatus.Done && t.CarrierBillId == null && t.Date <= to.Date && t.ActualFreight > 0
            && t.Vehicle != null && t.Vehicle.IsHired && t.Vehicle.CarrierId != null).ToListAsync();
        var carriers = orders.Select(o => o.Carrier!).Concat(trips.Select(t => t.Vehicle!.Carrier!)).DistinctBy(p => p.Id).OrderBy(p => p.Name).ToList();
        return carriers.Select(c => new CarrierDue(c, orders.Where(o => o.CarrierId == c.Id).OrderBy(o => o.PodAt).ToList(), trips.Where(t => t.Vehicle!.CarrierId == c.Id).OrderBy(t => t.Date).ToList())).ToList();
    }

    /// <summary>Bảng kê cước phải trả nhà xe đến ngày: lập hóa đơn mua nháp (Nợ 6277 / Có 331 khi kế toán nhập số hóa đơn của nhà xe và phát hành)</summary>
    public async Task<CarrierBill> BillCarrierAsync(int carrierId, DateTime to)
    {
        var due = (await CarrierDueAsync(to)).FirstOrDefault(d => d.Carrier.Id == carrierId) ?? throw new BusinessException("Nhà xe không có đơn / chuyến đã xong chưa lập bảng kê.");
        var acc = await _db.Accounts.Where(a => a.Code == "6277" && a.IsActive).Select(a => (int?)a.Id).FirstOrDefaultAsync();
        var vat = await _db.CarrierRates.Where(r => r.CarrierId == carrierId && r.IsActive).Select(r => (int?)r.VatRate).FirstOrDefaultAsync() ?? 8;
        var date = DateTime.Today;
        var inv = new Invoice
        {
            Direction = InvoiceDirection.Purchase, Number = await _invoices.NextNumberAsync(InvoiceDirection.Purchase, date), Date = date, DueDate = date.AddDays(due.Carrier.PaymentTermDays > 0 ? due.Carrier.PaymentTermDays : 30),
            PartnerId = carrierId, CreatedById = _user.Id, Note = $"Cước thuê xe {due.Carrier.Name} đến {to:dd/MM/yyyy}: {due.Orders.Count} đơn, {due.Trips.Count} chuyến"
        };
        foreach (var o in due.Orders) inv.Lines.Add(new InvoiceLine { Description = $"Cước đơn {o.Number}: {o.Origin} → {o.Destination}", Unit = "Chuyến", Quantity = 1, UnitPrice = o.BuyCost, VatRate = vat, AccountId = acc });
        foreach (var t in due.Trips) inv.Lines.Add(new InvoiceLine { Description = $"Thuê xe {t.Vehicle?.Plate} chuyến {t.Number} ngày {t.Date:dd/MM}" + (t.RouteName == null ? "" : $" ({t.RouteName})"), Unit = "Chuyến", Quantity = 1, UnitPrice = t.ActualFreight, VatRate = vat, AccountId = acc });
        InvoiceService.Recalc(inv); _db.Invoices.Add(inv); await _db.SaveChangesAsync();
        var bill = new CarrierBill { Number = await DocNumbers.NextAsync(_db.CarrierBills.Select(x => x.Number), "NX", date), CarrierId = carrierId, ToDate = to.Date, Orders = due.Orders.Count, Trips = due.Trips.Count, Amount = due.Amount, InvoiceId = inv.Id };
        _db.CarrierBills.Add(bill); await _db.SaveChangesAsync();
        foreach (var o in due.Orders) o.CarrierBillId = bill.Id;
        foreach (var t in due.Trips) t.CarrierBillId = bill.Id;
        await _db.SaveChangesAsync(); return bill;
    }

    /// <summary>Hóa đơn mua của bảng kê bị xóa / hủy: các đơn và chuyến được lập bảng kê lại</summary>
    public static async Task ReleaseInvoiceAsync(ErpDbContext db, int invoiceId)
    {
        foreach (var b in await db.CarrierBills.Where(x => x.InvoiceId == invoiceId && x.Status == CarrierBillStatus.Drafted).ToListAsync())
        {
            foreach (var o in await db.TransportOrders.Where(x => x.CarrierBillId == b.Id).ToListAsync()) o.CarrierBillId = null;
            foreach (var t in await db.DeliveryTrips.Where(x => x.CarrierBillId == b.Id).ToListAsync()) t.CarrierBillId = null;
            b.Status = CarrierBillStatus.Released;
        }
        await db.SaveChangesAsync();
    }

    /// <summary>So lãi theo cách chạy: xe công ty (chi phí chuyến chia theo trọng lượng), xe thuê theo chuyến, giao nhà xe</summary>
    public async Task<List<ModeMarginRow>> ModeMarginAsync(DateTime from, DateTime to)
    {
        var end = to.Date.AddDays(1);
        var orders = await _db.TransportOrders.AsNoTracking().Include(o => o.Trip).ThenInclude(t => t!.Vehicle).Where(o => o.Status == TransportStatus.Delivered && o.PodAt >= from.Date && o.PodAt < end).ToListAsync();
        var tripIds = orders.Where(o => o.TripId != null).Select(o => o.TripId!.Value).Distinct().ToList();
        var tripKg = (await _db.TransportOrders.AsNoTracking().Where(o => o.TripId != null && tripIds.Contains(o.TripId.Value) && o.Status != TransportStatus.Cancelled).Select(o => new { o.TripId, o.WeightKg }).ToListAsync())
            .GroupBy(x => x.TripId!.Value).ToDictionary(g => g.Key, g => (Kg: g.Sum(x => x.WeightKg), N: g.Count()));
        var costs = (await _db.VehicleCosts.AsNoTracking().Where(c => c.TripId != null && tripIds.Contains(c.TripId.Value)).Select(c => new { c.TripId, c.Amount }).ToListAsync())
            .GroupBy(x => x.TripId!.Value).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
        var profs = await _db.VehicleProfiles.AsNoTracking().ToDictionaryAsync(p => p.VehicleId);
        decimal TripCost(DeliveryTrip t) => (t.Vehicle?.IsHired == true ? (t.ActualFreight > 0 ? t.ActualFreight : t.PlannedFreight) : TripPay(t.VehicleId == null ? null : profs.GetValueOrDefault(t.VehicleId.Value), t)) + costs.GetValueOrDefault(t.Id);
        decimal Share(TransportOrder o)
        {
            var (kg, n) = tripKg.GetValueOrDefault(o.TripId!.Value);
            return Math.Round(TripCost(o.Trip!) * (kg > 0 ? o.WeightKg / kg : 1m / Math.Max(1, n)), 0);
        }
        var own = orders.Where(o => o.TripId != null && o.Trip?.Vehicle?.IsHired != true).ToList();
        var hired = orders.Where(o => o.TripId != null && o.Trip?.Vehicle?.IsHired == true).ToList();
        var sub = orders.Where(o => o.CarrierId != null).ToList();
        return new List<ModeMarginRow>
        {
            new("Xe công ty", own.Count, own.Sum(o => o.Freight + o.ChargesTotal), own.Sum(Share)),
            new("Xe thuê theo chuyến", hired.Count, hired.Sum(o => o.Freight + o.ChargesTotal), hired.Sum(Share)),
            new("Giao nhà xe", sub.Count, sub.Sum(o => o.Freight + o.ChargesTotal), sub.Sum(o => o.BuyCost)),
        };
    }

    // ================================================================== container & hải quan
    /// <summary>Số kiểm tra (chữ số thứ 11) của số container theo ISO 6346</summary>
    public static int CheckDigit(string first10)
    {
        int Val(char c) { if (char.IsDigit(c)) return c - '0'; var v = 10 + (c - 'A'); return v + (v - 1) / 10; }   // bỏ qua bội số của 11 (11, 22, 33)
        var sum = 0; for (var i = 0; i < 10; i++) sum += Val(first10[i]) << i;
        return sum % 11 % 10;
    }

    /// <summary>Kiểm tra số container theo ISO 6346 (4 chữ cái, 6 số, 1 số kiểm tra)</summary>
    public static bool ValidContainerNo(string no)
    {
        if (no.Length != 11 || !no[..4].All(char.IsAsciiLetterUpper) || !no[4..].All(char.IsAsciiDigit)) return false;
        return CheckDigit(no[..10]) == no[10] - '0';
    }

    public async Task<ContainerUnit> SaveContainerAsync(ContainerUnit m)
    {
        if (!await _db.ForwardingJobs.AnyAsync(j => j.Id == m.JobId)) throw new BusinessException("Không tìm thấy lô giao nhận.");
        m.ContainerNo = new string((m.ContainerNo ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        if (!ValidContainerNo(m.ContainerNo)) throw new BusinessException($"Số container {m.ContainerNo} không hợp lệ (sai định dạng hoặc số kiểm tra theo ISO 6346).");
        m.SizeType = (m.SizeType ?? "").Trim().ToUpperInvariant();
        if (await _db.ContainerUnits.AnyAsync(c => c.JobId == m.JobId && c.ContainerNo == m.ContainerNo && c.Id != m.Id)) throw new BusinessException("Container đã có trong lô.");
        if (m.Id == 0)
        {
            // hàng nhập: theo dõi từ khi tàu chở container về; hàng xuất: từ lúc lấy container rỗng
            if (m.IsImport) m.Status = ContainerStatus.Loaded; else { m.EmptyPickedAt ??= DateTime.Now; m.Status = ContainerStatus.EmptyPicked; }
            _db.ContainerUnits.Add(m);
        }
        else
        {
            var e = await _db.ContainerUnits.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy container.");
            e.ContainerNo = m.ContainerNo; e.SizeType = m.SizeType; e.SealNo = m.SealNo; e.ShippingLine = m.ShippingLine; e.IsImport = m.IsImport;
            e.FreeDemDays = m.FreeDemDays; e.FreeDetDays = m.FreeDetDays; e.DemPerDay = m.DemPerDay; e.DetPerDay = m.DetPerDay; e.Note = m.Note; m = e;
        }
        await _db.SaveChangesAsync(); return m;
    }

    /// <summary>Ghi mốc container (không lùi trạng thái, mốc sau không sớm hơn mốc trước)</summary>
    public async Task<ContainerUnit> ContainerEventAsync(int id, ContainerStatus status, DateTime at)
    {
        var c = await _db.ContainerUnits.FindAsync(id) ?? throw new BusinessException("Không tìm thấy container.");
        if (status <= c.Status && !(status == ContainerStatus.EmptyPicked && c.Status == ContainerStatus.EmptyPicked)) throw new BusinessException($"Container đã ở bước {c.Status.GetDisplayName()}.");
        if (at > DateTime.Now.AddMinutes(10)) throw new BusinessException("Không ghi mốc ở tương lai.");
        var prev = new[] { c.ReturnedAt, c.GatedOutAt, c.DischargedAt, c.LoadedAt, c.GatedInAt, c.EmptyPickedAt }.FirstOrDefault(x => x != null);
        if (prev != null && at < prev) throw new BusinessException($"Mốc mới không được sớm hơn mốc trước ({prev:dd/MM/yyyy HH:mm}).");
        switch (status)
        {
            case ContainerStatus.GatedIn: c.GatedInAt = at; break;
            case ContainerStatus.Loaded: c.LoadedAt = at; break;
            case ContainerStatus.Discharged: c.DischargedAt = at; break;
            case ContainerStatus.GatedOut: c.GatedOutAt = at; break;
            case ContainerStatus.Returned: c.ReturnedAt = at; break;
            default: c.EmptyPickedAt = at; break;
        }
        c.Status = status; await _db.SaveChangesAsync(); return c;
    }

    private static ContainerCharge? Charge(string kind, DateTime? start, DateTime? stop, int free, decimal rate, DateTime today)
    {
        if (start == null) return null;
        var end = (stop ?? today).Date; var days = Math.Max(0, (end - start.Value.Date).Days + 1);
        var over = Math.Max(0, days - free);
        return new ContainerCharge(kind, start, end, days, free, over, over * rate, stop == null);
    }

    /// <summary>Phí lưu cont tại cảng (DEM) và lưu vỏ ngoài cảng (DET): hàng nhập tính từ ngày dỡ / lấy hàng khỏi cảng; hàng xuất tính từ ngày lấy rỗng / hạ bãi</summary>
    public static ContainerRow Charges(ContainerUnit c, DateTime today) => c.IsImport
        ? new ContainerRow(c, Charge("DEM", c.DischargedAt, c.GatedOutAt, c.FreeDemDays, c.DemPerDay, today), Charge("DET", c.GatedOutAt, c.ReturnedAt, c.FreeDetDays, c.DetPerDay, today))
        : new ContainerRow(c, Charge("DEM", c.GatedInAt, c.LoadedAt, c.FreeDemDays, c.DemPerDay, today), Charge("DET", c.EmptyPickedAt, c.GatedInAt, c.FreeDetDays, c.DetPerDay, today));

    public async Task<List<ContainerRow>> ContainersAsync(int? jobId = null, bool onlyOpen = false)
    {
        var list = await _db.ContainerUnits.AsNoTracking().Include(c => c.Job).ThenInclude(j => j!.Customer).Where(c => (jobId == null || c.JobId == jobId) && (!onlyOpen || c.Status != ContainerStatus.Returned)).OrderBy(c => c.JobId).ThenBy(c => c.ContainerNo).ToListAsync();
        return list.Select(c => Charges(c, DateTime.Today)).ToList();
    }

    public async Task<CustomsDeclaration> SaveDeclarationAsync(CustomsDeclaration m)
    {
        var job = await _db.ForwardingJobs.FindAsync(m.JobId) ?? throw new BusinessException("Không tìm thấy lô giao nhận.");
        m.DeclarationNo = (m.DeclarationNo ?? "").Trim();
        if (m.DeclarationNo.Length < 6 || !m.DeclarationNo.All(char.IsDigit)) throw new BusinessException("Số tờ khai là dãy số (tối thiểu 6 chữ số).");
        if (m.ClearedAt != null && m.ClearedAt < m.RegisteredAt) throw new BusinessException("Ngày thông quan không được trước ngày đăng ký.");
        if (m.DutyAmount < 0 || m.VatAmount < 0) throw new BusinessException("Tiền thuế không được âm.");
        if (await _db.CustomsDeclarations.AnyAsync(d => d.DeclarationNo == m.DeclarationNo && d.Id != m.Id)) throw new BusinessException($"Tờ khai {m.DeclarationNo} đã có.");
        if (m.Id == 0) _db.CustomsDeclarations.Add(m);
        else
        {
            var e = await _db.CustomsDeclarations.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy tờ khai.");
            e.DeclarationNo = m.DeclarationNo; e.IsImport = m.IsImport; e.TypeCode = m.TypeCode; e.RegisteredAt = m.RegisteredAt; e.Channel = m.Channel; e.DutyAmount = m.DutyAmount; e.VatAmount = m.VatAmount; e.ClearedAt = m.ClearedAt; e.Note = m.Note; m = e;
        }
        job.CustomsNo ??= m.DeclarationNo;
        if (m.ClearedAt != null && job.Status is ForwardStatus.Booked or ForwardStatus.InTransit or ForwardStatus.Arrived) job.Status = ForwardStatus.Cleared;
        await _db.SaveChangesAsync(); return m;
    }

    public static readonly string[] DefaultDocuments = { "Hợp đồng ngoại thương", "Hóa đơn thương mại (Invoice)", "Phiếu đóng gói (Packing list)", "Vận đơn (B/L, AWB)", "Giấy chứng nhận xuất xứ (C/O)", "Giấy phép / kiểm tra chuyên ngành" };

    public async Task<List<ShipmentDocument>> DocumentsAsync(int jobId)
    {
        var docs = await _db.ShipmentDocuments.Where(d => d.JobId == jobId).OrderBy(d => d.Id).ToListAsync();
        if (docs.Count > 0) return docs;
        docs = DefaultDocuments.Select(n => new ShipmentDocument { JobId = jobId, Name = n }).ToList();
        _db.ShipmentDocuments.AddRange(docs); await _db.SaveChangesAsync(); return docs;
    }

    public async Task SetDocumentAsync(int id, bool received, string? reference)
    {
        var d = await _db.ShipmentDocuments.FindAsync(id) ?? throw new BusinessException("Không tìm thấy chứng từ.");
        d.Received = received; d.Ref = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim(); d.ReceivedAt = received ? DateTime.Now : null;
        await _db.SaveChangesAsync();
    }

    public async Task AddDocumentAsync(int jobId, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new BusinessException("Nhập tên chứng từ.");
        await DocumentsAsync(jobId);
        _db.ShipmentDocuments.Add(new ShipmentDocument { JobId = jobId, Name = name.Trim().Length > 120 ? name.Trim()[..120] : name.Trim() }); await _db.SaveChangesAsync();
    }

    // ================================================================== điều phối, GPS, tra cứu
    /// <summary>Vùng giao hàng: phần cuối của địa chỉ (tỉnh / thành)</summary>
    public static string Region(string place) { var parts = place.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); return parts.Length == 0 ? place.Trim() : parts[^1]; }

    public async Task<(List<TransportOrder> Open, List<TripLoad> Trips)> BoardAsync(DateTime date)
    {
        var open = await _db.TransportOrders.AsNoTracking().Include(o => o.Customer).Where(o => o.Status == TransportStatus.Booked).OrderBy(o => o.RequiredBy ?? DateTime.MaxValue).ThenBy(o => o.Id).Take(300).ToListAsync();
        var trips = await _db.DeliveryTrips.AsNoTracking().Include(t => t.Vehicle).Where(t => t.Date == date.Date && t.Status != TripStatus.Cancelled).OrderBy(t => t.Number).ToListAsync();
        var ids = trips.Select(t => t.Id).ToList();
        var orders = await _db.TransportOrders.AsNoTracking().Include(o => o.Customer).Where(o => o.TripId != null && ids.Contains(o.TripId.Value) && o.Status != TransportStatus.Cancelled).ToListAsync();
        var profs = await _db.VehicleProfiles.AsNoTracking().ToDictionaryAsync(p => p.VehicleId, p => p.MaxCbm);
        var last = (await _db.VehiclePositions.AsNoTracking().Where(p => ids.Contains(p.TripId)).GroupBy(p => p.TripId).Select(g => g.OrderByDescending(x => x.At).First()).ToListAsync()).ToDictionary(p => p.TripId);
        return (open, trips.Select(t => new TripLoad(t, orders.Where(o => o.TripId == t.Id).ToList(), t.VehicleId == null ? 0 : profs.GetValueOrDefault(t.VehicleId.Value), last.GetValueOrDefault(t.Id))).ToList());
    }

    /// <summary>Gợi ý gom đơn: nhóm đơn chờ theo vùng giao, xếp vào xe công ty còn rảnh trong ngày theo tải trọng / thể tích (đơn gấp xếp trước)</summary>
    public async Task<List<TripSuggestion>> SuggestAsync(DateTime date)
    {
        var open = await _db.TransportOrders.AsNoTracking().Where(o => o.Status == TransportStatus.Booked).OrderBy(o => o.RequiredBy ?? DateTime.MaxValue).ThenByDescending(o => o.WeightKg).ToListAsync();
        // xe bận: đang có chuyến lập / đang chạy trong ngày (xe đã chạy xong chuyến vẫn nhận được chuyến khác)
        var busy = await _db.DeliveryTrips.Where(t => t.Date == date.Date && (t.Status == TripStatus.Planned || t.Status == TripStatus.OnRoad) && t.VehicleId != null).Select(t => t.VehicleId!.Value).ToListAsync();
        var profs = await _db.VehicleProfiles.AsNoTracking().ToDictionaryAsync(p => p.VehicleId);
        var free = (await _db.DeliveryVehicles.AsNoTracking().Where(v => v.IsActive && !v.IsHired && !busy.Contains(v.Id)).OrderByDescending(v => v.CapacityKg).ToListAsync())
            .Where(v => profs.GetValueOrDefault(v.Id)?.InspectionExpiry is not { } exp || exp >= date.Date).ToList();
        var result = new List<TripSuggestion>();
        foreach (var g in open.GroupBy(o => Region(o.Destination)).OrderByDescending(g => g.Sum(o => o.WeightKg)))
        {
            var left = g.ToList();
            while (left.Count > 0 && free.Count > 0)
            {
                var need = left.Sum(o => o.WeightKg);
                var v = free.Where(x => x.CapacityKg >= need).OrderBy(x => x.CapacityKg).FirstOrDefault() ?? free.First();   // xe nhỏ nhất chở hết, không thì xe lớn nhất
                var cbmMax = profs.GetValueOrDefault(v.Id)?.MaxCbm ?? 0; decimal kg = 0, cbm = 0; var take = new List<TransportOrder>();
                foreach (var o in left.ToList())
                    if (kg + o.WeightKg <= v.CapacityKg && (cbmMax <= 0 || cbm + o.VolumeCbm <= cbmMax)) { take.Add(o); kg += o.WeightKg; cbm += o.VolumeCbm; left.Remove(o); }
                if (take.Count == 0) break;   // đơn quá khổ so với mọi xe còn lại
                free.Remove(v); result.Add(new TripSuggestion(g.Key, v, take));
            }
        }
        return result;
    }

    /// <summary>Lập chuyến từ gợi ý (hoặc chọn tay) và xếp các đơn lên chuyến (kiểm tra tải trọng, thể tích, đăng kiểm)</summary>
    public async Task<DeliveryTrip> CreateTripAsync(DateTime date, int vehicleId, IEnumerable<int> orderIds, string? route, decimal km)
    {
        var v = await _db.DeliveryVehicles.FindAsync(vehicleId) ?? throw new BusinessException("Chọn xe.");
        var ids = orderIds.Distinct().ToList(); if (ids.Count == 0) throw new BusinessException("Chọn ít nhất một đơn.");
        var t = new DeliveryTrip { Date = date.Date, VehicleId = v.Id, RouteName = string.IsNullOrWhiteSpace(route) ? null : route.Trim(), DistanceKm = Math.Max(0, km), PlannedFreight = TripService.PlannedFreight(v, km), CreatedById = _user.Id,
            Number = await DocNumbers.NextAsync(_db.DeliveryTrips.Select(x => x.Number), "CG", date) };
        _db.DeliveryTrips.Add(t); await _db.SaveChangesAsync();
        foreach (var id in ids) await _logi.AssignAsync(id, t.Id);
        return t;
    }

    /// <summary>Chuyến chở đơn vận chuyển xuất phát (chuyến có vận đơn bán hàng thì làm ở mục Chuyến giao hàng)</summary>
    public async Task<DeliveryTrip> StartTripAsync(int tripId)
    {
        var t = await _db.DeliveryTrips.Include(x => x.Shipments).FirstOrDefaultAsync(x => x.Id == tripId) ?? throw new BusinessException("Không tìm thấy chuyến.");
        if (t.Status != TripStatus.Planned) throw new BusinessException("Chuyến đã xuất phát hoặc đã kết thúc.");
        if (t.Shipments.Count > 0) throw new BusinessException("Chuyến có vận đơn bán hàng: xuất phát ở mục Chuyến giao hàng.");
        if (!await _db.TransportOrders.AnyAsync(o => o.TripId == tripId && o.Status != TransportStatus.Cancelled)) throw new BusinessException("Chuyến chưa có đơn vận chuyển.");
        t.Status = TripStatus.OnRoad; t.DepartedAt = DateTime.Now; await _db.SaveChangesAsync(); return t;
    }

    /// <summary>Hoàn thành chuyến chở đơn vận chuyển: mọi đơn đã giao hoặc giao thất bại; ghi km thực tế và cước xe thuê (nếu xe thuê)</summary>
    public async Task<DeliveryTrip> FinishTripAsync(int tripId, decimal distanceKm, decimal actualFreight)
    {
        var t = await _db.DeliveryTrips.Include(x => x.Vehicle).Include(x => x.Shipments).FirstOrDefaultAsync(x => x.Id == tripId) ?? throw new BusinessException("Không tìm thấy chuyến.");
        if (t.Status != TripStatus.OnRoad) throw new BusinessException("Chỉ hoàn thành chuyến đang chạy.");
        if (t.Shipments.Count > 0) throw new BusinessException("Chuyến có vận đơn bán hàng: hoàn thành ở mục Chuyến giao hàng.");
        var open = await _db.TransportOrders.CountAsync(o => o.TripId == tripId && o.Status != TransportStatus.Delivered && o.Status != TransportStatus.Failed && o.Status != TransportStatus.Cancelled);
        if (open > 0) throw new BusinessException($"Còn {open} đơn chưa giao xong hoặc chưa ghi giao thất bại.");
        if (distanceKm < 0 || actualFreight < 0) throw new BusinessException("Km và cước không được âm.");
        if (distanceKm > 0) t.DistanceKm = Math.Round(distanceKm, 1);
        t.ActualFreight = t.Vehicle?.IsHired == true ? Math.Round(actualFreight > 0 ? actualFreight : t.PlannedFreight, 0) : Math.Round(actualFreight, 0);
        t.Status = TripStatus.Done; t.CompletedAt = DateTime.Now; await _db.SaveChangesAsync(); return t;
    }

    /// <summary>Vị trí do ứng dụng tài xế gửi lên (chuyến đang lập / đang chạy)</summary>
    public async Task RecordPositionAsync(int tripId, decimal lat, decimal lng, decimal? accuracy, decimal? speed)
    {
        if (lat is < -90 or > 90 || lng is < -180 or > 180 || (lat == 0 && lng == 0)) throw new BusinessException("Tọa độ không hợp lệ.");
        var t = await _db.DeliveryTrips.FindAsync(tripId) ?? throw new BusinessException("Không tìm thấy chuyến.");
        if (t.Status is not (TripStatus.Planned or TripStatus.OnRoad)) throw new BusinessException("Chuyến đã kết thúc, không ghi vị trí.");
        var last = await _db.VehiclePositions.Where(p => p.TripId == tripId).OrderByDescending(p => p.At).Select(p => (DateTime?)p.At).FirstOrDefaultAsync();
        if (last != null && last > DateTime.Now.AddSeconds(-20)) return;   // máy gửi dồn dập: bỏ qua
        _db.VehiclePositions.Add(new VehiclePosition { TripId = tripId, Latitude = Math.Round(lat, 6), Longitude = Math.Round(lng, 6), AccuracyM = accuracy, SpeedKmh = speed, UserId = _user.Id });
        await _db.SaveChangesAsync();
    }

    public async Task<string> EnsureTrackingCodeAsync(int orderId)
    {
        var o = await _db.TransportOrders.FindAsync(orderId) ?? throw new BusinessException("Không tìm thấy đơn vận chuyển.");
        if (o.TrackingCode == null) { o.TrackingCode = NewTrackingCode(); await _db.SaveChangesAsync(); }
        return o.TrackingCode;
    }
}
