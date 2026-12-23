using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

// =====================================================================
//  LOGISTICS VẬN HÀNH: bằng chứng giao hàng điện tử, thu hộ COD, phụ phí & giá hợp đồng,
//  chi phí lô giao nhận theo khoản (nhiều loại tiền), kho 3PL chi tiết, báo khách tự động
// =====================================================================

public enum PodKind
{
    [Display(Name = "Ảnh giao hàng")] Photo = 1,
    [Display(Name = "Chữ ký người nhận")] Signature = 2
}

/// <summary>Ảnh / chữ ký xác nhận giao hàng (lưu trong cơ sở dữ liệu, tối đa 3 MB mỗi tệp)</summary>
public class PodAttachment
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public TransportOrder? Order { get; set; }
    public PodKind Kind { get; set; }
    [Required, StringLength(40)] public string ContentType { get; set; } = "image/jpeg";
    public byte[] Data { get; set; } = Array.Empty<byte>();
    public int SizeBytes { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
    [Column(TypeName = "decimal(9,6)")] public decimal? Latitude { get; set; }
    [Column(TypeName = "decimal(9,6)")] public decimal? Longitude { get; set; }
    public int? UserId { get; set; }
}

/// <summary>Tài xế nộp tiền thu hộ (COD) về quỹ: phiếu thu, Có 3388 – tiền thu hộ phải trả chủ hàng</summary>
public class CodRemittance
{
    public int Id { get; set; }
    [StringLength(30)] public string Number { get; set; } = string.Empty;
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    [StringLength(100)] public string? Collector { get; set; }
    public int CashAccountId { get; set; }
    public decimal Amount { get; set; }
    public int Orders { get; set; }
    public int? CashVoucherId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>Trả tiền thu hộ cho chủ hàng: phiếu chi, Nợ 3388 (có thể cấn trừ cước chưa thu)</summary>
public class CodPayout
{
    public int Id { get; set; }
    [StringLength(30)] public string Number { get; set; } = string.Empty;
    public int CustomerId { get; set; }
    public Partner? Customer { get; set; }
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    public decimal CodTotal { get; set; }
    /// <summary>Cước vận chuyển chưa thu được cấn trừ vào tiền thu hộ</summary>
    public decimal FreightOffset { get; set; }
    public decimal Paid { get; set; }
    public int Orders { get; set; }
    public int? CashAccountId { get; set; }
    public int? CashVoucherId { get; set; }
    public int? OffsetJournalId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public enum SurchargeBasis
{
    [Display(Name = "Cố định mỗi đơn")] Fixed = 1,
    [Display(Name = "Theo số lượng (giờ, pallet, lần…)")] PerUnit = 2,
    [Display(Name = "% cước chính")] Percent = 3
}

/// <summary>Danh mục phụ phí: phí chờ, bốc xếp, giao lại, hàng quá khổ…</summary>
public class SurchargeType
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(120)][Display(Name = "Tên phụ phí")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Cách tính")] public SurchargeBasis Basis { get; set; } = SurchargeBasis.Fixed;
    [StringLength(20)][Display(Name = "Đơn vị")] public string? Unit { get; set; }
    [Range(0, 1_000_000_000)][Display(Name = "Đơn giá / %")] public decimal Rate { get; set; }
    [Display(Name = "Đang dùng")] public bool IsActive { get; set; } = true;
}

/// <summary>Phụ phí của đơn vận chuyển, lập hóa đơn cùng cước chính</summary>
public class TransportCharge
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public TransportOrder? Order { get; set; }
    public int? SurchargeTypeId { get; set; }
    public SurchargeType? SurchargeType { get; set; }
    [Required, StringLength(200)] public string Description { get; set; } = string.Empty;
    public decimal Quantity { get; set; } = 1;
    public decimal UnitPrice { get; set; }
    public decimal Amount { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>Nấc trọng lượng của bảng cước: từ X kg trở lên áp giá mỗi kg riêng</summary>
public class FreightRateBreak
{
    public int Id { get; set; }
    public int RateId { get; set; }
    public FreightRate? Rate { get; set; }
    [Range(0, 1_000_000)] public decimal FromKg { get; set; }
    [Range(0, 10_000_000)] public decimal PerKg { get; set; }
}

/// <summary>Phụ phí nhiên liệu theo giá dầu: từ ngày nào áp bao nhiêu % (cho bảng cước chọn theo giá dầu)</summary>
public class FuelSurcharge
{
    public int Id { get; set; }
    [DataType(DataType.Date)][Display(Name = "Áp dụng từ")] public DateTime FromDate { get; set; } = DateTime.Today;
    [Range(0, 100_000)][Display(Name = "Giá dầu (đ/lít)")] public decimal DieselPrice { get; set; }
    [Range(0, 100)][Display(Name = "Phụ phí (%)")] public decimal Pct { get; set; }
    [StringLength(200)][Display(Name = "Ghi chú")] public string? Note { get; set; }
}

/// <summary>Khoản thu / chi của lô giao nhận theo từng đối tác, có thể bằng ngoại tệ</summary>
public class JobCharge
{
    public int Id { get; set; }
    public int JobId { get; set; }
    public ForwardingJob? Job { get; set; }
    [Display(Name = "Khoản thu (bán cho khách)")] public bool IsRevenue { get; set; } = true;
    [Required(ErrorMessage = "Nhập tên khoản"), StringLength(150)][Display(Name = "Khoản")] public string Description { get; set; } = string.Empty;
    [Display(Name = "Đối tác")] public int? PartnerId { get; set; }
    public Partner? Partner { get; set; }
    [Required, StringLength(3)][Display(Name = "Loại tiền")] public string Currency { get; set; } = "VND";
    [Display(Name = "Số tiền nguyên tệ")] public decimal FcAmount { get; set; }
    [Display(Name = "Tỷ giá")] public decimal ExchangeRate { get; set; } = 1;
    /// <summary>Số tiền quy đổi VND (chưa thuế)</summary>
    public decimal Amount { get; set; }
    [Range(0, 100)][Display(Name = "Thuế GTGT (%)")] public int VatRate { get; set; } = 8;
    public int? InvoiceId { get; set; }
}

public enum TplOrderKind
{
    [Display(Name = "Nhập kho")] In = 1,
    [Display(Name = "Xuất kho")] Out = 2
}

public enum TplOrderStatus
{
    [Display(Name = "Chờ thực hiện")] Open = 1,
    [Display(Name = "Đã hoàn thành")] Done = 2,
    [Display(Name = "Đã hủy")] Cancelled = 3
}

/// <summary>Lệnh nhập / xuất kho 3PL theo yêu cầu của chủ hàng</summary>
public class ThirdPartyOrder
{
    public int Id { get; set; }
    [StringLength(30)] public string Number { get; set; } = string.Empty;
    [Display(Name = "Chủ hàng")] public int OwnerId { get; set; }
    public Partner? Owner { get; set; }
    public TplOrderKind Kind { get; set; }
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    [StringLength(60)][Display(Name = "Số chứng từ của khách")] public string? Ref { get; set; }
    public TplOrderStatus Status { get; set; } = TplOrderStatus.Open;
    [StringLength(300)] public string? Note { get; set; }
    public DateTime? DoneAt { get; set; }
    public ICollection<ThirdPartyOrderLine> Lines { get; set; } = new List<ThirdPartyOrderLine>();
}

public class ThirdPartyOrderLine
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public ThirdPartyOrder? Order { get; set; }
    public int GoodsId { get; set; }
    public ThirdPartyGoods? Goods { get; set; }
    public decimal Quantity { get; set; }
    public decimal Pallets { get; set; }
    [StringLength(40)] public string? LotNo { get; set; }
    [DataType(DataType.Date)] public DateTime? ExpiryDate { get; set; }
    [StringLength(30)] public string? Bin { get; set; }
    /// <summary>Số lượng đã quét / đếm thực tế khi thực hiện</summary>
    public decimal Scanned { get; set; }
}

/// <summary>Dịch vụ cộng thêm của kho 3PL (dán nhãn, đóng gói lại, kiểm đếm…), tính tiền cùng phí kho</summary>
public class ThirdPartyService
{
    public int Id { get; set; }
    public int OwnerId { get; set; }
    public Partner? Owner { get; set; }
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    [Required, StringLength(150)] public string Name { get; set; } = string.Empty;
    public decimal Quantity { get; set; } = 1;
    [StringLength(20)] public string? Unit { get; set; }
    public decimal UnitPrice { get; set; }
    public int? StorageBillId { get; set; }
}

/// <summary>Cài đặt báo trạng thái đơn cho khách qua email / Zalo</summary>
public class TransportNoticeSetting
{
    public int Id { get; set; }
    [Display(Name = "Khách hàng")] public int CustomerId { get; set; }
    public Partner? Customer { get; set; }
    [StringLength(300)][Display(Name = "Email nhận (nhiều email cách bằng dấu ;)")] public string? Email { get; set; }
    [StringLength(60)][Display(Name = "Zalo user id (đã quan tâm OA)")] public string? ZaloUserId { get; set; }
    [Display(Name = "Khi lấy hàng")] public bool OnPickedUp { get; set; } = true;
    [Display(Name = "Khi đang giao / cập nhật hành trình")] public bool OnInTransit { get; set; }
    [Display(Name = "Khi đã giao")] public bool OnDelivered { get; set; } = true;
    [Display(Name = "Khi giao thất bại")] public bool OnFailed { get; set; } = true;
    [Display(Name = "Đang dùng")] public bool IsActive { get; set; } = true;
}
