using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

// =====================================================================
//  LOGISTICS: đơn vận chuyển, bảng cước, kho 3PL (hàng của khách), phí kho, giao nhận
// =====================================================================
public enum TransportStatus
{
    [Display(Name = "Mới nhận")] Booked = 1,
    [Display(Name = "Đã xếp xe")] Assigned = 2,
    [Display(Name = "Đã lấy hàng")] PickedUp = 3,
    [Display(Name = "Đang vận chuyển")] InTransit = 4,
    [Display(Name = "Đã giao")] Delivered = 5,
    [Display(Name = "Giao thất bại")] Failed = 6,
    [Display(Name = "Hủy")] Cancelled = 7
}

public enum StockMoveKind
{
    [Display(Name = "Nhập kho")] In = 1,
    [Display(Name = "Xuất kho")] Out = 2
}

public enum ForwardMode
{
    [Display(Name = "Đường bộ")] Road = 1,
    [Display(Name = "Đường biển")] Sea = 2,
    [Display(Name = "Đường hàng không")] Air = 3,
    [Display(Name = "Đường sắt")] Rail = 4
}

public enum ForwardStatus
{
    [Display(Name = "Đã nhận booking")] Booked = 1,
    [Display(Name = "Đang vận chuyển")] InTransit = 2,
    [Display(Name = "Đã đến cảng / sân bay")] Arrived = 3,
    [Display(Name = "Đã thông quan")] Cleared = 4,
    [Display(Name = "Đã giao")] Delivered = 5,
    [Display(Name = "Hủy")] Cancelled = 6
}

/// <summary>Bảng cước theo tuyến: tính theo trọng lượng hoặc thể tích (lấy giá trị cao hơn), có cước tối thiểu và phụ phí nhiên liệu</summary>
public class FreightRate
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập tên bảng cước"), StringLength(150)][Display(Name = "Tên bảng cước")] public string Name { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập điểm đi"), StringLength(150)][Display(Name = "Điểm đi")] public string Origin { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập điểm đến"), StringLength(150)][Display(Name = "Điểm đến")] public string Destination { get; set; } = string.Empty;
    [Range(0, 10_000_000)][Display(Name = "Giá mỗi kg")] public decimal PerKg { get; set; }
    [Range(0, 100_000_000)][Display(Name = "Giá mỗi m³")] public decimal PerCbm { get; set; }
    [Range(0, 1_000_000_000)][Display(Name = "Cước tối thiểu")] public decimal MinCharge { get; set; }
    [Range(0, 100)][Display(Name = "Phụ phí nhiên liệu (%)")] public decimal FuelPct { get; set; }
    [Display(Name = "Giá hợp đồng riêng của khách")] public int? CustomerId { get; set; }
    public Partner? Customer { get; set; }
    [Display(Name = "Phụ phí nhiên liệu theo bảng giá dầu")] public bool UseFuelIndex { get; set; }
    public ICollection<FreightRateBreak> Breaks { get; set; } = new List<FreightRateBreak>();
    [Display(Name = "Đang áp dụng")] public bool IsActive { get; set; } = true;
    [NotMapped] public string Display => $"{Name} ({Origin} → {Destination})";
}

