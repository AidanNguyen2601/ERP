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

/// <summary>Quản lý dòng tiền: hợp đồng tín dụng, hồ sơ vay / tiền gửi có kỳ hạn và giao dịch, dự báo và kiểm soát dòng tiền</summary>
[Authorize(Roles = AppRoles.FinanceView)]
public class TreasuryController : ErpControllerBase
{
    private readonly TreasuryService _svc;
    public TreasuryController(ErpDbContext db, TreasuryService svc) : base(db) => _svc = svc;

    private string Company => HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<ErpSettings>>().Value.CompanyName;
    private const string Nav = "_CashNav";

    private IActionResult Show(ReportTable t, bool export)
    {
        t.Nav = Nav;
        if (!export) return View("~/Views/AssetReports/Table.cshtml", t);
        var sub = new List<string> { Company }; sub.AddRange(t.Sub);
        return File(ReportExport.Xlsx(t.ExportName, t.Title, sub, t.Cols.Select(c => new ReportExport.Col(c.Header, c.Kind)).ToList(), t.Rows, t.Totals),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{t.ExportName}_{DateTime.Now:yyyyMMdd}.xlsx");
    }

    private static List<(string, string)> KindOptions => new() { ("Loan", "Khoản vay"), ("Deposit", "Tiền gửi có kỳ hạn") };
    private async Task<SelectList> BankAccountsAsync(int? selected = null) =>
        new(await Db.CashAccounts.Where(c => c.IsActive && c.CurrencyCode == "VND").OrderBy(c => c.Type == CashAccountType.Cash).ThenBy(c => c.Code).Select(c => new { c.Id, Name = c.Code + " – " + c.Name }).ToListAsync(), "Id", "Name", selected);

    // ------------------------------------------------------------------ Hợp đồng tín dụng
    public async Task<IActionResult> Contracts(int? id)
    {
        var list = await Db.CreditContracts.OrderByDescending(c => c.SignDate).ToListAsync();
        var used = new Dictionary<int, decimal>(); foreach (var c in list) used[c.Id] = await _svc.ContractUsedAsync(c.Id);
        ViewBag.Used = used; ViewBag.CanEdit = User.CanAccounting();
        ViewBag.Form = id != null ? await Db.CreditContracts.FindAsync(id) ?? new CreditContract() : new CreditContract();
        return View(list);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> ContractSave(CreditContract m)
    {
        if (m.ExpiryDate.Date <= m.SignDate.Date) { Error("Ngày hết hạn phải sau ngày ký."); return RedirectToAction(nameof(Contracts), new { id = m.Id == 0 ? (int?)null : m.Id }); }
        if (await Db.CreditContracts.AnyAsync(c => c.Number == m.Number && c.Id != m.Id)) { Error($"Số hợp đồng {m.Number} đã tồn tại."); return RedirectToAction(nameof(Contracts)); }
        if (!ModelState.IsValid) { Error(string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage))); return RedirectToAction(nameof(Contracts)); }
        if (m.Id == 0) Db.CreditContracts.Add(m);
        else
        {
            var c = await Db.CreditContracts.FindAsync(m.Id); if (c == null) return NotFound();
            var used = await _svc.ContractUsedAsync(c.Id);
            if (m.LimitAmount < used) { Error($"Hạn mức mới thấp hơn dư nợ đang vay ({used.ToMoney()})."); return RedirectToAction(nameof(Contracts), new { id = m.Id }); }
            c.Number = m.Number; c.BankName = m.BankName; c.SignDate = m.SignDate; c.ExpiryDate = m.ExpiryDate; c.LimitAmount = m.LimitAmount; c.InterestRate = m.InterestRate; c.Purpose = m.Purpose; c.Collateral = m.Collateral; c.Status = m.Status; c.Note = m.Note;
        }
        await Db.SaveChangesAsync(); Success($"Đã lưu hợp đồng tín dụng {m.Number}.");
        return RedirectToAction(nameof(Contracts));
    }

