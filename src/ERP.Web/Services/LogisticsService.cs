using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record TripProfit(DeliveryTrip Trip, int Orders, decimal Revenue, decimal Cost, decimal WeightKg, decimal VolumeCbm)
{
    public decimal Margin => Revenue - Cost;
    public decimal MarginPct => Revenue == 0 ? 0 : Math.Round(Margin * 100 / Revenue, 1);
}

public record StockRow(ThirdPartyGoods Goods, decimal Quantity);
public record FeeCalc(DateTime From, DateTime To, decimal PalletDays, decimal PalletsIn, decimal PalletsOut, decimal Storage, decimal InFee, decimal OutFee, decimal CbmDays = 0, decimal CbmStorage = 0, decimal Services = 0)
{
    public decimal Total => Storage + InFee + OutFee + CbmStorage + Services;
}
public record FleetAlert(DeliveryVehicle Vehicle, string What, DateTime Expiry, int DaysLeft);

/// <summary>Logistics: đơn vận chuyển, bảng cước, xếp xe theo tải trọng, hành trình và POD, kho 3PL và tính phí kho, lô giao nhận, lãi lỗ chuyến</summary>
public class LogisticsService
{
    private readonly ErpDbContext _db;
    private readonly InvoiceService _invoices;
    private readonly ErpSettings _cfg;
    private readonly CurrentUser _user;
    private readonly TransportNoticeService _notice;
    public LogisticsService(ErpDbContext db, InvoiceService invoices, IOptions<ErpSettings> cfg, CurrentUser user, TransportNoticeService notice) { _db = db; _invoices = invoices; _cfg = cfg.Value; _user = user; _notice = notice; }

    // ------------------------------------------------------------------ Bảng cước
    /// <summary>Cước = lớn hơn của (kg x giá kg) và (m³ x giá m³), không thấp hơn cước tối thiểu, cộng phụ phí nhiên liệu</summary>
    public static decimal Quote(FreightRate r, decimal kg, decimal cbm) => Quote(r, kg, cbm, null, r.FuelPct);

    /// <summary>Cước có nấc trọng lượng (từ X kg trở lên áp giá kg riêng) và phụ phí nhiên liệu cho trước</summary>
    public static decimal Quote(FreightRate r, decimal kg, decimal cbm, IEnumerable<FreightRateBreak>? breaks, decimal fuelPct)
    {
        var perKg = breaks?.Where(b => b.FromKg <= kg).OrderByDescending(b => b.FromKg).Select(b => (decimal?)b.PerKg).FirstOrDefault() ?? r.PerKg;
        var basis = Math.Max(kg * perKg, cbm * r.PerCbm);
        return Math.Round(Math.Max(basis, r.MinCharge) * (1 + fuelPct / 100m), 0);
    }

    /// <summary>Phụ phí nhiên liệu đang áp dụng theo bảng giá dầu (0 nếu chưa khai báo)</summary>
    public async Task<decimal> FuelPctAsync(DateTime date) =>
        await _db.FuelSurcharges.Where(f => f.FromDate <= date.Date).OrderByDescending(f => f.FromDate).Select(f => (decimal?)f.Pct).FirstOrDefaultAsync() ?? 0;

    public async Task<decimal> QuoteAsync(FreightRate r, decimal kg, decimal cbm, DateTime date)
    {
        var breaks = await _db.FreightRateBreaks.Where(b => b.RateId == r.Id).ToListAsync();
        return Quote(r, kg, cbm, breaks, r.UseFuelIndex ? await FuelPctAsync(date) : r.FuelPct);
    }

