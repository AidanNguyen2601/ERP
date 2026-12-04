using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

/// <summary>Loại lệnh sản xuất: gắn hình thức sản xuất (MTS / MTO), mức ưu tiên và tự trừ NVL mặc định cho lệnh</summary>
public class MfgOrderType
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã loại lệnh")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(150)][Display(Name = "Tên loại lệnh sản xuất")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Hình thức sản xuất")] public ProductionType BaseType { get; set; } = ProductionType.MakeToStock;
    [Display(Name = "Mức ưu tiên mặc định")] public OrderPriority DefaultPriority { get; set; } = OrderPriority.Normal;
    [Display(Name = "Tự trừ NVL theo sản lượng")] public bool AutoBackflush { get; set; }
    [StringLength(300)][Display(Name = "Mô tả")] public string? Description { get; set; }
    [Display(Name = "Đang sử dụng")] public bool IsActive { get; set; } = true;
}

public partial class ProductionOrder
{
    [Display(Name = "Loại lệnh sản xuất")] public int? MfgOrderTypeId { get; set; }
}

/// <summary>Loại trạm sản xuất (chuyền, máy, bàn thao tác, khu đóng gói…)</summary>
public class WorkCenterType
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã loại trạm")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(150)][Display(Name = "Tên loại trạm sản xuất")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Loại nguồn lực")] public ResourceKind Kind { get; set; } = ResourceKind.Line;
    [StringLength(300)][Display(Name = "Mô tả")] public string? Description { get; set; }
    [Display(Name = "Đang sử dụng")] public bool IsActive { get; set; } = true;
}

public partial class WorkCenter
{
    [Display(Name = "Loại trạm")] public int? TypeId { get; set; }
}

/// <summary>Công đoạn chuẩn: danh mục dùng để dựng quy trình (routing) và BOM</summary>
public class OperationMaster
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã công đoạn")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(100)][Display(Name = "Tên công đoạn")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Loại trạm thực hiện")] public int? WorkCenterTypeId { get; set; }
    [Display(Name = "Thời gian chuẩn bị (phút / lô)")] public decimal SetupMinutes { get; set; }
    [Display(Name = "Thời gian chạy (phút / SP)")] public decimal RunMinutesPerUnit { get; set; }
    [Display(Name = "Số công nhân")] public int Workers { get; set; } = 1;
    [StringLength(300)][Display(Name = "Mô tả")] public string? Description { get; set; }
    [Display(Name = "Đang sử dụng")] public bool IsActive { get; set; } = true;
}

/// <summary>Quy trình sản xuất mẫu: chuỗi công đoạn chuẩn, áp vào BOM</summary>
public class RoutingTemplate
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã quy trình")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(150)][Display(Name = "Tên quy trình")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Sản phẩm áp dụng")] public int? ItemId { get; set; }
    [StringLength(300)][Display(Name = "Mô tả")] public string? Description { get; set; }
    [Display(Name = "Đang sử dụng")] public bool IsActive { get; set; } = true;
    public ICollection<RoutingTemplateLine> Lines { get; set; } = new List<RoutingTemplateLine>();
}

public class RoutingTemplateLine
{
    public int Id { get; set; }
    public int RoutingTemplateId { get; set; }
    public RoutingTemplate? RoutingTemplate { get; set; }
    public int Seq { get; set; }
    public int OperationMasterId { get; set; }
    public OperationMaster? OperationMaster { get; set; }
    public int? WorkCenterId { get; set; }
    public decimal? SetupMinutes { get; set; }
    public decimal? RunMinutesPerUnit { get; set; }
    public int? Workers { get; set; }
}

/// <summary>Quy cách sản phẩm: các thông số kỹ thuật (kích thước, vật liệu, màu, dung sai…) của thành phẩm / bán thành phẩm</summary>
public class ProductSpec
{
    public int Id { get; set; }
    public int ItemId { get; set; }
    public Item? Item { get; set; }
    [StringLength(20)][Display(Name = "Phiên bản")] public string Version { get; set; } = "1.0";
    [StringLength(300)][Display(Name = "Mô tả quy cách")] public string? Description { get; set; }
    [Display(Name = "Đang áp dụng")] public bool IsActive { get; set; } = true;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public ICollection<ProductSpecLine> Lines { get; set; } = new List<ProductSpecLine>();
}

public class ProductSpecLine
{
    public int Id { get; set; }
    public int ProductSpecId { get; set; }
    public ProductSpec? ProductSpec { get; set; }
    [StringLength(100)] public string Name { get; set; } = string.Empty;
    [StringLength(100)] public string? Value { get; set; }
    [StringLength(20)] public string? Unit { get; set; }
    public decimal? Min { get; set; }
    public decimal? Max { get; set; }
}

