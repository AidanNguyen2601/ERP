using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using ERP.Web.Services.Reporting;

namespace ERP.Web.Controllers;

/// <summary>Kế toán phải thu: quản lý giao dịch, tăng / giảm công nợ, khách hàng trả trước và cấn trừ, các báo cáo công nợ phải thu</summary>
[Authorize(Roles = AppRoles.FinanceView)]
public class ReceivablesController : ErpControllerBase
{
    private readonly ReceivableService _svc; private readonly AccountingService _acc; private readonly ReportService _rpt;
    public ReceivablesController(ErpDbContext db, ReceivableService svc, AccountingService acc, ReportService rpt) : base(db) { _svc = svc; _acc = acc; _rpt = rpt; }

    private string Company => HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<ErpSettings>>().Value.CompanyName;
    private FileContentResult Excel(string name, string title, IEnumerable<string> sub, List<ReportExport.Col> cols, IEnumerable<object?[]> rows, object?[]? totals) =>
        File(ReportExport.Xlsx(name, title, sub, cols, rows, totals), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{name}_{DateTime.Now:yyyyMMdd}.xlsx");
    private async Task<List<SelectListItem>> CustomerItemsAsync(int? selected = null) =>
        (await Db.Partners.Where(p => p.IsCustomer && p.IsActive || p.Id == selected).OrderBy(p => p.Code).Select(p => new { p.Id, p.Code, p.Name }).ToListAsync()).Select(p => new SelectListItem($"{p.Code} – {p.Name}", p.Id.ToString(), p.Id == selected)).ToList();

    // ------------------------------------------------------------------ Quản lý giao dịch
    public record TxRow(DateTime Date, string Number, string Type, string? Url, string Customer, string Description, decimal Debit, decimal Credit);

    private static string TypeOf(JournalEntry e, HashSet<string> creditNotes, HashSet<string> advances) => e.Source switch
    {
        JournalSource.SalesInvoice => creditNotes.Contains(e.SourceRef ?? "") ? "Điều chỉnh giảm / hàng bán trả lại" : "Hóa đơn bán hàng",
        JournalSource.Cash => advances.Contains(e.SourceRef ?? "") ? "Khách hàng trả trước" : "Thu tiền khách hàng",
        JournalSource.Offset => "Cấn trừ / bù trừ công nợ",
        JournalSource.Receivable => "Tăng / giảm công nợ",
        JournalSource.Opening => "Số dư đầu kỳ",
        JournalSource.Fx => "Đánh giá lại tỷ giá",
        JournalSource.Manual => "Chứng từ kế toán",
        _ => e.Source.GetDisplayName()
    };

    public static readonly (string Key, string Label)[] TxTypes =
    {
        ("invoice", "Hóa đơn bán hàng"), ("receipt", "Thu tiền khách hàng"), ("advance", "Khách hàng trả trước"), ("adjust", "Tăng / giảm công nợ"), ("credit", "Điều chỉnh giảm / hàng bán trả lại"),
        ("offset", "Cấn trừ / bù trừ công nợ"), ("other", "Khác (số dư đầu kỳ, đánh giá tỷ giá, chứng từ kế toán)")
    };

    public async Task<IActionResult> Transactions(int? partnerId, string? type, DateTime? from, DateTime? to, string? q)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? t.AddMonths(-1)).Date;
        var lines = _acc.PostedLines().Include(l => l.JournalEntry).Include(l => l.Partner).Where(l => l.Account!.Code.StartsWith("131") && l.JournalEntry!.Date >= f && l.JournalEntry.Date <= t);
        if (partnerId != null) lines = lines.Where(l => l.PartnerId == partnerId);
        var list = await lines.OrderByDescending(l => l.JournalEntry!.Date).ThenByDescending(l => l.JournalEntryId).Take(1500).ToListAsync();
        var refs = list.Select(l => l.JournalEntry!.SourceRef ?? "").Where(x => x != "").Distinct().ToList();
        var creditNotes = (await Db.SalesCreditNotes.Where(n => refs.Contains(n.Number)).Select(n => new { n.Number, n.Id }).ToListAsync()).ToDictionary(n => n.Number, n => n.Id);
        var vouchers = (await Db.CashVouchers.Include(v => v.Allocations).Where(v => refs.Contains(v.Number)).ToListAsync()).ToDictionary(v => v.Number);
        var invoices = (await Db.Invoices.Where(i => refs.Contains(i.Number)).Select(i => new { i.Number, i.Id }).ToListAsync()).ToDictionary(i => i.Number, i => i.Id);
        var offsets = (await Db.DebtOffsets.Where(o => refs.Contains(o.Number)).Select(o => new { o.Number, o.Id }).ToListAsync()).ToDictionary(o => o.Number, o => o.Id);
        var adjustments = (await Db.ReceivableAdjustments.Where(a => refs.Contains(a.Number)).Select(a => new { a.Number, a.Id }).ToListAsync()).ToDictionary(a => a.Number, a => a.Id);
        var advances = vouchers.Values.Where(v => v.Purpose == CashPurpose.CustomerReceipt && (v.IsForeign ? v.FcAmount > v.Allocations.Sum(a => a.FcAmount) : v.Amount > v.Allocations.Sum(a => a.Amount))).Select(v => v.Number).ToHashSet();
        var cn = creditNotes.Keys.ToHashSet();
        string Key(string label) => label switch { "Hóa đơn bán hàng" => "invoice", "Thu tiền khách hàng" => "receipt", "Khách hàng trả trước" => "advance", "Tăng / giảm công nợ" => "adjust", "Điều chỉnh giảm / hàng bán trả lại" => "credit", "Cấn trừ / bù trừ công nợ" => "offset", _ => "other" };
        string? UrlOf(JournalEntry e)
        {
            var r = e.SourceRef ?? "";
            return e.Source switch
            {
                JournalSource.SalesInvoice => creditNotes.TryGetValue(r, out var n) ? $"/SalesCreditNotes/Details/{n}" : invoices.TryGetValue(r, out var i) ? $"/Invoices/Details/{i}" : null,
                JournalSource.Cash => vouchers.TryGetValue(r, out var v) ? $"/Cash/Details/{v.Id}" : null,
                JournalSource.Receivable => adjustments.TryGetValue(r, out var a) ? $"/Receivables/Adjustments?number={r}" : null,
                _ => $"/Journals/Details/{e.Id}"
            };
        }
        var rows = list.Select(l =>
        {
            var e = l.JournalEntry!; var label = TypeOf(e, cn, advances);
            return (Row: new TxRow(e.Date, e.SourceRef ?? e.Number, label, UrlOf(e), l.Partner?.Name ?? "", l.Description ?? e.Description, l.Debit, l.Credit), Key: Key(label));
        }).Where(x => string.IsNullOrEmpty(type) || x.Key == type).Where(x => string.IsNullOrWhiteSpace(q) || x.Row.Number.Contains(q, StringComparison.OrdinalIgnoreCase) || x.Row.Description.Contains(q, StringComparison.OrdinalIgnoreCase) || x.Row.Customer.Contains(q, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Row).ToList();
        ViewBag.From = f; ViewBag.To = t; ViewBag.PartnerId = partnerId; ViewBag.Type = type; ViewBag.Q = q; ViewBag.Customers = await CustomerItemsAsync(partnerId);
        ViewBag.Truncated = list.Count >= 1500;
        return View(rows);
    }

