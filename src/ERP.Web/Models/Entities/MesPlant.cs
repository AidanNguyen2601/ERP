using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

// =====================================================================
//  MES: bảo trì theo giờ chạy (MESA-9), kiểm soát tài liệu và hồ sơ lô điện tử (MESA-4),
//  phân tích hiệu suất và Andon (MESA-11), tích hợp ERP và phân quyền theo xưởng (ISA-95)
// =====================================================================
public partial class MaintenancePlan
{
    /// <summary>Chu kỳ theo giờ chạy máy (0 = chỉ theo lịch ngày). Đến hạn khi giờ chạy kể từ lần bảo dưỡng trước vượt chu kỳ.</summary>
    [Range(0, 1_000_000)][Display(Name = "Chu kỳ theo giờ chạy (giờ)")] public decimal IntervalHours { get; set; }
    /// <summary>Số giờ chạy lũy kế của thiết bị tại lần bảo dưỡng gần nhất</summary>
    public decimal HoursAtLastDone { get; set; }
}

public partial class Equipment
{
    /// <summary>Số giờ chạy trước khi dùng MES (cộng với giờ chạy ghi nhận từ sản lượng để ra tổng giờ chạy)</summary>
    [Range(0, 10_000_000)][Display(Name = "Giờ chạy ban đầu")] public decimal InitialRunHours { get; set; }
}

public partial class MaintenanceOrder
{
    /// <summary>Sự cố dừng máy ghi nhận tại xưởng sinh ra phiếu sửa chữa này</summary>
    public int? ResourceStatusLogId { get; set; }
}

public enum ControlledDocKind
{
    [Display(Name = "Bản vẽ")] Drawing = 1,
    [Display(Name = "SOP / hướng dẫn công việc")] Sop = 2,
    [Display(Name = "Công thức / định mức")] Recipe = 3,
    [Display(Name = "Tiêu chuẩn / quy cách")] Spec = 4,
    [Display(Name = "Khác")] Other = 5
}

public enum ControlledDocStatus
{
    [Display(Name = "Soạn thảo")] Draft = 1,
    [Display(Name = "Chờ phê duyệt")] Pending = 2,
    [Display(Name = "Đã phê duyệt")] Approved = 3,
    [Display(Name = "Bị từ chối")] Rejected = 4,
    [Display(Name = "Hết hiệu lực")] Obsolete = 5
}

/// <summary>Tài liệu kiểm soát: bản vẽ, SOP, công thức, tiêu chuẩn có phiên bản, phê duyệt và hiệu lực theo ngày</summary>
public class ControlledDoc
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã tài liệu"), StringLength(40)][Display(Name = "Mã tài liệu")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tiêu đề"), StringLength(200)][Display(Name = "Tiêu đề")] public string Title { get; set; } = string.Empty;
    [Display(Name = "Loại")] public ControlledDocKind Kind { get; set; } = ControlledDocKind.Drawing;
    [Range(1, 999)][Display(Name = "Phiên bản")] public int Version { get; set; } = 1;
    [Display(Name = "Trạng thái")] public ControlledDocStatus Status { get; set; } = ControlledDocStatus.Draft;
    [Display(Name = "Sản phẩm")] public int? ItemId { get; set; }
    public Item? Item { get; set; }
    /// <summary>SOP gắn với tài liệu: chỉ khi tài liệu đang hiệu lực thì SOP mới hiển thị tại xưởng</summary>
    public int? SopId { get; set; }
    public Sop? Sop { get; set; }
    /// <summary>Công thức (BOM) gắn với tài liệu</summary>
    public int? BomId { get; set; }
    public Bom? Bom { get; set; }
    [StringLength(400)][Display(Name = "Đường dẫn / vị trí tệp")] public string? Link { get; set; }
    [StringLength(1500)][Display(Name = "Nội dung thay đổi / ghi chú")] public string? Note { get; set; }
    [DataType(DataType.Date)][Display(Name = "Hiệu lực từ")] public DateTime? EffectiveFrom { get; set; }
    [DataType(DataType.Date)][Display(Name = "Hiệu lực đến")] public DateTime? EffectiveTo { get; set; }
    public int? AuthorId { get; set; }
    [StringLength(100)] public string? AuthorName { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? SubmittedAt { get; set; }
    [StringLength(100)] public string? ApprovedByName { get; set; }
    public int? ApprovedById { get; set; }
    public DateTime? ApprovedAt { get; set; }
    [StringLength(300)] public string? RejectReason { get; set; }
    [NotMapped] public bool EffectiveNow => Status == ControlledDocStatus.Approved && (EffectiveFrom == null || EffectiveFrom <= DateTime.Today) && (EffectiveTo == null || EffectiveTo >= DateTime.Today);
}

/// <summary>Ký duyệt hồ sơ lô điện tử (eBR) của một lệnh sản xuất; dấu vân tay dữ liệu để phát hiện thay đổi sau khi ký</summary>
public class EbrApproval
{
    public int Id { get; set; }
    public int ProductionOrderId { get; set; }
    public ProductionOrder? ProductionOrder { get; set; }
    public DateTime ApprovedAt { get; set; } = DateTime.Now;
    public int? ApprovedById { get; set; }
    [StringLength(100)] public string? ApprovedByName { get; set; }
    [StringLength(500)] public string? Remarks { get; set; }
    [Required, StringLength(80)] public string DataHash { get; set; } = string.Empty;
}

public enum AndonKind
{
    [Display(Name = "Bảo trì / sửa máy")] Maintenance = 1,
    [Display(Name = "Chất lượng")] Quality = 2,
    [Display(Name = "Vật tư")] Material = 3,
    [Display(Name = "Quản lý / hỗ trợ khác")] Supervisor = 4
}

/// <summary>Cuộc gọi hỗ trợ Andon từ chuyền: hiển thị trên bảng Andon cho tới khi được xử lý xong</summary>
public class AndonCall
{
    public int Id { get; set; }
    public int WorkCenterId { get; set; }
    public WorkCenter? WorkCenter { get; set; }
    public AndonKind Kind { get; set; } = AndonKind.Maintenance;
    [StringLength(200)] public string? Message { get; set; }
    public DateTime RaisedAt { get; set; } = DateTime.Now;
    [StringLength(100)] public string? RaisedByName { get; set; }
    public DateTime? AckedAt { get; set; }
    [StringLength(100)] public string? AckedByName { get; set; }
    public DateTime? ResolvedAt { get; set; }
    [StringLength(100)] public string? ResolvedByName { get; set; }
    [StringLength(40)] public string? ClientRef { get; set; }
    [NotMapped] public bool Open => ResolvedAt == null;
}

/// <summary>Giới hạn quyền của người dùng theo xưởng; người dùng không có dòng nào được xem mọi xưởng</summary>
public class WorkshopAccess
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public AppUser? User { get; set; }
    public int WorkCenterId { get; set; }
    public WorkCenter? WorkCenter { get; set; }
}