    // ------------------------------------------------------------------ Đơn vận chuyển
    public async Task<TransportOrder> SaveOrderAsync(TransportOrder m)
    {
        if (m.WeightKg <= 0 && m.VolumeCbm <= 0 && m.Pallets <= 0) throw new BusinessException("Nhập trọng lượng, thể tích hoặc số pallet của hàng.");
        TransportOrder o;
        if (m.Id == 0) { o = new TransportOrder { Date = m.Date }; _db.TransportOrders.Add(o); }
        else
        {
            o = await _db.TransportOrders.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy đơn vận chuyển.");
            if (o.Status != TransportStatus.Booked) throw new BusinessException("Chỉ sửa được đơn mới nhận, chưa xếp xe.");
        }
        o.Date = m.Date; o.CustomerId = m.CustomerId; o.Origin = m.Origin.Trim(); o.Destination = m.Destination.Trim(); o.Cargo = m.Cargo;
        o.WeightKg = m.WeightKg; o.VolumeCbm = m.VolumeCbm; o.Pallets = m.Pallets; o.RequiredBy = m.RequiredBy; o.FreightRateId = m.FreightRateId;
        o.VatRate = m.VatRate; o.Note = m.Note;
        if (m.CodAmount < 0) throw new BusinessException("Tiền thu hộ không âm.");
        o.CodAmount = Math.Round(m.CodAmount, 0);
        if (m.FreightRateId != null)
        {
            var r = await _db.FreightRates.FindAsync(m.FreightRateId) ?? throw new BusinessException("Không tìm thấy bảng cước.");
            if (r.CustomerId != null && r.CustomerId != m.CustomerId) throw new BusinessException($"Bảng cước {r.Name} là giá hợp đồng của khách khác.");
        }
        if (m.FreightRateId != null && m.Freight <= 0)
        {
            var r = await _db.FreightRates.FindAsync(m.FreightRateId) ?? throw new BusinessException("Không tìm thấy bảng cước.");
            o.Freight = await QuoteAsync(r, m.WeightKg, m.VolumeCbm, m.Date);
        }
        else o.Freight = m.Freight;
        if (o.Freight < 0) throw new BusinessException("Cước không âm.");
        if (string.IsNullOrEmpty(o.Number)) o.Number = await DocNumbers.NextAsync(_db.TransportOrders.Select(x => x.Number), "VD", o.Date);
        o.TrackingCode ??= LogisticsPlusService.NewTrackingCode();
        await _db.SaveChangesAsync();
        if (m.Id == 0) await AddEventAsync(o.Id, TransportStatus.Booked, o.Origin, "Nhận đơn vận chuyển");
        return o;
    }

    /// <summary>Xếp đơn lên chuyến: chuyến phải chưa chạy và tổng tải không vượt tải trọng / thể tích thùng xe</summary>
    public async Task AssignAsync(int orderId, int tripId)
    {
        var o = await _db.TransportOrders.FindAsync(orderId) ?? throw new BusinessException("Không tìm thấy đơn vận chuyển.");
        if (o.Status != TransportStatus.Booked) throw new BusinessException("Chỉ xếp xe cho đơn mới nhận.");
        var trip = await _db.DeliveryTrips.Include(t => t.Vehicle).FirstOrDefaultAsync(t => t.Id == tripId) ?? throw new BusinessException("Không tìm thấy chuyến.");
        if (trip.Status != TripStatus.Planned) throw new BusinessException("Chuyến đã chạy hoặc đã đóng, không xếp thêm hàng.");
        var load = await _db.TransportOrders.Where(x => x.TripId == tripId && x.Status != TransportStatus.Cancelled).ToListAsync();
        var kg = load.Sum(x => x.WeightKg) + o.WeightKg; var cbm = load.Sum(x => x.VolumeCbm) + o.VolumeCbm;
        if (trip.Vehicle != null)
        {
            if (kg > trip.Vehicle.CapacityKg) throw new BusinessException($"Vượt tải trọng xe {trip.Vehicle.Plate}: {kg:N0} / {trip.Vehicle.CapacityKg:N0} kg.");
            var prof = await _db.VehicleProfiles.FirstOrDefaultAsync(p => p.VehicleId == trip.Vehicle.Id);
            if (prof != null && prof.MaxCbm > 0 && cbm > prof.MaxCbm) throw new BusinessException($"Vượt thể tích thùng xe {trip.Vehicle.Plate}: {cbm:0.##} / {prof.MaxCbm:0.##} m³.");
            if (prof?.InspectionExpiry != null && prof.InspectionExpiry < trip.Date) throw new BusinessException($"Xe {trip.Vehicle.Plate} hết hạn đăng kiểm ngày {prof.InspectionExpiry:dd/MM/yyyy}.");
        }
        o.TripId = tripId; o.Status = TransportStatus.Assigned;
        await _db.SaveChangesAsync();
        await AddEventAsync(orderId, TransportStatus.Assigned, null, $"Xếp lên chuyến {trip.Number}");
    }