    // ------------------------------------------------------------------ Tăng / giảm công nợ
    public async Task<IActionResult> Adjustments(DateTime? from, DateTime? to, int? partnerId, string? number)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? t.AddMonths(-3)).Date;
        var q = Db.ReceivableAdjustments.AsNoTracking().Include(a => a.Partner).Include(a => a.CounterAccount).Include(a => a.Invoice).Where(a => a.Date >= f && a.Date <= t);
        if (partnerId != null) q = q.Where(a => a.PartnerId == partnerId);
        if (!string.IsNullOrWhiteSpace(number)) q = q.Where(a => a.Number == number);
        ViewBag.From = f; ViewBag.To = t; ViewBag.PartnerId = partnerId; ViewBag.Customers = await CustomerItemsAsync(partnerId); ViewBag.CanEdit = User.CanAccounting();
        return View(await q.OrderByDescending(a => a.Date).ThenByDescending(a => a.Id).Take(300).ToListAsync());
    }

    [Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> AdjustCreate(int? partnerId, AdjustmentKind? kind, int? invoiceId)
    {
        var f = new AdjustmentForm { PartnerId = partnerId, Kind = kind ?? AdjustmentKind.Decrease, InvoiceId = invoiceId };
        if (invoiceId != null) { var inv = await Db.Invoices.FindAsync(invoiceId); if (inv != null) f.PartnerId = inv.PartnerId; }
        await LoadFormAsync(f);
        return View(f);
    }

    private async Task LoadFormAsync(AdjustmentForm f)
    {
        ViewBag.Customers = await CustomerItemsAsync(f.PartnerId);
        ViewBag.Accounts = (await Db.Accounts.Where(a => a.IsPostable && a.IsActive && !a.Code.StartsWith("131") && !a.Code.StartsWith("111") && !a.Code.StartsWith("112")).OrderBy(a => a.Code).Select(a => new { a.Id, a.Code, a.Name }).ToListAsync())
            .Select(a => new SelectListItem($"{a.Code} – {a.Name}", a.Id.ToString(), a.Id == f.CounterAccountId)).ToList();
        ViewBag.Invoices = (await Db.Invoices.Include(i => i.Partner).Where(i => i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.PaidAmount < i.Total).OrderBy(i => i.Partner!.Code).ThenBy(i => i.Date).Take(500).ToListAsync())
            .Select(i => (i.Id, i.PartnerId, Label: i.IsForeign ? $"{i.Series} {i.InvoiceNo ?? i.Number} – còn nợ {i.FcOutstanding:N2} {i.CurrencyCode} ({i.Outstanding.ToMoney()} VND)" : $"{i.Series} {i.InvoiceNo ?? i.Number} – còn nợ {(i.Total - i.PaidAmount).ToMoney()}",
                Outstanding: i.IsForeign ? i.FcOutstanding : i.Total - i.PaidAmount, Currency: i.CurrencyCode)).ToList();
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> AdjustSave(AdjustmentForm f)
    {
        if (!ModelState.IsValid) { await LoadFormAsync(f); return View(nameof(AdjustCreate), f); }
        try { var adj = await _svc.AdjustAsync(f); Success($"Đã ghi sổ {adj.Number}: {adj.Kind.GetDisplayName().ToLowerInvariant()} {(adj.IsForeign ? $"{adj.FcAmount:N2} {adj.CurrencyCode} (= {adj.Amount.ToMoney()} đ)" : adj.Amount.ToMoney() + " đ")}."); return RedirectToAction(nameof(Adjustments)); }
        catch (BusinessException ex) { ModelState.AddModelError("", ex.Message); await LoadFormAsync(f); return View(nameof(AdjustCreate), f); }
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> AdjustCancel(int id, string reason)
    {
        var adj = await Db.ReceivableAdjustments.FindAsync(id); if (adj == null) return NotFound();
        await _svc.CancelAsync(adj, reason);
        Success($"Đã hủy {adj.Number} và đảo bút toán.");
        return RedirectToAction(nameof(Adjustments));
    }

    // ------------------------------------------------------------------ Khách hàng trả trước và cấn trừ
    public async Task<IActionResult> Advances(int? partnerId)
    {
        ViewBag.PartnerId = partnerId; ViewBag.Customers = await CustomerItemsAsync(partnerId); ViewBag.CanEdit = User.CanAccounting();
        // số dư Có của TK 131 theo khách hàng (trả trước + thu thừa)
        var bal = await _acc.PartnerBalancesAsync("131");
        var names = await Db.Partners.IgnoreQueryFilters().Where(p => bal.Keys.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Code + " – " + p.Name);
        ViewBag.CreditBalances = bal.Where(b => b.Value < 0 && (partnerId == null || b.Key == partnerId)).OrderBy(b => b.Value).Select(b => (Name: names.GetValueOrDefault(b.Key) ?? "?", PartnerId: b.Key, Amount: -b.Value)).ToList();
        ViewBag.Deposits = await _svc.DepositsAsync(partnerId);
        return View(await _svc.UnappliedAsync(partnerId));
    }

    [Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> Apply(int id)
    {
        var v = await Db.CashVouchers.Include(x => x.Partner).Include(x => x.Allocations).FirstOrDefaultAsync(x => x.Id == id);
        if (v == null || v.PartnerId == null) return NotFound();
        ViewBag.Voucher = v; ViewBag.Avail = v.IsForeign ? v.FcAmount - v.Allocations.Sum(a => a.FcAmount) : v.Amount - v.Allocations.Sum(a => a.Amount);
        if (v.SalesOrderId != null) ViewBag.Order = await Db.SalesOrders.FindAsync(v.SalesOrderId);
        var invs = await Db.Invoices.Where(i => i.PartnerId == v.PartnerId && i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.PaidAmount < i.Total && i.CurrencyCode == v.CurrencyCode).ToListAsync();
        // hóa đơn của chính đơn bán đã đặt cọc xếp trước, sau đó theo hạn thanh toán
        return View(invs.OrderByDescending(i => v.SalesOrderId != null && i.SalesOrderId == v.SalesOrderId).ThenBy(i => i.DueDate).ThenBy(i => i.Id).ToList());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> ApplySave(int id, Dictionary<int, decimal?> amounts)
    {
        try
        {
            var total = await _svc.ApplyAsync(id, amounts.Where(a => a.Value > 0).ToDictionary(a => a.Key, a => a.Value!.Value));
            var cur = (await Db.CashVouchers.AsNoTracking().Where(x => x.Id == id).Select(x => x.CurrencyCode).FirstOrDefaultAsync()) ?? "VND";
            Success($"Đã cấn trừ {(cur == "VND" ? total.ToMoney() + " đ" : $"{total:N2} {cur}")} tiền khách hàng trả trước vào hóa đơn.");
            return RedirectToAction(nameof(Advances));
        }
        catch (BusinessException ex) { Error(ex.Message); return RedirectToAction(nameof(Apply), new { id }); }
    }

    // ------------------------------------------------------------------ Sổ chi tiết công nợ phải thu khách hàng (chọn khách hàng)
    public async Task<IActionResult> Ledger(int? partnerId, DateTime? from, DateTime? to)
    {
        if (partnerId != null) return RedirectToAction("Statement", "Debts", new { id = partnerId, kind = "ar", from = from?.ToString("yyyy-MM-dd"), to = to?.ToString("yyyy-MM-dd") });
        var t = (to ?? DateTime.Today).Date; var f = (from ?? t.AddMonths(-6)).Date;
        ViewBag.From = f; ViewBag.To = t; ViewBag.Customers = await CustomerItemsAsync();
        var bal = await _acc.PartnerBalancesAsync("131");
        var names = await Db.Partners.IgnoreQueryFilters().Where(p => bal.Keys.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p);
        return View(bal.Where(b => b.Value != 0).OrderByDescending(b => b.Value).Select(b => (Partner: names[b.Key], Balance: b.Value)).ToList());
    }

    // ------------------------------------------------------------------ Báo cáo tổng hợp công nợ phải thu
    public record SummaryRow(string Code, string Name, decimal Opening, decimal Debit, decimal Credit)
    {
        public decimal Closing => Opening + Debit - Credit;
    }

    private async Task<List<SummaryRow>> SummaryRowsAsync(DateTime f, DateTime t, string? prefix = null)
    {
        var q = _acc.PostedLines().Where(l => l.Account!.Code.StartsWith(prefix ?? "131") && l.PartnerId != null && l.JournalEntry!.Date <= t);
        var agg = await q.GroupBy(l => l.PartnerId!.Value).Select(g => new { Id = g.Key, Open = g.Where(x => x.JournalEntry!.Date < f).Sum(x => x.Debit - x.Credit), Dr = g.Where(x => x.JournalEntry!.Date >= f).Sum(x => x.Debit), Cr = g.Where(x => x.JournalEntry!.Date >= f).Sum(x => x.Credit) }).ToListAsync();
        var names = await Db.Partners.IgnoreQueryFilters().Where(p => agg.Select(a => a.Id).Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p);
        return agg.Where(a => a.Open != 0 || a.Dr != 0 || a.Cr != 0).Select(a => new SummaryRow(names[a.Id].Code, names[a.Id].Name, a.Open, a.Dr, a.Cr)).OrderBy(r => r.Code).ToList();
    }

    public async Task<IActionResult> Summary(DateTime? from, DateTime? to, bool export = false)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? new DateTime(t.Year, t.Month, 1)).Date;
        var rows = await SummaryRowsAsync(f, t);
        if (export)
            return Excel("Tong_hop_cong_no_phai_thu", "BÁO CÁO TỔNG HỢP CÔNG NỢ PHẢI THU", new[] { Company, $"Từ ngày {f:dd/MM/yyyy} đến ngày {t:dd/MM/yyyy}" },
                new List<ReportExport.Col> { new("Mã khách hàng", FieldKind.Text), new("Tên khách hàng", FieldKind.Text), new("Dư đầu kỳ", FieldKind.Money), new("Phát sinh Nợ", FieldKind.Money), new("Phát sinh Có", FieldKind.Money), new("Dư cuối kỳ", FieldKind.Money) },
                rows.Select(r => new object?[] { r.Code, r.Name, r.Opening, r.Debit, r.Credit, r.Closing }), new object?[] { "Tổng cộng", null, rows.Sum(r => r.Opening), rows.Sum(r => r.Debit), rows.Sum(r => r.Credit), rows.Sum(r => r.Closing) });
        ViewBag.From = f; ViewBag.To = t;
        return View(rows);
    }

    // ------------------------------------------------------------------ Sổ chi tiết công nợ khách hàng nhóm theo tài khoản
    public record AccountGroup(string Code, string Name, List<SummaryRow> Rows);

    public async Task<IActionResult> ByAccount(DateTime? from, DateTime? to, bool export = false)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? new DateTime(t.Year, t.Month, 1)).Date;
        var accounts = await Db.Accounts.AsNoTracking().Where(a => a.Code.StartsWith("131") && a.IsPostable).OrderBy(a => a.Code).ToListAsync();
        var groups = new List<AccountGroup>();
        foreach (var a in accounts)
        {
            var lines = await _acc.PostedLines().Where(l => l.AccountId == a.Id && l.PartnerId != null && l.JournalEntry!.Date <= t).GroupBy(l => l.PartnerId!.Value)
                .Select(g => new { Id = g.Key, Open = g.Where(x => x.JournalEntry!.Date < f).Sum(x => x.Debit - x.Credit), Dr = g.Where(x => x.JournalEntry!.Date >= f).Sum(x => x.Debit), Cr = g.Where(x => x.JournalEntry!.Date >= f).Sum(x => x.Credit) }).ToListAsync();
            var names = await Db.Partners.IgnoreQueryFilters().Where(p => lines.Select(x => x.Id).Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p);
            var rows = lines.Where(x => x.Open != 0 || x.Dr != 0 || x.Cr != 0).Select(x => new SummaryRow(names[x.Id].Code, names[x.Id].Name, x.Open, x.Dr, x.Cr)).OrderBy(r => r.Code).ToList();
            if (rows.Count > 0) groups.Add(new AccountGroup(a.Code, a.Name, rows));
        }
        if (export)
        {
            var data = groups.SelectMany(g => g.Rows.Select(r => new object?[] { g.Code, g.Name, r.Code, r.Name, r.Opening, r.Debit, r.Credit, r.Closing })).ToList();
            return Excel("Cong_no_phai_thu_theo_tai_khoan", "SỔ CHI TIẾT CÔNG NỢ KHÁCH HÀNG NHÓM THEO TÀI KHOẢN", new[] { Company, $"Từ ngày {f:dd/MM/yyyy} đến ngày {t:dd/MM/yyyy}" },
                new List<ReportExport.Col> { new("Tài khoản", FieldKind.Text), new("Tên tài khoản", FieldKind.Text), new("Mã khách hàng", FieldKind.Text), new("Tên khách hàng", FieldKind.Text), new("Dư đầu kỳ", FieldKind.Money), new("Phát sinh Nợ", FieldKind.Money), new("Phát sinh Có", FieldKind.Money), new("Dư cuối kỳ", FieldKind.Money) },
                data, null);
        }
        ViewBag.From = f; ViewBag.To = t;
        return View(groups);
    }

    // ------------------------------------------------------------------ Sổ chi tiết công nợ theo tuổi nợ (từng hóa đơn)
    public record AgingRow(Invoice Invoice, decimal Outstanding, int DaysOverdue)
    {
        public int Bucket => DaysOverdue <= 0 ? 0 : DaysOverdue <= 30 ? 1 : DaysOverdue <= 60 ? 2 : DaysOverdue <= 90 ? 3 : 4;
    }

    public async Task<IActionResult> AgingDetail(DateTime? at, int? partnerId, bool export = false)
    {
        var d = (at ?? DateTime.Today).Date;
        var q = Db.Invoices.AsNoTracking().Include(i => i.Partner).Where(i => i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.PaidAmount < i.Total && i.Date <= d);
        if (partnerId != null) q = q.Where(i => i.PartnerId == partnerId);
        var rows = (await q.OrderBy(i => i.Partner!.Code).ThenBy(i => i.DueDate).ToListAsync()).Select(i => new AgingRow(i, i.Total - i.PaidAmount, (d - i.DueDate.Date).Days)).ToList();
        if (export)
            return Excel("Cong_no_theo_tuoi_no", "SỔ CHI TIẾT CÔNG NỢ PHẢI THU THEO TUỔI NỢ", new[] { Company, $"Tại ngày {d:dd/MM/yyyy}" },
                new List<ReportExport.Col> { new("Mã KH", FieldKind.Text), new("Khách hàng", FieldKind.Text), new("Ký hiệu", FieldKind.Text), new("Số HĐ", FieldKind.Text), new("Ngày HĐ", FieldKind.Date), new("Hạn thanh toán", FieldKind.Date), new("Còn nợ", FieldKind.Money), new("Số ngày quá hạn", FieldKind.Number), new("Nhóm tuổi nợ", FieldKind.Text) },
                rows.Select(r => new object?[] { r.Invoice.Partner?.Code, r.Invoice.Partner?.Name, r.Invoice.Series, r.Invoice.InvoiceNo ?? r.Invoice.Number, r.Invoice.Date, r.Invoice.DueDate, r.Outstanding, Math.Max(0, r.DaysOverdue), new[] { "Chưa đến hạn", "1–30 ngày", "31–60 ngày", "61–90 ngày", "> 90 ngày" }[r.Bucket] }), null);
        ViewBag.At = d; ViewBag.PartnerId = partnerId; ViewBag.Customers = await CustomerItemsAsync(partnerId);
        return View(rows);
    }

    // ------------------------------------------------------------------ Bảng kê hóa đơn, chứng từ hàng hóa, dịch vụ bán ra (Mẫu 01-1/GTGT)
    public record SalesListRow(Invoice Invoice, int Rate, decimal Amount, decimal Vat, string Goods);

    public async Task<IActionResult> SalesInvoiceList(DateTime? from, DateTime? to, bool export = false)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? new DateTime(t.Year, t.Month, 1)).Date;
        var invs = await Db.Invoices.AsNoTracking().Include(i => i.Partner).Include(i => i.Lines)
            .Where(i => i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.Date >= f && i.Date <= t && i.Series != "DK" && i.Series != AssetService.AssetInvoiceSeries)
            .OrderBy(i => i.Date).ThenBy(i => i.InvoiceNo).ToListAsync();
        var rows = new List<SalesListRow>();
        foreach (var i in invs)
            foreach (var g in i.Lines.GroupBy(l => l.VatRate).OrderBy(g => g.Key))
            {
                var amount = g.Sum(l => l.Amount); var vat = Math.Round(amount * g.Key / 100m, 0);
                var goods = string.Join("; ", g.Select(l => l.Description).Distinct().Take(2)) + (g.Select(l => l.Description).Distinct().Count() > 2 ? "…" : "");
                rows.Add(new SalesListRow(i, g.Key, amount, vat, goods));
            }
        if (export)
            return Excel("Bang_ke_ban_ra", "BẢNG KÊ HÓA ĐƠN, CHỨNG TỪ HÀNG HÓA, DỊCH VỤ BÁN RA (Mẫu 01-1/GTGT)", new[] { Company, $"Từ ngày {f:dd/MM/yyyy} đến ngày {t:dd/MM/yyyy}" },
                new List<ReportExport.Col> { new("STT", FieldKind.Number), new("Ký hiệu hóa đơn", FieldKind.Text), new("Số hóa đơn", FieldKind.Text), new("Ngày", FieldKind.Date), new("Tên người mua", FieldKind.Text), new("Mã số thuế", FieldKind.Text), new("Mặt hàng", FieldKind.Text), new("Doanh số chưa thuế", FieldKind.Money), new("Thuế suất (%)", FieldKind.Number), new("Thuế GTGT", FieldKind.Money) },
                rows.Select((r, n) => new object?[] { n + 1, r.Invoice.Series, r.Invoice.InvoiceNo ?? r.Invoice.Number, r.Invoice.Date, r.Invoice.Partner?.Name, r.Invoice.Partner?.TaxCode, r.Goods, r.Amount, r.Rate, r.Vat }),
                new object?[] { "Tổng cộng", null, null, null, null, null, null, rows.Sum(r => r.Amount), null, rows.Sum(r => r.Vat) });
        ViewBag.From = f; ViewBag.To = t;
        return View(rows);
    }
}
