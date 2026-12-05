using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using Xunit;

namespace ERP.Tests;

/// <summary>Gửi form thật (đăng nhập, antiforgery, model binding) cho An toàn lao động và Lịch cửa kho.</summary>
[Collection("erp")]
public class SafetyDockHttpTests
{
    private readonly ErpFixture _f;
    public SafetyDockHttpTests(ErpFixture f) => _f = f;

    private static bool Ok(HttpResponseMessage r) => (int)r.StatusCode is >= 200 and < 400;
    private static string D(DateTime d) => d.ToString("yyyy-MM-dd");

    [Fact]
    public async Task Safety_Incident_Equipment_Ppe_Training_ThroughHttp()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
        var empId = await _f.WithDbAsync(async db =>
        {
            var e = new Employee { Code = "AT" + tag, FullName = "NV an toàn " + tag, Department = "SX" };
            db.Employees.Add(e); await db.SaveChangesAsync(); return e.Id;
        });
        var today = D(DateTime.Today);

        // Sự cố: báo cáo rồi đóng
        var r = await _f.PostAsync(admin, "/Safety/Incidents", "/Safety/Report",
            ("Date", today), ("Kind", ((int)IncidentKind.NearMiss).ToString()), ("Severity", ((int)IncidentSeverity.Minor).ToString()),
            ("Location", "Xưởng " + tag), ("EmployeeId", empId.ToString()), ("Description", "Suýt trượt " + tag), ("LostDays", "0"));
        Assert.True(Ok(r), "Report → " + (int)r.StatusCode);
        var inc = await _f.WithDbAsync(db => db.SafetyIncidents.AsNoTracking().FirstAsync(i => i.Location == "Xưởng " + tag));
        Assert.Equal(IncidentStatus.Open, inc.Status); Assert.False(string.IsNullOrEmpty(inc.Number));
        r = await _f.PostAsync(admin, "/Safety/Incidents", $"/Safety/CloseIncident/{inc.Id}", ("cause", "Sàn ướt"), ("corrective", "Đặt biển cảnh báo"));
        Assert.True(Ok(r), "CloseIncident → " + (int)r.StatusCode);
        Assert.Equal(IncidentStatus.Closed, (await _f.WithDbAsync(db => db.SafetyIncidents.AsNoTracking().FirstAsync(i => i.Id == inc.Id))).Status);

        // Thiết bị PCCC: lưu rồi kiểm tra
        r = await _f.PostAsync(admin, "/Safety/Equipment", "/Safety/SaveEquipment",
            ("Code", "BC" + tag), ("Kind", ((int)FireEquipmentKind.Extinguisher).ToString()), ("Location", "Cổng " + tag),
            ("InspectEveryDays", "30"), ("InstalledDate", today), ("IsActive", "true"), ("LastPassed", "true"));
        Assert.True(Ok(r), "SaveEquipment → " + (int)r.StatusCode);
        var eq = await _f.WithDbAsync(db => db.FireEquipments.AsNoTracking().FirstAsync(e => e.Code == "BC" + tag));
        r = await _f.PostAsync(admin, "/Safety/Equipment", $"/Safety/Inspect/{eq.Id}", ("date", today), ("passed", "true"), ("note", "Tốt"));
        Assert.True(Ok(r), "Inspect → " + (int)r.StatusCode);
        eq = await _f.WithDbAsync(db => db.FireEquipments.AsNoTracking().FirstAsync(e => e.Id == eq.Id));
        Assert.Equal(DateTime.Today, eq.LastInspected?.Date);
        Assert.True(await _f.WithDbAsync(db => db.FireInspections.AnyAsync(i => i.EquipmentId == eq.Id)));