/// <summary>Lịch làm việc nhà máy: ngày nghỉ / ngày làm thêm / số giờ làm việc khác mặc định</summary>
public class FactoryDay
{
    public int Id { get; set; }
    [DataType(DataType.Date)] public DateTime Date { get; set; }
    public bool IsWorking { get; set; }
    /// <summary>Số giờ làm việc trong ngày (khi làm việc)</summary>
    public decimal Hours { get; set; } = 8;
    [StringLength(150)] public string? Note { get; set; }
}

public enum CostObjectKind
{
    [Display(Name = "Sản phẩm")] Product = 1,
    [Display(Name = "Trạm / chuyền sản xuất")] WorkCenter = 2,
    [Display(Name = "Bộ phận")] Department = 3
}

/// <summary>Đối tượng nhận phân bổ chi phí sản xuất chung</summary>
public class CostObject
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã đối tượng")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(150)][Display(Name = "Tên đối tượng nhận phân bổ")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Loại đối tượng")] public CostObjectKind Kind { get; set; } = CostObjectKind.Product;
    [Display(Name = "Sản phẩm")] public int? ItemId { get; set; }
    [Display(Name = "Trạm sản xuất")] public int? WorkCenterId { get; set; }
    [Display(Name = "Đang sử dụng")] public bool IsActive { get; set; } = true;
}

/// <summary>Hệ số phân bổ chi phí của đối tượng (dùng cho tiêu thức “hệ số” khi chạy tính giá thành)</summary>
public class AllocationCoefficient
{
    public int Id { get; set; }
    [Display(Name = "Đối tượng nhận phân bổ")] public int CostObjectId { get; set; }
    [Display(Name = "Năm")] public int Year { get; set; } = DateTime.Today.Year;
    [Display(Name = "Tháng (0 = cả năm)")] public int Month { get; set; }
    [Display(Name = "Hệ số")] public decimal Coefficient { get; set; } = 1;
    [StringLength(200)][Display(Name = "Ghi chú")] public string? Note { get; set; }
}

public enum LotRule
{
    [Display(Name = "Lô theo nhu cầu")] LotForLot = 1,
    [Display(Name = "Lô cố định")] Fixed = 2,
    [Display(Name = "Tối thiểu theo lô")] MinLot = 3
}

/// <summary>Tham số hoạch định của mặt hàng: thời gian chờ, tồn an toàn, quy tắc cỡ lô, hao hụt</summary>
public class PlanningParam
{
    public int Id { get; set; }
    [Display(Name = "Mặt hàng")] public int ItemId { get; set; }
    [Display(Name = "Thời gian chờ (ngày)")] public int LeadDays { get; set; } = 3;
    [Display(Name = "Tồn an toàn")] public decimal SafetyStock { get; set; }
    [Display(Name = "Quy tắc cỡ lô")] public LotRule LotRule { get; set; } = LotRule.LotForLot;
    [Display(Name = "Cỡ lô cố định / tối thiểu")] public decimal LotSize { get; set; }
    [Display(Name = "Bội số đặt")] public decimal Multiple { get; set; }
    [Display(Name = "Hao hụt (%)")] public decimal ScrapPct { get; set; }
    [Display(Name = "Đang áp dụng")] public bool IsActive { get; set; } = true;
}

/// <summary>Tổ nhân công sản xuất</summary>
public class WorkCrew
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã tổ")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(150)][Display(Name = "Tên tổ nhân công")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Trạm / chuyền")] public int? WorkCenterId { get; set; }
    [Display(Name = "Tổ trưởng")] public int? LeaderUserId { get; set; }
    [Display(Name = "Số người tối đa")] public int MaxMembers { get; set; } = 10;
    [Display(Name = "Đang sử dụng")] public bool IsActive { get; set; } = true;
}

public class WorkCrewMember
{
    public int Id { get; set; }
    public int WorkCrewId { get; set; }
    public int UserId { get; set; }
}

/// <summary>Tổ hợp sản xuất: bộ máy – khuôn – tổ nhân công hợp lệ cho một sản phẩm, kèm năng suất</summary>
public class ProductionCombo
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã tổ hợp")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(150)][Display(Name = "Tên tổ hợp sản xuất")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Sản phẩm")] public int? ItemId { get; set; }
    [Display(Name = "Máy / chuyền")] public int? WorkCenterId { get; set; }
    [Display(Name = "Khuôn / công cụ")] public int? ToolId { get; set; }
    [Display(Name = "Tổ nhân công")] public int? CrewId { get; set; }
    [Display(Name = "Năng suất (SP / giờ)")] public decimal UnitsPerHour { get; set; }
    [Display(Name = "Đang sử dụng")] public bool IsActive { get; set; } = true;
}

