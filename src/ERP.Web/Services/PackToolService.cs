using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Quản lý khuôn bế và bản in: ghi nhận số tấm đã chạy, cảnh báo gần hết tuổi thọ, khuôn nằm không</summary>
public class PackToolService
{
    public const decimal WarnPct = 80;
    private readonly ErpDbContext _db; private readonly CurrentUser _user;
    public PackToolService(ErpDbContext db, CurrentUser user) { _db = db; _user = user; }

    /// <summary>Ghi một lần dùng khuôn. Trả về cảnh báo (gần hết hoặc vượt tuổi thọ) hoặc null.</summary>
    public async Task<string?> LogUseAsync(int toolId, DateTime date, decimal qty, int? productionOrderId = null, string? orderNumber = null, string? note = null)
    {
        var t = await _db.PackTools.FindAsync(toolId) ?? throw new BusinessException("Không tìm thấy khuôn.");
        if (t.Status != PackToolStatus.Active) throw new BusinessException($"Khuôn {t.Code} đang ở trạng thái “{t.Status.GetDisplayName()}”, không ghi nhận sử dụng được.");
        if (qty <= 0) throw new BusinessException("Số tấm phải lớn hơn 0.");
        Apply(t, date, qty, productionOrderId, orderNumber, note, _user.Name);
        await _db.SaveChangesAsync();
        return Warning(t);
    }

    private void Apply(PackTool t, DateTime date, decimal qty, int? poId, string? orderNumber, string? note, string? by)
    {
        t.UsedQty += qty; t.LastUsedAt = date;
        _db.PackToolUses.Add(new PackToolUse { ToolId = t.Id, Date = date, Qty = qty, ProductionOrderId = poId, OrderNumber = orderNumber, Note = note, CreatedBy = by });
    }

    public static string? Warning(PackTool t) =>
        t.LifeQty <= 0 ? null
        : t.UsedQty >= t.LifeQty ? $"Khuôn {t.Code} đã dùng {t.UsedQty:N0}/{t.LifeQty:N0} tấm (vượt tuổi thọ): cần kiểm tra, sửa hoặc làm khuôn mới."
        : t.LifeUsedPct >= WarnPct ? $"Khuôn {t.Code} đã dùng {t.LifeUsedPct:0.#}% tuổi thọ: nên chuẩn bị khuôn mới."
        : null;

    /// <summary>Gọi khi hoàn thành lệnh sản xuất: ghi số tấm đã chạy vào các khuôn đang dùng của thành phẩm (không ghi đè lỗi nghiệp vụ của lệnh)</summary>
    public static async Task LogProductionAsync(ErpDbContext db, ProductionOrder po, decimal completedQty, DateTime date, string? by)
    {
        var tools = await db.PackTools.Where(t => t.ItemId == po.ItemId && t.Status == PackToolStatus.Active).ToListAsync();
        foreach (var t in tools)
        {
            t.UsedQty += completedQty; t.LastUsedAt = date;
            db.PackToolUses.Add(new PackToolUse { ToolId = t.Id, Date = date, Qty = completedQty, ProductionOrderId = po.Id, OrderNumber = po.Number, Note = "Tự ghi khi hoàn thành lệnh sản xuất", CreatedBy = by });
        }
    }

    /// <summary>Tạo khuôn chờ làm từ báo giá có chi phí khuôn (chưa dùng lại khuôn có sẵn)</summary>
    public async Task<PackTool?> CreateFromQuoteAsync(PackQuote q)
    {
        if (q.ToolId != null || q.ToolingCost <= 0) return null;
        var code = (q.DieCut ? "KB-" : "BI-") + q.Number.Replace("BGB-", "").Replace("BGB", "");
        if (await _db.PackTools.AnyAsync(t => t.Code == code)) code += "-" + q.Id;
        var t = new PackTool { Code = code, Name = $"{(q.DieCut ? "Khuôn bế" : "Bản in")} {q.ProductName}", Kind = q.DieCut ? PackToolKind.DieCut : PackToolKind.Plate, CustomerId = q.CustomerId, ItemId = q.ItemId, QuoteId = q.Id, Cost = q.ToolingCost, Status = PackToolStatus.Planned, MadeDate = null, Note = $"Sinh từ báo giá {q.Number}" };
        _db.PackTools.Add(t); await _db.SaveChangesAsync();
        q.ToolId = t.Id;
        return t;
    }

    public record Alert(PackTool Tool, string Reason);

    public async Task<List<Alert>> AlertsAsync(int idleDays = 180)
    {
        var list = new List<Alert>(); var cut = DateTime.Today.AddDays(-idleDays);
        foreach (var t in await _db.PackTools.Include(x => x.Customer).AsNoTracking().Where(x => x.Status != PackToolStatus.Retired).ToListAsync())
        {
            if (Warning(t) is { } w) list.Add(new Alert(t, w));
            if (t.Status == PackToolStatus.Active && (t.LastUsedAt ?? t.MadeDate ?? DateTime.Today) < cut) list.Add(new Alert(t, $"Khuôn {t.Code} không dùng từ {(t.LastUsedAt ?? t.MadeDate)?.ToString("dd/MM/yyyy")} (hơn {idleDays} ngày)."));
            if (t.Status == PackToolStatus.Active && t.UncollectedCost > 0 && t.CustomerId != null) list.Add(new Alert(t, $"Khuôn {t.Code} còn {t.UncollectedCost:N0} đ chưa thu của khách hàng."));
        }
        return list;
    }
}