        // Trang bị bảo hộ: cấp rồi thu hồi
        r = await _f.PostAsync(admin, "/Safety/Ppe", "/Safety/IssuePpe", ("EmployeeId", empId.ToString()), ("Item", "Mũ " + tag), ("Quantity", "1"), ("IssuedDate", today));
        Assert.True(Ok(r), "IssuePpe → " + (int)r.StatusCode);
        var ppe = await _f.WithDbAsync(db => db.PpeIssues.AsNoTracking().FirstAsync(p => p.Item == "Mũ " + tag));
        r = await _f.PostAsync(admin, "/Safety/Ppe", $"/Safety/ReturnPpe/{ppe.Id}");
        Assert.True(Ok(r), "ReturnPpe → " + (int)r.StatusCode);
        Assert.NotNull((await _f.WithDbAsync(db => db.PpeIssues.AsNoTracking().FirstAsync(p => p.Id == ppe.Id))).ReturnedDate);

        // Huấn luyện
        r = await _f.PostAsync(admin, "/Safety/Training", "/Safety/AddTraining", ("EmployeeId", empId.ToString()), ("Course", "PCCC " + tag), ("TrainedDate", today), ("ExpiryDate", D(DateTime.Today.AddYears(1))));
        Assert.True(Ok(r), "AddTraining → " + (int)r.StatusCode);
        Assert.True(await _f.WithDbAsync(db => db.SafetyTrainings.AnyAsync(t => t.Course == "PCCC " + tag)));
    }

    [Fact]
    public async Task Dock_Door_Book_CheckIn_Start_Complete_ThroughHttp()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
        var whId = await _f.WithDbAsync(db => db.Warehouses.Where(w => w.IsActive && w.ConsignmentPartnerId == null).OrderBy(w => w.Id).Select(w => w.Id).FirstAsync());

        var r = await _f.PostAsync(admin, "/Dock/Doors", "/Dock/SaveDoor", ("WarehouseId", whId.ToString()), ("Code", "C" + tag), ("Name", "Cửa " + tag), ("Direction", ((int)DockDirection.Both).ToString()), ("IsActive", "true"));
        Assert.True(Ok(r), "SaveDoor → " + (int)r.StatusCode);
        var door = await _f.WithDbAsync(db => db.DockDoors.AsNoTracking().FirstAsync(d => d.Code == "C" + tag));

        // Ngày làm việc xa trong tương lai để không đụng lịch khác; giờ trong khung mở cửa mặc định
        var day = DateTime.Today.AddDays(30 + Random.Shared.Next(0, 300));
        r = await _f.PostAsync(admin, "/Dock", "/Dock/Book", ("DoorId", door.Id.ToString()), ("Direction", ((int)DockDirection.Inbound).ToString()),
            ("day", D(day)), ("startTime", "09:00"), ("minutes", "60"), ("Plate", "51C-" + tag), ("Driver", "Tài xế " + tag));
        Assert.True(Ok(r), "Book → " + (int)r.StatusCode);
        var a = await _f.WithDbAsync(db => db.DockAppointments.AsNoTracking().FirstAsync(x => x.Plate == "51C-" + tag));
        Assert.Equal(DockStatus.Booked, a.Status); Assert.Equal(day.Date.AddHours(9), a.Start); Assert.Equal(a.Start.AddMinutes(60), a.End);

        // Đặt trùng khung giờ trên cùng cửa phải bị từ chối, không tạo thêm lịch
        await _f.PostAsync(admin, "/Dock", "/Dock/Book", ("DoorId", door.Id.ToString()), ("Direction", ((int)DockDirection.Inbound).ToString()),
            ("day", D(day)), ("startTime", "09:30"), ("minutes", "60"), ("Plate", "DUP-" + tag));
        Assert.False(await _f.WithDbAsync(db => db.DockAppointments.AnyAsync(x => x.Plate == "DUP-" + tag)));

        foreach (var (what, expect) in new[] { ("checkin", DockStatus.CheckedIn), ("start", DockStatus.Docked), ("done", DockStatus.Completed) })
        {
            r = await _f.PostAsync(admin, "/Dock", $"/Dock/Action/{a.Id}", ("what", what), ("day", D(day)));
            Assert.True(Ok(r), what + " → " + (int)r.StatusCode);
            Assert.Equal(expect, (await _f.WithDbAsync(db => db.DockAppointments.AsNoTracking().FirstAsync(x => x.Id == a.Id))).Status);
        }
    }
}
