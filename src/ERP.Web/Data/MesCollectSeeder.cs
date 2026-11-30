using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;

namespace ERP.Web.Data;

/// <summary>Danh mục nguyên nhân dừng mặc định (luôn nạp) và dữ liệu mẫu thiết bị, thông số quy trình</summary>
public static class MesCollectSeeder
{
    public static readonly (string Code, string Name, DowntimeCategory Cat, int Order)[] Reasons =
    {
        ("HONG-DIEN", "Hỏng điện / điều khiển", DowntimeCategory.Breakdown, 10), ("HONG-CO", "Hỏng cơ khí / kẹt máy", DowntimeCategory.Breakdown, 11), ("MAT-DIEN", "Mất điện", DowntimeCategory.Breakdown, 12),
        ("BT-KH", "Bảo trì theo kế hoạch", DowntimeCategory.Planned, 20), ("BT-HANG-NGAY", "Bảo dưỡng hằng ngày", DowntimeCategory.Planned, 21),
        ("THIEU-NVL", "Chờ nguyên vật liệu", DowntimeCategory.Material, 30), ("THIEU-BTP", "Chờ bán thành phẩm", DowntimeCategory.Material, 31),
        ("DOI-MA", "Đổi mã hàng / đổi khuôn", DowntimeCategory.Changeover, 40), ("VE-SINH", "Vệ sinh dây chuyền", DowntimeCategory.Changeover, 41),
        ("CHO-QC", "Chờ kiểm tra chất lượng", DowntimeCategory.Quality, 50), ("LOI-CL", "Xử lý lỗi chất lượng", DowntimeCategory.Quality, 51),
        ("THIEU-NHAN-LUC", "Thiếu nhân lực", DowntimeCategory.Labor, 60), ("NGHI-GIUA-CA", "Nghỉ giữa ca / họp", DowntimeCategory.Labor, 61),
        ("KHAC", "Lý do khác", DowntimeCategory.Other, 90)
    };

    public static async Task SeedReasonsAsync(ErpDbContext db)
    {
        var have = (await db.DowntimeReasons.Select(r => r.Code).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var r in Reasons.Where(r => !have.Contains(r.Code))) db.DowntimeReasons.Add(new DowntimeReason { Code = r.Code, Name = r.Name, Category = r.Cat, SortOrder = r.Order });
        if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync();
    }

    public static async Task SeedDemoAsync(IServiceProvider sp, ErpDbContext db, ILogger log)
    {
        if (!sp.GetRequiredService<IConfiguration>().GetValue("Database:SeedProcessDemo", true)) return;
        try
        {
            if (await db.MesDevices.AnyAsync()) return;
            var wcs = await db.WorkCenters.Where(w => w.Kind == ResourceKind.Line || w.Kind == ResourceKind.Machine).ToDictionaryAsync(w => w.Code);
            WorkCenter? W(string c) => wcs.GetValueOrDefault(c);
            if (W("CAT") != null) db.MesDevices.Add(new MesDevice { Code = "PLC-CAT1", Name = "PLC dây chuyền cắt", Kind = DeviceKind.Plc, WorkCenterId = W("CAT")!.Id, Protocol = "Modbus TCP qua gateway", OfflineAfterSeconds = 300 });
            if (W("LR") != null) db.MesDevices.Add(new MesDevice { Code = "CNT-LR1", Name = "Bộ đếm sản phẩm chuyền lắp ráp", Kind = DeviceKind.Counter, WorkCenterId = W("LR")!.Id, Protocol = "HTTP", OfflineAfterSeconds = 300 });
            if (W("SON") != null)
            {
                db.MesDevices.Add(new MesDevice { Code = "SNS-SON1", Name = "Cảm biến nhiệt độ / độ ẩm buồng sơn", Kind = DeviceKind.Sensor, WorkCenterId = W("SON")!.Id, Protocol = "MQTT qua gateway", OfflineAfterSeconds = 600 });
                db.ProcessSpecs.Add(new ProcessSpec { WorkCenterId = W("SON")!.Id, Parameter = "Nhiệt độ", Unit = "°C", MinValue = 18, MaxValue = 32 });
                db.ProcessSpecs.Add(new ProcessSpec { WorkCenterId = W("SON")!.Id, Parameter = "Độ ẩm", Unit = "%", MinValue = 40, MaxValue = 75 });
            }
            db.MesDevices.Add(new MesDevice { Code = "CAN-01", Name = "Cân điện tử khu thành phẩm", Kind = DeviceKind.Scale, Protocol = "API phiếu cân", OfflineAfterSeconds = 3600 });
            await db.SaveChangesAsync();
        }
        catch (Exception ex) { log.LogWarning(ex, "Không tạo được dữ liệu mẫu thu thập dữ liệu"); }
    }
}
