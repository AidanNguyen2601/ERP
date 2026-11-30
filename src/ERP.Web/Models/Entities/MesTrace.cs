using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

// =====================================================================
//  MES: vật tư tại xưởng (MESA-4) và truy xuất nguồn gốc (MESA-10)
// =====================================================================
public enum MaterialRequestKind
{
    [Display(Name = "Xin cấp NVL")] Issue = 1,
    [Display(Name = "Trả NVL thừa")] Return = 2
}

public enum MaterialRequestStatus
{
    [Display(Name = "Chờ duyệt")] Pending = 1,
    [Display(Name = "Đã duyệt")] Approved = 2,
    [Display(Name = "Đã xuất kho – đang vận chuyển")] Issued = 3,
    [Display(Name = "Xưởng đã nhận")] Received = 4,
    [Display(Name = "Từ chối")] Rejected = 5,
    [Display(Name = "Đã hủy")] Cancelled = 6
}

/// <summary>Phiếu yêu cầu vật tư của xưởng: xin cấp NVL (duyệt, xuất kho, vận chuyển nội bộ, xưởng xác nhận nhận) hoặc trả NVL thừa về kho</summary>
public class MaterialRequest
{
    public int Id { get; set; }
    [Required, StringLength(30)][Display(Name = "Số phiếu")] public string Number { get; set; } = string.Empty;
    [Display(Name = "Loại")] public MaterialRequestKind Kind { get; set; } = MaterialRequestKind.Issue;
    public int ProductionOrderId { get; set; }
    public ProductionOrder? ProductionOrder { get; set; }
    [Display(Name = "Chuyền / máy nhận")] public int? WorkCenterId { get; set; }
    public WorkCenter? WorkCenter { get; set; }
    [Display(Name = "Trạng thái")] public MaterialRequestStatus Status { get; set; } = MaterialRequestStatus.Pending;
    [Display(Name = "Mức ưu tiên")] public OrderPriority Priority { get; set; } = OrderPriority.Normal;
    [Display(Name = "Cần trước")] public DateTime? NeededBy { get; set; }
    public DateTime RequestedAt { get; set; } = DateTime.Now;
    public int? RequestedById { get; set; }
    [StringLength(100)] public string? RequestedByName { get; set; }
    public int? ApprovedById { get; set; }
    [StringLength(100)] public string? ApprovedByName { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public DateTime? IssuedAt { get; set; }
    [StringLength(100)] public string? IssuedByName { get; set; }
    public DateTime? ReceivedAt { get; set; }
    [StringLength(100)] public string? ReceivedByName { get; set; }
    [StringLength(200)] public string? RejectReason { get; set; }
    [StringLength(300)][Display(Name = "Ghi chú")] public string? Note { get; set; }
    public int? InventoryDocId { get; set; }
    public ICollection<MaterialRequestLine> Lines { get; set; } = new List<MaterialRequestLine>();
}

public class MaterialRequestLine
{
    public int Id { get; set; }
    public int MaterialRequestId { get; set; }
    public MaterialRequest? MaterialRequest { get; set; }
    public int ItemId { get; set; }
    public Item? Item { get; set; }
    public decimal Qty { get; set; }
    public decimal IssuedQty { get; set; }
    public decimal ReceivedQty { get; set; }
    /// <summary>Cấp theo lô chỉ định (để trống = hệ thống tự chọn theo FEFO / FIFO)</summary>
    [StringLength(40)] public string? LotNo { get; set; }
}

public enum ScrapCategory
{
    [Display(Name = "Lỗi nguyên vật liệu")] Material = 1,
    [Display(Name = "Lỗi máy móc")] Machine = 2,
    [Display(Name = "Lỗi thao tác")] Operator = 3,
    [Display(Name = "Lỗi thiết kế / quy trình")] Process = 4,
    [Display(Name = "Khác")] Other = 5
}

/// <summary>Danh mục nguyên nhân phế phẩm</summary>
public class ScrapReason
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(100)][Display(Name = "Nguyên nhân phế phẩm")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Nhóm")] public ScrapCategory Category { get; set; } = ScrapCategory.Other;
    [Display(Name = "Đang sử dụng")] public bool IsActive { get; set; } = true;
}

public partial class ProductionOutput
{
    public int? ScrapReasonId { get; set; }
    public ScrapReason? ScrapReason { get; set; }
}

public partial class ProductionOrder
{
    /// <summary>Tự động trừ NVL theo định mức khi ghi nhận sản lượng ở công đoạn cuối (không cần xuất kho tay)</summary>
    [Display(Name = "Tự trừ NVL theo sản lượng (backflush)")] public bool AutoBackflush { get; set; }
}

/// <summary>Liên kết lô NVL đã dùng với lô thành phẩm của một mẻ sản xuất (truy xuất nguồn gốc)</summary>
public class LotLink
{
    public int Id { get; set; }
    public int ProductionOrderId { get; set; }
    public ProductionOrder? ProductionOrder { get; set; }
    public int? WorkJobId { get; set; }
    public WorkJob? WorkJob { get; set; }
    [StringLength(40)] public string? FgLotNo { get; set; }
    public int FgItemId { get; set; }
    public int ItemId { get; set; }
    public Item? Item { get; set; }
    [Required, StringLength(40)] public string RmLotNo { get; set; } = string.Empty;
    public decimal Qty { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
    [StringLength(20)] public string Source { get; set; } = "Quét lô";
    [StringLength(100)] public string? UserName { get; set; }
    [StringLength(40)] public string? ClientRef { get; set; }
}

public enum LotCodeKind
{
    [Display(Name = "Lô / mẻ thành phẩm")] Lot = 1,
    [Display(Name = "Pallet")] Pallet = 2
}

/// <summary>Quy tắc đặt mã. Thẻ: {WS} mã xưởng, {LN} mã chuyền, {PO} số lệnh, {ITEM} mã hàng, {DATE:yyMMdd} ngày sản xuất, {SEQ:000} số thứ tự tăng dần theo phần mã đứng trước</summary>
public class LotCodeRule
{
    public int Id { get; set; }
    [Display(Name = "Đối tượng")] public LotCodeKind Kind { get; set; }
    [Required(ErrorMessage = "Nhập quy tắc"), StringLength(80)][Display(Name = "Quy tắc")] public string Pattern { get; set; } = string.Empty;
}

/// <summary>Bộ đếm số thứ tự cho từng tiền tố mã đã sinh</summary>
public class LotCodeCounter
{
    public int Id { get; set; }
    [Required, StringLength(100)] public string Key { get; set; } = string.Empty;
    public int LastNo { get; set; }
}
