using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;

namespace ERP.Web.Data;

/// <summary>Dữ liệu mẫu: SOP, kỹ năng và điều kiện tay nghề, đơn giá lương sản phẩm</summary>
public static class MesQualitySeeder
{
    public static async Task SeedDemoAsync(IServiceProvider sp, ErpDbContext db, ILogger log)
    {
        if (!sp.GetRequiredService<IConfiguration>().GetValue("Database:SeedProcessDemo", true)) return;
        try
        {
            if (!await db.Skills.AnyAsync())
            {
                var skills = new[] { new Skill { Code = "VH-CAT", Name = "Vận hành máy cắt ván" }, new Skill { Code = "SON-PU", Name = "Sơn PU" }, new Skill { Code = "ATLD", Name = "An toàn lao động" } };
                db.Skills.AddRange(skills); await db.SaveChangesAsync();
                var emps = await db.Employees.Where(e => e.IsActive).OrderBy(e => e.Code).Take(6).ToListAsync();
                for (var i = 0; i < emps.Count; i++)
                {
                    db.EmployeeSkills.Add(new EmployeeSkill { EmployeeId = emps[i].Id, SkillId = skills[2].Id, Level = 3, CertNo = "ATLD-" + (100 + i), IssuedDate = DateTime.Today.AddMonths(-10), ExpiryDate = DateTime.Today.AddMonths(i == 0 ? 0 : 14) });
                    if (i % 2 == 0) db.EmployeeSkills.Add(new EmployeeSkill { EmployeeId = emps[i].Id, SkillId = skills[0].Id, Level = 2 + i % 3 });
                    if (i % 3 == 0) db.EmployeeSkills.Add(new EmployeeSkill { EmployeeId = emps[i].Id, SkillId = skills[1].Id, Level = 3 });
                }
                var cat = await db.WorkCenters.FirstOrDefaultAsync(w => w.Code == "CAT"); var son = await db.WorkCenters.FirstOrDefaultAsync(w => w.Code == "SON");
                if (cat != null) db.SkillRequirements.Add(new SkillRequirement { SkillId = skills[0].Id, WorkCenterId = cat.Id, MinLevel = 2 });
                if (son != null) db.SkillRequirements.Add(new SkillRequirement { SkillId = skills[1].Id, WorkCenterId = son.Id, MinLevel = 3 });
                await db.SaveChangesAsync();
            }
            if (!await db.Sops.AnyAsync())
            {
                var son = await db.WorkCenters.FirstOrDefaultAsync(w => w.Code == "SON");
                var sop = new Sop { Code = "SOP-SON-01", Title = "Sơn PU bề mặt gỗ", Version = 1, WorkCenterId = son?.Id, EffectiveFrom = DateTime.Today.AddMonths(-1), RequireAck = false };
                var steps = new[] { "!Đeo khẩu trang than hoạt tính, kính và găng tay trước khi vào buồng sơn", "Kiểm tra nhiệt độ buồng sơn 18–32 °C và độ ẩm 40–75 %", "Pha sơn theo tỷ lệ phiếu pha, khuấy đều 3 phút", "Phun lớp lót, chờ khô 20 phút", "Phun lớp phủ, kiểm tra độ phủ và vết chảy", "!Ghi nhiệt độ buồng sơn vào màn hình xưởng mỗi 30 phút" };
                sop.Steps = steps.Select((t, i) => new SopStep { Seq = i + 1, IsCritical = t.StartsWith('!'), Text = t.TrimStart('!') }).ToList();
                db.Sops.Add(sop);
                db.Sops.Add(new Sop { Code = "SOP-CHUNG-01", Title = "Quy tắc an toàn chung tại xưởng", Version = 1, EffectiveFrom = DateTime.Today.AddMonths(-2), Steps = new[] { "!Mang đồ bảo hộ đúng quy định", "Giữ lối đi thông thoáng, không để vật tư dưới sàn", "Báo ngay quản lý khi máy có tiếng ồn hoặc mùi lạ" }.Select((t, i) => new SopStep { Seq = i + 1, IsCritical = t.StartsWith('!'), Text = t.TrimStart('!') }).ToList() });
                await db.SaveChangesAsync();
            }
            if (!await db.PieceRateRules.AnyAsync())
            {
                db.PieceRateRules.Add(new PieceRateRule { OperationName = null, ItemId = null, Rate = 3000, EffectiveFrom = DateTime.Today.AddMonths(-1), Note = "Đơn giá chung / sản phẩm đạt" });
                await db.SaveChangesAsync();
            }
        }
        catch (Exception ex) { log.LogWarning(ex, "Không tạo được dữ liệu mẫu chất lượng / nhân công"); }
    }
}
