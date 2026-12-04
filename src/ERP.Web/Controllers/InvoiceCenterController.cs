using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Quản lý hóa đơn: cấu hình tích hợp nhà cung cấp (đầu ra / đầu vào), khai báo ký hiệu – mẫu hóa đơn, lịch sử nhập hóa đơn</summary>
[Authorize(Roles = AppRoles.FinanceView)]
public class InvoiceCenterController : ErpControllerBase
{
    private readonly InvoiceCenterService _svc; private readonly SettingsService _set;
    public InvoiceCenterController(ErpDbContext db, InvoiceCenterService svc, SettingsService set) : base(db) { _svc = svc; _set = set; }

    public static readonly (string Key, string Label, string Kind, string? Hint)[] OutFields =
    {
        ("EInvoice.Enabled", "Phát hành hóa đơn điện tử khi phát hành hóa đơn bán", "bool", null),
        ("EInvoice.Provider", "Nhà cung cấp", "provider", "Demo = giả lập cấp mã (không gửi đi đâu)"),
        ("EInvoice.Url", "Địa chỉ API nhà cung cấp", "text", "Viettel: https://api-vinvoice.viettel.vn · VNPT: https://<mst>-tt78admin.vnpt-invoice.com.vn"),
        ("EInvoice.Username", "Tài khoản tích hợp", "text", null),
        ("EInvoice.ApiKey", "Khóa API / mật khẩu tích hợp", "secret", "Để trống nếu không đổi"),
        ("EInvoice.ServiceAccount", "Tài khoản dịch vụ (VNPT: Account)", "text", "Chỉ dùng cho VNPT"),
        ("EInvoice.ServicePassword", "Mật khẩu dịch vụ (VNPT: ACpass)", "secret", "Để trống nếu không đổi"),
        ("EInvoice.TemplateCode", "Ký hiệu mẫu số mặc định", "text", "Viettel: templateCode; VNPT: pattern. Demo: 1 = HĐ GTGT"),
    };

    public static readonly (string Key, string Label, string Kind, string? Hint)[] InFields =
    {
        ("EInvoiceIn.Enabled", "Bật lấy hóa đơn đầu vào từ cổng tích hợp", "bool", "Khi tắt, chỉ nhập hóa đơn đầu vào bằng file Excel / CSV tải từ cổng thuế"),
        ("EInvoiceIn.Url", "Địa chỉ cổng tích hợp (https)", "text", "Hệ thống gọi GET {địa chỉ}?from=yyyy-MM-dd&to=yyyy-MM-dd và đọc mảng JSON: series, invoiceNo, date, taxCode, name, subtotal, vat"),
        ("EInvoiceIn.Username", "Tài khoản (bỏ trống nếu dùng Bearer token)", "text", null),
        ("EInvoiceIn.ApiKey", "Khóa API / mật khẩu / token", "secret", "Để trống nếu không đổi"),
    };

