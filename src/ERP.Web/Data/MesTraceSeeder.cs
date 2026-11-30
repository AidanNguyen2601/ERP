using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Data;

/// <summary>Danh mục nguyên nhân phế phẩm và quy tắc đặt mã lô / pallet mặc định (luôn nạp, chạy lại không trùng)</summary>
public static class MesTraceSeeder
{
    public static readonly (string Code, string Name, ScrapCategory Cat)[] Reasons =
    {
        ("NVL-LOI", "Nguyên vật liệu lỗi", ScrapCategory.Material), ("NVL-SAI-QC", "Nguyên vật liệu sai quy cách", ScrapCategory.Material),
        ("MAY-LOI", "Máy chạy lỗi / sai thông số", ScrapCategory.Machine), ("MAY-KET", "Kẹt máy làm hỏng sản phẩm", ScrapCategory.Machine),
        ("TT-SAI", "Thao tác sai", ScrapCategory.Operator), ("TT-RoI", "Rơi vỡ khi thao tác", ScrapCategory.Operator),
        ("QT-LOI", "Lỗi quy trình / bản vẽ", ScrapCategory.Process), ("KHAC", "Lý do khác", ScrapCategory.Other)
    };

    public static async Task SeedCatalogAsync(ErpDbContext db)
    {
        var have = (await db.ScrapReasons.Select(r => r.Code).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var r in Reasons.Where(r => !have.Contains(r.Code))) db.ScrapReasons.Add(new ScrapReason { Code = r.Code, Name = r.Name, Category = r.Cat });
        foreach (var k in Enum.GetValues<LotCodeKind>())
            if (!await db.LotCodeRules.AnyAsync(r => r.Kind == k)) db.LotCodeRules.Add(new LotCodeRule { Kind = k, Pattern = LotCodeService.Default(k) });
        if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync();
    }
}
