using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record DockSlot(DateTime Start, DateTime End, List<DockDoor> FreeDoors);

public record DockPartnerStat(string Name, int Visits, int Late, int NoShow, decimal AvgLateMinutes, decimal AvgDwellMinutes)
{
    public decimal OnTimePct => Visits == 0 ? 0 : Math.Round((Visits - Late) * 100m / Visits, 1);
}

/// <summary>
/// Đặt lịch nhận / giao hàng tại cửa kho: mỗi cửa một lịch, không trùng khung giờ, trong giờ làm việc của kho;
/// xe đến thì check-in (so với giờ hẹn để biết đến muộn), bắt đầu và kết thúc bốc dỡ; xe quá giờ không đến tự chuyển "không đến".
/// </summary>
public class DockService
{
    private readonly ErpDbContext _db; private readonly SettingsService _set; private readonly CurrentUser _user;
    public DockService(ErpDbContext db, SettingsService set, CurrentUser user) { _db = db; _set = set; _user = user; }

    public async Task<int> OpenHourAsync() => (int)await _set.DecAsync("Dock.OpenHour", 7);
    public async Task<int> CloseHourAsync() => (int)await _set.DecAsync("Dock.CloseHour", 17);
    public async Task<int> GraceMinutesAsync() => (int)await _set.DecAsync("Dock.GraceMinutes", 15);
    public async Task<int> NoShowMinutesAsync() => (int)await _set.DecAsync("Dock.NoShowMinutes", 120);
    public async Task<int> SlotMinutesAsync() => (int)await _set.DecAsync("Dock.SlotMinutes", 60);

    private static bool Active(DockStatus s) => s is DockStatus.Booked or DockStatus.CheckedIn or DockStatus.Docked;