public class TransportOrder : IBranchOwned
{
    public int Id { get; set; }
    [StringLength(30)][Display(Name = "Số đơn")] public string Number { get; set; } = string.Empty;
    [DataType(DataType.Date)][Display(Name = "Ngày nhận")] public DateTime Date { get; set; } = DateTime.Today;
    [Required(ErrorMessage = "Chọn khách hàng")][Display(Name = "Khách hàng")] public int? CustomerId { get; set; }
    public Partner? Customer { get; set; }
    [Required(ErrorMessage = "Nhập điểm lấy hàng"), StringLength(250)][Display(Name = "Điểm lấy hàng")] public string Origin { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập điểm giao hàng"), StringLength(250)][Display(Name = "Điểm giao hàng")] public string Destination { get; set; } = string.Empty;
    [StringLength(250)][Display(Name = "Hàng hóa")] public string? Cargo { get; set; }
    [Range(0, 1_000_000)][Display(Name = "Trọng lượng (kg)")] public decimal WeightKg { get; set; }
    [Range(0, 100_000)][Display(Name = "Thể tích (m³)")] public decimal VolumeCbm { get; set; }
    [Range(0, 100_000)][Display(Name = "Số pallet / kiện")] public decimal Pallets { get; set; }
    [DataType(DataType.Date)][Display(Name = "Giao trước ngày")] public DateTime? RequiredBy { get; set; }
    [Display(Name = "Bảng cước")] public int? FreightRateId { get; set; }
    public FreightRate? FreightRate { get; set; }
    [Range(0, 100_000_000_000)][Display(Name = "Cước thu khách (chưa VAT)")] public decimal Freight { get; set; }
    [Range(0, 100)][Display(Name = "Thuế GTGT (%)")] public int VatRate { get; set; } = 8;
    public TransportStatus Status { get; set; } = TransportStatus.Booked;
    public int? TripId { get; set; }
    public DeliveryTrip? Trip { get; set; }
    /// <summary>Giao cho nhà xe thuê ngoài (không chạy bằng chuyến xe của công ty)</summary>
    [Display(Name = "Nhà xe thuê ngoài")] public int? CarrierId { get; set; }
    public Partner? Carrier { get; set; }
    [Range(0, 100_000_000_000)][Display(Name = "Cước trả nhà xe (chưa VAT)")] public decimal BuyCost { get; set; }
    public int? CarrierBillId { get; set; }
    /// <summary>Mã cho khách tra cứu hành trình (không đoán được từ số đơn)</summary>
    [StringLength(12)] public string? TrackingCode { get; set; }
    [StringLength(100)][Display(Name = "Người nhận hàng")] public string? ReceiverName { get; set; }
    public DateTime? PodAt { get; set; }
    [Column(TypeName = "decimal(9,6)")] public decimal? PodLatitude { get; set; }
    [Column(TypeName = "decimal(9,6)")] public decimal? PodLongitude { get; set; }
    [Range(0, 100_000_000_000)][Display(Name = "Tiền thu hộ (COD)")] public decimal CodAmount { get; set; }
    public decimal CodCollected { get; set; }
    public DateTime? CodCollectedAt { get; set; }
    public int? CodRemittanceId { get; set; }
    public int? CodPayoutId { get; set; }
    /// <summary>Tổng phụ phí (chưa VAT) của đơn</summary>
    public decimal ChargesTotal { get; set; }
    [StringLength(500)][Display(Name = "Ghi chú giao nhận")] public string? PodNote { get; set; }
    public int? InvoiceId { get; set; }
    [Display(Name = "Chi nhánh")] public int? BranchId { get; set; }
    [StringLength(500)][Display(Name = "Ghi chú")] public string? Note { get; set; }
    public ICollection<TransportEvent> Events { get; set; } = new List<TransportEvent>();
}

/// <summary>Mốc hành trình của đơn vận chuyển (lấy hàng, qua trạm, giao...)</summary>
public class TransportEvent
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public TransportOrder? Order { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
    public TransportStatus Status { get; set; }
    [StringLength(250)] public string? Location { get; set; }
    [StringLength(500)] public string? Note { get; set; }
    public int? ByUserId { get; set; }
}

/// <summary>Bổ sung cho xe giao hàng: thể tích thùng, hạn đăng kiểm và bảo hiểm</summary>
public class VehicleProfile
{
    public int Id { get; set; }
    public int VehicleId { get; set; }
    public DeliveryVehicle? Vehicle { get; set; }
    [Range(0, 1000)][Display(Name = "Thể tích thùng (m³)")] public decimal MaxCbm { get; set; }
    [DataType(DataType.Date)][Display(Name = "Hạn đăng kiểm")] public DateTime? InspectionExpiry { get; set; }
    [DataType(DataType.Date)][Display(Name = "Hạn bảo hiểm")] public DateTime? InsuranceExpiry { get; set; }
    [Display(Name = "Tài xế (nhân viên)")] public int? DriverEmployeeId { get; set; }
    public Employee? DriverEmployee { get; set; }
    [Range(0, 100_000_000)][Display(Name = "Lương tài xế mỗi chuyến")] public decimal TripPayFixed { get; set; }
    [Range(0, 10_000_000)][Display(Name = "Lương tài xế mỗi km")] public decimal TripPayPerKm { get; set; }
    [StringLength(300)][Display(Name = "Ghi chú")] public string? Note { get; set; }
}

/// <summary>Hợp đồng lưu kho cho chủ hàng (3PL): đơn giá lưu theo pallet-ngày và phí nhập / xuất</summary>
public class StorageContract
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã hợp đồng")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Chọn chủ hàng")][Display(Name = "Chủ hàng")] public int? CustomerId { get; set; }
    public Partner? Customer { get; set; }
    [Range(0, 100_000_000)][Display(Name = "Phí lưu kho / pallet / ngày")] public decimal PalletDayRate { get; set; }
    [Range(0, 100_000_000)][Display(Name = "Phí lưu kho / m³ / ngày")] public decimal CbmDayRate { get; set; }
    [Range(0, 100_000_000)][Display(Name = "Phí nhập / pallet")] public decimal InRate { get; set; }
    [Range(0, 100_000_000)][Display(Name = "Phí xuất / pallet")] public decimal OutRate { get; set; }
    [Range(0, 100)][Display(Name = "Thuế GTGT (%)")] public int VatRate { get; set; } = 8;
    [DataType(DataType.Date)][Display(Name = "Hiệu lực từ")] public DateTime StartDate { get; set; } = DateTime.Today;
    [DataType(DataType.Date)][Display(Name = "Đến")] public DateTime? EndDate { get; set; }
    [Display(Name = "Đang hiệu lực")] public bool IsActive { get; set; } = true;
    [StringLength(300)][Display(Name = "Ghi chú")] public string? Note { get; set; }
}

