using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

// =====================================================================
//  MES: quản lý nguồn lực (MESA-1) và lập lịch chi tiết (MESA-2)
// =====================================================================
public enum ResourceKind
{
    [Display(Name = "Xưởng")] Workshop = 1,
    [Display(Name = "Chuyền")] Line = 2,
    [Display(Name = "Máy")] Machine = 3,
    [Display(Name = "Công cụ")] Tool = 4,
    [Display(Name = "Khuôn")] Mold = 5
}

/// <summary>Trạng thái nguồn lực hiển thị theo thời gian thực</summary>
public enum ResourceState
{
    [Display(Name = "Đang chạy")] Running = 1,
    [Display(Name = "Dừng")] Down = 2,
    [Display(Name = "Chờ")] Waiting = 3,
    [Display(Name = "Bảo trì")] Maintenance = 4
}

public enum OrderPriority
{
    [Display(Name = "Thấp")] Low = 1,
    [Display(Name = "Bình thường")] Normal = 2,
    [Display(Name = "Cao")] High = 3,
    [Display(Name = "Khẩn cấp")] Urgent = 4
}

public partial class WorkCenter
{
    [Display(Name = "Loại nguồn lực")] public ResourceKind Kind { get; set; } = ResourceKind.Line;
    [Display(Name = "Thuộc (xưởng / chuyền)")] public int? ParentId { get; set; }
    public WorkCenter? Parent { get; set; }
    [Range(0, 1440)][Display(Name = "Thời gian đổi mã hàng (phút)")] public decimal SetupMinutes { get; set; }
    [Range(0, 1440)][Display(Name = "Thời gian vệ sinh dây chuyền (phút)")] public decimal CleaningMinutes { get; set; }
    /// <summary>Các nguồn lực cùng nhóm tương đương có thể thay thế nhau khi máy hỏng</summary>
    [StringLength(30)][Display(Name = "Nhóm tương đương")] public string? AltGroup { get; set; }
    [NotMapped] public bool Schedulable => Kind is ResourceKind.Line or ResourceKind.Machine;
    [NotMapped] public decimal DailyHours => HoursPerDay * Efficiency / 100m;
    /// <summary>Năng lực tối đa mỗi ngày (số sản phẩm) = giờ hữu dụng × năng suất định mức</summary>
    [NotMapped] public decimal DailyUnits => DailyHours * UnitsPerHour;
}

public partial class ProductionOrder
{
    [Display(Name = "Mức ưu tiên")] public OrderPriority Priority { get; set; } = OrderPriority.Normal;
}

public partial class ProductionOperation
{
    /// <summary>Khuôn / công cụ chuyên dùng của công đoạn (nguồn lực loại Khuôn, Công cụ)</summary>
    public int? ToolId { get; set; }
    public WorkCenter? Tool { get; set; }
    /// <summary>Lịch đã được người lập kế hoạch kéo thả cố định: bộ lập lịch tự động không xê dịch</summary>
    public bool Locked { get; set; }
    public ICollection<OperationCrew> Crew { get; set; } = new List<OperationCrew>();
}

/// <summary>Nhân sự được gán cho một công đoạn của lệnh sản xuất</summary>
public class OperationCrew
{
    public int Id { get; set; }
    public int ProductionOperationId { get; set; }
    public ProductionOperation? Operation { get; set; }
    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }
}

