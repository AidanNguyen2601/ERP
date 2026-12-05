using System.ComponentModel.DataAnnotations;

namespace ERP.Web.Models.Entities;

public enum DockDirection
{
    [Display(Name = "Nhận hàng")] Inbound = 1,
    [Display(Name = "Giao hàng")] Outbound = 2,
    [Display(Name = "Cả hai")] Both = 3
}

public enum DockStatus
{
    [Display(Name = "Đã đặt lịch")] Booked = 1,
    [Display(Name = "Xe đã đến, chờ vào cửa")] CheckedIn = 2,
    [Display(Name = "Đang bốc dỡ")] Docked = 3,
    [Display(Name = "Hoàn thành")] Completed = 4,
    [Display(Name = "Xe không đến")] NoShow = 5,
    [Display(Name = "Đã hủy")] Cancelled = 6
}

/// <summary>Cửa nhận / giao hàng (dock door) của một kho</summary>
public class DockDoor
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Chọn kho")][Display(Name = "Kho")] public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    [Required(ErrorMessage = "Nhập mã cửa"), StringLength(20)][Display(Name = "Mã cửa")] public string Code { get; set; } = string.Empty;
    [StringLength(100)][Display(Name = "Tên / mô tả")] public string? Name { get; set; }
    [Display(Name = "Dùng cho")] public DockDirection Direction { get; set; } = DockDirection.Both;
    public bool IsActive { get; set; } = true;
}

/// <summary>Lịch hẹn xe nhận / giao hàng tại cửa kho theo khung giờ; theo dõi xe đến muộn, thời gian bốc dỡ</summary>
public class DockAppointment
{
    public int Id { get; set; }
    [StringLength(20)] public string Number { get; set; } = string.Empty;
    public int DoorId { get; set; }
    public DockDoor? Door { get; set; }
    public DockDirection Direction { get; set; } = DockDirection.Inbound;
    [Display(Name = "Nhà cung cấp / khách hàng")] public int? PartnerId { get; set; }
    public Partner? Partner { get; set; }
    [Display(Name = "Đơn mua liên quan")] public int? PurchaseOrderId { get; set; }
    public PurchaseOrder? PurchaseOrder { get; set; }
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    [StringLength(20)][Display(Name = "Biển số xe")] public string? Plate { get; set; }
    [StringLength(100)][Display(Name = "Tài xế")] public string? Driver { get; set; }
    [StringLength(30)][Display(Name = "Điện thoại tài xế")] public string? Phone { get; set; }
    [StringLength(300)] public string? Note { get; set; }
    public DockStatus Status { get; set; } = DockStatus.Booked;
    public DateTime? ArrivedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public int? CreatedById { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}
