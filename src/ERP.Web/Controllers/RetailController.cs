using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Bán lẻ và chuỗi cửa hàng: bán tại quầy, ca thu ngân, thành viên tích điểm, tồn và điều chuyển giữa cửa hàng, báo cáo</summary>
[Authorize(Roles = AppRoles.FinanceView + "," + AppRoles.Sales + "," + AppRoles.Warehouse + "," + AppRoles.Retail)]
public class RetailController : ErpControllerBase
{
    private readonly RetailService _svc;
    public RetailController(ErpDbContext db, RetailService svc) : base(db) { _svc = svc; }
    private bool CanSell => User.InAny(AppRoles.SalesTeam + "," + AppRoles.Director + "," + AppRoles.Retail);
    private bool CanManage => User.InAny(AppRoles.FinanceView + "," + AppRoles.Retail);
    private bool CanTransfer => User.InAny(AppRoles.FinanceView + "," + AppRoles.WarehouseTeam + "," + AppRoles.Retail);

    private async Task<List<RetailStore>> StoresAsync() => await Db.RetailStores.AsNoTracking().Include(s => s.Warehouse).Where(s => s.IsActive).OrderBy(s => s.Code).ToListAsync();

    // ------------------------------------------------------------------ bán tại quầy
    public async Task<IActionResult> Pos(int? storeId)
    {
        var stores = await StoresAsync(); ViewBag.Stores = stores; ViewBag.CanSell = CanSell;
        var store = stores.FirstOrDefault(s => s.Id == storeId) ?? stores.FirstOrDefault();
        ViewBag.Store = store;
        if (store == null) return View(new List<object>());
        ViewBag.Shift = await _svc.OpenShiftOfAsync(store.Id);
        ViewBag.Recent = await Db.PosSales.AsNoTracking().Include(s => s.Member).Where(s => s.StoreId == store.Id).OrderByDescending(s => s.Id).Take(8).ToListAsync();
        return View(await _svc.CatalogAsync(store));
    }

