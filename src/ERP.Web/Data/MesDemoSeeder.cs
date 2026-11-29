using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Data;

/// <summary>Dữ liệu mẫu MES: phân cấp xưởng – chuyền – máy, khuôn / công cụ, nhóm tương đương, định biên và năng suất, đổi mã – vệ sinh, nhân sự gán công đoạn, lịch sử dừng máy, lịch ban đầu</summary>
public static class MesDemoSeeder
{
    public static async Task SeedAsync(IServiceProvider sp, ErpDbContext db, ILogger log)
    {
        if (!sp.GetRequiredService<IConfiguration>().GetValue("Database:SeedProcessDemo", true)) return;
        try
        {
            if (await db.ResourceStandards.AnyAsync()) return;
            var wcs = await db.WorkCenters.ToDictionaryAsync(w => w.Code);
            if (!wcs.TryGetValue("CAT", out var cat) || !wcs.TryGetValue("LR", out var lr) || !wcs.TryGetValue("SON", out var son)) return;
            wcs.TryGetValue("DG", out var dg);

            // xưởng
            var xsx = wcs.GetValueOrDefault("XSX") ?? new WorkCenter { Code = "XSX", Name = "Xưởng sản xuất chính", Department = "Xưởng sản xuất", Kind = ResourceKind.Workshop, HoursPerDay = 8, Efficiency = 100, IsActive = true };
            if (xsx.Id == 0) db.WorkCenters.Add(xsx);
            await db.SaveChangesAsync();
            foreach (var w in new[] { cat, lr, son }) { w.Kind = ResourceKind.Line; w.ParentId = xsx.Id; }
            if (dg != null) dg.Kind = ResourceKind.Line;
            cat.SetupMinutes = 15; cat.AltGroup = "CAT";
            lr.SetupMinutes = 10; lr.CleaningMinutes = 0;
            son.SetupMinutes = 20; son.CleaningMinutes = 45;
            if (dg != null) dg.SetupMinutes = 5;

            // chuyền dự phòng cùng nhóm tương đương, máy, khuôn, công cụ
            var cat2 = wcs.GetValueOrDefault("CAT2") ?? new WorkCenter { Code = "CAT2", Name = "Tổ cắt ván thủ công (dự phòng)", Department = "Xưởng sản xuất", Kind = ResourceKind.Line, ParentId = xsx.Id, HoursPerDay = 8, Efficiency = 80, Workers = 3, UnitsPerHour = 3, LaborRatePerHour = cat.LaborRatePerHour, OverheadRatePerHour = cat.OverheadRatePerHour, SetupMinutes = 10, AltGroup = "CAT" };
            var cnc = wcs.GetValueOrDefault("M-CNC1") ?? new WorkCenter { Code = "M-CNC1", Name = "Máy CNC cắt ván 2 đầu", Department = "Xưởng sản xuất", Kind = ResourceKind.Machine, ParentId = cat.Id, HoursPerDay = 8, Efficiency = 85, Workers = 1, UnitsPerHour = 6 };
            var mold = wcs.GetValueOrDefault("KH-DV01") ?? new WorkCenter { Code = "KH-DV01", Name = "Khuôn kẹp định vị tủ 3 cánh", Department = "Xưởng sản xuất", Kind = ResourceKind.Mold, ParentId = lr.Id, HoursPerDay = 8, Efficiency = 100, Workers = 1 };
            var gun = wcs.GetValueOrDefault("CC-SON01") ?? new WorkCenter { Code = "CC-SON01", Name = "Súng phun sơn PU", Department = "Xưởng sản xuất", Kind = ResourceKind.Tool, ParentId = son.Id, HoursPerDay = 8, Efficiency = 100, Workers = 1 };
            foreach (var w in new[] { cat2, cnc, mold, gun }) if (w.Id == 0) db.WorkCenters.Add(w);
            await db.SaveChangesAsync();
            var cncEq = await db.Equipments.FirstOrDefaultAsync(e => e.Code == "TB-CNC01");
            if (cncEq != null && cncEq.WorkCenterId == cat.Id) cncEq.WorkCenterId = cnc.Id;   // thiết bị CNC gắn với máy

            // định biên và năng suất định mức
            var items = await db.Items.Where(i => i.Code == "TP-THS3" || i.Code == "TP-BLV120" || i.Code == "TP-KS06").ToDictionaryAsync(i => i.Code);
            var stds = new List<ResourceStandard>
            {
                new() { WorkCenterId = cat.Id, Crew = 2, UnitsPerHour = 5, Note = "Định mức chung" }, new() { WorkCenterId = cat2.Id, Crew = 3, UnitsPerHour = 3 },
                new() { WorkCenterId = lr.Id, Crew = 4, UnitsPerHour = 2.5m, Note = "Định mức chung" }, new() { WorkCenterId = son.Id, Crew = 3, UnitsPerHour = 3 },
                new() { WorkCenterId = cnc.Id, Crew = 1, UnitsPerHour = 6 },
            };
            if (dg != null) stds.Add(new() { WorkCenterId = dg.Id, Crew = 2, UnitsPerHour = 8 });
            if (items.TryGetValue("TP-THS3", out var ths)) stds.Add(new() { WorkCenterId = lr.Id, ItemId = ths.Id, Crew = 4, UnitsPerHour = 2, Note = "Tủ 3 cánh lắp chậm hơn" });
            if (items.TryGetValue("TP-BLV120", out var blv)) stds.Add(new() { WorkCenterId = lr.Id, ItemId = blv.Id, Crew = 3, UnitsPerHour = 3.5m });
            db.ResourceStandards.AddRange(stds);

            // đổi mã & vệ sinh theo nhóm hàng
            var groups = await db.ItemGroups.ToListAsync();
            var tp = groups.FirstOrDefault(g => g.Code == "TP");
            db.ChangeoverRules.AddRange(
                new ChangeoverRule { WorkCenterId = son.Id, SetupMinutes = 20, CleaningMinutes = 45, Note = "Đổi màu sơn: vệ sinh súng phun, buồng sơn" },
                new ChangeoverRule { WorkCenterId = lr.Id, FromGroupId = tp?.Id, ToGroupId = tp?.Id, SetupMinutes = 10, CleaningMinutes = 0, Note = "Đổi đồ gá khi đổi mẫu" });

            // ưu tiên: lệnh có sẵn trong dữ liệu mẫu
            var urgent = await db.ProductionOrders.FirstOrDefaultAsync(p => p.Number == "LSX2611-0007");
            if (urgent != null) urgent.Priority = OrderPriority.High;
            await db.SaveChangesAsync();

            // phân bổ nhân sự / khuôn cho các công đoạn của lệnh đang làm
            var emps = await db.Employees.Where(e => e.IsActive && e.Department == "Xưởng sản xuất").OrderBy(e => e.Code).Take(6).ToListAsync();
            var running = await db.ProductionOrders.Include(p => p.Operations).Where(p => p.Status == ProductionStatus.InProgress).OrderBy(p => p.Id).FirstOrDefaultAsync();
            if (running != null)
                foreach (var op in running.Operations.OrderBy(o => o.Seq))
                {
                    if (op.WorkCenterId == lr.Id) op.ToolId = mold.Id;
                    if (op.WorkCenterId == son.Id) op.ToolId = gun.Id;
                    var need = op.WorkCenterId == lr.Id ? 4 : op.WorkCenterId == son.Id ? 3 : 2;
                    foreach (var e in emps.Take(Math.Min(need, emps.Count))) db.OperationCrews.Add(new OperationCrew { ProductionOperationId = op.Id, EmployeeId = e.Id });
                }

            // lịch sử dừng máy (tham khảo cho báo cáo thời gian dừng)
            var t = DateTime.Today;
            db.ResourceStatusLogs.AddRange(
                new ResourceStatusLog { WorkCenterId = cat.Id, State = ResourceState.Down, Reason = "Hỏng motor trục chính", StartedAt = t.AddDays(-4).AddHours(9), EndedAt = t.AddDays(-4).AddHours(13), UserName = "Hệ thống (mẫu)" },
                new ResourceStatusLog { WorkCenterId = son.Id, State = ResourceState.Down, Reason = "Mất điện", StartedAt = t.AddDays(-2).AddHours(14), EndedAt = t.AddDays(-2).AddHours(15.5), UserName = "Hệ thống (mẫu)" },
                new ResourceStatusLog { WorkCenterId = lr.Id, State = ResourceState.Down, Reason = "Thiếu người (nghỉ ốm)", StartedAt = t.AddDays(-1).AddHours(8), EndedAt = t.AddDays(-1).AddHours(10), UserName = "Hệ thống (mẫu)" },
                new ResourceStatusLog { WorkCenterId = cat.Id, State = ResourceState.Maintenance, Reason = "Bảo dưỡng định kỳ lưỡi cưa", StartedAt = t.AddDays(-7).AddHours(16), EndedAt = t.AddDays(-7).AddHours(17.5), UserName = "Hệ thống (mẫu)" });
            await db.SaveChangesAsync();

            // lịch ban đầu
            var sched = sp.GetRequiredService<CapacityScheduler>();
            var plan = await sched.PlanAsync(t.AddHours(8));
            await sched.ApplyAsync(plan, ScheduleTrigger.Manual, "Lập lịch ban đầu (dữ liệu mẫu)");
            log.LogInformation("Đã nạp dữ liệu mẫu MES.");
        }
        catch (Exception ex) { db.ChangeTracker.Clear(); log.LogWarning(ex, "Dữ liệu mẫu MES chưa nạp được: {Msg}", ex.Message); }
    }
}
