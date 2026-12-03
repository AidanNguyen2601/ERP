using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Quản lý hóa đơn: khai báo ký hiệu / dải số, nhập hóa đơn từ cổng thuế (file hoặc cổng tích hợp), lịch sử nhập, tạo hóa đơn mua nháp</summary>
public class InvoiceCenterService
{
    private readonly ErpDbContext _db; private readonly SettingsService _set; private readonly CurrentUser _user; private readonly IHttpClientFactory? _http;
    public InvoiceCenterService(ErpDbContext db, SettingsService set, CurrentUser user, IHttpClientFactory? http = null) { _db = db; _set = set; _user = user; _http = http; }

    // ------------------------------------------------------------------ ký hiệu, dải số
    public async Task<InvoiceSeriesDecl?> DefaultSeriesAsync() =>
        await _db.InvoiceSeriesDecls.Where(s => s.Status == SeriesStatus.Active && s.ValidFrom <= DateTime.Today).OrderByDescending(s => s.IsDefault).ThenByDescending(s => s.ValidFrom).ThenBy(s => s.Id).FirstOrDefaultAsync();

    /// <summary>Số hóa đơn kế tiếp của ký hiệu (7 chữ số): nếu ký hiệu đã khai báo thì bắt đầu từ số bắt đầu và không vượt số kết thúc</summary>
    public Task<string> NextInvoiceNoAsync(string series) => NextInvoiceNoAsync(_db, series);

    public static async Task<string> NextInvoiceNoAsync(ErpDbContext db, string series)
    {
        var used = await db.Invoices.Where(i => i.Direction == InvoiceDirection.Sales && i.Series == series && i.InvoiceNo != null).Select(i => i.InvoiceNo!).ToListAsync();
        var max = used.Select(n => int.TryParse(n, out var k) ? k : 0).DefaultIfEmpty(0).Max();
        var decl = await db.InvoiceSeriesDecls.Where(s => s.Series == series && s.Status == SeriesStatus.Active).OrderByDescending(s => s.ValidFrom).FirstOrDefaultAsync();
        var next = max + 1;
        if (decl != null)
        {
            if (next < decl.FromNo) next = decl.FromNo;
            if (decl.ToNo > 0 && next > decl.ToNo) throw new BusinessException($"Ký hiệu {series} đã dùng hết dải số được cấp ({decl.FromNo:0000000}–{decl.ToNo:0000000}). Khai báo dải số / ký hiệu mới.");
        }
        return next.ToString("0000000");
    }

    public record SeriesUsage(InvoiceSeriesDecl Decl, int Used, int? LastNo)
    {
        public int? Remaining => Decl.ToNo > 0 && LastNo != null ? Math.Max(0, Decl.ToNo - LastNo.Value) : Decl.ToNo > 0 ? Decl.ToNo - Decl.FromNo + 1 : null;
    }

    public async Task<List<SeriesUsage>> SeriesUsageAsync()
    {
        var list = await _db.InvoiceSeriesDecls.OrderByDescending(s => s.Status == SeriesStatus.Active).ThenBy(s => s.Series).ThenBy(s => s.FromNo).ToListAsync();
        var invs = await _db.Invoices.Where(i => i.Direction == InvoiceDirection.Sales && i.InvoiceNo != null && i.Status != InvoiceStatus.Draft).Select(i => new { i.Series, i.InvoiceNo }).ToListAsync();
        return list.Select(s =>
        {
            var nos = invs.Where(i => i.Series == s.Series).Select(i => int.TryParse(i.InvoiceNo, out var k) ? k : 0).Where(k => k >= s.FromNo && (s.ToNo == 0 || k <= s.ToNo)).ToList();
            return new SeriesUsage(s, nos.Count, nos.Count == 0 ? null : nos.Max());
        }).ToList();
    }