public enum ProdRequestStatus
{
    [Display(Name = "Chờ duyệt")] Pending = 1,
    [Display(Name = "Đã duyệt")] Approved = 2,
    [Display(Name = "Đã lập lệnh sản xuất")] Converted = 3,
    [Display(Name = "Từ chối")] Rejected = 4,
    [Display(Name = "Đã hủy")] Cancelled = 5
}

/// <summary>Yêu cầu sản xuất (từ kinh doanh / kho / kế hoạch) → duyệt → lập lệnh sản xuất</summary>
public class ProductionRequest : IBranchOwned
{
    public int Id { get; set; }
    [Required, StringLength(30)][Display(Name = "Số yêu cầu")] public string Number { get; set; } = string.Empty;
    [DataType(DataType.Date)][Display(Name = "Ngày yêu cầu")] public DateTime Date { get; set; } = DateTime.Today;
    [Display(Name = "Thành phẩm")] public int ItemId { get; set; }
    public Item? Item { get; set; }
    [Range(0.001, 1_000_000)][Display(Name = "Số lượng")] public decimal Quantity { get; set; } = 1;
    [DataType(DataType.Date)][Display(Name = "Cần hàng trước ngày")] public DateTime RequiredDate { get; set; } = DateTime.Today.AddDays(14);
    [Display(Name = "Đơn bán liên quan")] public int? SalesOrderId { get; set; }
    [Display(Name = "Loại lệnh sản xuất")] public int? MfgOrderTypeId { get; set; }
    [Display(Name = "Mức ưu tiên")] public OrderPriority Priority { get; set; } = OrderPriority.Normal;
    [StringLength(500)][Display(Name = "Lý do / ghi chú")] public string? Reason { get; set; }
    [Display(Name = "Trạng thái")] public ProdRequestStatus Status { get; set; } = ProdRequestStatus.Pending;
    [StringLength(150)] public string? RequestedBy { get; set; }
    [StringLength(150)] public string? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    [StringLength(300)] public string? DecisionNote { get; set; }
    public int? ProductionOrderId { get; set; }
    public int? BranchId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public partial class ProductionOutput
{
    /// <summary>Đã được giám sát / quản lý xác nhận sản lượng</summary>
    public bool Confirmed { get; set; }
    public DateTime? ConfirmedAt { get; set; }
    [StringLength(150)] public string? ConfirmedBy { get; set; }
}

public enum PlannedOrderKind
{
    [Display(Name = "Sản xuất")] Make = 1,
    [Display(Name = "Mua hàng")] Buy = 2
}

public enum PlannedOrderStatus
{
    [Display(Name = "Kế hoạch")] Planned = 1,
    [Display(Name = "Đã chốt")] Firmed = 2,
    [Display(Name = "Đã phát lệnh")] Released = 3,
    [Display(Name = "Đã hủy")] Cancelled = 4
}

/// <summary>Lệnh kế hoạch do hoạch định NVL (MRP) đề xuất: chốt rồi phát thành lệnh sản xuất nháp hoặc đề nghị mua hàng</summary>
public class PlannedOrder : IBranchOwned
{
    public int Id { get; set; }
    [Required, StringLength(30)] public string Number { get; set; } = string.Empty;
    public PlannedOrderKind Kind { get; set; }
    public int ItemId { get; set; }
    public Item? Item { get; set; }
    public decimal Quantity { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime DueDate { get; set; }
    public PlannedOrderStatus Status { get; set; } = PlannedOrderStatus.Planned;
    [StringLength(300)] public string? Source { get; set; }
    /// <summary>Lệnh sản xuất hoặc đề nghị mua hàng đã tạo khi phát lệnh</summary>
    [StringLength(30)] public string? ReleasedDoc { get; set; }
    public int? ReleasedDocId { get; set; }
    [StringLength(150)] public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public int? BranchId { get; set; }
}

/// <summary>Chốt WIP (sản phẩm dở dang) cuối tháng theo lệnh sản xuất</summary>
public class WipSnapshot
{
    public int Id { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public int ProductionOrderId { get; set; }
    public ProductionOrder? ProductionOrder { get; set; }
    public decimal Material { get; set; }
    public decimal Labor { get; set; }
    public decimal Overhead { get; set; }
    public decimal CompletedQty { get; set; }
    public decimal Quantity { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    [StringLength(150)] public string? CreatedBy { get; set; }
    [NotMapped] public decimal Total => Material + Labor + Overhead;
}

/// <summary>Lịch sử chuyển lệnh sản xuất giữa các nhà máy (chi nhánh)</summary>
public class InterPlantTransfer
{
    public int Id { get; set; }
    public int ProductionOrderId { get; set; }
    public ProductionOrder? ProductionOrder { get; set; }
    public int? FromBranchId { get; set; }
    public int? ToBranchId { get; set; }
    [StringLength(300)] public string? Reason { get; set; }
    [StringLength(150)] public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}
