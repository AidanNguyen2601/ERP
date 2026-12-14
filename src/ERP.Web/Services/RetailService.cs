using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.ViewModels;

namespace ERP.Web.Services;

/// <summary>Dòng giỏ hàng; Price chỉ dùng cho hóa đơn bán ngoại tuyến (giá theo bảng giá máy đã tải về)</summary>
public record PosLineIn(int ItemId, decimal Qty, decimal? Price = null);
public record PosQuoteLine(Item Item, decimal Qty, decimal UnitPrice, decimal ListPrice, int VatRate, decimal Amount, decimal NetAmount, string? Promo);
public record PosQuote(List<PosQuoteLine> Lines, LoyaltyMember? Member, int PointsUsed, bool IncludeVat, decimal Gross, decimal PointsDiscount, decimal Subtotal, decimal Vat, decimal Total, int PointsEarned);
public record PosLineDto(int ItemId, decimal Qty, decimal? Price);
public record PosCheckoutIn(int ShiftId, string? ClientRef, List<PosLineDto>? Lines, string? Phone, int Points, decimal Cash, decimal Card, decimal Transfer, bool Offline, DateTime? At);
public record CheckoutResult(PosSale Sale, decimal Change, bool Duplicate = false, string? Warning = null);
public record StoreSalesRow(RetailStore Store, int Receipts, int Refunds, decimal Revenue, decimal Vat, decimal Cost, decimal PointsDiscount)
{
    public decimal Margin => Revenue - Cost;
    public decimal MarginPct => Revenue == 0 ? 0 : Math.Round(Margin * 100 / Revenue, 1);
    public decimal AvgBasket => Receipts == 0 ? 0 : Math.Round((Revenue + Vat) / Receipts, 0);
}
public record TopItemRow(Item Item, decimal Qty, decimal Revenue, decimal Margin);
public record StoreStockRow(Item Item, Dictionary<int, decimal> ByStore) { public decimal Total => ByStore.Values.Sum(); }

/// <summary>
/// Bán lẻ tại quầy. Hạch toán:
/// – mỗi hóa đơn bán lẻ ghi ngay phiếu xuất kho (nguồn Bán hàng, Nợ 632 / Có 156) để tồn kho cửa hàng luôn đúng;
/// – khi kết ca: một hóa đơn bán tổng hợp cho "Khách lẻ" (Nợ 131 / Có 511, 3331), phiếu thu theo quỹ tiền mặt / ngân hàng (Nợ 111, 112 / Có 131),
///   tiền thiếu / thừa so với sổ: phiếu chi Nợ 1381 hoặc phiếu thu Có 3381;
/// – trả hàng trong ca: nhập lại kho theo giá vốn lúc bán, giảm doanh số của ca; trả hàng sau khi kết ca: hóa đơn điều chỉnh giảm (Nợ 5212, 3331 / Có 131)
///   + nhập lại kho + phiếu chi trả khách (Nợ 131 / Có 111, 112).
/// </summary>
public class RetailService
{
    public const string WalkInCode = "KHACHLE";
    private readonly ErpDbContext _db; private readonly InventoryService _inv; private readonly InvoiceService _invoices; private readonly CashService _cash;
    private readonly AccountingService _acc; private readonly PricingService _pricing; private readonly SalesCreditService _credit; private readonly CurrentUser _user;
    public RetailService(ErpDbContext db, InventoryService inv, InvoiceService invoices, CashService cash, AccountingService acc, PricingService pricing, SalesCreditService credit, CurrentUser user)
    { _db = db; _inv = inv; _invoices = invoices; _cash = cash; _acc = acc; _pricing = pricing; _credit = credit; _user = user; }

    /// <summary>Chạy nghiệp vụ nhiều bước trọn vẹn: trong giao dịch đang có thì dùng điểm lưu (savepoint), không thì mở giao dịch riêng; lỗi thì bỏ hết</summary>
    private async Task<T> AtomicAsync<T>(Func<Task<T>> work)
    {
        var current = _db.Database.CurrentTransaction;
        if (current == null)
        {
            await using var tx = await _db.Database.BeginTransactionAsync();
            try { var r = await work(); await tx.CommitAsync(); return r; }
            catch { _db.ChangeTracker.Clear(); throw; }
        }
        var point = "pos" + Guid.NewGuid().ToString("N")[..12];
        await current.CreateSavepointAsync(point);
        try { var r = await work(); await current.ReleaseSavepointAsync(point); return r; }
        catch { await current.RollbackToSavepointAsync(point); _db.ChangeTracker.Clear(); throw; }
    }

    // ------------------------------------------------------------------ cửa hàng
    public async Task<RetailStore> SaveStoreAsync(RetailStore m)
    {
        m.Code = (m.Code ?? "").Trim().ToUpperInvariant(); m.Name = (m.Name ?? "").Trim(); m.ReceiptFooter = string.IsNullOrWhiteSpace(m.ReceiptFooter) ? null : m.ReceiptFooter.Trim();
        if (m.Code.Length == 0 || m.Name.Length == 0) throw new BusinessException("Nhập mã và tên cửa hàng.");
        if (await _db.RetailStores.AnyAsync(s => s.Code == m.Code && s.Id != m.Id)) throw new BusinessException($"Mã cửa hàng {m.Code} đã tồn tại.");
        if (!await _db.Warehouses.AnyAsync(w => w.Id == m.WarehouseId && w.IsActive)) throw new BusinessException("Chọn kho của cửa hàng.");
        if (await _db.RetailStores.AnyAsync(s => s.WarehouseId == m.WarehouseId && s.Id != m.Id)) throw new BusinessException("Kho này đã gắn với cửa hàng khác.");
        if (m.SpendPerPoint < 1000) throw new BusinessException("Chi tiêu để được 1 điểm tối thiểu 1.000 đ.");
        if (m.PointValue < 0) throw new BusinessException("Giá trị điểm không được âm.");
        if (m.CashAccountId != null && !await _db.CashAccounts.AnyAsync(c => c.Id == m.CashAccountId && c.Type == CashAccountType.Cash)) throw new BusinessException("Quỹ tiền mặt không hợp lệ.");
        if (m.BankAccountId != null && !await _db.CashAccounts.AnyAsync(c => c.Id == m.BankAccountId && c.Type == CashAccountType.Bank)) throw new BusinessException("Tài khoản ngân hàng không hợp lệ.");
        if (m.Id == 0) _db.RetailStores.Add(m);
        else
        {
            var e = await _db.RetailStores.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy cửa hàng.");
            if (e.WarehouseId != m.WarehouseId && await _db.PosSales.AnyAsync(s => s.StoreId == e.Id)) throw new BusinessException("Cửa hàng đã bán hàng, không đổi kho được.");
            if (e.PricesIncludeVat != m.PricesIncludeVat && await _db.PosShifts.AnyAsync(s => s.StoreId == e.Id && s.Status == ShiftStatus.Open)) throw new BusinessException("Kết ca đang mở trước khi đổi cách niêm yết giá.");
            e.Code = m.Code; e.Name = m.Name; e.WarehouseId = m.WarehouseId; e.SpendPerPoint = m.SpendPerPoint; e.PointValue = m.PointValue; e.CashAccountId = m.CashAccountId; e.BankAccountId = m.BankAccountId;
            e.PricesIncludeVat = m.PricesIncludeVat; e.ReceiptFooter = m.ReceiptFooter; e.IsActive = m.IsActive; m = e;
        }
        await _db.SaveChangesAsync(); return m;
    }

