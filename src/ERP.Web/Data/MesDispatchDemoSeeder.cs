using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Data;

/// <summary>Dữ liệu mẫu điều độ: phát một lệnh sản xuất đang chạy xuống xưởng, chia theo mẻ</summary>
public static class MesDispatchDemoSeeder
{
    public static async Task SeedAsync(IServiceProvider sp, ErpDbContext db, ILogger log)
    {
        if (!sp.GetRequiredService<IConfiguration>().GetValue("Database:SeedProcessDemo", true)) return;
        try
        {
            if (await db.WorkJobs.AnyAsync()) return;
            var po = await db.ProductionOrders.Include(p => p.Operations).Include(p => p.Lines).Include(p => p.Outputs)
                .Where(p => (p.Status == ProductionStatus.Released || p.Status == ProductionStatus.InProgress) && p.Operations.Any(o => o.WorkCenterId != null))
                .OrderBy(p => p.DueDate).FirstOrDefaultAsync();
            if (po == null) return;
            var svc = sp.GetRequiredService<DispatchService>();
            await svc.DispatchAsync(po, new DispatchOptions(Math.Max(1, Math.Ceiling(po.Quantity / 2)), false));
        }
        catch (Exception ex) { log.LogWarning(ex, "Không tạo được dữ liệu mẫu điều độ"); }
    }
}
