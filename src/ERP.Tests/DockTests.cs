using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class DockTests
{
    private readonly ErpFixture _f;
    public DockTests(ErpFixture f) => _f = f;

    [Fact]
    public void LateMinutes_OnlyCountsBeyondGrace()
    {
        var s = new DateTime(2026, 6, 1, 9, 0, 0);
        Assert.Equal(0, DockService.LateMinutes(new DockAppointment { Start = s }, 15));
        Assert.Equal(0, DockService.LateMinutes(new DockAppointment { Start = s, ArrivedAt = s.AddMinutes(-20) }, 15));
        Assert.Equal(0, DockService.LateMinutes(new DockAppointment { Start = s, ArrivedAt = s.AddMinutes(15) }, 15));
        Assert.Equal(40, DockService.LateMinutes(new DockAppointment { Start = s, ArrivedAt = s.AddMinutes(40) }, 15));
    }

    [Fact]
    public async Task Flow_BookClashCheckInDockComplete_AndNoShow()
    {
        if (!_f.Enabled) return;
        await _f.LoginAsync("admin");
        using var scope = _f.Factory!.Services.CreateScope();
        var sp = scope.ServiceProvider; var db = sp.GetRequiredService<ErpDbContext>(); var svc = sp.GetRequiredService<DockService>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            await db.DockAppointments.ExecuteDeleteAsync();   // bỏ lịch của dữ liệu mẫu (hoàn tác cùng giao dịch) để đếm "xe không đến" không phụ thuộc ngày chạy
            var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
            var wh = new Warehouse { Code = "DK" + tag, Name = "Kho dock" }; var v1 = new Partner { Code = "DV" + tag, Name = "NCC A " + tag, IsVendor = true }; var v2 = new Partner { Code = "DW" + tag, Name = "NCC B " + tag, IsVendor = true };
            db.AddRange(wh, v1, v2); await db.SaveChangesAsync();
            var inDoor = await svc.SaveDoorAsync(new DockDoor { WarehouseId = wh.Id, Code = "C1", Direction = DockDirection.Inbound });
            var outDoor = await svc.SaveDoorAsync(new DockDoor { WarehouseId = wh.Id, Code = "C2", Direction = DockDirection.Outbound });
            await Assert.ThrowsAsync<BusinessException>(() => svc.SaveDoorAsync(new DockDoor { WarehouseId = wh.Id, Code = "C1" }));    // trùng mã

            var day = DateTime.Today.AddDays(1); var open = await svc.OpenHourAsync();
            var t9 = day.AddHours(9);
            var a = await svc.BookAsync(new DockAppointment { DoorId = inDoor.Id, Direction = DockDirection.Inbound, PartnerId = v1.Id, Start = t9, End = t9.AddHours(1), Plate = "51c-123.45" });
            Assert.Equal("51C-123.45", a.Plate); Assert.StartsWith("LH", a.Number);
            await Assert.ThrowsAsync<BusinessException>(() => svc.BookAsync(new DockAppointment { DoorId = inDoor.Id, Direction = DockDirection.Inbound, Start = t9.AddMinutes(30), End = t9.AddMinutes(90) }));   // trùng giờ
            await Assert.ThrowsAsync<BusinessException>(() => svc.BookAsync(new DockAppointment { DoorId = outDoor.Id, Direction = DockDirection.Inbound, Start = t9, End = t9.AddHours(1) }));                 // sai chiều cửa
            await Assert.ThrowsAsync<BusinessException>(() => svc.BookAsync(new DockAppointment { DoorId = inDoor.Id, Direction = DockDirection.Inbound, Start = day.AddHours(2), End = day.AddHours(3) }));      // ngoài giờ làm việc
            await Assert.ThrowsAsync<BusinessException>(() => svc.BookAsync(new DockAppointment { DoorId = inDoor.Id, Direction = DockDirection.Inbound, Start = DateTime.Today.AddDays(-1).AddHours(9), End = DateTime.Today.AddDays(-1).AddHours(10) }));   // ngày đã qua
            var slots = await svc.FreeSlotsAsync(day, DockDirection.Inbound, wh.Id, 60);
            Assert.DoesNotContain(slots, s => s.Start == t9); Assert.Contains(slots, s => s.Start == t9.AddHours(1) && s.FreeDoors.Any(d => d.Id == inDoor.Id));
            Assert.DoesNotContain(slots.SelectMany(s => s.FreeDoors), d => d.Id == outDoor.Id);

            await Assert.ThrowsAsync<BusinessException>(() => svc.StartAsync(a.Id));      // chưa check-in
            await svc.CheckInAsync(a.Id, t9.AddMinutes(40)); Assert.Equal(DockStatus.CheckedIn, a.Status); Assert.Equal(40, DockService.LateMinutes(a, 15));
            await Assert.ThrowsAsync<BusinessException>(() => svc.CancelAsync(a.Id));      // xe đã đến
            await svc.StartAsync(a.Id, t9.AddMinutes(50));
            await svc.CompleteAsync(a.Id, t9.AddMinutes(110)); Assert.Equal(DockStatus.Completed, a.Status);

            // xe không đến
            var b = await svc.BookAsync(new DockAppointment { DoorId = inDoor.Id, Direction = DockDirection.Inbound, PartnerId = v2.Id, Start = day.AddHours(13), End = day.AddHours(14) });
            Assert.Equal(0, await svc.EvaluateAsync(day.AddHours(13).AddMinutes(30)));
            Assert.Contains(await svc.LateOpenAsync(day.AddHours(13).AddMinutes(30)), x => x.Id == b.Id);
            Assert.True(await svc.EvaluateAsync(day.AddHours(16)) >= 1); Assert.Equal(DockStatus.NoShow, b.Status);

            var perf = await svc.PerformanceAsync(day, day);
            var pa = perf.Single(x => x.Name == v1.Name); Assert.Equal(1, pa.Visits); Assert.Equal(1, pa.Late); Assert.Equal(40m, pa.AvgLateMinutes); Assert.Equal(60m, pa.AvgDwellMinutes); Assert.Equal(0m, pa.OnTimePct);
            var pb = perf.Single(x => x.Name == v2.Name); Assert.Equal(1, pb.NoShow);
        }
        finally { await tx.RollbackAsync(); }
    }
}