    // ------------------------------------------------------------------ cấu hình tích hợp nhà cung cấp
    public async Task<IActionResult> Providers(string? direction)
    {
        var inbound = direction == "in";
        ViewBag.Inbound = inbound; ViewBag.CanEdit = User.InAny(AppRoles.Admin + "," + AppRoles.Accountant);
        var fields = inbound ? InFields : OutFields;
        ViewBag.Fields = fields;
        var vals = new Dictionary<string, string>(); foreach (var f in fields) vals[f.Key] = await _set.GetAsync(f.Key);
        ViewBag.Values = vals;
        ViewBag.Recent = inbound ? await Db.InvoiceImportBatches.Where(b => b.Source == "api" && !b.IsDeleted).OrderByDescending(b => b.CreatedAt).Take(5).ToListAsync() : new List<InvoiceImportBatch>();
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Admin + "," + AppRoles.Accountant)]
    public async Task<IActionResult> SaveProviders(string direction, IFormCollection form)
    {
        var inbound = direction == "in";
        foreach (var f in inbound ? InFields : OutFields)
        {
            var v = f.Kind == "bool" ? (form[f.Key].Contains("true") ? "true" : "false") : form[f.Key].ToString().Trim();
            if (f.Kind == "secret" && v == "") continue;
            if (f.Key == "EInvoiceIn.Url" && v != "" && !(Uri.TryCreate(v, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.IsLoopback))) { Error("Địa chỉ cổng tích hợp phải là URL https hợp lệ."); return RedirectToAction(nameof(Providers), new { direction }); }
            await _set.SetAsync(f.Key, v);
        }
        Success(inbound ? "Đã lưu cấu hình tích hợp hóa đơn đầu vào." : "Đã lưu cấu hình tích hợp nhà cung cấp hóa đơn đầu ra.");
        return RedirectToAction(nameof(Providers), new { direction });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> Fetch(DateTime? from, DateTime? to)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? t.AddMonths(-1)).Date;
        try { var b = await _svc.FetchInboundAsync(f, t); Success($"Đã lấy {b.TotalRows - b.SkippedRows} hóa đơn đầu vào ({b.NewRows} mới, {b.UpdatedRows} cập nhật)."); return RedirectToAction(nameof(ImportDetails), new { id = b.Id }); }
        catch (BusinessException ex) { Error(ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { Error("Không kết nối / đọc được dữ liệu từ cổng tích hợp: " + ex.Message); }
        return RedirectToAction(nameof(Providers), new { direction = "in" });
    }


    // ------------------------------------------------------------------ hàng chờ hóa đơn điện tử (chưa gửi / lỗi)
    public async Task<IActionResult> Outbox([FromServices] EInvoiceService einv, DateTime? from, DateTime? to)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? t.AddMonths(-3)).Date;
        ViewBag.Enabled = await einv.EnabledAsync(); ViewBag.Provider = await einv.ProviderNameAsync(); ViewBag.From = f; ViewBag.To = t;
        var rows = await Db.Invoices.Include(i => i.Partner).AsNoTracking()
            .Where(i => i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && (i.EInvoiceStatus == EInvoiceStatus.None || i.EInvoiceStatus == EInvoiceStatus.Error) && i.Date >= f && i.Date <= t && i.Series != "DK")
            .OrderBy(i => i.Date).ThenBy(i => i.Id).ToListAsync();
        ViewBag.CanRetry = User.InAny(AppRoles.Accounting);
        return View(rows);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> Retry([FromServices] EInvoiceService einv, int[] id)
    {
        if (!await einv.EnabledAsync()) { Error("Chưa bật phát hành hóa đơn điện tử (Cấu hình tích hợp nhà cung cấp – đầu ra)."); return RedirectToAction(nameof(Outbox)); }
        int ok = 0, fail = 0;
        foreach (var i in id.Distinct())
        {
            var inv = await Db.Invoices.Include(x => x.Lines).ThenInclude(l => l.Item).Include(x => x.Partner).FirstOrDefaultAsync(x => x.Id == i && x.Direction == InvoiceDirection.Sales && x.Status == InvoiceStatus.Issued && (x.EInvoiceStatus == EInvoiceStatus.None || x.EInvoiceStatus == EInvoiceStatus.Error));
            if (inv == null) continue;
            try { await einv.IssueAsync(inv); ok++; }
            catch (BusinessException ex) { inv.EInvoiceStatus = EInvoiceStatus.Error; inv.EInvoiceMessage = ex.Message.Length > 300 ? ex.Message[..300] : ex.Message; fail++; }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { inv.EInvoiceStatus = EInvoiceStatus.Error; inv.EInvoiceMessage = "Không kết nối được nhà cung cấp: " + ex.Message; fail++; }
            await Db.SaveChangesAsync();
        }
        if (ok > 0) Success($"Đã gửi {ok} hóa đơn điện tử." + (fail > 0 ? $" {fail} hóa đơn còn lỗi." : "")); else if (fail > 0) Error($"{fail} hóa đơn gửi lỗi — xem thông báo từng dòng."); else Error("Chọn hóa đơn cần gửi.");
        return RedirectToAction(nameof(Outbox));
    }
    // ------------------------------------------------------------------ khai báo ký hiệu, mẫu hóa đơn
    public async Task<IActionResult> Series(int? id)
    {
        ViewBag.CanEdit = User.CanAccounting(); ViewBag.Form = id != null ? await Db.InvoiceSeriesDecls.FindAsync(id) ?? new InvoiceSeriesDecl() : new InvoiceSeriesDecl();
        ViewBag.Fallback = HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<ErpSettings>>().Value.InvoiceSeries;
        return View(await _svc.SeriesUsageAsync());
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> SeriesSave(InvoiceSeriesDecl m)
    {
        if (!ModelState.IsValid) { Error(string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage))); return RedirectToAction(nameof(Series)); }
        try { await _svc.SaveSeriesAsync(m); Success($"Đã lưu khai báo ký hiệu {m.Series.ToUpperInvariant()}."); }
        catch (BusinessException ex) { Error(ex.Message); return RedirectToAction(nameof(Series), new { id = m.Id == 0 ? (int?)null : m.Id }); }
        return RedirectToAction(nameof(Series));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> SeriesDelete(int id)
    {
        var s = await Db.InvoiceSeriesDecls.FindAsync(id); if (s == null) return NotFound();
        if (await Db.Invoices.AnyAsync(i => i.Direction == InvoiceDirection.Sales && i.Series == s.Series && i.InvoiceNo != null && i.Status != InvoiceStatus.Draft)) { Error($"Ký hiệu {s.Series} đã phát hành hóa đơn – chuyển sang “Ngừng sử dụng” thay vì xóa."); return RedirectToAction(nameof(Series)); }
        Db.InvoiceSeriesDecls.Remove(s); await Db.SaveChangesAsync(); Success("Đã xóa khai báo."); return RedirectToAction(nameof(Series));
    }

    // ------------------------------------------------------------------ lịch sử nhập hóa đơn
    public async Task<IActionResult> Imports(DateTime? from, DateTime? to, InvoiceDirection? direction)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? t.AddMonths(-6)).Date;
        var q = Db.InvoiceImportBatches.Where(b => b.CreatedAt >= f && b.CreatedAt < t.AddDays(1));
        if (direction != null) q = q.Where(b => b.Direction == direction);
        ViewBag.From = f; ViewBag.To = t; ViewBag.Direction = direction; ViewBag.CanEdit = User.CanAccounting();
        return View(await q.OrderByDescending(b => b.CreatedAt).Take(300).ToListAsync());
    }

    public async Task<IActionResult> ImportDetails(int id)
    {
        var b = await Db.InvoiceImportBatches.FindAsync(id); if (b == null) return NotFound();
        ViewBag.Rows = await Db.TaxPortalInvoices.Where(p => p.BatchId == id).OrderBy(p => p.Date).ThenBy(p => p.InvoiceNo).ToListAsync();
        var nos = ((List<TaxPortalInvoice>)ViewBag.Rows).Select(r => r.InvoiceNo).ToList();
        // hóa đơn đã có trong hệ thống (khớp số hóa đơn + chiều)
        ViewBag.InSystem = (await Db.Invoices.Where(i => i.Direction == b.Direction && i.InvoiceNo != null && nos.Contains(i.InvoiceNo) && i.Status != InvoiceStatus.Cancelled).Select(i => new { i.InvoiceNo, i.Id, i.Series }).ToListAsync())
            .GroupBy(i => i.InvoiceNo!).ToDictionary(g => g.Key, g => g.First().Id);
        ViewBag.CanEdit = User.CanAccounting();
        return View(b);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> CreateDrafts(int id)
    {
        var (created, noVendor, existing) = await _svc.CreateDraftsAsync(id);
        Success($"Đã tạo {created} hóa đơn mua nháp." + (existing > 0 ? $" {existing} hóa đơn đã có trong hệ thống." : "") + (noVendor > 0 ? $" {noVendor} dòng chưa khớp nhà cung cấp theo mã số thuế." : ""));
        return RedirectToAction(nameof(ImportDetails), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> DeleteBatch(int id)
    {
        try { await _svc.DeleteBatchAsync(id); Success("Đã xóa lần nhập (giữ lại các dòng đã tạo hóa đơn)."); }
        catch (BusinessException ex) { Error(ex.Message); }
        return RedirectToAction(nameof(Imports));
    }
}