    public async Task SaveSeriesAsync(InvoiceSeriesDecl m)
    {
        m.Series = m.Series.Trim().ToUpperInvariant(); m.TemplateCode = m.TemplateCode?.Trim();
        if (m.ToNo != 0 && m.ToNo < m.FromNo) throw new BusinessException("Số kết thúc phải lớn hơn hoặc bằng số bắt đầu.");
        if (m.FromNo < 1) throw new BusinessException("Số bắt đầu tối thiểu là 1.");
        var others = await _db.InvoiceSeriesDecls.Where(s => s.Id != m.Id && s.Series == m.Series).ToListAsync();
        bool Overlap(InvoiceSeriesDecl o) => m.FromNo <= (o.ToNo == 0 ? int.MaxValue : o.ToNo) && o.FromNo <= (m.ToNo == 0 ? int.MaxValue : m.ToNo);
        if (others.Any(o => o.Status == SeriesStatus.Active && m.Status == SeriesStatus.Active && Overlap(o))) throw new BusinessException($"Dải số của ký hiệu {m.Series} trùng với một khai báo đang sử dụng khác.");
        InvoiceSeriesDecl target;
        if (m.Id == 0) { _db.InvoiceSeriesDecls.Add(m); target = m; }
        else
        {
            target = await _db.InvoiceSeriesDecls.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy khai báo.");
            target.Series = m.Series; target.TemplateCode = m.TemplateCode; target.Name = m.Name; target.FromNo = m.FromNo; target.ToNo = m.ToNo; target.ValidFrom = m.ValidFrom; target.Status = m.Status; target.Note = m.Note; target.IsDefault = m.IsDefault;
        }
        if (target.Status != SeriesStatus.Active) target.IsDefault = false;
        if (target.IsDefault) foreach (var o in await _db.InvoiceSeriesDecls.Where(s => s.Id != target.Id && s.IsDefault).ToListAsync()) o.IsDefault = false;
        await _db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ nhập hóa đơn
    public record ImportRow(string InvoiceNo, DateTime Date, string? Series, string? TaxCode, string? Name, decimal Subtotal, decimal Vat);

    /// <summary>Nhập các dòng hóa đơn vào bảng dữ liệu cổng thuế và ghi lịch sử lần nhập</summary>
    public async Task<InvoiceImportBatch> ImportAsync(InvoiceDirection direction, IEnumerable<ImportRow> rows, int skipped, string source, string? fileName, string? message = null)
    {
        var list = rows.ToList();
        var batch = new InvoiceImportBatch { Direction = direction, Source = source, FileName = fileName, TotalRows = list.Count + skipped, SkippedRows = skipped, Message = message, CreatedBy = _user.Name };
        _db.InvoiceImportBatches.Add(batch); await _db.SaveChangesAsync();
        foreach (var r in list)
        {
            var exist = await _db.TaxPortalInvoices.FirstOrDefaultAsync(p => p.Direction == direction && p.InvoiceNo == r.InvoiceNo && p.PartnerTaxCode == r.TaxCode && p.Series == r.Series);
            if (exist == null) { _db.TaxPortalInvoices.Add(exist = new TaxPortalInvoice { Direction = direction, InvoiceNo = r.InvoiceNo, PartnerTaxCode = r.TaxCode, Series = r.Series }); batch.NewRows++; }
            else batch.UpdatedRows++;
            exist.Date = r.Date; exist.PartnerName = r.Name; exist.Subtotal = r.Subtotal; exist.VatAmount = r.Vat; exist.ImportedAt = DateTime.Now; exist.BatchId = batch.Id;
            await _db.SaveChangesAsync();
        }
        if (list.Count > 0) { batch.PeriodFrom = list.Min(r => r.Date); batch.PeriodTo = list.Max(r => r.Date); }
        await _db.SaveChangesAsync();
        return batch;
    }

    /// <summary>Đọc JSON từ cổng tích hợp: mảng đối tượng {series, invoiceNo, date, taxCode, name, subtotal, vat} (hoặc bọc trong "data" / "invoices")</summary>
    public static (List<ImportRow> Rows, int Skipped) ParseJson(string json)
    {
        using var doc = JsonDocument.Parse(json); var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object)
            foreach (var key in new[] { "data", "invoices", "items", "result" }) if (root.TryGetProperty(key, out var inner) && inner.ValueKind == JsonValueKind.Array) { root = inner; break; }
        if (root.ValueKind != JsonValueKind.Array) throw new BusinessException("Dữ liệu trả về không phải danh sách hóa đơn (mảng JSON).");
        string? S(JsonElement e, params string[] names) { foreach (var n in names) foreach (var p in e.EnumerateObject()) if (string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase)) return p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.ToString(); return null; }
        decimal D(string? s) => decimal.TryParse(s, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
        var rows = new List<ImportRow>(); var skipped = 0;
        foreach (var e in root.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) { skipped++; continue; }
            var no = S(e, "invoiceNo", "number", "soHoaDon", "so_hoa_don"); var ds = S(e, "date", "invoiceDate", "ngayLap", "issuedDate");
            if (string.IsNullOrWhiteSpace(no) || !DateTime.TryParse(ds, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)) { skipped++; continue; }
            rows.Add(new ImportRow(no.Trim(), d.Date, S(e, "series", "invoiceSeries", "kyHieu"), S(e, "taxCode", "sellerTaxCode", "buyerTaxCode", "mst"), S(e, "name", "sellerName", "buyerName", "partnerName"), D(S(e, "subtotal", "amount", "totalBeforeTax")), D(S(e, "vat", "taxAmount", "vatAmount"))));
        }
        return (rows, skipped);
    }

    /// <summary>Lấy hóa đơn đầu vào qua cổng tích hợp đã cấu hình (GET {Url}?from=&to=, xác thực Bearer / Basic)</summary>
    public async Task<InvoiceImportBatch> FetchInboundAsync(DateTime from, DateTime to)
    {
        if (!await _set.BoolAsync("EInvoiceIn.Enabled")) throw new BusinessException("Chưa bật kết nối hóa đơn đầu vào (Cấu hình tích hợp nhà cung cấp – đầu vào).");
        var url = (await _set.GetAsync("EInvoiceIn.Url")).Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps && !uri.IsLoopback) throw new BusinessException("Địa chỉ cổng tích hợp phải là URL https hợp lệ.");
        var user = await _set.GetAsync("EInvoiceIn.Username"); var key = await _set.GetAsync("EInvoiceIn.ApiKey");
        using var client = _http?.CreateClient() ?? new HttpClient(); client.Timeout = TimeSpan.FromSeconds(60);
        var req = new HttpRequestMessage(HttpMethod.Get, $"{url}{(url.Contains('?') ? "&" : "?")}from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}");
        if (!string.IsNullOrEmpty(key)) req.Headers.Authorization = string.IsNullOrEmpty(user) ? new("Bearer", key) : new("Basic", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{user}:{key}")));
        var res = await client.SendAsync(req);
        var body = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode) throw new BusinessException($"Cổng tích hợp trả lỗi {(int)res.StatusCode}: {(body.Length > 200 ? body[..200] : body)}");
        var (rows, skipped) = ParseJson(body);
        return await ImportAsync(InvoiceDirection.Purchase, rows, skipped, "api", uri.Host, $"Lấy từ cổng tích hợp {from:dd/MM/yyyy}–{to:dd/MM/yyyy}");
    }

    /// <summary>Xóa lần nhập: bỏ các dòng dữ liệu cổng thuế của lần đó chưa được tạo thành hóa đơn</summary>
    public async Task DeleteBatchAsync(int batchId)
    {
        var b = await _db.InvoiceImportBatches.FindAsync(batchId) ?? throw new BusinessException("Không tìm thấy lần nhập.");
        if (b.IsDeleted) throw new BusinessException("Lần nhập đã xóa.");
        await _db.TaxPortalInvoices.Where(p => p.BatchId == batchId && p.CreatedInvoiceId == null).ExecuteDeleteAsync();
        b.IsDeleted = true; await _db.SaveChangesAsync();
    }

    /// <summary>Tạo hóa đơn mua nháp từ các dòng hóa đơn đầu vào của lần nhập mà hệ thống chưa có (khớp nhà cung cấp theo mã số thuế)</summary>
    public async Task<(int Created, int NoVendor, int Existing)> CreateDraftsAsync(int batchId)
    {
        var rows = await _db.TaxPortalInvoices.Where(p => p.BatchId == batchId && p.Direction == InvoiceDirection.Purchase && p.CreatedInvoiceId == null).ToListAsync();
        var vendors = (await _db.Partners.Where(p => p.IsVendor && p.TaxCode != null && p.TaxCode != "").ToListAsync()).GroupBy(p => p.TaxCode!.Trim()).ToDictionary(g => g.Key, g => g.First());
        int created = 0, noVendor = 0, existing = 0;
        foreach (var r in rows)
        {
            var tax = r.PartnerTaxCode?.Trim();
            if (tax == null || !vendors.TryGetValue(tax, out var v)) { noVendor++; continue; }
            if (await _db.Invoices.AnyAsync(i => i.Direction == InvoiceDirection.Purchase && i.PartnerId == v.Id && i.InvoiceNo == r.InvoiceNo && (r.Series == null || i.Series == r.Series) && i.Status != InvoiceStatus.Cancelled)) { existing++; continue; }
            var rate = r.Subtotal > 0 ? (int)Math.Round(r.VatAmount * 100m / r.Subtotal, 0) : 0;
            var inv = new Invoice
            {
                Direction = InvoiceDirection.Purchase, Number = await DocNumbers.NextAsync(_db.Invoices.Select(i => i.Number), "HDM", r.Date), Date = r.Date, DueDate = r.Date.AddDays(v.PaymentTermDays > 0 ? v.PaymentTermDays : 30),
                PartnerId = v.Id, Series = r.Series, InvoiceNo = r.InvoiceNo, Status = InvoiceStatus.Draft, CreatedById = _user.Id, Note = "Tạo từ dữ liệu hóa đơn đã nhập – cần bổ sung tài khoản chi phí / hàng hóa trước khi ghi sổ",
                Subtotal = r.Subtotal, VatAmount = r.VatAmount, Total = r.Subtotal + r.VatAmount
            };
            inv.Lines.Add(new InvoiceLine { Description = $"Theo hóa đơn {r.Series} {r.InvoiceNo} – {r.PartnerName}", Quantity = 1, UnitPrice = r.Subtotal, Amount = r.Subtotal, VatRate = rate, VatAmount = r.VatAmount });
            _db.Invoices.Add(inv); await _db.SaveChangesAsync(); r.CreatedInvoiceId = inv.Id; created++;
        }
        await _db.SaveChangesAsync();
        return (created, noVendor, existing);
    }
}