    public async Task<DockDoor> SaveDoorAsync(DockDoor m)
    {
        if (string.IsNullOrWhiteSpace(m.Code)) throw new BusinessException("Nhập mã cửa.");
        if (!await _db.Warehouses.AnyAsync(w => w.Id == m.WarehouseId)) throw new BusinessException("Chọn kho.");
        m.Code = m.Code.Trim();
        if (await _db.DockDoors.AnyAsync(d => d.WarehouseId == m.WarehouseId && d.Code == m.Code && d.Id != m.Id)) throw new BusinessException($"Kho đã có cửa {m.Code}.");
        if (m.Id == 0) _db.DockDoors.Add(m);
        else { var t = await _db.DockDoors.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy cửa."); t.Code = m.Code; t.Name = m.Name; t.Direction = m.Direction; t.IsActive = m.IsActive; t.WarehouseId = m.WarehouseId; }
        await _db.SaveChangesAsync(); return m;
    }

    /// <summary>Kiểm tra khung giờ hợp lệ và chưa bị cửa khác lịch trùng</summary>
    private async Task ValidateSlotAsync(DockDoor door, DockDirection dir, DateTime start, DateTime end, int? ignoreId)
    {
        if (end <= start) throw new BusinessException("Giờ kết thúc phải sau giờ bắt đầu.");
        if (start.Date != end.Date) throw new BusinessException("Lịch hẹn phải nằm trong một ngày.");
        var open = await OpenHourAsync(); var close = await CloseHourAsync();
        if (start.TimeOfDay < TimeSpan.FromHours(open) || end.TimeOfDay > TimeSpan.FromHours(close)) throw new BusinessException($"Chỉ nhận lịch trong giờ làm việc của kho ({open}h – {close}h).");
        if (!door.IsActive) throw new BusinessException($"Cửa {door.Code} đã ngừng sử dụng.");
        if (door.Direction != DockDirection.Both && door.Direction != dir) throw new BusinessException($"Cửa {door.Code} chỉ dùng cho {door.Direction.GetDisplayName().ToLower()}.");
        var clash = await _db.DockAppointments.Where(a => a.DoorId == door.Id && a.Id != (ignoreId ?? 0) && (a.Status == DockStatus.Booked || a.Status == DockStatus.CheckedIn || a.Status == DockStatus.Docked) && a.Start < end && a.End > start).FirstOrDefaultAsync();
        if (clash != null) throw new BusinessException($"Cửa {door.Code} đã có lịch {clash.Number} từ {clash.Start:HH:mm} đến {clash.End:HH:mm}.");
    }

    public async Task<DockAppointment> BookAsync(DockAppointment m)
    {
        var door = await _db.DockDoors.FindAsync(m.DoorId) ?? throw new BusinessException("Chọn cửa.");
        if (m.Start < DateTime.Now.AddMinutes(-5) && m.Start.Date < DateTime.Today) throw new BusinessException("Không đặt lịch cho ngày đã qua.");
        await ValidateSlotAsync(door, m.Direction, m.Start, m.End, null);
        if (m.PartnerId != null && !await _db.Partners.AnyAsync(p => p.Id == m.PartnerId)) throw new BusinessException("Đối tác không hợp lệ.");
        if (m.PurchaseOrderId != null) { var po = await _db.PurchaseOrders.FindAsync(m.PurchaseOrderId) ?? throw new BusinessException("Không tìm thấy đơn mua."); if (m.PartnerId == null) m.PartnerId = po.VendorId; }
        m.Id = 0; m.Status = DockStatus.Booked; m.CreatedById = _user.Id; m.Plate = m.Plate?.Trim().ToUpper();
        m.Number = await DocNumbers.NextAsync(_db.DockAppointments.Select(x => x.Number), "LH", m.Start);
        _db.DockAppointments.Add(m); await _db.SaveChangesAsync(); return m;
    }

    public async Task RescheduleAsync(int id, int doorId, DateTime start, DateTime end)
    {
        var a = await _db.DockAppointments.FindAsync(id) ?? throw new BusinessException("Không tìm thấy lịch hẹn.");
        if (a.Status != DockStatus.Booked) throw new BusinessException("Chỉ đổi giờ được lịch chưa có xe đến.");
        var door = await _db.DockDoors.FindAsync(doorId) ?? throw new BusinessException("Chọn cửa.");
        await ValidateSlotAsync(door, a.Direction, start, end, id); a.DoorId = doorId; a.Start = start; a.End = end; await _db.SaveChangesAsync();
    }

    public async Task<DockAppointment> CheckInAsync(int id, DateTime? now = null)
    {
        var a = await _db.DockAppointments.FindAsync(id) ?? throw new BusinessException("Không tìm thấy lịch hẹn.");
        if (a.Status is not (DockStatus.Booked or DockStatus.NoShow)) throw new BusinessException("Lịch hẹn không ở trạng thái chờ xe đến.");
        a.ArrivedAt = now ?? DateTime.Now; a.Status = DockStatus.CheckedIn; await _db.SaveChangesAsync(); return a;
    }

    public async Task<DockAppointment> StartAsync(int id, DateTime? now = null)
    {
        var a = await _db.DockAppointments.FindAsync(id) ?? throw new BusinessException("Không tìm thấy lịch hẹn.");
        if (a.Status != DockStatus.CheckedIn) throw new BusinessException("Xe phải check-in trước khi bắt đầu bốc dỡ.");
        var busy = await _db.DockAppointments.AnyAsync(x => x.DoorId == a.DoorId && x.Id != id && x.Status == DockStatus.Docked);
        if (busy) throw new BusinessException("Cửa đang có xe khác bốc dỡ.");
        a.StartedAt = now ?? DateTime.Now; a.Status = DockStatus.Docked; await _db.SaveChangesAsync(); return a;
    }

    public async Task<DockAppointment> CompleteAsync(int id, DateTime? now = null)
    {
        var a = await _db.DockAppointments.FindAsync(id) ?? throw new BusinessException("Không tìm thấy lịch hẹn.");
        if (a.Status != DockStatus.Docked) throw new BusinessException("Chỉ hoàn thành lịch xe đang bốc dỡ.");
        a.FinishedAt = now ?? DateTime.Now; a.Status = DockStatus.Completed; await _db.SaveChangesAsync(); return a;
    }

    public async Task CancelAsync(int id)
    {
        var a = await _db.DockAppointments.FindAsync(id) ?? throw new BusinessException("Không tìm thấy lịch hẹn.");
        if (a.Status is not (DockStatus.Booked or DockStatus.NoShow)) throw new BusinessException("Xe đã đến, không hủy được lịch.");
        a.Status = DockStatus.Cancelled; await _db.SaveChangesAsync();
    }

    /// <summary>Đến muộn (phút) so với giờ hẹn, tính sau thời gian châm chước; 0 nếu đúng giờ hoặc chưa đến</summary>
    public static int LateMinutes(DockAppointment a, int grace) => a.ArrivedAt == null ? 0 : Math.Max(0, (int)(a.ArrivedAt.Value - a.Start).TotalMinutes) is var m && m > grace ? m : 0;

    /// <summary>Lịch chưa có xe đến mà đã quá giờ hẹn cộng thời gian châm chước (xe đến muộn / sắp là không đến)</summary>
    public async Task<List<DockAppointment>> LateOpenAsync(DateTime now)
    {
        var grace = await GraceMinutesAsync();
        return (await _db.DockAppointments.AsNoTracking().Include(a => a.Door).Include(a => a.Partner).Where(a => a.Status == DockStatus.Booked && a.Start < now).ToListAsync())
            .Where(a => (now - a.Start).TotalMinutes > grace).OrderBy(a => a.Start).ToList();
    }

    /// <summary>Chuyển các lịch quá giờ hẹn quá lâu mà xe chưa đến thành "xe không đến"</summary>
    public async Task<int> EvaluateAsync(DateTime? now = null)
    {
        var t = now ?? DateTime.Now; var lim = await NoShowMinutesAsync(); var n = 0;
        foreach (var a in await _db.DockAppointments.Where(x => x.Status == DockStatus.Booked && x.Start < t).ToListAsync())
            if ((t - a.Start).TotalMinutes >= lim) { a.Status = DockStatus.NoShow; n++; }
        if (n > 0) await _db.SaveChangesAsync(); return n;
    }

    /// <summary>Các khung giờ còn trống trong ngày: mỗi khung liệt kê những cửa còn trống</summary>
    public async Task<List<DockSlot>> FreeSlotsAsync(DateTime day, DockDirection dir, int? warehouseId, int? minutes = null)
    {
        var len = minutes ?? await SlotMinutesAsync(); if (len < 10) len = 10;
        var open = await OpenHourAsync(); var close = await CloseHourAsync(); var d = day.Date;
        var doors = await _db.DockDoors.AsNoTracking().Where(x => x.IsActive && (x.Direction == DockDirection.Both || x.Direction == dir) && (warehouseId == null || x.WarehouseId == warehouseId)).OrderBy(x => x.Code).ToListAsync();
        var ids = doors.Select(x => x.Id).ToList();
        var booked = await _db.DockAppointments.AsNoTracking().Where(a => ids.Contains(a.DoorId) && a.Start >= d && a.Start < d.AddDays(1) && (a.Status == DockStatus.Booked || a.Status == DockStatus.CheckedIn || a.Status == DockStatus.Docked)).ToListAsync();
        var res = new List<DockSlot>();
        for (var s = d.AddHours(open); s.AddMinutes(len) <= d.AddHours(close); s = s.AddMinutes(len))
        {
            var e = s.AddMinutes(len); var free = doors.Where(x => !booked.Any(a => a.DoorId == x.Id && a.Start < e && a.End > s)).ToList();
            if (free.Count > 0) res.Add(new DockSlot(s, e, free));
        }
        return res;
    }

    public async Task<List<DockPartnerStat>> PerformanceAsync(DateTime from, DateTime to)
    {
        var grace = await GraceMinutesAsync(); var f = from.Date; var t = to.Date.AddDays(1);
        var list = await _db.DockAppointments.AsNoTracking().Include(a => a.Partner).Where(a => a.Start >= f && a.Start < t && (a.Status == DockStatus.Completed || a.Status == DockStatus.Docked || a.Status == DockStatus.CheckedIn || a.Status == DockStatus.NoShow)).ToListAsync();
        return list.GroupBy(a => a.Partner?.Name ?? "(không rõ)").Select(g =>
        {
            var arrived = g.Where(a => a.ArrivedAt != null).ToList(); var lates = arrived.Select(a => LateMinutes(a, grace)).Where(m => m > 0).ToList();
            var dwell = g.Where(a => a.StartedAt != null && a.FinishedAt != null).Select(a => (decimal)(a.FinishedAt!.Value - a.StartedAt!.Value).TotalMinutes).ToList();
            return new DockPartnerStat(g.Key, g.Count(), lates.Count + g.Count(a => a.Status == DockStatus.NoShow), g.Count(a => a.Status == DockStatus.NoShow), lates.Count == 0 ? 0 : Math.Round((decimal)lates.Average(), 1), dwell.Count == 0 ? 0 : Math.Round(dwell.Average(), 1));
        }).OrderByDescending(s => s.Visits).ToList();
    }
}