/// <summary>Mỗi lần tính phí kho: kỳ từ - đến và hóa đơn đã lập (kỳ sau bắt đầu ngay sau kỳ trước)</summary>
public class StorageBill
{
    public int Id { get; set; }
    public int ContractId { get; set; }
    public StorageContract? Contract { get; set; }
    public DateTime FromDate { get; set; }
    public DateTime ToDate { get; set; }
    public int InvoiceId { get; set; }
}

/// <summary>Hàng của khách gửi kho (không phải hàng của công ty, không vào tồn kho và sổ kế toán)</summary>
public class ThirdPartyGoods
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Chọn chủ hàng")][Display(Name = "Chủ hàng")] public int? OwnerId { get; set; }
    public Partner? Owner { get; set; }
    [Required(ErrorMessage = "Nhập mã hàng"), StringLength(40)][Display(Name = "Mã hàng")] public string Sku { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên hàng"), StringLength(200)][Display(Name = "Tên hàng")] public string Name { get; set; } = string.Empty;
    [Required, StringLength(20)][Display(Name = "Đơn vị")] public string Unit { get; set; } = "Thùng";
    [StringLength(60)][Display(Name = "Vị trí")] public string? Location { get; set; }
    [StringLength(50)][Display(Name = "Mã vạch")] public string? Barcode { get; set; }
    [Range(0, 1000)][Display(Name = "Thể tích mỗi đơn vị (m³)")] public decimal CbmPerUnit { get; set; }
}

public class ThirdPartyMove
{
    public int Id { get; set; }
    public int GoodsId { get; set; }
    public ThirdPartyGoods? Goods { get; set; }
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    public StockMoveKind Kind { get; set; }
    [Range(0.0001, 1_000_000_000)] public decimal Quantity { get; set; }
    /// <summary>Số pallet chiếm chỗ của lần nhập / xuất này (tính phí)</summary>
    [Range(0, 1_000_000)] public decimal Pallets { get; set; }
    [StringLength(60)] public string? Ref { get; set; }
    [StringLength(40)] public string? LotNo { get; set; }
    [DataType(DataType.Date)] public DateTime? ExpiryDate { get; set; }
    [StringLength(30)] public string? Bin { get; set; }
    public int? OrderLineId { get; set; }
    [StringLength(300)] public string? Note { get; set; }
}

/// <summary>Lô hàng giao nhận (forwarding): booking, vận đơn, container, thông quan, doanh thu và chi phí của lô</summary>
public class ForwardingJob : IBranchOwned
{
    public int Id { get; set; }
    [StringLength(30)][Display(Name = "Số lô")] public string Number { get; set; } = string.Empty;
    [DataType(DataType.Date)][Display(Name = "Ngày nhận")] public DateTime Date { get; set; } = DateTime.Today;
    [Required(ErrorMessage = "Chọn khách hàng")][Display(Name = "Khách hàng")] public int? CustomerId { get; set; }
    public Partner? Customer { get; set; }
    [Display(Name = "Phương thức")] public ForwardMode Mode { get; set; } = ForwardMode.Sea;
    [StringLength(10)][Display(Name = "Incoterms")] public string? Incoterm { get; set; }
    [StringLength(150)][Display(Name = "Cảng / điểm đi")] public string? Origin { get; set; }
    [StringLength(150)][Display(Name = "Cảng / điểm đến")] public string? Destination { get; set; }
    [StringLength(60)][Display(Name = "Số vận đơn (B/L, AWB)")] public string? BillNo { get; set; }
    [StringLength(60)][Display(Name = "Số container / chuyến bay")] public string? ContainerNo { get; set; }
    [StringLength(60)][Display(Name = "Tàu / chuyến")] public string? Vessel { get; set; }
    [DataType(DataType.Date)][Display(Name = "Ngày đi dự kiến (ETD)")] public DateTime? Etd { get; set; }
    [DataType(DataType.Date)][Display(Name = "Ngày đến dự kiến (ETA)")] public DateTime? Eta { get; set; }
    [StringLength(60)][Display(Name = "Số tờ khai hải quan")] public string? CustomsNo { get; set; }
    public ForwardStatus Status { get; set; } = ForwardStatus.Booked;
    [Range(0, 100_000_000_000)][Display(Name = "Doanh thu (chưa VAT)")] public decimal Revenue { get; set; }
    [Range(0, 100)][Display(Name = "Thuế GTGT (%)")] public int VatRate { get; set; } = 8;
    [Range(0, 100_000_000_000)][Display(Name = "Chi phí (hãng tàu, thuê xe, thủ tục)")] public decimal Cost { get; set; }
    public int? InvoiceId { get; set; }
    [Display(Name = "Chi nhánh")] public int? BranchId { get; set; }
    [StringLength(500)][Display(Name = "Ghi chú")] public string? Note { get; set; }
    [NotMapped] public decimal Margin => Revenue - Cost;
}