/// <summary>Lịch sử trạng thái nguồn lực đặt tay (dừng, chờ, bảo trì) kèm lý do – nguồn tính thời gian dừng máy</summary>
public class ResourceStatusLog
{
    public int Id { get; set; }
    public int WorkCenterId { get; set; }
    public WorkCenter? WorkCenter { get; set; }
    public ResourceState State { get; set; }
    [StringLength(200)] public string? Reason { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.Now;
    public DateTime? EndedAt { get; set; }
    /// <summary>Dự kiến hoạt động lại – bộ lập lịch không xếp việc cho nguồn lực này trước thời điểm đó</summary>
    public DateTime? ExpectedBack { get; set; }
    public int? UserId { get; set; }
    [StringLength(100)] public string? UserName { get; set; }
    [NotMapped] public decimal Minutes => (decimal)((EndedAt ?? DateTime.Now) - StartedAt).TotalMinutes;
}

/// <summary>Định biên và năng suất định mức của một chuyền / máy cho một sản phẩm (để trống sản phẩm = áp dụng cho mọi sản phẩm)</summary>
public class ResourceStandard
{
    public int Id { get; set; }
    public int WorkCenterId { get; set; }
    public WorkCenter? WorkCenter { get; set; }
    public int? ItemId { get; set; }
    public Item? Item { get; set; }
    [Range(1, 1000)][Display(Name = "Định biên (người / ca)")] public int Crew { get; set; } = 1;
    [Range(0, 1_000_000)][Display(Name = "Năng suất định mức (SP / giờ)")] public decimal UnitsPerHour { get; set; }
    [StringLength(200)] public string? Note { get; set; }
}

/// <summary>Thời gian đổi mã hàng và vệ sinh khi chuyển từ nhóm hàng này sang nhóm hàng khác trên một nguồn lực (để trống = mọi nguồn lực / mọi nhóm)</summary>
public class ChangeoverRule
{
    public int Id { get; set; }
    public int? WorkCenterId { get; set; }
    public WorkCenter? WorkCenter { get; set; }
    public int? FromGroupId { get; set; }
    public ItemGroup? FromGroup { get; set; }
    public int? ToGroupId { get; set; }
    public ItemGroup? ToGroup { get; set; }
    [Range(0, 1440)][Display(Name = "Đổi mã (phút)")] public decimal SetupMinutes { get; set; }
    [Range(0, 1440)][Display(Name = "Vệ sinh (phút)")] public decimal CleaningMinutes { get; set; }
    [StringLength(200)] public string? Note { get; set; }
}

public enum ScheduleTrigger
{
    [Display(Name = "Lập lịch thủ công")] Manual = 1,
    [Display(Name = "Máy hỏng / nguồn lực dừng")] ResourceDown = 2,
    [Display(Name = "Thiếu nguyên vật liệu")] MaterialShortage = 3,
    [Display(Name = "Đơn hàng gấp")] UrgentOrder = 4,
    [Display(Name = "Kéo thả trên Gantt")] Drag = 5
}

/// <summary>Một lần lập / lập lại lịch và các thay đổi so với lịch trước</summary>
public class ScheduleRun
{
    public int Id { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
    public int? UserId { get; set; }
    [StringLength(100)] public string? UserName { get; set; }
    public ScheduleTrigger Trigger { get; set; } = ScheduleTrigger.Manual;
    [StringLength(300)] public string? Note { get; set; }
    public int Operations { get; set; }
    public int Moved { get; set; }
    public int Late { get; set; }
    public ICollection<ScheduleChange> Changes { get; set; } = new List<ScheduleChange>();
}

public class ScheduleChange
{
    public int Id { get; set; }
    public int ScheduleRunId { get; set; }
    public ScheduleRun? Run { get; set; }
    public int ProductionOperationId { get; set; }
    public ProductionOperation? Operation { get; set; }
    public DateTime? OldStart { get; set; }
    public DateTime? OldEnd { get; set; }
    public DateTime NewStart { get; set; }
    public DateTime NewEnd { get; set; }
    public int? OldWorkCenterId { get; set; }
    public int? NewWorkCenterId { get; set; }
    [StringLength(200)] public string? Why { get; set; }
}

// =====================================================================
//  MES: điều độ sản xuất (MESA-3)
// =====================================================================
public enum WorkJobStatus
{
    [Display(Name = "Đã phát")] Dispatched = 1,
    [Display(Name = "Đang chạy")] InProgress = 2,
    [Display(Name = "Hoàn thành")] Done = 3,
    [Display(Name = "Đã hủy")] Cancelled = 4
}

/// <summary>Lệnh việc phát xuống xưởng: một công đoạn của lệnh sản xuất, chia theo mẻ / lô / ca, giao cho một chuyền hoặc máy</summary>
public class WorkJob
{
    public int Id { get; set; }
    [Required, StringLength(30)] public string Number { get; set; } = string.Empty;
    public int ProductionOrderId { get; set; }
    public ProductionOrder? ProductionOrder { get; set; }
    public int? ProductionOperationId { get; set; }
    public ProductionOperation? Operation { get; set; }
    /// <summary>Chuyền / máy thực hiện</summary>
    public int? WorkCenterId { get; set; }
    public WorkCenter? WorkCenter { get; set; }
    /// <summary>Xưởng quản lý chuyền (cha của chuyền)</summary>
    public int? WorkshopId { get; set; }
    public WorkCenter? Workshop { get; set; }
    /// <summary>Số thứ tự mẻ trong công đoạn (1, 2, 3…)</summary>
    public int BatchNo { get; set; } = 1;
    [StringLength(40)] public string? LotNo { get; set; }
    [StringLength(20)] public string Shift { get; set; } = "Ca 1";
    [DataType(DataType.Date)] public DateTime PlannedDate { get; set; } = DateTime.Today;
    public DateTime PlannedStart { get; set; }
    public DateTime PlannedEnd { get; set; }
    public decimal PlannedQty { get; set; }
    public decimal GoodQty { get; set; }
    public decimal ScrapQty { get; set; }
    public decimal Minutes { get; set; }
    public WorkJobStatus Status { get; set; } = WorkJobStatus.Dispatched;
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    [StringLength(300)] public string? Note { get; set; }
    public int? CreatedById { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    [NotMapped] public bool IsOpen => Status is WorkJobStatus.Dispatched or WorkJobStatus.InProgress;
    [NotMapped] public decimal Remaining => Math.Max(0, PlannedQty - GoodQty);
}
