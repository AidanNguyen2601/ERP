using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Một nhóm bút toán thuộc một chứng từ liên quan (ví dụ phiếu xuất kho của đơn bán)</summary>
public record DocJournalGroup(string Label, string? Url, List<JournalEntry> Entries);

/// <summary>Tìm mọi bút toán sinh ra từ một chứng từ gốc, kể cả chứng từ liên quan (phiếu kho, hóa đơn, chi phí mua hàng) và bút toán đảo khi hủy</summary>
public class JournalLookupService
{
    public static readonly string[] Kinds = { "invoice", "cash", "inventory", "creditnote", "payroll", "salesorder", "purchaseorder", "asset", "ar-adjustment" };
    private readonly ErpDbContext _db;
    public JournalLookupService(ErpDbContext db) => _db = db;

    private IQueryable<JournalEntry> Entries() => _db.JournalEntries.AsNoTracking().Include(j => j.Lines).ThenInclude(l => l.Account).Include(j => j.Lines).ThenInclude(l => l.Partner);

    private async Task<List<JournalEntry>> ForSourceAsync(JournalSource[] sources, int sourceId, string? sourceRef)
    {
        var q = Entries().Where(j => sources.Contains(j.Source) && j.SourceId == sourceId);
        if (!string.IsNullOrEmpty(sourceRef)) q = q.Where(j => j.SourceRef == sourceRef);
        var list = await q.ToListAsync();
        var ids = list.Select(j => j.Id).ToList();
        if (ids.Count > 0) list.AddRange(await Entries().Where(j => j.ReversalOfId != null && ids.Contains(j.ReversalOfId.Value) && !ids.Contains(j.Id)).ToListAsync());   // bút toán đảo
        return list.OrderBy(j => j.Date).ThenBy(j => j.Id).ToList();
    }

    public async Task<(string Title, List<DocJournalGroup> Groups)> ForDocumentAsync(string kind, int id)
    {
        var groups = new List<DocJournalGroup>(); string title = "";
        async Task Add(string label, string? url, JournalSource[] src, int sid, string? sref) { var e = await ForSourceAsync(src, sid, sref); if (e.Count > 0) groups.Add(new DocJournalGroup(label, url, e)); }
        switch (kind)
        {
            case "invoice":
                {
                    var i = await _db.Invoices.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id); if (i == null) break;
                    title = $"Hóa đơn {(i.Direction == InvoiceDirection.Sales ? "bán" : "mua")} {i.InvoiceNo ?? i.Number}";
                    await Add(title, $"/Invoices/Details/{i.Id}", new[] { JournalSource.SalesInvoice, JournalSource.PurchaseInvoice }, i.Id, i.Number);
                    foreach (var a in await _db.ReceivableAdjustments.AsNoTracking().Where(a => a.InvoiceId == i.Id).ToListAsync()) await Add($"{a.Kind.GetDisplayName()} {a.Number}", $"/Receivables/Adjustments?number={a.Number}", new[] { JournalSource.Receivable }, a.Id, a.Number);
                    foreach (var n in await _db.SalesCreditNotes.AsNoTracking().Where(n => n.InvoiceId == i.Id).ToListAsync()) await Add($"Điều chỉnh giảm {n.Number}", $"/SalesCreditNotes/Details/{n.Id}", new[] { JournalSource.SalesInvoice }, n.Id, n.Number);
                    break;
                }
            case "ar-adjustment":
                {
                    var a = await _db.ReceivableAdjustments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id); if (a == null) break;
                    title = $"{a.Kind.GetDisplayName()} {a.Number}"; await Add(title, $"/Receivables/Adjustments?number={a.Number}", new[] { JournalSource.Receivable }, a.Id, a.Number); break;
                }
            case "cash":
                {
                    var v = await _db.CashVouchers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id); if (v == null) break;
                    title = $"Phiếu {v.Number}"; await Add(title, $"/Cash/Details/{v.Id}", new[] { JournalSource.Cash }, v.Id, v.Number); break;
                }
            case "inventory":
                {
                    var d = await _db.InventoryDocs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id); if (d == null) break;
                    title = $"Phiếu kho {d.Number}"; await Add(title, $"/Inventory/Details/{d.Id}", new[] { JournalSource.Inventory }, d.Id, d.Number); break;
                }
            case "creditnote":
                {
                    var n = await _db.SalesCreditNotes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id); if (n == null) break;
                    title = $"Điều chỉnh giảm {n.Number}"; await Add(title, $"/SalesCreditNotes/Details/{n.Id}", new[] { JournalSource.SalesInvoice }, n.Id, n.Number); break;
                }
            case "payroll":
                {
                    var r = await _db.PayrollRuns.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id); if (r == null) break;
                    title = $"Bảng lương tháng {r.Month:00}/{r.Year}"; await Add(title, $"/Payroll/Details/{r.Id}", new[] { JournalSource.Payroll }, r.Id, null); break;
                }
            case "asset":
                {
                    var a = await _db.FixedAssets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id); if (a == null) break;
                    title = $"Tài sản {a.Code}"; await Add(title, $"/Assets/Details/{a.Id}", new[] { JournalSource.FixedAsset }, a.Id, a.Code); break;
                }
            case "salesorder":
                {
                    var so = await _db.SalesOrders.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id); if (so == null) break;
                    title = $"Đơn bán {so.Number}";
                    foreach (var d in await _db.InventoryDocs.AsNoTracking().Where(d => d.Origin == DocOrigin.Sales && d.OriginId == so.Id).OrderBy(d => d.Date).ToListAsync()) await Add($"Phiếu kho {d.Number} ({d.Type.GetDisplayName()})", $"/Inventory/Details/{d.Id}", new[] { JournalSource.Inventory }, d.Id, d.Number);
                    foreach (var i in await _db.Invoices.AsNoTracking().Where(i => i.SalesOrderId == so.Id).OrderBy(i => i.Date).ToListAsync()) await Add($"Hóa đơn bán {i.InvoiceNo ?? i.Number}", $"/Invoices/Details/{i.Id}", new[] { JournalSource.SalesInvoice }, i.Id, i.Number);
                    break;
                }
            case "purchaseorder":
                {
                    var po = await _db.PurchaseOrders.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id); if (po == null) break;
                    title = $"Đơn mua {po.Number}";
                    foreach (var d in await _db.InventoryDocs.AsNoTracking().Where(d => d.Origin == DocOrigin.Purchase && d.OriginId == po.Id).OrderBy(d => d.Date).ToListAsync()) await Add($"Phiếu kho {d.Number} ({d.Type.GetDisplayName()})", $"/Inventory/Details/{d.Id}", new[] { JournalSource.Inventory }, d.Id, d.Number);
                    foreach (var i in await _db.Invoices.AsNoTracking().Where(i => i.PurchaseOrderId == po.Id).OrderBy(i => i.Date).ToListAsync()) await Add($"Hóa đơn mua {i.InvoiceNo ?? i.Number}", $"/Invoices/Details/{i.Id}", new[] { JournalSource.PurchaseInvoice }, i.Id, i.Number);
                    foreach (var lc in await _db.LandedCosts.AsNoTracking().Where(l => l.PurchaseOrderId == po.Id).OrderBy(l => l.Id).ToListAsync()) await Add($"Chi phí mua hàng {lc.Number}", null, new[] { JournalSource.Inventory }, lc.Id, lc.Number);
                    break;
                }
        }
        return (title, groups);
    }
}
