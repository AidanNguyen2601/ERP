using System.ComponentModel.DataAnnotations;

namespace ERP.Web.Models.Entities;

public enum TripStatus
{
    [Display(Name = "Đã lập")] Planned = 1,
    [Display(Name = "Đang chạy")] OnRoad = 2,
    [Display(Name = "Hoàn thành")] Done = 3,
    [Display(Name = "Hủy")] Cancelled = 4
}

public partial class Item
{
    [Range(0, 1_000_000)][Display(Name = "Khối lượng một đơn vị (kg)")] public decimal UnitWeightKg { get; set; }
}

public partial class Shipment
{
    public int? TripId { get; set; }
    public DeliveryTrip? Trip { get; set; }
}

/// <summary>Xe giao hàng: xe nhà hoặc xe thuê ngoài, tải trọng và đơn giá cước</summary>
public class DeliveryVehicle
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập biển số"), StringLength(20)][Display(Name = "Biển số")] public string Plate { get; set; } = string.Empty;
    [StringLength(100)][Display(Name = "Tài xế")] public string? Driver { get; set; }
    [Range(1, 1_000_000)][Display(Name = "Tải trọng (kg)")] public decimal CapacityKg { get; set; } = 1500;
    [Display(Name = "Xe thuê ngoài")] public bool IsHired { get; set; }
    [Display(Name = "Nhà vận chuyển")] public int? CarrierId { get; set; }
    public Partner? Carrier { get; set; }
    [Range(0, 100_000_000)][Display(Name = "Cước cố định mỗi chuyến")] public decimal RatePerTrip { get; set; }
    [Range(0, 10_000_000)][Display(Name = "Cước mỗi km")] public decimal RatePerKm { get; set; }
    [Display(Name = "Đang dùng")] public bool IsActive { get; set; } = true;
}

/// <summary>Chuyến giao hàng: gom nhiều vận đơn trên một xe, theo tải trọng và tuyến; đối chiếu cước dự kiến với cước nhà vận chuyển tính</summary>
public class DeliveryTrip
{
    public int Id { get; set; }
    [StringLength(30)] public string Number { get; set; } = string.Empty;
    [DataType(DataType.Date)][Display(Name = "Ngày chạy")] public DateTime Date { get; set; } = DateTime.Today;
    [Display(Name = "Xe")] public int? VehicleId { get; set; }
    public DeliveryVehicle? Vehicle { get; set; }
    [StringLength(200)][Display(Name = "Tuyến")] public string? RouteName { get; set; }
    [Range(0, 100_000)][Display(Name = "Quãng đường (km)")] public decimal DistanceKm { get; set; }
    public decimal PlannedFreight { get; set; }
    public decimal ActualFreight { get; set; }
    [StringLength(60)][Display(Name = "Số bảng kê cước")] public string? StatementRef { get; set; }
    /// <summary>Bảng kê cước phải trả nhà xe đã đưa chuyến xe thuê này vào</summary>
    public int? CarrierBillId { get; set; }
    public TripStatus Status { get; set; } = TripStatus.Planned;
    public DateTime? DepartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    [StringLength(500)][Display(Name = "Ghi chú")] public string? Note { get; set; }
    public int? CreatedById { get; set; }
    public ICollection<Shipment> Shipments { get; set; } = new List<Shipment>();
}

public partial class Item
{
    [Range(0, 1_000_000_000)][Display(Name = "Số lượng đặt tối thiểu (MOQ)")] public decimal MinOrderQty { get; set; }
    [Range(0, 1_000_000_000)][Display(Name = "Bội số đặt hàng")] public decimal OrderMultiple { get; set; }
}

public partial class Partner
{
    [StringLength(100)][Display(Name = "Tuyến giao hàng")] public string? DeliveryRoute { get; set; }
}
