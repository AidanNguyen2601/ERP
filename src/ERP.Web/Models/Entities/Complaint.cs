using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

public enum ComplaintStatus
{
    [Display(Name = "Mới")] New = 1,
    [Display(Name = "Đang điều tra")] Investigating = 2,
    [Display(Name = "Đã xử lý")] Resolved = 3,
    [Display(Name = "Đã đóng")] Closed = 4,
    [Display(Name = "Từ chối (không phải lỗi của ta)")] Rejected = 5
}

public enum DefectType
{
    [Display(Name = "Sai kích thước")] Dimension = 1,
    [Display(Name = "Lỗi in (lem, lệch, sai màu)")] Print = 2,
    [Display(Name = "Độ cứng, chịu nén kém")] Strength = 3,
    [Display(Name = "Cong vênh, ẩm")] Warp = 4,
    [Display(Name = "Lỗi dán, bế")] Glue = 5,
    [Display(Name = "Bẩn, trầy xước")] Surface = 6,
    [Display(Name = "Thiếu số lượng")] Shortage = 7,
    [Display(Name = "Khác")] Other = 9
}

public enum ComplaintCause
{
    [Display(Name = "Chưa xác định")] Unknown = 0,
    [Display(Name = "Nguyên vật liệu (giấy)")] Material = 1,
    [Display(Name = "Máy móc")] Machine = 2,
    [Display(Name = "Thao tác")] Operator = 3,
    [Display(Name = "Thiết kế, quy trình")] Process = 4,
    [Display(Name = "Vận chuyển, bảo quản")] Transport = 5,
    [Display(Name = "Phía khách hàng")] Customer = 6
}

public enum ComplaintResolution
{
    [Display(Name = "Chưa quyết định")] Pending = 0,
    [Display(Name = "Giao bù hàng")] Replace = 1,
    [Display(Name = "Nhận hàng trả lại, ghi giảm công nợ")] Credit = 2,
    [Display(Name = "Giảm giá")] Discount = 3,
    [Display(Name = "Không bồi thường")] None = 4
}

/// <summary>Khiếu nại chất lượng của khách: truy vết lô thành phẩm về lệnh sản xuất và lô giấy, xác định nguyên nhân và cách xử lý</summary>
public class QualityComplaint
{
    public int Id { get; set; }
    [StringLength(30)] public string Number { get; set; } = string.Empty;
    [DataType(DataType.Date)][Display(Name = "Ngày nhận")] public DateTime Date { get; set; } = DateTime.Today;
    [Required(ErrorMessage = "Chọn khách hàng")][Display(Name = "Khách hàng")] public int? CustomerId { get; set; }
    public Partner? Customer { get; set; }
    [Display(Name = "Sản phẩm")] public int? ItemId { get; set; }
    public Item? Item { get; set; }
    [StringLength(40)][Display(Name = "Số lô thành phẩm")] public string? LotNo { get; set; }
    [Range(0, 1_000_000_000)][Display(Name = "Số lượng đã giao")] public decimal DeliveredQty { get; set; }
    [Range(0, 1_000_000_000)][Display(Name = "Số lượng lỗi")] public decimal DefectQty { get; set; }
    [Display(Name = "Loại lỗi")] public DefectType DefectType { get; set; } = DefectType.Other;
    [Required(ErrorMessage = "Mô tả lỗi"), StringLength(2000)][Display(Name = "Mô tả lỗi khách phản ánh")] public string Description { get; set; } = string.Empty;
    [Display(Name = "Trạng thái")] public ComplaintStatus Status { get; set; } = ComplaintStatus.New;

    // truy vết
    public int? ProductionOrderId { get; set; }
    public ProductionOrder? ProductionOrder { get; set; }
    public DateTime? TracedAt { get; set; }

    // điều tra, xử lý
    [Display(Name = "Nhóm nguyên nhân")] public ComplaintCause Cause { get; set; } = ComplaintCause.Unknown;
    [StringLength(1000)][Display(Name = "Nguyên nhân gốc")] public string? RootCause { get; set; }
    [StringLength(1000)][Display(Name = "Hành động khắc phục, phòng ngừa")] public string? CorrectiveAction { get; set; }
    [Display(Name = "Cách xử lý với khách")] public ComplaintResolution Resolution { get; set; } = ComplaintResolution.Pending;
    [Range(0, 100_000_000_000)][Display(Name = "Giá trị thiệt hại (đ)")] public decimal LossAmount { get; set; }
    [Display(Name = "Chứng từ điều chỉnh giảm")] public int? CreditNoteId { get; set; }
    public SalesCreditNote? CreditNote { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public int? CreatedById { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public ICollection<QualityComplaintLot> Lots { get; set; } = new List<QualityComplaintLot>();
    [NotMapped] public decimal DefectRatePct => DeliveredQty <= 0 ? 0 : Math.Round(DefectQty / DeliveredQty * 100m, 2);
    [NotMapped] public bool IsOpen => Status is ComplaintStatus.New or ComplaintStatus.Investigating;
}

/// <summary>Lô nguyên vật liệu (giấy) đã dùng cho lô bị khiếu nại, ghi lại lúc truy vết để tổng hợp theo lô và nhà cung cấp</summary>
public class QualityComplaintLot
{
    public int Id { get; set; }
    public int ComplaintId { get; set; }
    public QualityComplaint? Complaint { get; set; }
    [StringLength(30)] public string ItemCode { get; set; } = string.Empty;
    [StringLength(200)] public string ItemName { get; set; } = string.Empty;
    [StringLength(40)] public string LotNo { get; set; } = string.Empty;
    [StringLength(200)] public string? Supplier { get; set; }
}