    // ------------------------------------------------------------------ ca bán hàng
    public Task<PosShift?> OpenShiftOfAsync(int storeId) => _db.PosShifts.Include(s => s.Store).Include(s => s.Cashier).FirstOrDefaultAsync(s => s.StoreId == storeId && s.Status == ShiftStatus.Open);

    public async Task<PosShift> OpenShiftAsync(int storeId, decimal openingCash)
    {
        var st = await _db.RetailStores.FindAsync(storeId) ?? throw new BusinessException("Không tìm thấy cửa hàng.");
        if (!st.IsActive) throw new BusinessException("Cửa hàng đã ngừng hoạt động.");
        if (openingCash < 0) throw new BusinessException("Tiền đầu ca không được âm.");
        if (await _db.PosShifts.AnyAsync(s => s.StoreId == storeId && s.Status == ShiftStatus.Open)) throw new BusinessException("Cửa hàng đang có ca chưa kết. Kết ca trước khi mở ca mới.");
        var now = DateTime.Now;
        var s = new PosShift { Number = await DocNumbers.NextAsync(_db.PosShifts.Select(x => x.Number), "CA", now), StoreId = storeId, CashierId = _user.Id, OpenedAt = now, OpeningCash = Math.Round(openingCash, 0), ExpectedCash = Math.Round(openingCash, 0) };
        _db.PosShifts.Add(s); await _db.SaveChangesAsync(); return s;
    }

    // ------------------------------------------------------------------ thành viên
    public static string NormalizePhone(string? p) => new string((p ?? "").Where(char.IsDigit).ToArray());

    public async Task<LoyaltyMember> SaveMemberAsync(LoyaltyMember m)
    {
        m.Phone = NormalizePhone(m.Phone); m.Name = (m.Name ?? "").Trim();
        if (m.Phone.Length is < 9 or > 12) throw new BusinessException("Số điện thoại phải có 9–12 chữ số.");
        if (m.Name.Length == 0) throw new BusinessException("Nhập họ tên thành viên.");
        if (await _db.LoyaltyMembers.AnyAsync(x => x.Phone == m.Phone && x.Id != m.Id)) throw new BusinessException($"Số điện thoại {m.Phone} đã là thành viên.");
        if (m.Id == 0) { m.Points = 0; m.LifetimeSpend = 0; _db.LoyaltyMembers.Add(m); }
        else { var e = await _db.LoyaltyMembers.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy thành viên."); e.Phone = m.Phone; e.Name = m.Name; e.IsActive = m.IsActive; m = e; }
        await _db.SaveChangesAsync(); return m;
    }

    public async Task<LoyaltyMember?> FindMemberAsync(string? phone)
    {
        var p = NormalizePhone(phone); if (p.Length == 0) return null;
        return await _db.LoyaltyMembers.FirstOrDefaultAsync(m => m.Phone == p && m.IsActive);
    }

    // ------------------------------------------------------------------ tính tiền
    /// <summary>Giá tại quầy của một đơn giá chưa thuế (đã gồm thuế nếu cửa hàng niêm yết giá gồm thuế)</summary>
    public static decimal ShelfPrice(decimal netPrice, int vatRate, bool includeVat) => includeVat ? Math.Round(netPrice * (100 + vatRate) / 100m, 0) : Math.Round(netPrice, 0);

    /// <summary>Tiền chưa thuế lớn nhất n sao cho n + thuế(n) không vượt số tiền đã gồm thuế (thuế làm tròn như hóa đơn)</summary>
    public static decimal NetFromGross(decimal gross, int rate)
    {
        if (rate == 0 || gross <= 0) return Math.Max(0, gross);
        decimal F(decimal n) => n + Math.Round(n * rate / 100m, 0);
        var n = Math.Floor(gross * 100 / (100 + rate));
        while (F(n + 1) <= gross) n++;
        while (n > 0 && F(n) > gross) n--;
        return n;
    }

    /// <summary>Chia phần giảm bằng điểm theo tiền hàng từng dòng, tách thuế theo từng thuế suất. Trả về tiền chưa thuế của từng dòng và thuế</summary>
    public static (List<decimal> Nets, decimal Vat) Split(IReadOnlyList<(decimal Amount, int Rate)> lines, decimal discount, bool includeVat)
    {
        var gross = lines.Sum(l => l.Amount);
        var after = lines.Select(l => gross == 0 ? 0 : l.Amount - Math.Round(discount * l.Amount / gross, 0)).ToList();
        if (lines.Count > 0) { var big = Enumerable.Range(0, lines.Count).MaxBy(i => lines[i].Amount); after[big] += gross - discount - after.Sum(); }
        var nets = new decimal[lines.Count]; decimal vat = 0;
        foreach (var g in Enumerable.Range(0, lines.Count).GroupBy(i => lines[i].Rate))
        {
            var idx = g.ToList(); var groupAmount = idx.Sum(i => after[i]);
            var groupNet = includeVat ? NetFromGross(groupAmount, g.Key) : groupAmount;
            foreach (var i in idx) nets[i] = groupAmount == 0 ? 0 : Math.Round(groupNet * after[i] / groupAmount, 0);
            if (idx.Count > 0) { var big = idx.MaxBy(i => after[i]); nets[big] += groupNet - idx.Sum(i => nets[i]); }
            vat += Math.Round(groupNet * g.Key / 100m, 0);
        }
        return (nets.ToList(), vat);
    }

    public async Task<PosQuote> QuoteAsync(int storeId, IEnumerable<PosLineIn> wanted, int? memberId, int pointsToUse)
    {
        var st = await _db.RetailStores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId) ?? throw new BusinessException("Không tìm thấy cửa hàng.");
        var want = wanted.Where(w => w.Qty != 0).GroupBy(w => (w.ItemId, w.Price)).Select(g => (g.Key.ItemId, Qty: g.Sum(x => x.Qty), g.Key.Price)).ToList();
        if (want.Count == 0) throw new BusinessException("Chưa có hàng trong giỏ.");
        if (want.Any(w => w.Qty < 0)) throw new BusinessException("Số lượng không được âm.");
        if (want.Any(w => w.Price < 0)) throw new BusinessException("Đơn giá không được âm.");
        var ids = want.Select(w => w.ItemId).ToList();
        var items = await _db.Items.AsNoTracking().Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id);
        var walkIn = await WalkInIdAsync(false);
        var date = DateTime.Today;
        var raw = new List<(Item It, decimal Qty, decimal Unit, decimal List, string? Promo)>();
        foreach (var (itemId, qty, price) in want)
        {
            if (!items.TryGetValue(itemId, out var it) || !it.IsActive) throw new BusinessException("Mặt hàng không hợp lệ hoặc đã ngừng kinh doanh.");
            if (!it.IsStocked) throw new BusinessException($"{it.Code} là dịch vụ, không bán tại quầy.");
            if (price != null) { raw.Add((it, qty, price.Value, price.Value, "Giá bán ngoại tuyến")); continue; }
            var pr = await _pricing.GetAsync(itemId, walkIn, qty, date);
            if (pr.Price <= 0) throw new BusinessException($"{it.Code} chưa có giá bán.");
            var list = ShelfPrice(pr.Price, it.VatRate, st.PricesIncludeVat);
            var unit = ShelfPrice(pr.Price * (1 - pr.DiscountPct / 100m), it.VatRate, st.PricesIncludeVat);
            raw.Add((it, qty, unit, list, pr.DiscountPct > 0 ? $"{pr.Source}: giảm {pr.DiscountPct:0.##}%" : null));
        }
        var amounts = raw.Select(r => (Amount: Math.Round(r.Qty * r.Unit, 0), Rate: r.It.VatRate)).ToList();
        var gross = amounts.Sum(a => a.Amount);

