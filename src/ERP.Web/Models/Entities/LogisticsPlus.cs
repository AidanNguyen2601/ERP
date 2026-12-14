using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

// =====================================================================
//  LOGISTICS NÂNG CAO: chi phí xe & tài xế, thuê xe ngoài, container & hải quan, điều phối & tra cứu
// =====================================================================

public enum VehicleCostKind
{
    [Display(Name = "Nhiên liệu")] Fuel = 1,
    [Display(Name = "Cầu đường, phà")] Toll = 2,
    [Display(Name = "Sửa chữa, bảo dưỡng")] Repair = 3,
    [Display(Name = "Bến bãi, gửi xe")] Parking = 4,
    [Display(Name = "Bốc xếp")] Loading = 5,
    [Display(Name = "Chi phí khác")] Other = 6
}

public enum CostPaidBy
{
    [Display(Name = "Công ty chi tiền mặt")] Company = 1,
    [Display(Name = "Tài xế ứng trước (quyết toán chuyến)")] Driver = 2,
    [Display(Name = "Công nợ nhà cung cấp")] Supplier = 3
}

/// <summary>Chi phí phát sinh của xe: nhiên liệu, cầu đường, sửa chữa… gắn với chuyến nếu có</summary>
public class VehicleCost
{
    public int Id { get; set; }
    [Display(Name = "Xe")] public int VehicleId { get; set; }
    public DeliveryVehicle? Vehicle { get; set; }
    [Display(Name = "Chuyến")] public int? TripId { get; set; }
    public DeliveryTrip? Trip { get; set; }
    [DataType(DataType.Date)][Display(Name = "Ngày")] public DateTime Date { get; set; } = DateTime.Today;
    [Display(Name = "Loại chi phí")] public VehicleCostKind Kind { get; set; } = VehicleCostKind.Fuel;
    [Range(1, 10_000_000_000, ErrorMessage = "Số tiền phải lớn hơn 0")][Display(Name = "Số tiền")] public decimal Amount { get; set; }
    [Range(0, 100_000)][Display(Name = "Số lít")] public decimal Liters { get; set; }
    [Range(0, 10_000_000)][Display(Name = "Số km trên đồng hồ")] public decimal OdometerKm { get; set; }
    [Display(Name = "Ai chi")] public CostPaidBy PaidBy { get; set; } = CostPaidBy.Company;
    /// <summary>Để trống thì lấy theo loại chi phí (nhiên liệu 6272, khác 6278, còn lại 6277)</summary>
    [StringLength(10)][Display(Name = "TK chi phí")] public string AccountCode { get; set; } = string.Empty;
    [StringLength(60)][Display(Name = "Số hóa đơn / biên lai")] public string? ReceiptNo { get; set; }
    [StringLength(300)][Display(Name = "Ghi chú")] public string? Note { get; set; }
    public int? CashVoucherId { get; set; }
    /// <summary>Bản kê chi phí (quyết toán chuyến) của tài xế đã đưa khoản này vào</summary>
    public int? ClaimId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>Giá cước mua của nhà xe thuê ngoài theo tuyến</summary>
public class CarrierRate
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Chọn nhà xe")][Display(Name = "Nhà xe")] public int? CarrierId { get; set; }
    public Partner? Carrier { get; set; }
    [Required(ErrorMessage = "Nhập điểm đi"), StringLength(150)][Display(Name = "Điểm đi")] public string Origin { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập điểm đến"), StringLength(150)][Display(Name = "Điểm đến")] public string Destination { get; set; } = string.Empty;
    [Range(0, 1_000_000_000)][Display(Name = "Giá mỗi chuyến")] public decimal PerTrip { get; set; }
    [Range(0, 10_000_000)][Display(Name = "Giá mỗi kg")] public decimal PerKg { get; set; }
    [Range(0, 1_000_000_000)][Display(Name = "Cước tối thiểu")] public decimal MinCharge { get; set; }
    [Range(0, 100)][Display(Name = "Thuế GTGT (%)")] public int VatRate { get; set; } = 8;
    [Display(Name = "Đang áp dụng")] public bool IsActive { get; set; } = true;
}

public enum CarrierBillStatus
{
    [Display(Name = "Đã lập hóa đơn mua nháp")] Drafted = 1,
    [Display(Name = "Hóa đơn đã hủy / xóa")] Released = 2
}

/// <summary>Bảng kê cước phải trả nhà xe trong kỳ: các đơn giao thuê và chuyến xe thuê đã xong</summary>
public class CarrierBill
{
    public int Id { get; set; }
    [StringLength(30)] public string Number { get; set; } = string.Empty;
    public int CarrierId { get; set; }
    public Partner? Carrier { get; set; }
    [DataType(DataType.Date)] public DateTime ToDate { get; set; }
    public int Orders { get; set; }
    public int Trips { get; set; }
    public decimal Amount { get; set; }
    public int? InvoiceId { get; set; }
    public CarrierBillStatus Status { get; set; } = CarrierBillStatus.Drafted;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public enum ContainerStatus
{
    [Display(Name = "Đã lấy rỗng")] EmptyPicked = 1,
    [Display(Name = "Đã đóng hàng / hạ bãi")] GatedIn = 2,
    [Display(Name = "Đã lên tàu")] Loaded = 3,
    [Display(Name = "Đã dỡ tại cảng đến")] Discharged = 4,
    [Display(Name = "Đã lấy hàng khỏi cảng")] GatedOut = 5,
    [Display(Name = "Đã trả rỗng")] Returned = 6
}

/// <summary>Container của lô giao nhận: mốc lấy rỗng → hạ bãi → lên tàu → dỡ → lấy khỏi cảng → trả rỗng; tính phí lưu cont (DEM) và lưu vỏ (DET)</summary>
public class ContainerUnit
{
    public int Id { get; set; }
    [Display(Name = "Lô giao nhận")] public int JobId { get; set; }
    public ForwardingJob? Job { get; set; }
    [Required(ErrorMessage = "Nhập số container"), StringLength(11, MinimumLength = 11, ErrorMessage = "Số container gồm 11 ký tự (4 chữ + 7 số)")][Display(Name = "Số container")] public string ContainerNo { get; set; } = string.Empty;
    [Required, StringLength(6)][Display(Name = "Loại")] public string SizeType { get; set; } = "40HC";
    [StringLength(30)][Display(Name = "Số seal")] public string? SealNo { get; set; }
    [StringLength(80)][Display(Name = "Hãng tàu")] public string? ShippingLine { get; set; }
    [Display(Name = "Hàng nhập (tính DEM ở cảng đến)")] public bool IsImport { get; set; } = true;
    [Range(0, 60)][Display(Name = "Miễn phí lưu cont (ngày)")] public int FreeDemDays { get; set; } = 5;
    [Range(0, 60)][Display(Name = "Miễn phí lưu vỏ (ngày)")] public int FreeDetDays { get; set; } = 7;
    [Range(0, 100_000_000)][Display(Name = "Phí lưu cont / ngày")] public decimal DemPerDay { get; set; }
    [Range(0, 100_000_000)][Display(Name = "Phí lưu vỏ / ngày")] public decimal DetPerDay { get; set; }
    public ContainerStatus Status { get; set; } = ContainerStatus.EmptyPicked;
    public DateTime? EmptyPickedAt { get; set; }
    public DateTime? GatedInAt { get; set; }
    public DateTime? LoadedAt { get; set; }
    public DateTime? DischargedAt { get; set; }
    public DateTime? GatedOutAt { get; set; }
    public DateTime? ReturnedAt { get; set; }
    [StringLength(300)] public string? Note { get; set; }
}

public enum CustomsChannel
{
    [Display(Name = "Chưa phân luồng")] None = 0,
    [Display(Name = "Luồng xanh")] Green = 1,
    [Display(Name = "Luồng vàng")] Yellow = 2,
    [Display(Name = "Luồng đỏ")] Red = 3
}

/// <summary>Tờ khai hải quan của lô hàng: luồng, thuế, ngày thông quan</summary>
public class CustomsDeclaration
{
    public int Id { get; set; }
    public int JobId { get; set; }
    public ForwardingJob? Job { get; set; }
    [Required(ErrorMessage = "Nhập số tờ khai"), StringLength(30)][Display(Name = "Số tờ khai")] public string DeclarationNo { get; set; } = string.Empty;
    [Display(Name = "Tờ khai nhập khẩu")] public bool IsImport { get; set; } = true;
    [StringLength(10)][Display(Name = "Mã loại hình")] public string? TypeCode { get; set; }
    [DataType(DataType.Date)][Display(Name = "Ngày đăng ký")] public DateTime RegisteredAt { get; set; } = DateTime.Today;
    [Display(Name = "Phân luồng")] public CustomsChannel Channel { get; set; }
    [Range(0, 100_000_000_000)][Display(Name = "Thuế nhập / xuất khẩu")] public decimal DutyAmount { get; set; }
    [Range(0, 100_000_000_000)][Display(Name = "Thuế GTGT hàng nhập")] public decimal VatAmount { get; set; }
    [DataType(DataType.Date)][Display(Name = "Ngày thông quan")] public DateTime? ClearedAt { get; set; }
    [StringLength(300)][Display(Name = "Ghi chú")] public string? Note { get; set; }
}

/// <summary>Chứng từ cần có của lô hàng (hóa đơn thương mại, phiếu đóng gói, C/O, vận đơn…)</summary>
public class ShipmentDocument
{
    public int Id { get; set; }
    public int JobId { get; set; }
    public ForwardingJob? Job { get; set; }
    [Required, StringLength(120)] public string Name { get; set; } = string.Empty;
    public bool Received { get; set; }
    [StringLength(60)] public string? Ref { get; set; }
    public DateTime? ReceivedAt { get; set; }
}

/// <summary>Vị trí xe do ứng dụng tài xế gửi lên khi chia sẻ vị trí</summary>
public class VehiclePosition
{
    public long Id { get; set; }
    public int TripId { get; set; }
    public DeliveryTrip? Trip { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
    [Column(TypeName = "decimal(9,6)")] public decimal Latitude { get; set; }
    [Column(TypeName = "decimal(9,6)")] public decimal Longitude { get; set; }
    public decimal? AccuracyM { get; set; }
    public decimal? SpeedKmh { get; set; }
    public int? UserId { get; set; }
}