    public async Task UnassignAsync(int orderId)
    {
        var o = await _db.TransportOrders.FindAsync(orderId) ?? throw new BusinessException("Không tìm thấy đơn vận chuyển.");
        if (o.Status != TransportStatus.Assigned) throw new BusinessException("Chỉ gỡ khỏi chuyến khi chưa lấy hàng.");
        var wasCarrier = o.CarrierId != null; o.TripId = null; o.CarrierId = null; o.BuyCost = 0; o.Status = TransportStatus.Booked;
        await _db.SaveChangesAsync();
        await AddEventAsync(orderId, TransportStatus.Booked, null, wasCarrier ? "Thu hồi đơn đã giao nhà xe" : "Gỡ khỏi chuyến");
    }

    private static readonly Dictionary<TransportStatus, TransportStatus[]> Next = new()
    {
        [TransportStatus.Assigned] = new[] { TransportStatus.PickedUp, TransportStatus.Failed },
        [TransportStatus.PickedUp] = new[] { TransportStatus.InTransit, TransportStatus.Delivered, TransportStatus.Failed },
        [TransportStatus.InTransit] = new[] { TransportStatus.InTransit, TransportStatus.Delivered, TransportStatus.Failed },
    };

    private async Task AddEventAsync(int orderId, TransportStatus status, string? location, string? note)
    {
        _db.TransportEvents.Add(new TransportEvent { OrderId = orderId, Status = status, Location = location, Note = note, ByUserId = _user.Id });
        await _db.SaveChangesAsync();
    }

    /// <summary>Ghi mốc hành trình (lấy hàng, đang chạy, giao thất bại). Giao thành công phải qua <see cref="ConfirmPodAsync"/> (có người nhận)</summary>
    public async Task TrackAsync(int orderId, TransportStatus status, string? location, string? note)
    {
        var o = await _db.TransportOrders.FindAsync(orderId) ?? throw new BusinessException("Không tìm thấy đơn vận chuyển.");
        if (status == TransportStatus.Delivered) throw new BusinessException("Xác nhận giao hàng cần tên người nhận (POD).");
        if (!Next.TryGetValue(o.Status, out var allowed) || !allowed.Contains(status))
            throw new BusinessException($"Không chuyển được từ \"{o.Status.GetDisplayName()}\" sang \"{status.GetDisplayName()}\".");
        if (status == TransportStatus.Failed && string.IsNullOrWhiteSpace(note)) throw new BusinessException("Nhập lý do giao thất bại.");
        o.Status = status;
        await AddEventAsync(orderId, status, location, note);
        await _notice.NotifyAsync(o, status, location, note);
    }

    public async Task ConfirmPodAsync(int orderId, string receiver, string? note, string? location = null)
    {
        if (string.IsNullOrWhiteSpace(receiver)) throw new BusinessException("Nhập tên người nhận hàng.");
        var o = await _db.TransportOrders.FindAsync(orderId) ?? throw new BusinessException("Không tìm thấy đơn vận chuyển.");
        if (o.Status is not (TransportStatus.PickedUp or TransportStatus.InTransit)) throw new BusinessException("Chỉ xác nhận giao cho đơn đã lấy hàng hoặc đang vận chuyển.");
        o.Status = TransportStatus.Delivered; o.ReceiverName = receiver.Trim(); o.PodAt = DateTime.Now; o.PodNote = note;
        _db.TransportEvents.Add(new TransportEvent { OrderId = orderId, Status = TransportStatus.Delivered, Location = location ?? o.Destination, Note = $"Người nhận: {o.ReceiverName}. {note}".Trim(), ByUserId = _user.Id });
        await _db.SaveChangesAsync();
        await _notice.NotifyAsync(o, TransportStatus.Delivered, location ?? o.Destination, $"Người nhận: {o.ReceiverName}");
    }