    // ------------------------------------------------------------------ Hồ sơ vay / tiền gửi
    public async Task<IActionResult> Files(FinanceKind? kind, FinanceStatus? status)
    {
        var q = Db.FinanceFiles.Include(f => f.CreditContract).AsQueryable();
        if (kind != null) q = q.Where(f => f.Kind == kind);
        if (status != null) q = q.Where(f => f.Status == status);
        ViewBag.Kind = kind; ViewBag.Status = status; ViewBag.CanEdit = User.CanAccounting();
        return View(await q.OrderByDescending(f => f.StartDate).ThenByDescending(f => f.Id).ToListAsync());
    }

    [Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> FileCreate(FinanceKind kind = FinanceKind.Loan, int? contractId = null)
    {
        var f = new FinanceFile { Kind = kind, CreditContractId = contractId };
        if (contractId != null && await Db.CreditContracts.FindAsync(contractId) is { } c) { f.BankName = c.BankName; f.InterestRate = c.InterestRate; }
        await FormBagAsync(f); return View(f);
    }

    private async Task FormBagAsync(FinanceFile f)
    {
        ViewBag.Contracts = new SelectList(await Db.CreditContracts.Where(c => c.Status == CreditContractStatus.Active || c.Id == f.CreditContractId).OrderBy(c => c.Number).Select(c => new { c.Id, Name = c.Number + " – " + c.BankName }).ToListAsync(), "Id", "Name", f.CreditContractId);
        ViewBag.CashAccounts = await BankAccountsAsync(f.CashAccountId);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> FileSave(FinanceFile f)
    {
        ModelState.Remove(nameof(f.Number));
        if (!ModelState.IsValid) { await FormBagAsync(f); return View(nameof(FileCreate), f); }
        try { await _svc.CreateFileAsync(f); Success($"Đã lập hồ sơ {f.Number}."); return RedirectToAction(nameof(FileDetails), new { id = f.Id }); }
        catch (BusinessException ex) { ModelState.AddModelError("", ex.Message); await FormBagAsync(f); return View(nameof(FileCreate), f); }
    }

    public async Task<IActionResult> FileDetails(int id)
    {
        var f = await Db.FinanceFiles.Include(x => x.CreditContract).Include(x => x.CashAccount).FirstOrDefaultAsync(x => x.Id == id); if (f == null) return NotFound();
        ViewBag.Txs = await Db.FinanceTransactions.Include(t => t.CashAccount).Where(t => t.FinanceFileId == id).OrderBy(t => t.Date).ThenBy(t => t.Id).ToListAsync();
        var from = await _svc.InterestFromAsync(f);
        ViewBag.InterestFrom = from; ViewBag.AccruedInterest = TreasuryService.EstimatedInterest(f, from, DateTime.Today); ViewBag.MaturityInterest = TreasuryService.EstimatedInterest(f, from, f.MaturityDate);
        ViewBag.CashAccounts = await BankAccountsAsync(f.CashAccountId); ViewBag.CanEdit = User.CanAccounting();
        return View(f);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> Disburse(int id, DateTime date, int cashAccountId, decimal amount, string? note, string? returnUrl)
    {
        try { var t = await _svc.DisburseAsync(id, date, cashAccountId, amount, note); Success($"Đã ghi sổ {t.Number}: {t.Principal.ToMoney()} đ."); }
        catch (BusinessException ex) { Error(ex.Message); }
        return Back(returnUrl, id);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> Pay(int id, DateTime date, int cashAccountId, decimal principal, decimal interest, string? note, string? returnUrl)
    {
        try { var t = await _svc.PayAsync(id, date, cashAccountId, principal, interest, note); Success($"Đã ghi sổ {t.Number}: gốc {t.Principal.ToMoney()}, lãi {t.Interest.ToMoney()} đ."); }
        catch (BusinessException ex) { Error(ex.Message); }
        return Back(returnUrl, id);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> CancelTx(int txId, string reason, string? returnUrl)
    {
        var fileId = await Db.FinanceTransactions.Where(t => t.Id == txId).Select(t => t.FinanceFileId).FirstOrDefaultAsync();
        try { await _svc.CancelAsync(txId, reason); Success("Đã hủy giao dịch và đảo bút toán."); }
        catch (BusinessException ex) { Error(ex.Message); }
        return Back(returnUrl, fileId);
    }

    private IActionResult Back(string? returnUrl, int fileId) => !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? Redirect(returnUrl) : RedirectToAction(nameof(FileDetails), new { id = fileId });

    // ------------------------------------------------------------------ Giao dịch / thanh toán vay – tiền gửi
    public Task<IActionResult> Transactions(DateTime? from, DateTime? to, FinanceKind? kind) => TxListAsync(FinanceTxType.Disbursement, from, to, kind);
    public Task<IActionResult> Payments(DateTime? from, DateTime? to, FinanceKind? kind) => TxListAsync(FinanceTxType.Payment, from, to, kind);

    private async Task<IActionResult> TxListAsync(FinanceTxType type, DateTime? from, DateTime? to, FinanceKind? kind)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? t.AddMonths(-6)).Date;
        var q = Db.FinanceTransactions.Include(x => x.FinanceFile).Include(x => x.CashAccount).Where(x => x.Type == type && x.Date >= f && x.Date <= t);
        if (kind != null) q = q.Where(x => x.FinanceFile!.Kind == kind);
        ViewBag.Type = type; ViewBag.From = f; ViewBag.To = t; ViewBag.Kind = kind; ViewBag.CanEdit = User.CanAccounting();
        ViewBag.Files = await Db.FinanceFiles.Where(x => type == FinanceTxType.Disbursement ? x.Status != FinanceStatus.Settled && x.Disbursed < x.Principal : x.Status == FinanceStatus.Active).OrderBy(x => x.Number).ToListAsync();
        ViewBag.CashAccounts = await BankAccountsAsync();
        return View("TxList", await q.OrderByDescending(x => x.Date).ThenByDescending(x => x.Id).ToListAsync());
    }

    // ------------------------------------------------------------------ Dự báo dòng tiền
    public async Task<IActionResult> ForecastItems(int? id)
    {
        ViewBag.Form = id != null ? await Db.CashForecastItems.FindAsync(id) ?? new CashForecastItem() : new CashForecastItem();
        ViewBag.CanEdit = User.CanAccounting();
        ViewBag.Categories = await Db.CashForecastItems.Select(x => x.Category).Distinct().OrderBy(x => x).ToListAsync();
        return View(await Db.CashForecastItems.OrderByDescending(x => x.IsActive).ThenBy(x => x.Date).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> ForecastItemSave(CashForecastItem m)
    {
        if (!ModelState.IsValid) { Error(string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage))); return RedirectToAction(nameof(ForecastItems)); }
        m.Category = m.Category.Trim(); m.Description = m.Description.Trim();
        if (m.Id == 0) Db.CashForecastItems.Add(m);
        else
        {
            var x = await Db.CashForecastItems.FindAsync(m.Id); if (x == null) return NotFound();
            x.Direction = m.Direction; x.Category = m.Category; x.Description = m.Description; x.Date = m.Date; x.Amount = m.Amount; x.RepeatMonths = m.RepeatMonths; x.IsActive = m.IsActive;
        }
        await Db.SaveChangesAsync(); Success("Đã lưu khoản dự báo.");
        return RedirectToAction(nameof(ForecastItems));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> ForecastItemDelete(int id)
    {
        await Db.CashForecastItems.Where(x => x.Id == id).ExecuteDeleteAsync(); Success("Đã xóa khoản dự báo.");
        return RedirectToAction(nameof(ForecastItems));
    }

    public async Task<IActionResult> Forecast(string? view, int? periods, bool export = false)
    {
        var weekly = view == "week"; var n = Math.Clamp(periods ?? (weekly ? 8 : 6), 1, weekly ? 26 : 24);
        var ps = await _svc.ForecastAsync(n, weekly);
        var t = new ReportTable { Action = "Forecast", Title = "BÁO CÁO DỰ BÁO DÒNG TIỀN", ExportName = "Du_bao_dong_tien", Query = new AssetQuery() };
        t.Sub.Add($"Từ ngày {DateTime.Today:dd/MM/yyyy} – {n} {(weekly ? "tuần" : "tháng")} tới · nợ quá hạn và khoản đến hạn trước hôm nay tính vào kỳ đầu");
        t.Selects.Add(new FilterSelect("view", "Kỳ dự báo", new() { ("month", "Theo tháng"), ("week", "Theo tuần") }, weekly ? "week" : "month"));
        t.Selects.Add(new FilterSelect("periods", "Số kỳ", (weekly ? new[] { 4, 8, 13, 26 } : new[] { 3, 6, 12, 24 }).Select(x => (x.ToString(), x.ToString())).ToList(), n.ToString()));
        t.Cols = new List<TCol> { new("Khoản mục", FieldKind.Text) }.Concat(ps.Select(p => new TCol(p.Label, FieldKind.Money))).Append(new TCol("Cộng", FieldKind.Money)).ToList();
        object?[] Row(string label, Func<FlowPeriod, decimal> v, bool total = true) => new object?[] { label }.Concat(ps.Select(p => (object?)v(p))).Append(total ? ps.Sum(v) : null).ToArray();
        t.Add(Row("Số dư tiền đầu kỳ", p => p.Opening, false), null, "sub");
        t.Add(new object?[] { "I. DÒNG TIỀN VÀO" }, null, "grp");
        foreach (var k in ps.SelectMany(p => p.In.Keys).Distinct().OrderBy(x => x)) t.Add(Row(k, p => p.In.GetValueOrDefault(k)));
        t.Add(Row("Cộng tiền vào", p => p.TotalIn), null, "sub");
        t.Add(new object?[] { "II. DÒNG TIỀN RA" }, null, "grp");
        foreach (var k in ps.SelectMany(p => p.Out.Keys).Distinct().OrderBy(x => x)) t.Add(Row(k, p => p.Out.GetValueOrDefault(k)));
        t.Add(Row("Cộng tiền ra", p => p.TotalOut), null, "sub");
        t.Add(Row("Dòng tiền thuần trong kỳ", p => p.TotalIn - p.TotalOut), null, "sub");
        t.Totals = Row("Số dư tiền cuối kỳ", p => p.Closing, false);
        var neg = ps.Where(p => p.Closing < 0).ToList();
        t.Note = neg.Any() ? $"Cảnh báo: số dư dự báo âm ở {string.Join(", ", neg.Select(p => p.Label))} – cần bổ sung nguồn tiền (vay, thu hồi công nợ) hoặc giãn chi." : "Số dư dự báo không âm trong các kỳ đã chọn.";
        return Show(t, export);
    }

    public async Task<IActionResult> Control(DateTime? from, DateTime? to, bool export = false)
    {
        var q = AssetQuery.Create(from, to, null, null, null, null, null, null, null);
        var rows = await _svc.ControlAsync(q.From, q.To);
        var t = new ReportTable { Action = "Control", Title = "BÁO CÁO KIỂM SOÁT DÒNG TIỀN", ExportName = "Kiem_soat_dong_tien", Query = q, Filters = TFilter.Range };
        t.Sub.Add($"Từ tháng {q.From:MM/yyyy} đến tháng {q.To:MM/yyyy} – kế hoạch so với thực tế");
        t.Cols = new() { new("Tháng", FieldKind.Text), new("Kế hoạch thu", FieldKind.Money), new("Thực thu", FieldKind.Money), new("Chênh lệch thu", FieldKind.Money), new("% thực hiện thu", FieldKind.Percent),
            new("Kế hoạch chi", FieldKind.Money), new("Thực chi", FieldKind.Money), new("Chênh lệch chi", FieldKind.Money), new("% thực hiện chi", FieldKind.Percent), new("Dòng tiền thuần KH", FieldKind.Money), new("Dòng tiền thuần TT", FieldKind.Money) };
        static decimal? Pct(decimal a, decimal p) => p == 0 ? null : Math.Round(a * 100m / p, 1);
        foreach (var r in rows) t.Add(new object?[] { r.Month.ToString("MM/yyyy"), r.PlanIn, r.ActualIn, r.DiffIn, Pct(r.ActualIn, r.PlanIn), r.PlanOut, r.ActualOut, r.DiffOut, Pct(r.ActualOut, r.PlanOut), r.PlanNet, r.ActualNet });
        decimal pi = rows.Sum(r => r.PlanIn), ai = rows.Sum(r => r.ActualIn), po = rows.Sum(r => r.PlanOut), ao = rows.Sum(r => r.ActualOut);
        t.Totals = new object?[] { "Tổng cộng", pi, ai, ai - pi, Pct(ai, pi), po, ao, ao - po, Pct(ao, po), pi - po, ai - ao };
        t.Note = "Kế hoạch = khoản thu / chi khai báo + hóa đơn bán / mua đến hạn trong tháng + giải ngân, gửi tiền, đáo hạn vay / tiền gửi. Thực tế = phát sinh các tài khoản tiền (không gồm chuyển tiền nội bộ).";
        return Show(t, export);
    }

    // ------------------------------------------------------------------ Báo cáo vay / tiền gửi
    private static FilterSelect KindSelect(FinanceKind? kind) => new("kind", "Loại", KindOptions, kind?.ToString(), true);

    public async Task<IActionResult> FileSummary(DateTime? at, FinanceKind? kind, bool export = false)
    {
        var q = AssetQuery.Create(null, null, null, null, at, null, null, null, null);
        var t = new ReportTable { Action = "FileSummary", Title = "BÁO CÁO TỔNG HỢP HỒ SƠ VAY / TIỀN GỬI", ExportName = "Tong_hop_ho_so_vay_tien_gui", Query = q, Filters = TFilter.At };
        t.Sub.Add($"Tại ngày {q.At:dd/MM/yyyy}"); t.Selects.Add(KindSelect(kind));
        t.Cols = new() { new("Số hồ sơ", FieldKind.Text), new("Loại", FieldKind.Text), new("Ngân hàng", FieldKind.Text), new("Hợp đồng tín dụng", FieldKind.Text), new("Ngày bắt đầu", FieldKind.Date), new("Ngày đáo hạn", FieldKind.Date), new("Lãi suất %/năm", FieldKind.Number),
            new("Số tiền hồ sơ", FieldKind.Money), new("Đã giải ngân / gửi", FieldKind.Money), new("Đã trả / rút gốc", FieldKind.Money), new("Dư nợ / số dư", FieldKind.Money), new("Lãi đã trả / nhận", FieldKind.Money), new("Lãi dự tính đến ngày", FieldKind.Money), new("Trạng thái", FieldKind.Text) };
        var files = Db.FinanceFiles.Include(f => f.CreditContract).Where(f => f.StartDate <= q.At);
        if (kind != null) files = files.Where(f => f.Kind == kind);
        var txs = await Db.FinanceTransactions.Where(x => x.Status == DocStatus.Posted && x.Date <= q.At).ToListAsync();
        var sums = new decimal[6];
        foreach (var g in (await files.OrderBy(f => f.Kind).ThenBy(f => f.Number).ToListAsync()).GroupBy(f => f.Kind))
        {
            t.Add(new object?[] { g.Key == FinanceKind.Loan ? "KHOẢN VAY" : "TIỀN GỬI CÓ KỲ HẠN" }, null, "grp");
            foreach (var f in g)
            {
                var my = txs.Where(x => x.FinanceFileId == f.Id).ToList();
                var dis = my.Where(x => x.Type == FinanceTxType.Disbursement).Sum(x => x.Principal); var rep = my.Where(x => x.Type == FinanceTxType.Payment).Sum(x => x.Principal); var intr = my.Sum(x => x.Interest);
                var lastInt = my.Where(x => x.Type == FinanceTxType.Payment && x.Interest > 0).Select(x => (DateTime?)x.Date).Max() ?? my.Where(x => x.Type == FinanceTxType.Disbursement).Select(x => (DateTime?)x.Date).Min() ?? f.StartDate;
                var acc = TreasuryService.EstimatedInterest(f, lastInt, q.At < f.MaturityDate ? q.At : f.MaturityDate, dis - rep);
                var row = new[] { f.Principal, dis, rep, dis - rep, intr, acc }; for (var i = 0; i < 6; i++) sums[i] += row[i];
                t.Add(new object?[] { f.Number, f.Kind.GetDisplayName(), f.BankName, f.CreditContract?.Number, f.StartDate, f.MaturityDate, f.InterestRate }.Concat(row.Cast<object?>()).Append(f.Status.GetDisplayName()).ToArray(), $"/Treasury/FileDetails/{f.Id}");
            }
        }
        t.Totals = new object?[] { "Tổng cộng", null, null, null, null, null, null }.Concat(sums.Cast<object?>()).Append(null).ToArray();
        t.Note = "Lãi dự tính = dư nợ / số dư × lãi suất × số ngày kể từ lần trả / nhận lãi gần nhất ÷ 365 (lãi đơn).";
        return Show(t, export);
    }

    public async Task<IActionResult> TxReport(DateTime? from, DateTime? to, FinanceKind? kind, bool export = false) => Show(await TxTableAsync(FinanceTxType.Disbursement, from, to, kind), export);
    public async Task<IActionResult> PaymentDetail(DateTime? from, DateTime? to, FinanceKind? kind, bool export = false) => Show(await TxTableAsync(FinanceTxType.Payment, from, to, kind), export);

    private async Task<ReportTable> TxTableAsync(FinanceTxType type, DateTime? from, DateTime? to, FinanceKind? kind)
    {
        var q = AssetQuery.Create(from, to, null, null, null, null, null, null, null);
        var pay = type == FinanceTxType.Payment;
        var t = new ReportTable { Action = pay ? "PaymentDetail" : "TxReport", Title = pay ? "BÁO CÁO CHI TIẾT THANH TOÁN VAY / TIỀN GỬI" : "BÁO CÁO GIAO DỊCH VAY / TIỀN GỬI", ExportName = pay ? "Chi_tiet_thanh_toan_vay_tien_gui" : "Giao_dich_vay_tien_gui", Query = q, Filters = TFilter.Range };
        t.Sub.Add($"Từ ngày {q.From:dd/MM/yyyy} đến ngày {q.To:dd/MM/yyyy}"); t.Selects.Add(KindSelect(kind));
        t.Cols = pay
            ? new() { new("Số hồ sơ", FieldKind.Text), new("Ngân hàng", FieldKind.Text), new("Số chứng từ", FieldKind.Text), new("Ngày", FieldKind.Date), new("Quỹ / TK", FieldKind.Text), new("Dư nợ / số dư trước", FieldKind.Money), new("Gốc", FieldKind.Money), new("Lãi", FieldKind.Money), new("Tổng thanh toán", FieldKind.Money), new("Dư nợ / số dư sau", FieldKind.Money), new("Ghi chú", FieldKind.Text) }
            : new() { new("Số hồ sơ", FieldKind.Text), new("Loại", FieldKind.Text), new("Ngân hàng", FieldKind.Text), new("Số chứng từ", FieldKind.Text), new("Ngày", FieldKind.Date), new("Quỹ / TK", FieldKind.Text), new("Số tiền", FieldKind.Money), new("Ghi chú", FieldKind.Text) };
        var all = await Db.FinanceTransactions.Include(x => x.FinanceFile).Include(x => x.CashAccount).Where(x => x.Status == DocStatus.Posted && x.Date <= q.To).OrderBy(x => x.Date).ThenBy(x => x.Id).ToListAsync();
        if (kind != null) all = all.Where(x => x.FinanceFile!.Kind == kind).ToList();
        decimal p = 0, i = 0;
        foreach (var g in all.GroupBy(x => x.FinanceFile!).OrderBy(g => g.Key.Number))
        {
            decimal bal = 0; var shown = false;
            foreach (var x in g)
            {
                var before = bal; bal += x.Type == FinanceTxType.Disbursement ? x.Principal : -x.Principal;
                if (x.Type != type || x.Date < q.From) continue;
                var f = g.Key; var link = $"/Treasury/FileDetails/{f.Id}"; shown = true;
                if (pay) { t.Add(new object?[] { f.Number, f.BankName, x.Number, x.Date, x.CashAccount?.Code, before, x.Principal, x.Interest, x.Total, bal, x.Note }, link); p += x.Principal; i += x.Interest; }
                else { t.Add(new object?[] { f.Number, f.Kind.GetDisplayName(), f.BankName, x.Number, x.Date, x.CashAccount?.Code, x.Principal, x.Note }, link); p += x.Principal; }
            }
            if (pay && shown) t.Add(new object?[] { $"Cộng {g.Key.Number}", null, null, null, null, null, g.Where(x => x.Type == type && x.Date >= q.From).Sum(x => x.Principal), g.Where(x => x.Type == type && x.Date >= q.From).Sum(x => x.Interest), g.Where(x => x.Type == type && x.Date >= q.From).Sum(x => x.Total), null, null }, null, "sub");
        }
        t.Totals = pay ? new object?[] { "Tổng cộng", null, null, null, null, null, p, i, p + i, null, null } : new object?[] { "Tổng cộng", null, null, null, null, null, p, null };
        return t;
    }
}