    private static List<PosLineIn> Parse(string? cart) =>
        (cart ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split(':')).Where(p => p.Length == 2 && int.TryParse(p[0], out _) && decimal.TryParse(p[1], System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out _))
            .Select(p => new PosLineIn(int.Parse(p[0]), decimal.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture))).ToList();

    public static object QuoteJson(PosQuote q) => new
    {
        lines = q.Lines.Select(l => new { id = l.Item.Id, code = l.Item.Code, name = l.Item.Name, qty = l.Qty, price = l.UnitPrice, list = l.ListPrice, amount = l.Amount, vat = l.VatRate, promo = l.Promo }),
        member = q.Member == null ? null : new { q.Member.Id, q.Member.Name, q.Member.Phone, q.Member.Points, tier = q.Member.Tier.GetDisplayName() },
        includeVat = q.IncludeVat, q.Gross, q.PointsDiscount, q.Subtotal, q.Vat, q.Total, q.PointsEarned
    };

    /// <summary>Tính tiền giỏ hàng (giá theo bảng giá khách lẻ, giảm bằng điểm, thuế) – trả JSON cho màn hình quầy</summary>
    public async Task<IActionResult> Quote(int storeId, string? cart, string? phone, int points = 0)
    {
        try
        {
            var member = await _svc.FindMemberAsync(phone);
            if (!string.IsNullOrWhiteSpace(phone) && member == null) return Json(new { error = "Không tìm thấy thành viên có số điện thoại này." });
            return Json(QuoteJson(await _svc.QuoteAsync(storeId, Parse(cart), member?.Id, points)));
        }
        catch (BusinessException ex) { return Json(new { error = ex.Message }); }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> OpenShift(int storeId, decimal openingCash)
    {
        if (!CanSell) return Denied();
        var s = await _svc.OpenShiftAsync(storeId, openingCash); Success($"Đã mở ca {s.Number}."); return RedirectToAction(nameof(Pos), new { storeId });
    }

    /// <summary>Thanh toán từ màn hình quầy (JSON). Dùng cả khi đồng bộ hóa đơn bán lúc mất mạng; gửi lại cùng mã máy không ghi trùng</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Checkout([FromBody] PosCheckoutIn m)
    {
        if (!CanSell) return StatusCode(403, new { error = "Bạn không có quyền bán hàng tại quầy." });
        var r = await _svc.CheckoutAsync(m);
        return Json(new { id = r.Sale.Id, number = r.Sale.Number, total = r.Sale.Total, change = r.Change, duplicate = r.Duplicate, warning = r.Warning, url = Url.Action(nameof(Receipt), new { id = r.Sale.Id, change = r.Change }) });
    }

    public async Task<IActionResult> Receipt(int id, decimal change = 0)
    {
        var s = await LoadSaleAsync(id);
        if (s == null) return NotFound();
        ViewBag.Change = change; ViewBag.CanSell = CanSell;
        ViewBag.Refunds = await Db.PosRefunds.AsNoTracking().Include(r => r.Lines).Where(r => r.SaleId == id).OrderBy(r => r.Id).ToListAsync();
        ViewBag.ShiftOpen = await Db.PosShifts.AnyAsync(x => x.StoreId == s.StoreId && x.Status == ShiftStatus.Open);
        return View(s);
    }

    /// <summary>Hóa đơn bán lẻ khổ giấy 80 mm cho máy in nhiệt (trang riêng, tự mở hộp thoại in)</summary>
    public async Task<IActionResult> PrintReceipt(int id, decimal change = 0)
    {
        var s = await LoadSaleAsync(id);
        if (s == null) return NotFound();
        ViewBag.Change = change;
        return View(s);
    }

    private Task<PosSale?> LoadSaleAsync(int id) => Db.PosSales.AsNoTracking().Include(x => x.Store).Include(x => x.Shift).ThenInclude(x => x!.Cashier).Include(x => x.Member)
        .Include(x => x.Lines).ThenInclude(l => l.Item).Include(x => x.Payments).FirstOrDefaultAsync(x => x.Id == id);

    /// <summary>Trả hàng: qty[mã dòng] = số lượng trả; để trống cả hóa đơn thì trả hết</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Refund(int id, Dictionary<int, decimal>? qty, bool all, PosPayMethod method, string reason)
    {
        if (!CanSell) return Denied();
        var r = await _svc.RefundAsync(id, all ? null : qty, method, reason);
        Success($"Đã lập phiếu trả hàng {r.Number}: trả khách {r.Total.ToMoney()} đ ({r.Method.GetDisplayName()}), hàng đã nhập lại kho."); return RedirectToAction(nameof(Receipt), new { id });
    }


    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelRefund(int id, int saleId, string reason)
    {
        if (!CanSell) return Denied();
        var r = await _svc.CancelRefundAsync(id, reason); Success($"Đã hủy phiếu trả hàng {r.Number}: hàng rút lại khỏi kho, hóa đơn bán lẻ trở lại như trước."); return RedirectToAction(nameof(Receipt), new { id = saleId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SettleDifference(int id, bool chargeCashier, string? note)
    {
        if (!User.InAny(AppRoles.Accounting)) return Denied();
        var s = await _svc.SettleDifferenceAsync(id, chargeCashier, note); Success($"Đã xử lý chênh lệch tiền ca {s.Number}: {s.DiffSettleNote}."); return RedirectToAction(nameof(ShiftDetails), new { id });
    }

    /// <summary>Service worker của màn hình quầy: lưu trang quầy và tài nguyên tĩnh để mở lại được khi mất mạng</summary>
    [ResponseCache(NoStore = true)]
    public IActionResult Sw() => Content(ServiceWorker, "application/javascript; charset=utf-8");

    private const string ServiceWorker = """
        const CACHE = 'erp-pos-v1';
        self.addEventListener('install', e => self.skipWaiting());
        self.addEventListener('activate', e => e.waitUntil(self.clients.claim()));
        self.addEventListener('fetch', e => {
            const req = e.request, url = new URL(req.url);
            if (req.method !== 'GET' || url.origin !== location.origin) return;
            const page = req.mode === 'navigate' && url.pathname.toLowerCase() === '/retail/pos';
            const asset = /\.(css|js|woff2?|ttf|png|svg|ico)$/i.test(url.pathname);
            if (!page && !asset) return;
            if (page) {
                // trang quầy: lấy mới khi có mạng (và lưu lại), mất mạng thì mở bản đã lưu
                e.respondWith(fetch(req).then(res => { if (res.ok && !res.redirected) { const copy = res.clone(); caches.open(CACHE).then(c => c.put(req, copy)); } return res; })
                    .catch(() => caches.match(req).then(r => r || caches.match(req, { ignoreSearch: true }))));
                return;
            }
            // tài nguyên tĩnh: dùng bản đã lưu, đồng thời cập nhật nền
            e.respondWith(caches.match(req).then(hit => {
                const net = fetch(req).then(res => { if (res.ok) { const copy = res.clone(); caches.open(CACHE).then(c => c.put(req, copy)); } return res; }).catch(() => hit);
                return hit || net;
            }));
        });
        """;
    // ------------------------------------------------------------------ ca thu ngân
    public async Task<IActionResult> Shifts(int? storeId)
    {
        ViewBag.Stores = await StoresAsync(); ViewBag.StoreId = storeId; ViewBag.CanSell = CanSell;
        var shifts = await Db.PosShifts.AsNoTracking().Include(s => s.Store).Include(s => s.Cashier).Where(s => storeId == null || s.StoreId == storeId).OrderByDescending(s => s.Id).Take(60).ToListAsync();
        var ids = shifts.Select(s => s.Id).ToList();
        ViewBag.Totals = (await Db.PosSales.AsNoTracking().Where(s => ids.Contains(s.ShiftId) && s.Status == PosSaleStatus.Completed).GroupBy(s => s.ShiftId)
            .Select(g => new { g.Key, N = g.Count(), T = g.Sum(x => x.Total) }).ToListAsync()).ToDictionary(x => x.Key, x => (x.N, x.T));
        return View(shifts);
    }

    public async Task<IActionResult> ShiftDetails(int id)
    {
        var s = await Db.PosShifts.AsNoTracking().Include(x => x.Store).Include(x => x.Cashier).FirstOrDefaultAsync(x => x.Id == id);
        if (s == null) return NotFound();
        ViewBag.Sales = await Db.PosSales.AsNoTracking().Include(x => x.Member).Include(x => x.Payments).Include(x => x.Lines).Where(x => x.ShiftId == id).OrderBy(x => x.Id).ToListAsync();
        ViewBag.Invoice = s.InvoiceId == null ? null : await Db.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.Id == s.InvoiceId);
        ViewBag.Refunds = await Db.PosRefunds.AsNoTracking().Include(r => r.Sale).Where(r => r.ShiftId == id).OrderBy(r => r.Id).ToListAsync();
        ViewBag.CanAccount = User.InAny(AppRoles.Accounting);
        ViewBag.DiffVoucher = s.DifferenceVoucherId == null ? null : await Db.CashVouchers.AsNoTracking().FirstOrDefaultAsync(v => v.Id == s.DifferenceVoucherId);
        ViewBag.CanSell = CanSell;
        return View(s);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CloseShift(int id, decimal countedCash, string? note)
    {
        if (!CanSell) return Denied();
        var s = await _svc.CloseShiftAsync(id, countedCash, note);
        Success($"Đã kết ca {s.Number}" + (s.Difference is { } d && d != 0 ? $": {(d > 0 ? "thừa" : "thiếu")} {Math.Abs(d).ToMoney()} đ so với sổ." : "."));
        return RedirectToAction(nameof(ShiftDetails), new { id });
    }

    // ------------------------------------------------------------------ thành viên
    public async Task<IActionResult> Members(string? q, int? id)
    {
        var key = RetailService.NormalizePhone(q); var text = (q ?? "").Trim();
        ViewBag.Q = q; ViewBag.CanSell = CanSell;
        ViewBag.Edit = id == null ? new LoyaltyMember() : await Db.LoyaltyMembers.FindAsync(id) ?? new LoyaltyMember();
        ViewBag.Txns = id == null ? new List<LoyaltyTxn>() : await Db.LoyaltyTxns.AsNoTracking().Where(t => t.MemberId == id).OrderByDescending(t => t.Id).Take(30).ToListAsync();
        var list = await Db.LoyaltyMembers.AsNoTracking().Where(m => text.Length == 0 || (key.Length > 0 && m.Phone.Contains(key)) || m.Name.Contains(text)).OrderByDescending(m => m.LifetimeSpend).Take(200).ToListAsync();
        return View(list);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveMember(LoyaltyMember m)
    {
        if (!CanSell) return Denied();
        var r = await _svc.SaveMemberAsync(m); Success($"Đã lưu thành viên {r.Name}."); return RedirectToAction(nameof(Members), new { id = r.Id });
    }

    // ------------------------------------------------------------------ tồn và điều chuyển
    public async Task<IActionResult> Stock(string? q)
    {
        var (stores, rows) = await _svc.StockByStoreAsync(q);
        ViewBag.Stores = stores; ViewBag.Q = q; ViewBag.CanTransfer = CanTransfer;
        ViewBag.Items = await Db.Items.AsNoTracking().Where(i => i.IsActive && i.Type != ItemType.Service).OrderBy(i => i.Code).Select(i => new { i.Id, i.Code, i.Name }).ToListAsync();
        return View(rows);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Transfer(int fromStoreId, int toStoreId, int itemId, decimal qty, string? note)
    {
        if (!CanTransfer) return Denied();
        var d = await _svc.TransferAsync(fromStoreId, toStoreId, itemId, qty, note); Success($"Đã điều chuyển, phiếu {d.Number}."); return RedirectToAction(nameof(Stock));
    }

    // ------------------------------------------------------------------ cửa hàng
    public async Task<IActionResult> Stores(int? id)
    {
        ViewBag.CanManage = CanManage;
        ViewBag.Edit = id == null ? new RetailStore() : await Db.RetailStores.FindAsync(id) ?? new RetailStore();
        ViewBag.Whs = await WarehousesAsync();
        var cash = await Db.CashAccounts.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.Code).ToListAsync();
        ViewBag.CashAccs = new SelectList(cash.Where(c => c.Type == CashAccountType.Cash), "Id", "Name");
        ViewBag.BankAccs = new SelectList(cash.Where(c => c.Type == CashAccountType.Bank), "Id", "Name");
        return View(await Db.RetailStores.AsNoTracking().Include(s => s.Warehouse).Include(s => s.CashAccount).Include(s => s.BankAccount).OrderBy(s => s.Code).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveStore(RetailStore m)
    {
        if (!CanManage) return Denied();
        var s = await _svc.SaveStoreAsync(m); Success($"Đã lưu cửa hàng {s.Code}."); return RedirectToAction(nameof(Stores));
    }

    // ------------------------------------------------------------------ báo cáo
    public async Task<IActionResult> Reports(DateTime? from, DateTime? to, int? storeId)
    {
        var f = from ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); var t = to ?? DateTime.Today;
        var (stores, top, days) = await _svc.ReportAsync(f, t, storeId);
        ViewBag.From = f; ViewBag.To = t; ViewBag.StoreId = storeId; ViewBag.Stores = await StoresAsync(); ViewBag.Top = top; ViewBag.Days = days;
        return View(stores);
    }
}