    public async Task CancelOrderAsync(int orderId, string? reason)
    {
        var o = await _db.TransportOrders.FindAsync(orderId) ?? throw new BusinessException("Không tìm thấy đơn vận chuyển.");
        if (o.Status is TransportStatus.Delivered or TransportStatus.Cancelled) throw new BusinessException("Đơn đã giao hoặc đã hủy.");
        if (o.InvoiceId != null) throw new BusinessException("Đơn đã lập hóa đơn.");
        o.Status = TransportStatus.Cancelled; o.TripId = null;
        _db.TransportEvents.Add(new TransportEvent { OrderId = orderId, Status = TransportStatus.Cancelled, Note = reason, ByUserId = _user.Id });
        await _db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ Hóa đơn
    private async Task<string> SeriesAsync() =>
        (await _db.InvoiceSeriesDecls.Where(s => s.Status == SeriesStatus.Active && s.ValidFrom <= DateTime.Today).OrderByDescending(s => s.IsDefault).ThenByDescending(s => s.ValidFrom).Select(s => s.Series).FirstOrDefaultAsync()) ?? _cfg.InvoiceSeries;

    private async Task<Invoice> NewInvoiceAsync(int customerId, DateTime date, string note, int vat, int? branchId)
    {
        var c = await _db.Partners.FindAsync(customerId);
        return new Invoice
        {
            Direction = InvoiceDirection.Sales, Number = await _invoices.NextNumberAsync(InvoiceDirection.Sales, date), Date = date,
            DueDate = date.AddDays(c?.PaymentTermDays ?? 30), PartnerId = customerId, BranchId = branchId, Series = await SeriesAsync(), CreatedById = _user.Id, Note = note
        };
    }

    /// <summary>Lập hóa đơn nháp cho các đơn đã giao chưa lập hóa đơn của một khách</summary>
    public async Task<Invoice> InvoiceOrdersAsync(int customerId, DateTime date)
    {
        var orders = await _db.TransportOrders.Where(o => o.CustomerId == customerId && o.Status == TransportStatus.Delivered && o.InvoiceId == null).OrderBy(o => o.Date).ToListAsync();
        if (orders.Count == 0) throw new BusinessException("Khách này chưa có đơn đã giao nào chưa lập hóa đơn.");
        if (orders.Any(o => o.Freight <= 0)) throw new BusinessException($"Đơn {orders.First(o => o.Freight <= 0).Number} chưa có cước.");
        var inv = await NewInvoiceAsync(customerId, date, "Cước vận chuyển", 0, orders[0].BranchId);
        var ids = orders.Select(o => o.Id).ToList();
        var charges = await _db.TransportCharges.Where(c => ids.Contains(c.OrderId)).OrderBy(c => c.Id).ToListAsync();
        foreach (var o in orders)
        {
            inv.Lines.Add(new InvoiceLine { Description = $"Cước vận chuyển {o.Number}: {o.Origin} → {o.Destination}", Unit = "chuyến", Quantity = 1, UnitPrice = o.Freight, VatRate = o.VatRate });
            foreach (var c in charges.Where(c => c.OrderId == o.Id && c.Amount > 0))
                inv.Lines.Add(new InvoiceLine { Description = $"{c.Description} – đơn {o.Number}", Unit = "lần", Quantity = 1, UnitPrice = c.Amount, VatRate = o.VatRate });
        }
        InvoiceService.Recalc(inv);
        _db.Invoices.Add(inv); await _db.SaveChangesAsync();
        foreach (var o in orders) o.InvoiceId = inv.Id;
        await _db.SaveChangesAsync();
        return inv;
    }

    public async Task<Invoice> InvoiceForwardingAsync(int jobId, DateTime date)
    {
        var j = await _db.ForwardingJobs.FindAsync(jobId) ?? throw new BusinessException("Không tìm thấy lô giao nhận.");
        if (j.InvoiceId != null) throw new BusinessException("Lô đã lập hóa đơn.");
        if (j.Status == ForwardStatus.Cancelled) throw new BusinessException("Lô đã hủy.");
        if (j.Revenue <= 0) throw new BusinessException("Lô chưa có doanh thu.");
        var inv = await NewInvoiceAsync(j.CustomerId!.Value, date, $"Lô giao nhận {j.Number}", j.VatRate, j.BranchId);
        // Lô có khoản thu chi tiết: mỗi khoản một dòng (ghi kèm số ngoại tệ và tỷ giá), không thì một dòng tổng
        var charges = await _db.JobCharges.Where(c => c.JobId == jobId && c.IsRevenue && c.InvoiceId == null && c.Amount > 0).OrderBy(c => c.Id).ToListAsync();
        if (charges.Count > 0)
            foreach (var c in charges)
                inv.Lines.Add(new InvoiceLine { Description = $"{c.Description} – lô {j.Number}" + (c.Currency == "VND" ? "" : $" ({c.Currency} {c.FcAmount:0.##} × {c.ExchangeRate:N0})"), Unit = "lô", Quantity = 1, UnitPrice = c.Amount, VatRate = c.VatRate });
        else
            inv.Lines.Add(new InvoiceLine { Description = $"Dịch vụ giao nhận {j.Number} ({j.Origin} → {j.Destination}{(j.BillNo == null ? "" : ", vận đơn " + j.BillNo)})", Unit = "lô", Quantity = 1, UnitPrice = j.Revenue, VatRate = j.VatRate });
        InvoiceService.Recalc(inv);
        _db.Invoices.Add(inv); await _db.SaveChangesAsync();
        j.InvoiceId = inv.Id;
        foreach (var c in charges) c.InvoiceId = inv.Id;
        await _db.SaveChangesAsync();
        return inv;
    }

    /// <summary>Hóa đơn bị xóa nháp / hủy: trả đơn vận chuyển, lô giao nhận và kỳ phí kho về trạng thái chưa lập hóa đơn</summary>
    public static async Task ReleaseInvoiceAsync(ErpDbContext db, int invoiceId)
    {
        foreach (var o in await db.TransportOrders.Where(x => x.InvoiceId == invoiceId).ToListAsync()) o.InvoiceId = null;
        foreach (var j in await db.ForwardingJobs.Where(x => x.InvoiceId == invoiceId).ToListAsync()) j.InvoiceId = null;
        var bills = await db.StorageBills.Where(x => x.InvoiceId == invoiceId).ToListAsync();
        var billIds = bills.Select(b => b.Id).ToList();
        foreach (var s in await db.ThirdPartyServices.Where(x => x.StorageBillId != null && billIds.Contains(x.StorageBillId.Value)).ToListAsync()) s.StorageBillId = null;
        db.StorageBills.RemoveRange(bills);
        foreach (var c in await db.JobCharges.Where(x => x.InvoiceId == invoiceId).ToListAsync()) c.InvoiceId = null;
        await LogisticsPlusService.ReleaseInvoiceAsync(db, invoiceId);
        await db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ Lãi lỗ chuyến, giao đúng hạn, giấy tờ xe
    public async Task<List<TripProfit>> TripProfitAsync(DateTime from, DateTime to)
    {
        var trips = await _db.DeliveryTrips.AsNoTracking().Include(t => t.Vehicle).Where(t => t.Date >= from.Date && t.Date <= to.Date && t.Status != TripStatus.Cancelled).OrderBy(t => t.Date).ToListAsync();
        var ids = trips.Select(t => t.Id).ToList();
        var orders = await _db.TransportOrders.AsNoTracking().Where(o => o.TripId != null && ids.Contains(o.TripId.Value) && o.Status != TransportStatus.Cancelled).ToListAsync();
        return trips.Select(t =>
        {
            var os = orders.Where(o => o.TripId == t.Id).ToList();
            return new TripProfit(t, os.Count, os.Sum(o => o.Freight + o.ChargesTotal),t.ActualFreight > 0 ? t.ActualFreight : t.PlannedFreight, os.Sum(o => o.WeightKg), os.Sum(o => o.VolumeCbm));
        }).ToList();
    }

    /// <summary>Tỷ lệ giao đúng hạn của các đơn đã giao trong kỳ (có hạn giao)</summary>
    public async Task<(int Total, int OnTime)> OnTimeAsync(DateTime from, DateTime to)
    {
        var rows = await _db.TransportOrders.AsNoTracking().Where(o => o.Status == TransportStatus.Delivered && o.RequiredBy != null && o.PodAt >= from.Date && o.PodAt < to.Date.AddDays(1)).ToListAsync();
        return (rows.Count, rows.Count(o => o.PodAt!.Value.Date <= o.RequiredBy!.Value.Date));
    }

    public async Task<List<FleetAlert>> FleetAlertsAsync(int withinDays = 30)
    {
        var limit = DateTime.Today.AddDays(withinDays);
        var list = new List<FleetAlert>();
        foreach (var p in await _db.VehicleProfiles.AsNoTracking().Include(p => p.Vehicle).Where(p => p.Vehicle!.IsActive).ToListAsync())
        {
            if (p.InspectionExpiry != null && p.InspectionExpiry <= limit) list.Add(new FleetAlert(p.Vehicle!, "Đăng kiểm", p.InspectionExpiry.Value, (p.InspectionExpiry.Value.Date - DateTime.Today).Days));
            if (p.InsuranceExpiry != null && p.InsuranceExpiry <= limit) list.Add(new FleetAlert(p.Vehicle!, "Bảo hiểm", p.InsuranceExpiry.Value, (p.InsuranceExpiry.Value.Date - DateTime.Today).Days));
        }
        return list.OrderBy(a => a.Expiry).ToList();
    }

    // ------------------------------------------------------------------ Kho 3PL
    public async Task<ThirdPartyMove> MoveAsync(int goodsId, StockMoveKind kind, DateTime date, decimal qty, decimal pallets, string? reference, string? note,
        string? lotNo = null, DateTime? expiry = null, string? bin = null, int? orderLineId = null)
    {
        lotNo = string.IsNullOrWhiteSpace(lotNo) ? null : lotNo.Trim(); bin = string.IsNullOrWhiteSpace(bin) ? null : bin.Trim();
        if (kind == StockMoveKind.Out && lotNo != null)
        {
            var lotQty = await _db.ThirdPartyMoves.Where(m => m.GoodsId == goodsId && m.LotNo == lotNo).SumAsync(m => (decimal?)(m.Kind == StockMoveKind.In ? m.Quantity : -m.Quantity)) ?? 0;
            if (qty > lotQty) throw new BusinessException($"Lô {lotNo} chỉ còn {lotQty:N0}, không xuất {qty:N0}.");
        }
        var g = await _db.ThirdPartyGoods.FindAsync(goodsId) ?? throw new BusinessException("Không tìm thấy hàng.");
        if (qty <= 0) throw new BusinessException("Số lượng phải lớn hơn 0.");
        if (pallets < 0) throw new BusinessException("Số pallet không âm.");
        date = date.Date;
        if (date > DateTime.Today) throw new BusinessException("Không ghi nhập / xuất ở ngày tương lai.");
        // Đã tính phí đến ngày nào thì không ghi thêm giao dịch trong kỳ đã khóa
        var locked = await _db.StorageBills.Where(b => b.Contract!.CustomerId == g.OwnerId).MaxAsync(b => (DateTime?)b.ToDate);
        if (locked != null && date <= locked) throw new BusinessException($"Phí kho của chủ hàng đã tính đến {locked:dd/MM/yyyy}; không ghi giao dịch trong kỳ đã tính phí.");
        if (kind == StockMoveKind.Out)
        {
            var onHand = await OnHandAsync(goodsId);
            if (qty > onHand) throw new BusinessException($"Chỉ còn {onHand:N0} {g.Unit} trong kho, không xuất {qty:N0}.");
            var palletsOnHand = await PalletsAsync(g.OwnerId!.Value, DateTime.Today);
            if (pallets > palletsOnHand) throw new BusinessException($"Chủ hàng chỉ đang chiếm {palletsOnHand:N0} pallet, không xuất {pallets:N0}.");
        }
        var m = new ThirdPartyMove { GoodsId = goodsId, Kind = kind, Date = date, Quantity = qty, Pallets = pallets, Ref = reference, Note = note, LotNo = lotNo, ExpiryDate = expiry?.Date, Bin = bin, OrderLineId = orderLineId };
        _db.ThirdPartyMoves.Add(m);
        await _db.SaveChangesAsync();
        return m;
    }

    public async Task<decimal> OnHandAsync(int goodsId) =>
        (await _db.ThirdPartyMoves.Where(m => m.GoodsId == goodsId).SumAsync(m => (decimal?)(m.Kind == StockMoveKind.In ? m.Quantity : -m.Quantity))) ?? 0;

    public async Task<decimal> PalletsAsync(int ownerId, DateTime asOf) =>
        (await _db.ThirdPartyMoves.Where(m => m.Goods!.OwnerId == ownerId && m.Date <= asOf.Date).SumAsync(m => (decimal?)(m.Kind == StockMoveKind.In ? m.Pallets : -m.Pallets))) ?? 0;

    public async Task<List<StockRow>> StockAsync(int? ownerId = null)
    {
        var goods = await _db.ThirdPartyGoods.AsNoTracking().Include(g => g.Owner).Where(g => ownerId == null || g.OwnerId == ownerId).OrderBy(g => g.Owner!.Code).ThenBy(g => g.Sku).ToListAsync();
        var sums = await _db.ThirdPartyMoves.GroupBy(m => m.GoodsId).Select(g => new { g.Key, Q = g.Sum(m => m.Kind == StockMoveKind.In ? m.Quantity : -m.Quantity) }).ToDictionaryAsync(x => x.Key, x => x.Q);
        return goods.Select(g => new StockRow(g, sums.GetValueOrDefault(g.Id))).ToList();
    }

    /// <summary>Tính phí kho cho kỳ: số pallet-ngày (tồn cuối mỗi ngày) x đơn giá + phí nhập / xuất theo pallet</summary>
    public async Task<FeeCalc> CalcFeeAsync(StorageContract c, DateTime from, DateTime to)
    {
        from = from.Date; to = to.Date;
        var moves = await _db.ThirdPartyMoves.AsNoTracking().Include(m => m.Goods).Where(m => m.Goods!.OwnerId == c.CustomerId && m.Date <= to).OrderBy(m => m.Date).ToListAsync();
        decimal Cbm(ThirdPartyMove m) => m.Quantity * (m.Goods?.CbmPerUnit ?? 0);
        decimal bal = moves.Where(m => m.Date < from).Sum(m => m.Kind == StockMoveKind.In ? m.Pallets : -m.Pallets);
        decimal cbmBal = moves.Where(m => m.Date < from).Sum(m => m.Kind == StockMoveKind.In ? Cbm(m) : -Cbm(m));
        decimal days = 0, pin = 0, pout = 0, cbmDays = 0;
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            foreach (var m in moves.Where(m => m.Date == d))
            {
                if (m.Kind == StockMoveKind.In) { bal += m.Pallets; pin += m.Pallets; cbmBal += Cbm(m); } else { bal -= m.Pallets; pout += m.Pallets; cbmBal -= Cbm(m); }
            }
            days += Math.Max(bal, 0); cbmDays += Math.Max(cbmBal, 0);
        }
        var vas = await _db.ThirdPartyServices.AsNoTracking().Where(s => s.OwnerId == c.CustomerId && s.StorageBillId == null && s.Date >= from && s.Date <= to).SumAsync(s => (decimal?)Math.Round(s.Quantity * s.UnitPrice, 0)) ?? 0;
        return new FeeCalc(from, to, days, pin, pout, Math.Round(days * c.PalletDayRate, 0), Math.Round(pin * c.InRate, 0), Math.Round(pout * c.OutRate, 0),
            Math.Round(cbmDays, 2), Math.Round(cbmDays * c.CbmDayRate, 0), vas);
    }

    /// <summary>Kỳ tiếp theo cần tính phí: từ sau lần tính trước (hoặc ngày bắt đầu hợp đồng)</summary>
    public async Task<DateTime> NextFromAsync(StorageContract c)
    {
        var last = await _db.StorageBills.Where(b => b.ContractId == c.Id).MaxAsync(b => (DateTime?)b.ToDate);
        return last == null ? c.StartDate.Date : last.Value.AddDays(1);
    }

    public async Task<Invoice> InvoiceStorageAsync(int contractId, DateTime to)
    {
        var c = await _db.StorageContracts.FindAsync(contractId) ?? throw new BusinessException("Không tìm thấy hợp đồng lưu kho.");
        if (!c.IsActive) throw new BusinessException("Hợp đồng không còn hiệu lực.");
        to = to.Date;
        if (to >= DateTime.Today) throw new BusinessException("Chỉ tính phí đến hết ngày hôm qua trở về trước.");
        if (c.EndDate != null && to > c.EndDate.Value.Date) to = c.EndDate.Value.Date;
        var from = await NextFromAsync(c);
        if (to < from) throw new BusinessException($"Đã tính phí đến {from.AddDays(-1):dd/MM/yyyy}; chưa có kỳ mới để tính.");
        var f = await CalcFeeAsync(c, from, to);
        if (f.Total <= 0) throw new BusinessException("Kỳ này không phát sinh phí.");
        var inv = await NewInvoiceAsync(c.CustomerId!.Value, DateTime.Today, $"Phí kho {c.Code}: {f.From:dd/MM/yyyy}–{f.To:dd/MM/yyyy}", c.VatRate, null);
        var span = $"{f.From:dd/MM}–{f.To:dd/MM/yyyy}";
        if (f.Storage > 0) inv.Lines.Add(new InvoiceLine { Description = $"Phí lưu kho {span} ({f.PalletDays:N0} pallet-ngày)", Unit = "pallet-ngày", Quantity = f.PalletDays, UnitPrice = c.PalletDayRate, VatRate = c.VatRate });
        if (f.InFee > 0) inv.Lines.Add(new InvoiceLine { Description = $"Phí nhập kho {span}", Unit = "pallet", Quantity = f.PalletsIn, UnitPrice = c.InRate, VatRate = c.VatRate });
        if (f.OutFee > 0) inv.Lines.Add(new InvoiceLine { Description = $"Phí xuất kho {span}", Unit = "pallet", Quantity = f.PalletsOut, UnitPrice = c.OutRate, VatRate = c.VatRate });
        if (f.CbmStorage > 0) inv.Lines.Add(new InvoiceLine { Description = $"Phí lưu kho theo thể tích {span} ({f.CbmDays:N2} m³-ngày)", Unit = "m³-ngày", Quantity = f.CbmDays, UnitPrice = c.CbmDayRate, VatRate = c.VatRate });
        var services = await _db.ThirdPartyServices.Where(s => s.OwnerId == c.CustomerId && s.StorageBillId == null && s.Date >= f.From && s.Date <= f.To).OrderBy(s => s.Date).ToListAsync();
        foreach (var s in services) inv.Lines.Add(new InvoiceLine { Description = $"{s.Name} ({s.Date:dd/MM})", Unit = s.Unit ?? "lần", Quantity = s.Quantity, UnitPrice = s.UnitPrice, VatRate = c.VatRate });
        InvoiceService.Recalc(inv);
        _db.Invoices.Add(inv); await _db.SaveChangesAsync();
        var bill = new StorageBill { ContractId = c.Id, FromDate = f.From, ToDate = f.To, InvoiceId = inv.Id };
        _db.StorageBills.Add(bill);
        await _db.SaveChangesAsync();
        foreach (var s in services) s.StorageBillId = bill.Id;
        await _db.SaveChangesAsync();
        return inv;
    }
}