        LoyaltyMember? member = null; decimal discount = 0;
        if (memberId != null) member = await _db.LoyaltyMembers.AsNoTracking().FirstOrDefaultAsync(m => m.Id == memberId && m.IsActive) ?? throw new BusinessException("Không tìm thấy thành viên.");
        if (pointsToUse < 0) throw new BusinessException("Số điểm dùng không được âm.");
        if (pointsToUse > 0)
        {
            if (member == null) throw new BusinessException("Chọn thành viên để dùng điểm.");
            if (pointsToUse > member.Points) throw new BusinessException($"Thành viên chỉ có {((decimal)(member.Points)).ToMoney()} điểm.");
            discount = pointsToUse * st.PointValue;
            if (discount > gross) throw new BusinessException($"Giảm bằng điểm ({((decimal)(discount)).ToMoney()}) không được lớn hơn tiền hàng ({((decimal)(gross)).ToMoney()}).");
        }
        var (nets, vat) = Split(amounts, discount, st.PricesIncludeVat);
        var lines = raw.Select((r, i) => new PosQuoteLine(r.It, r.Qty, r.Unit, r.List, r.It.VatRate, amounts[i].Amount, nets[i], r.Promo)).ToList();
        var subtotal = nets.Sum();
        var total = subtotal + vat;
        var earned = member == null ? 0 : (int)Math.Floor(total / st.SpendPerPoint);
        return new PosQuote(lines, member, pointsToUse, st.PricesIncludeVat, gross, discount, subtotal, vat, total, earned);
    }

    /// <summary>Thanh toán từ màn hình quầy / ứng dụng (JSON). Bán ngoại tuyến: thành viên không tìm thấy thì bỏ qua (không tích điểm) và báo lại</summary>
    public async Task<CheckoutResult> CheckoutAsync(PosCheckoutIn m)
    {
        var member = await FindMemberAsync(m.Phone); string? warn = null;
        if (!string.IsNullOrWhiteSpace(m.Phone) && member == null)
        {
            if (!m.Offline) throw new BusinessException("Không tìm thấy thành viên có số điện thoại này.");
            warn = $"Không tìm thấy thành viên {m.Phone}: hóa đơn không được tích điểm.";
        }
        var r = await CheckoutAsync(m.ShiftId, (m.Lines ?? new()).Select(l => new PosLineIn(l.ItemId, l.Qty, l.Price)), member?.Id, m.Points, m.Cash, m.Card, m.Transfer, m.ClientRef, m.Offline, m.At);
        return warn == null ? r : r with { Warning = warn };
    }

    /// <summary>Thanh toán. clientRef chống ghi trùng khi máy gửi lại; offline = hóa đơn bán lúc mất mạng (giá theo dòng, không dùng điểm, ghi vào ca đang mở)</summary>
    public Task<CheckoutResult> CheckoutAsync(int shiftId, IEnumerable<PosLineIn> wanted, int? memberId, int pointsToUse, decimal cashTendered, decimal card, decimal transfer,
        string? clientRef = null, bool offline = false, DateTime? at = null) =>
        AtomicAsync(() => CheckoutCoreAsync(shiftId, wanted, memberId, pointsToUse, cashTendered, card, transfer, clientRef, offline, at));

    private async Task<CheckoutResult> CheckoutCoreAsync(int shiftId, IEnumerable<PosLineIn> wanted, int? memberId, int pointsToUse, decimal cashTendered, decimal card, decimal transfer,
        string? clientRef = null, bool offline = false, DateTime? at = null)
    {
        clientRef = string.IsNullOrWhiteSpace(clientRef) ? null : clientRef.Trim();
        if (clientRef?.Length > 40) throw new BusinessException("Mã hóa đơn của máy quá dài.");
        if (clientRef != null)
        {
            var dup = await _db.PosSales.Include(s => s.Lines).Include(s => s.Payments).FirstOrDefaultAsync(s => s.ClientRef == clientRef);
            if (dup != null) return new CheckoutResult(dup, 0, true);
        }
        var shift = await _db.PosShifts.Include(s => s.Store).FirstOrDefaultAsync(s => s.Id == shiftId) ?? throw new BusinessException("Không tìm thấy ca bán hàng.");
        if (shift.Status != ShiftStatus.Open && offline)   // ca lúc bán đã kết trước khi đồng bộ: ghi vào ca đang mở của cửa hàng
            shift = await _db.PosShifts.Include(s => s.Store).FirstOrDefaultAsync(s => s.StoreId == shift.StoreId && s.Status == ShiftStatus.Open) ?? throw new BusinessException("Ca lúc bán đã kết: mở ca mới của cửa hàng để đồng bộ hóa đơn bán ngoại tuyến.");
        if (shift.Status != ShiftStatus.Open) throw new BusinessException("Ca bán hàng đã kết.");
        var lines = wanted.ToList();
        if (offline)
        {
            if (clientRef == null) throw new BusinessException("Hóa đơn bán ngoại tuyến phải có mã của máy.");
            if (pointsToUse != 0) throw new BusinessException("Không dùng điểm khi bán ngoại tuyến.");
            if (lines.Any(l => l.Price == null)) throw new BusinessException("Hóa đơn bán ngoại tuyến phải ghi đơn giá từng dòng.");
            if (at > DateTime.Now.AddMinutes(10)) throw new BusinessException("Giờ bán ngoại tuyến không hợp lệ (ở tương lai).");
        }
        else lines = lines.Select(l => l with { Price = null }).ToList();
        var q = await QuoteAsync(shift.StoreId, lines, memberId, pointsToUse);
        if (cashTendered < 0 || card < 0 || transfer < 0) throw new BusinessException("Số tiền thanh toán không được âm.");
        if (card + transfer > q.Total) throw new BusinessException($"Tiền thẻ và chuyển khoản ({((decimal)(card + transfer)).ToMoney()}) vượt số phải trả ({((decimal)(q.Total)).ToMoney()}).");
        var cash = q.Total - card - transfer;
        if (cashTendered < cash) throw new BusinessException($"Khách còn thiếu {((decimal)(cash - cashTendered)).ToMoney()} đ.");
        if (cash > 0 && shift.Store!.CashAccountId == null && await DefaultAccountAsync(CashAccountType.Cash) == null) throw new BusinessException("Chưa có quỹ tiền mặt để thu tiền.");

        var now = DateTime.Now;
        var sale = new PosSale
        {
            Number = await DocNumbers.NextAsync(_db.PosSales.Select(x => x.Number), "BL", now), StoreId = shift.StoreId, ShiftId = shift.Id, At = offline ? (at ?? now) : now, MemberId = q.Member?.Id,
            PricesIncludeVat = q.IncludeVat, Subtotal = q.Subtotal, VatAmount = q.Vat, PointsDiscount = q.PointsDiscount, Total = q.Total, PointsUsed = q.PointsUsed, PointsEarned = q.PointsEarned,
            ClientRef = clientRef, Offline = offline, SyncedAt = offline ? now : null
        };
        foreach (var l in q.Lines) sale.Lines.Add(new PosSaleLine { ItemId = l.Item.Id, Quantity = l.Qty, UnitPrice = l.UnitPrice, VatRate = l.VatRate, NetAmount = l.NetAmount });
        foreach (var (m, a) in new[] { (PosPayMethod.Cash, cash), (PosPayMethod.Card, card), (PosPayMethod.Transfer, transfer) }) if (a > 0) sale.Payments.Add(new PosPayment { Method = m, Amount = a });
        _db.PosSales.Add(sale); await _db.SaveChangesAsync();

        // Xuất kho ngay (hàng theo lô tự chọn lô hết hạn trước): tồn kho cửa hàng và giá vốn luôn cập nhật
        var date = now.Date;
        var doc = new InventoryDoc
        {
            Type = InvDocType.Issue, Origin = DocOrigin.Sales, OriginRef = sale.Number, Date = date, WarehouseId = shift.Store!.WarehouseId, PartnerId = await WalkInIdAsync(true),
            CounterAccountId = await _acc.RuleAsync(PostingCatalog.SdCogs), Reason = $"Bán lẻ {sale.Number} – {shift.Store.Name}", Number = await _inv.NextNumberAsync(InvDocType.Issue, date), CreatedById = _user.Id
        };
        foreach (var g in sale.Lines.GroupBy(l => l.ItemId)) doc.Lines.Add(new InventoryDocLine { ItemId = g.Key, Quantity = g.Sum(x => x.Quantity) });
        _db.InventoryDocs.Add(doc); await _db.SaveChangesAsync();
        await _inv.PostAsync(doc);
        sale.IssueDocId = doc.Id;
        foreach (var l in sale.Lines) l.UnitCost = doc.Lines.Where(d => d.ItemId == l.ItemId).Select(d => d.Quantity == 0 ? 0 : Math.Round(d.Amount / d.Quantity, 2)).FirstOrDefault();

        if (q.Member != null)
        {
            var mem = await _db.LoyaltyMembers.FindAsync(q.Member.Id) ?? throw new BusinessException("Không tìm thấy thành viên.");
            if (q.PointsUsed > mem.Points) throw new BusinessException($"Thành viên chỉ còn {((decimal)(mem.Points)).ToMoney()} điểm.");
            mem.Points += q.PointsEarned - q.PointsUsed; mem.LifetimeSpend += q.Total;
            if (q.PointsUsed > 0) _db.LoyaltyTxns.Add(new LoyaltyTxn { MemberId = mem.Id, At = now, Points = -q.PointsUsed, SaleId = sale.Id, Note = $"Dùng điểm cho {sale.Number}" });
            if (q.PointsEarned > 0) _db.LoyaltyTxns.Add(new LoyaltyTxn { MemberId = mem.Id, At = now, Points = q.PointsEarned, SaleId = sale.Id, Note = $"Tích điểm {sale.Number}" });
        }
        shift.ExpectedCash += cash;
        await _db.SaveChangesAsync();
        return new CheckoutResult(sale, cashTendered - cash);
    }

    // ------------------------------------------------------------------ trả hàng
    /// <summary>Số tiền tiền mặt / ngân hàng mà ca còn được dùng để trả lại khách (thu trong ca − đã trả lại trong ca)</summary>
    private async Task<(decimal Cash, decimal Bank)> ShiftNetAsync(int shiftId)
    {
        var pays = await _db.PosPayments.Where(p => p.Sale!.ShiftId == shiftId).Select(p => new { p.Method, p.Amount }).ToListAsync();
        var refunds = await _db.PosRefunds.Where(r => r.ShiftId == shiftId && !r.AfterClose && !r.Cancelled).Select(r => new { r.Method, r.Total }).ToListAsync();
        return (pays.Where(p => p.Method == PosPayMethod.Cash).Sum(p => p.Amount) - refunds.Where(r => r.Method == PosPayMethod.Cash).Sum(r => r.Total),
                pays.Where(p => p.Method != PosPayMethod.Cash).Sum(p => p.Amount) - refunds.Where(r => r.Method != PosPayMethod.Cash).Sum(r => r.Total));
    }

    /// <summary>Trả hàng: qtyByLine = số lượng trả theo dòng (null = trả hết phần còn lại). Trong ca: nhập lại kho, giảm doanh số ca.
    /// Ca đã kết: hóa đơn điều chỉnh giảm cho hóa đơn tổng hợp, nhập lại kho, phiếu chi trả khách từ ca đang mở (tiền mặt) hoặc tài khoản ngân hàng.</summary>
    public Task<PosRefund> RefundAsync(int saleId, IDictionary<int, decimal>? qtyByLine, PosPayMethod method, string reason) => AtomicAsync(() => RefundCoreAsync(saleId, qtyByLine, method, reason));

    private async Task<PosRefund> RefundCoreAsync(int saleId, IDictionary<int, decimal>? qtyByLine, PosPayMethod method, string reason)
    {
        var sale = await _db.PosSales.Include(s => s.Lines).ThenInclude(l => l.Item).Include(s => s.Shift).Include(s => s.Store).FirstOrDefaultAsync(s => s.Id == saleId) ?? throw new BusinessException("Không tìm thấy hóa đơn bán lẻ.");
        if (sale.Status == PosSaleStatus.Refunded) throw new BusinessException("Hóa đơn đã trả hết hàng.");
        if (string.IsNullOrWhiteSpace(reason)) throw new BusinessException("Nhập lý do trả hàng.");
        if (method == PosPayMethod.Card) method = PosPayMethod.Transfer;   // trả lại qua ngân hàng
        var want = new Dictionary<PosSaleLine, decimal>();
        foreach (var l in sale.Lines)
        {
            var q = qtyByLine == null ? l.RemainingQty : qtyByLine.TryGetValue(l.Id, out var x) ? x : 0;
            if (q == 0) continue;
            if (q < 0 || q > l.RemainingQty) throw new BusinessException($"Số lượng trả của {l.Item?.Code} phải từ 0 đến {l.RemainingQty.ToQty()}.");
            want[l] = q;
        }
        if (want.Count == 0) throw new BusinessException("Chọn ít nhất một mặt hàng và số lượng trả.");
        var inShift = sale.Shift!.Status == ShiftStatus.Open;
        var current = inShift ? sale.Shift : await _db.PosShifts.FirstOrDefaultAsync(s => s.StoreId == sale.StoreId && s.Status == ShiftStatus.Open);
        if (method == PosPayMethod.Cash && current == null) throw new BusinessException("Mở ca bán hàng của cửa hàng để trả tiền mặt cho khách.");

        // Tiền hàng chưa thuế trả lại từng dòng
        var refNet = want.ToDictionary(w => w.Key, w => w.Value == w.Key.RemainingQty ? w.Key.NetAmount - w.Key.RefundedNet : Math.Min(w.Key.NetAmount - w.Key.RefundedNet, Math.Round(w.Key.NetAmount * w.Value / w.Key.Quantity, 0)));
        var refVat = new Dictionary<PosSaleLine, decimal>();
        var now = DateTime.Now;
        var refund = new PosRefund
        {
            Number = await DocNumbers.NextAsync(_db.PosRefunds.Select(x => x.Number), "TL", now), SaleId = sale.Id, ShiftId = current?.Id, At = now, Method = method, AfterClose = !inShift,
            Reason = reason.Trim().Length > 300 ? reason.Trim()[..300] : reason.Trim(), CreatedBy = _user.Name
        };
        var walkIn = await WalkInIdAsync(true);

        if (inShift)
        {
            // Thuế trả lại = thuế phần còn lại trước − thuế phần còn lại sau (để hóa đơn tổng hợp cuối ca khớp tiền đã thu)
            foreach (var g in want.Keys.GroupBy(l => l.VatRate))
            {
                var rate = g.Key; var all = sale.Lines.Where(l => l.VatRate == rate).ToList();
                var before = all.Sum(l => l.NetAmount - l.RefundedNet); var after = before - g.Sum(l => refNet[l]);
                var vatG = Math.Round(before * rate / 100m, 0) - Math.Round(after * rate / 100m, 0);
                Allocate(g.ToList(), vatG, l => refNet[l], refVat);
            }
            var total = refNet.Values.Sum() + refVat.Values.Sum();
            var (cashLeft, bankLeft) = await ShiftNetAsync(sale.ShiftId);
            if (method == PosPayMethod.Cash && total > cashLeft) throw new BusinessException($"Tiền mặt thu trong ca chỉ còn {((decimal)(cashLeft)).ToMoney()} đ; trả qua chuyển khoản hoặc trả sau khi kết ca.");
            if (method == PosPayMethod.Transfer && total > bankLeft) throw new BusinessException($"Tiền thẻ / chuyển khoản thu trong ca chỉ còn {((decimal)(bankLeft)).ToMoney()} đ; trả bằng tiền mặt.");
        }
        else
        {
            var invoice = await _db.Invoices.Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == sale.Shift.InvoiceId) ?? throw new BusinessException("Không tìm thấy hóa đơn tổng hợp của ca.");
            var form = new CreditNoteForm { InvoiceId = invoice.Id, Date = DateTime.Today, Kind = CreditNoteKind.Return, StockHandledByCaller = true, Reason = $"Trả hàng bán lẻ {sale.Number}: {refund.Reason}" };
            var map = new Dictionary<int, int>();
            foreach (var g in want.Keys.GroupBy(l => l.VatRate))
            {
                var il = invoice.Lines.FirstOrDefault(x => x.Description == InvoiceLineText(sale, g.Key)) ?? throw new BusinessException("Không tìm thấy dòng của hóa đơn bán lẻ trên hóa đơn tổng hợp.");
                form.Lines.Add(new CreditLineInput { InvoiceLineId = il.Id, Amount = g.Sum(l => refNet[l]), Quantity = g.Sum(l => want[l]) }); map[il.Id] = g.Key;
            }
            var note = await _credit.CreateAsync(form);
            foreach (var cl in note.Lines) Allocate(want.Keys.Where(l => l.VatRate == map[cl.InvoiceLineId]).ToList(), cl.VatAmount, l => refNet[l], refVat);
            refund.CreditNoteId = note.Id;
            note.WarehouseId = sale.Store!.WarehouseId;
            refund.ReturnDocId = await ReturnStockAsync(sale, want, DocOrigin.SalesReturn, note.Id, note.Number);
            note.InventoryDocId = refund.ReturnDocId;

            var accType = method == PosPayMethod.Cash ? CashAccountType.Cash : CashAccountType.Bank;
            var acc = (accType == CashAccountType.Cash ? sale.Store.CashAccountId : sale.Store.BankAccountId) ?? await DefaultAccountAsync(accType) ?? throw new BusinessException("Chưa có quỹ / tài khoản để chi trả khách.");
            var v = await _cash.CreateAsync(new CashVoucherForm
            {
                Type = CashVoucherType.Payment, Date = DateTime.Today, CashAccountId = acc, Purpose = CashPurpose.Other, PartnerId = walkIn, CounterAccountId = await _acc.RuleAsync(PostingCatalog.SiReceivable),
                Amount = note.Total, Description = $"Trả tiền khách trả hàng {sale.Number} ({note.Number})", PayerPayee = "Khách lẻ"
            });
            refund.PaymentVoucherId = v.Id;
            // Phần ghi có cho khách đã chi trả bằng tiền: ghi là cấn trừ vào chính hóa đơn tổng hợp (Nợ 131 của phiếu chi bù Có 131 của điều chỉnh)
            if (note.Unapplied > 0) { note.Offsets.Add(new SalesCreditOffset { InvoiceId = invoice.Id, Amount = note.Unapplied }); note.Unapplied = 0; }
        }
        if (inShift) refund.ReturnDocId = await ReturnStockAsync(sale, want, DocOrigin.SalesReturn, null, refund.Number);

        foreach (var (l, q) in want)
        {
            refund.Lines.Add(new PosRefundLine { SaleLineId = l.Id, Quantity = q, NetAmount = refNet[l], VatAmount = refVat.GetValueOrDefault(l) });
            l.RefundedQty += q; l.RefundedNet += refNet[l]; l.RefundedVat += refVat.GetValueOrDefault(l);
        }
        refund.Subtotal = refund.Lines.Sum(x => x.NetAmount); refund.VatAmount = refund.Lines.Sum(x => x.VatAmount); refund.Total = refund.Subtotal + refund.VatAmount;
        var full = sale.Lines.All(l => l.RemainingQty == 0);
        sale.Status = full ? PosSaleStatus.Refunded : PosSaleStatus.PartlyRefunded;

        if (sale.MemberId != null)
        {
            var mem = await _db.LoyaltyMembers.FindAsync(sale.MemberId) ?? throw new BusinessException("Không tìm thấy thành viên.");
            var reverse = full ? sale.PointsEarned - sale.PointsReversed : (int)Math.Floor(sale.PointsEarned * refund.Total / Math.Max(1, sale.Total));
            var restore = full ? sale.PointsUsed - sale.PointsRestored : (int)Math.Floor(sale.PointsUsed * refund.Subtotal / Math.Max(1, sale.Subtotal));
            if (mem.Points + restore - reverse < 0) throw new BusinessException("Thành viên đã dùng số điểm tích từ hóa đơn này, không trả hàng được.");
            mem.Points += restore - reverse; mem.LifetimeSpend = Math.Max(0, mem.LifetimeSpend - refund.Total);
            sale.PointsReversed += reverse; sale.PointsRestored += restore; refund.PointsReversed = reverse; refund.PointsRestored = restore;
            if (restore != reverse) _db.LoyaltyTxns.Add(new LoyaltyTxn { MemberId = mem.Id, At = now, Points = restore - reverse, SaleId = sale.Id, Note = $"Trả hàng {sale.Number} ({refund.Number})" });
        }
        if (method == PosPayMethod.Cash) current!.ExpectedCash -= refund.Total;
        _db.PosRefunds.Add(refund);
        await _db.SaveChangesAsync();
        return refund;
    }

    private static void Allocate(List<PosSaleLine> lines, decimal amount, Func<PosSaleLine, decimal> weight, Dictionary<PosSaleLine, decimal> into)
    {
        var w = lines.Sum(weight);
        foreach (var l in lines) into[l] = w == 0 ? 0 : Math.Round(amount * weight(l) / w, 0);
        if (lines.Count > 0) { var big = lines.MaxBy(weight)!; into[big] += amount - lines.Sum(l => into[l]); }
    }

    /// <summary>Nhập lại kho hàng trả theo giá vốn lúc bán, đúng lô đã xuất</summary>
    private async Task<int> ReturnStockAsync(PosSale sale, Dictionary<PosSaleLine, decimal> want, DocOrigin origin, int? originId, string originRef)
    {
        var date = DateTime.Today;
        var doc = new InventoryDoc
        {
            Type = InvDocType.Receipt, Origin = origin, OriginId = originId, OriginRef = originRef, Date = date, WarehouseId = sale.Store!.WarehouseId, PartnerId = await WalkInIdAsync(true),
            CounterAccountId = await _acc.RuleAsync(PostingCatalog.SdCogs), Reason = $"Nhập lại hàng khách trả – bán lẻ {sale.Number}", Number = await _inv.NextNumberAsync(InvDocType.Receipt, date), CreatedById = _user.Id
        };
        var moves = sale.IssueDocId == null ? new List<StockLotMove>() : await _db.StockLotMoves.AsNoTracking().Where(m => m.InventoryDocId == sale.IssueDocId && m.Quantity < 0).OrderBy(m => m.Id).ToListAsync();
        var returnedByLot = await ReturnedLotsAsync(sale.Id);
        foreach (var (l, q) in want)
        {
            var lots = moves.Where(m => m.ItemId == l.ItemId).ToList();
            if (lots.Count == 0) { doc.Lines.Add(new InventoryDocLine { ItemId = l.ItemId, Quantity = q, UnitCost = l.UnitCost }); continue; }
            var left = q;
            foreach (var m in lots)
            {
                var avail = -m.Quantity - returnedByLot.GetValueOrDefault((m.ItemId, m.LotNo)); if (avail <= 0 || left <= 0) continue;
                var take = Math.Min(avail, left); left -= take; returnedByLot[(m.ItemId, m.LotNo)] = returnedByLot.GetValueOrDefault((m.ItemId, m.LotNo)) + take;
                doc.Lines.Add(new InventoryDocLine { ItemId = l.ItemId, Quantity = take, UnitCost = m.UnitCost, LotNo = m.LotNo, ExpiryDate = m.ExpiryDate });
            }
            if (left > 0) doc.Lines.Add(new InventoryDocLine { ItemId = l.ItemId, Quantity = left, UnitCost = l.UnitCost, LotNo = lots.Last().LotNo, ExpiryDate = lots.Last().ExpiryDate });
        }
        _db.InventoryDocs.Add(doc); await _db.SaveChangesAsync();
        await _inv.PostAsync(doc);
        return doc.Id;
    }

    private async Task<Dictionary<(int, string), decimal>> ReturnedLotsAsync(int saleId)
    {
        var docIds = await _db.PosRefunds.Where(r => r.SaleId == saleId && r.ReturnDocId != null && !r.Cancelled).Select(r => r.ReturnDocId!.Value).ToListAsync();
        return (await _db.InventoryDocLines.AsNoTracking().Where(l => docIds.Contains(l.InventoryDocId) && l.LotNo != null).Select(l => new { l.ItemId, l.LotNo, l.Quantity }).ToListAsync())
            .GroupBy(x => (x.ItemId, x.LotNo!)).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
    }

    /// <summary>Hủy phiếu trả hàng (lập nhầm): rút lại hàng đã nhập kho, đảo hóa đơn điều chỉnh và phiếu chi (nếu trả sau kết ca), trả lại số lượng, điểm và tiền mặt của ca</summary>
    public Task<PosRefund> CancelRefundAsync(int refundId, string reason) => AtomicAsync(async () =>
    {
        var r = await _db.PosRefunds.Include(x => x.Lines).Include(x => x.Shift).FirstOrDefaultAsync(x => x.Id == refundId) ?? throw new BusinessException("Không tìm thấy phiếu trả hàng.");
        if (r.Cancelled) throw new BusinessException("Phiếu trả hàng đã hủy.");
        if (string.IsNullOrWhiteSpace(reason)) throw new BusinessException("Nhập lý do hủy phiếu trả hàng.");
        var sale = await _db.PosSales.Include(s => s.Lines).Include(s => s.Shift).FirstAsync(s => s.Id == r.SaleId);
        if (!r.AfterClose && sale.Shift!.Status != ShiftStatus.Open) throw new BusinessException("Ca của hóa đơn đã kết và đã lập hóa đơn tổng hợp theo số đã trả: không hủy phiếu trả hàng được.");
        if (r.Method == PosPayMethod.Cash && r.Shift != null && r.Shift.Status != ShiftStatus.Open) throw new BusinessException("Ca đã chi tiền mặt trả khách đã kết: không hủy được (tiền đã đếm khi kết ca).");
        var why = $"Hủy phiếu trả hàng {r.Number}: {reason.Trim()}";
        if (r.AfterClose)
        {
            if (r.CreditNoteId != null)
            {
                var note = await _db.SalesCreditNotes.Include(n => n.Lines).Include(n => n.Offsets).FirstAsync(n => n.Id == r.CreditNoteId);
                // Phần cấn trừ do đã chi tiền trả khách không làm tăng số đã thu của hóa đơn: bỏ trước khi hủy để hóa đơn không bị giảm số đã thu
                _db.RemoveRange(note.Offsets.ToList()); note.Offsets.Clear(); await _db.SaveChangesAsync();
                await _credit.CancelAsync(note, why, fromRetail: true);
            }
            if (r.PaymentVoucherId != null)
            {
                var v = await _db.CashVouchers.Include(x => x.Allocations).FirstAsync(x => x.Id == r.PaymentVoucherId);
                await _cash.CancelAsync(v, why);
            }
        }
        else if (r.ReturnDocId != null)
        {
            var doc = await _db.InventoryDocs.Include(d => d.Lines).FirstAsync(d => d.Id == r.ReturnDocId);
            if (doc.Status == DocStatus.Posted) await _inv.ReverseAsync(doc, DateTime.Today, why, viaOwner: true);
        }
        foreach (var rl in r.Lines)
        {
            var l = sale.Lines.First(x => x.Id == rl.SaleLineId);
            l.RefundedQty -= rl.Quantity; l.RefundedNet -= rl.NetAmount; l.RefundedVat -= rl.VatAmount;
        }
        sale.Status = sale.Lines.All(l => l.RefundedQty == 0) ? PosSaleStatus.Completed : sale.Lines.All(l => l.RemainingQty == 0) ? PosSaleStatus.Refunded : PosSaleStatus.PartlyRefunded;
        if (sale.MemberId != null && (r.PointsRestored != 0 || r.PointsReversed != 0))
        {
            var mem = await _db.LoyaltyMembers.FindAsync(sale.MemberId) ?? throw new BusinessException("Không tìm thấy thành viên.");
            var delta = r.PointsReversed - r.PointsRestored;
            if (mem.Points + delta < 0) throw new BusinessException("Thành viên đã dùng số điểm được hoàn từ phiếu trả hàng này, không hủy được.");
            mem.Points += delta; mem.LifetimeSpend += r.Total;
            sale.PointsReversed -= r.PointsReversed; sale.PointsRestored -= r.PointsRestored;
            _db.LoyaltyTxns.Add(new LoyaltyTxn { MemberId = mem.Id, Points = delta, SaleId = sale.Id, Note = $"Hủy phiếu trả hàng {r.Number}" });
        }
        if (r.Method == PosPayMethod.Cash && r.Shift != null) r.Shift.ExpectedCash += r.Total;
        r.Cancelled = true; r.CancelledAt = DateTime.Now; r.CancelReason = reason.Trim().Length > 300 ? reason.Trim()[..300] : reason.Trim();
        await _db.SaveChangesAsync();
        return r;
    });

    /// <summary>Kế toán xử lý tiền thừa / thiếu đã ghi chờ xử lý khi kết ca:
    /// thiếu → ghi chi phí khác (Nợ 811) hoặc bắt thu ngân bồi thường (Nợ 1388); thừa → ghi thu nhập khác (Có 711)</summary>
    public Task<PosShift> SettleDifferenceAsync(int shiftId, bool chargeCashier, string? note) => AtomicAsync(async () =>
    {
        var s = await _db.PosShifts.Include(x => x.Store).Include(x => x.Cashier).FirstOrDefaultAsync(x => x.Id == shiftId) ?? throw new BusinessException("Không tìm thấy ca.");
        if (s.DifferenceVoucherId == null || s.Difference is not { } d || d == 0) throw new BusinessException("Ca không có tiền thừa / thiếu cần xử lý.");
        if (s.DiffSettledAt != null) throw new BusinessException("Chênh lệch của ca đã được xử lý.");
        async Task<int> Acc(params string[] codes)
        {
            foreach (var c in codes) { var id = await _db.Accounts.Where(a => a.Code == c && a.IsActive && a.IsPostable).Select(a => (int?)a.Id).FirstOrDefaultAsync(); if (id != null) return id.Value; }
            throw new BusinessException($"Chưa có tài khoản {codes[0]}.");
        }
        var amount = Math.Abs(d); List<JLine> lines; string what;
        if (d < 0)
        {
            var debit = chargeCashier ? await Acc("1388", "138") : await Acc("811");
            what = chargeCashier ? $"Thu ngân {s.Cashier?.FullName} bồi thường tiền thiếu" : "Ghi chi phí khác tiền thiếu";
            lines = new() { new JLine(debit, amount, 0, null, what), new JLine(await Acc("1381"), 0, amount, null, what) };
        }
        else
        {
            if (chargeCashier) throw new BusinessException("Tiền thừa chỉ ghi vào thu nhập khác.");
            what = "Ghi thu nhập khác tiền thừa";
            lines = new() { new JLine(await Acc("3381"), amount, 0, null, what), new JLine(await Acc("711"), 0, amount, null, what) };
        }
        var je = await _acc.PostAsync(DateTime.Today, $"{what} ca {s.Number} – {s.Store?.Name}" + (string.IsNullOrWhiteSpace(note) ? "" : $" ({note.Trim()})"), JournalSource.Manual, s.Number, s.Id, lines);
        s.DiffSettleJournalId = je.Id; s.DiffSettledAt = DateTime.Now;
        var full = what + (string.IsNullOrWhiteSpace(note) ? "" : ": " + note.Trim());
        s.DiffSettleNote = full.Length > 300 ? full[..300] : full;
        await _db.SaveChangesAsync();
        return s;
    });

    /// <summary>Danh mục hàng còn tồn ở kho cửa hàng kèm giá tại quầy. Có bảng giá / khuyến mại / chính sách giá đang chạy thì lấy giá theo khách lẻ (số lượng 1),
    /// để khi mất mạng máy vẫn bán đúng giá khách lẻ</summary>
    public async Task<List<object>> CatalogAsync(RetailStore store)
    {
        var stock = await _db.StockLevels.AsNoTracking().Where(l => l.WarehouseId == store.WarehouseId).ToDictionaryAsync(l => l.ItemId, l => l.Quantity);
        var ids = stock.Where(x => x.Value > 0).Select(x => x.Key).ToList();
        var items = await _db.Items.AsNoTracking().Where(i => i.IsActive && i.Type != ItemType.Service && i.SalePrice > 0 && ids.Contains(i.Id)).OrderBy(i => i.Code).Take(1500)
            .Select(i => new { i.Id, i.Code, i.Name, i.Unit, i.Barcode, i.SalePrice, i.VatRate }).ToListAsync();
        var today = DateTime.Today;
        var priced = await _db.PriceLists.AnyAsync(l => l.IsActive && l.ValidFrom <= today && (l.ValidTo == null || l.ValidTo >= today))
            || await _db.Promotions.AnyAsync(p => p.IsActive && p.ValidFrom <= today && (p.ValidTo == null || p.ValidTo >= today))
            || await _db.PricePolicies.AnyAsync(p => p.IsActive && p.ValidFrom <= today && (p.ValidTo == null || p.ValidTo >= today));
        var walkIn = await WalkInIdAsync(false);
        var res = new List<object>();
        foreach (var i in items)
        {
            var net = i.SalePrice;
            if (priced) { var pr = await _pricing.GetAsync(i.Id, walkIn, 1, today); if (pr.Price > 0) net = pr.Price * (1 - pr.DiscountPct / 100m); }
            res.Add(new { id = i.Id, code = i.Code, name = i.Name, unit = i.Unit, barcode = i.Barcode, price = ShelfPrice(net, i.VatRate, store.PricesIncludeVat), vat = i.VatRate, stock = stock.GetValueOrDefault(i.Id) });
        }
        return res;
    }

    private static string InvoiceLineText(PosSale s, int rate) => $"Bán lẻ {s.Number} – hàng thuế {rate}%";

    // ------------------------------------------------------------------ kết ca
    /// <summary>Kết ca: hóa đơn bán tổng hợp cho khách lẻ, phiếu thu theo quỹ, hạch toán tiền thừa / thiếu so với sổ</summary>
    public Task<PosShift> CloseShiftAsync(int shiftId, decimal countedCash, string? note) => AtomicAsync(() => CloseShiftCoreAsync(shiftId, countedCash, note));

    private async Task<PosShift> CloseShiftCoreAsync(int shiftId, decimal countedCash, string? note)
    {
        var shift = await _db.PosShifts.Include(s => s.Store).FirstOrDefaultAsync(s => s.Id == shiftId) ?? throw new BusinessException("Không tìm thấy ca bán hàng.");
        if (shift.Status != ShiftStatus.Open) throw new BusinessException("Ca đã kết.");
        if (countedCash < 0) throw new BusinessException("Tiền kiểm đếm không được âm.");
        var sales = await _db.PosSales.Include(s => s.Lines).Include(s => s.Payments).Where(s => s.ShiftId == shiftId).OrderBy(s => s.Id).ToListAsync();
        var date = DateTime.Today;
        var walkIn = await WalkInIdAsync(true);
        var cashAcc = shift.Store!.CashAccountId ?? await DefaultAccountAsync(CashAccountType.Cash);
        var lines = sales.SelectMany(s => s.Lines.GroupBy(l => l.VatRate).Select(g => (Sale: s, Rate: g.Key, Net: g.Sum(x => x.NetAmount - x.RefundedNet)))).Where(x => x.Net > 0).ToList();
        if (lines.Count > 0)
        {
            var inv = new Invoice
            {
                Direction = InvoiceDirection.Sales, Number = await _invoices.NextNumberAsync(InvoiceDirection.Sales, date), Date = date, DueDate = date, PartnerId = walkIn!.Value, CreatedById = _user.Id,
                Note = $"Bán lẻ tổng hợp ca {shift.Number} – {shift.Store.Name} ({lines.Select(x => x.Sale.Id).Distinct().Count()} hóa đơn bán lẻ)"
            };
            foreach (var x in lines) inv.Lines.Add(new InvoiceLine { Description = InvoiceLineText(x.Sale, x.Rate), Unit = "Lần", Quantity = 1, UnitPrice = x.Net, VatRate = x.Rate });
            InvoiceService.Recalc(inv);
            _db.Invoices.Add(inv); await _db.SaveChangesAsync();
            await _invoices.IssueAsync(inv);
            shift.InvoiceId = inv.Id;

            var (cash, bank) = await ShiftNetAsync(shift.Id);
            foreach (var (type, amount) in new[] { (CashAccountType.Cash, cash), (CashAccountType.Bank, bank) })
            {
                if (amount <= 0) continue;
                var acc = (type == CashAccountType.Cash ? cashAcc : shift.Store.BankAccountId ?? await DefaultAccountAsync(type))
                    ?? throw new BusinessException(type == CashAccountType.Cash ? "Chưa có quỹ tiền mặt để ghi thu." : "Chưa có tài khoản ngân hàng để ghi thu tiền thẻ / chuyển khoản.");
                await _cash.CreateAsync(new CashVoucherForm
                {
                    Type = CashVoucherType.Receipt, Date = date, CashAccountId = acc, Purpose = CashPurpose.CustomerReceipt, PartnerId = walkIn, InvoiceId = inv.Id, Amount = amount,
                    Description = $"Thu bán lẻ ca {shift.Number} – {(type == CashAccountType.Cash ? "tiền mặt" : "thẻ / chuyển khoản")}", PayerPayee = "Khách lẻ"
                });
            }
        }
        shift.CountedCash = Math.Round(countedCash, 0);
        var diff = shift.CountedCash.Value - shift.ExpectedCash;
        if (diff != 0)
        {
            if (cashAcc == null) throw new BusinessException("Chưa có quỹ tiền mặt để ghi tiền thừa / thiếu.");
            var code = diff < 0 ? "1381" : "3381";
            var counter = await _db.Accounts.Where(a => a.Code == code && a.IsActive).Select(a => (int?)a.Id).FirstOrDefaultAsync()
                ?? await _db.Accounts.Where(a => a.Code == (diff < 0 ? "1388" : "3388") && a.IsActive).Select(a => (int?)a.Id).FirstOrDefaultAsync()
                ?? throw new BusinessException($"Chưa có tài khoản {code} để ghi tiền {(diff < 0 ? "thiếu" : "thừa")} khi kết ca.");
            var v = await _cash.CreateAsync(new CashVoucherForm
            {
                Type = diff < 0 ? CashVoucherType.Payment : CashVoucherType.Receipt, Date = date, CashAccountId = cashAcc, Purpose = CashPurpose.Other, CounterAccountId = counter, Amount = Math.Abs(diff),
                Description = $"Tiền {(diff < 0 ? "thiếu" : "thừa")} khi kết ca {shift.Number} – {shift.Store.Name} (chờ xử lý)", PayerPayee = _user.Name
            });
            shift.DifferenceVoucherId = v.Id;
        }
        shift.ClosedAt = DateTime.Now; shift.Status = ShiftStatus.Closed;
        shift.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim().Length > 300 ? note.Trim()[..300] : note.Trim();
        await _db.SaveChangesAsync(); return shift;
    }

    private async Task<int?> DefaultAccountAsync(CashAccountType t) =>
        await _db.CashAccounts.Where(c => c.Type == t && c.IsActive && (c.CurrencyCode == null || c.CurrencyCode == "" || c.CurrencyCode == "VND")).OrderBy(c => c.Id).Select(c => (int?)c.Id).FirstOrDefaultAsync();

    /// <summary>Đối tượng "Khách lẻ" dùng cho hóa đơn tổng hợp; tạo khi cần</summary>
    public async Task<int?> WalkInIdAsync(bool create)
    {
        var id = await _db.Partners.Where(p => p.Code == WalkInCode).Select(p => (int?)p.Id).FirstOrDefaultAsync();
        if (id != null || !create) return id;
        var p = new Partner { Code = WalkInCode, Name = "Khách lẻ (bán tại quầy)", IsCustomer = true, IsActive = true };
        _db.Partners.Add(p); await _db.SaveChangesAsync(); return p.Id;
    }

    // ------------------------------------------------------------------ điều chuyển và tồn theo cửa hàng
    public async Task<InventoryDoc> TransferAsync(int fromStoreId, int toStoreId, int itemId, decimal qty, string? note)
    {
        if (fromStoreId == toStoreId) throw new BusinessException("Chọn hai cửa hàng khác nhau.");
        if (qty <= 0) throw new BusinessException("Số lượng điều chuyển phải lớn hơn 0.");
        var from = await _db.RetailStores.FindAsync(fromStoreId) ?? throw new BusinessException("Không tìm thấy cửa hàng chuyển.");
        var to = await _db.RetailStores.FindAsync(toStoreId) ?? throw new BusinessException("Không tìm thấy cửa hàng nhận.");
        var date = DateTime.Today;
        var doc = new InventoryDoc
        {
            Type = InvDocType.Transfer, Date = date, WarehouseId = from.WarehouseId, ToWarehouseId = to.WarehouseId, Origin = DocOrigin.Manual,
            Reason = $"Điều chuyển {from.Code} → {to.Code}" + (string.IsNullOrWhiteSpace(note) ? "" : ": " + note.Trim()), Number = await _inv.NextNumberAsync(InvDocType.Transfer, date), CreatedById = _user.Id
        };
        doc.Lines.Add(new InventoryDocLine { ItemId = itemId, Quantity = qty });
        _db.InventoryDocs.Add(doc); await _db.SaveChangesAsync();
        await _inv.PostAsync(doc);
        return doc;
    }

    public async Task<(List<RetailStore> Stores, List<StoreStockRow> Rows)> StockByStoreAsync(string? q)
    {
        var stores = await _db.RetailStores.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.Code).ToListAsync();
        var whs = stores.ToDictionary(s => s.WarehouseId, s => s.Id);
        var whIds = whs.Keys.ToList();
        var levels = await _db.StockLevels.AsNoTracking().Include(l => l.Item).Where(l => whIds.Contains(l.WarehouseId) && l.Quantity != 0).ToListAsync();
        var key = (q ?? "").Trim();
        var rows = levels.Where(l => key.Length == 0 || l.Item!.Code.Contains(key, StringComparison.OrdinalIgnoreCase) || l.Item.Name.Contains(key, StringComparison.OrdinalIgnoreCase))
            .GroupBy(l => l.ItemId).Select(g => new StoreStockRow(g.First().Item!, g.GroupBy(x => whs[x.WarehouseId]).ToDictionary(x => x.Key, x => x.Sum(y => y.Quantity))))
            .OrderBy(r => r.Item.Code).ToList();
        return (stores, rows);
    }

    // ------------------------------------------------------------------ báo cáo
    public async Task<(List<StoreSalesRow> Stores, List<TopItemRow> Top, List<(DateTime Day, decimal Revenue, int Receipts)> Days)> ReportAsync(DateTime from, DateTime to, int? storeId)
    {
        var end = to.Date.AddDays(1);
        var sales = await _db.PosSales.AsNoTracking().Include(s => s.Lines).ThenInclude(l => l.Item).Where(s => s.At >= from.Date && s.At < end && (storeId == null || s.StoreId == storeId)).ToListAsync();
        var stores = await _db.RetailStores.AsNoTracking().Where(s => storeId == null || s.Id == storeId).OrderBy(s => s.Code).ToListAsync();
        static decimal Rev(PosSale s) => s.Lines.Sum(l => l.NetAmount - l.RefundedNet);
        static decimal Vat(PosSale s) => s.VatAmount - s.Lines.Sum(l => l.RefundedVat);
        static decimal Cost(PosSale s) => s.Lines.Sum(l => Math.Round(l.RemainingQty * l.UnitCost, 0));
        var kept = sales.Where(s => s.Status != PosSaleStatus.Refunded).ToList();
        var rows = stores.Select(st =>
        {
            var mine = kept.Where(s => s.StoreId == st.Id).ToList();
            return new StoreSalesRow(st, mine.Count, sales.Count(s => s.StoreId == st.Id && s.Status != PosSaleStatus.Completed), mine.Sum(Rev), mine.Sum(Vat), mine.Sum(Cost), mine.Sum(s => s.PointsDiscount));
        }).ToList();
        var top = kept.SelectMany(s => s.Lines).Where(l => l.RemainingQty > 0).GroupBy(l => l.ItemId)
            .Select(g => new TopItemRow(g.First().Item!, g.Sum(l => l.RemainingQty), g.Sum(l => l.NetAmount - l.RefundedNet), g.Sum(l => l.NetAmount - l.RefundedNet - Math.Round(l.RemainingQty * l.UnitCost, 0))))
            .OrderByDescending(r => r.Revenue).Take(10).ToList();
        var days = kept.GroupBy(s => s.At.Date).OrderBy(g => g.Key).Select(g => (g.Key, g.Sum(Rev), g.Count())).ToList();
        return (rows, top, days);
    }
}
