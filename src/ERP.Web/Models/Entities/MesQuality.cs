using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

// =====================================================================
//  MES: chất lượng (MESA-7), quy trình (MESA-8), nhân công (MESA-6)
// =====================================================================
public partial class QcPlan
{
    /// <summary>Tần suất kiểm tra trong quá trình (phút) cho lệnh việc đang chạy; 0 = không theo tần suất</summary>
    [Range(0, 100000)][Display(Name = "Tần suất kiểm tra trong quá trình (phút)")] public int FrequencyMinutes { get; set; }
    /// <summary>Khóa lô (không xuất kho) từ lúc lập phiếu kiểm đến khi có kết quả Đạt</summary>
    [Display(Name = "Giữ lô chờ kết quả kiểm")] public bool HoldLot { get; set; }
}

public enum LotHoldSource
{
    [Display(Name = "Thủ công")] Manual = 1,
    [Display(Name = "Kiểm tra chất lượng")] Qc = 2,
    [Display(Name = "Điểm kiểm soát tới hạn (CCP)")] Ccp = 3
}

/// <summary>Lô đang bị giữ / biệt trữ: không được xuất kho (bán, sản xuất…) cho tới khi được giải phóng</summary>
public class LotHold
{
    public int Id { get; set; }
    /// <summary>Để trống = áp dụng cho mọi mặt hàng có số lô này</summary>
    public int? ItemId { get; set; }
    public Item? Item { get; set; }
    [Required, StringLength(60)] public string LotNo { get; set; } = string.Empty;
    [Required, StringLength(300)] public string Reason { get; set; } = string.Empty;
    public LotHoldSource Source { get; set; } = LotHoldSource.Manual;
    [StringLength(30)] public string? RefType { get; set; }
    public int? RefId { get; set; }
    public bool Active { get; set; } = true;
    public DateTime HeldAt { get; set; } = DateTime.Now;
    [StringLength(100)] public string? HeldByName { get; set; }
    public DateTime? ReleasedAt { get; set; }
    [StringLength(100)] public string? ReleasedByName { get; set; }
    [StringLength(300)] public string? ReleaseNote { get; set; }
}

public partial class ProcessSpec
{
    /// <summary>Điểm kiểm soát tới hạn (CCP / HACCP): vượt giới hạn là sai lệch bắt buộc xử lý và giữ lô</summary>
    [Display(Name = "Điểm kiểm soát tới hạn (CCP)")] public bool IsCcp { get; set; }
    [StringLength(200)][Display(Name = "Mối nguy")] public string? Hazard { get; set; }
    [StringLength(300)][Display(Name = "Hành động khắc phục chuẩn")] public string? CorrectiveAction { get; set; }
    [Display(Name = "Giá trị mục tiêu")] public decimal? Target { get; set; }
    /// <summary>Công thức (BOM / phiên bản) áp dụng; để trống = mọi công thức</summary>
    public int? BomId { get; set; }
    public Bom? Bom { get; set; }
    [Range(0, 100000)][Display(Name = "Giám sát mỗi (phút)")] public int MonitorEveryMinutes { get; set; }
}

public enum CcpDecision
{
    [Display(Name = "Giải phóng lô")] Release = 1,
    [Display(Name = "Xử lý lại / tái chế")] Rework = 2,
    [Display(Name = "Loại bỏ lô")] Reject = 3
}

/// <summary>Sai lệch tại điểm kiểm soát tới hạn: lô bị giữ cho tới khi ghi nhận hành động khắc phục và quyết định xử lý</summary>
public class CcpDeviation
{
    public int Id { get; set; }
    public DateTime OpenedAt { get; set; } = DateTime.Now;
    public int? ProcessReadingId { get; set; }
    public int? ProductionOrderId { get; set; }
    public ProductionOrder? ProductionOrder { get; set; }
    public int? WorkJobId { get; set; }
    public int? WorkCenterId { get; set; }
    public WorkCenter? WorkCenter { get; set; }
    [StringLength(60)] public string? LotNo { get; set; }
    [Required, StringLength(40)] public string Parameter { get; set; } = string.Empty;
    public decimal Value { get; set; }
    [StringLength(100)] public string? Limit { get; set; }
    [StringLength(200)] public string? Hazard { get; set; }
    public bool Open { get; set; } = true;
    [StringLength(500)] public string? Action { get; set; }
    public CcpDecision? Decision { get; set; }
    public DateTime? ClosedAt { get; set; }
    [StringLength(100)] public string? ClosedByName { get; set; }
    public int? LotHoldId { get; set; }
}

/// <summary>Hướng dẫn công việc chuẩn (SOP) theo công đoạn, hiển thị cho công nhân tại xưởng</summary>
public class Sop
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(30)][Display(Name = "Mã SOP")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tiêu đề"), StringLength(200)][Display(Name = "Tiêu đề")] public string Title { get; set; } = string.Empty;
    [Range(1, 999)][Display(Name = "Phiên bản")] public int Version { get; set; } = 1;
    [Display(Name = "Sản phẩm")] public int? ItemId { get; set; }
    public Item? Item { get; set; }
    [Display(Name = "Chuyền / máy")] public int? WorkCenterId { get; set; }
    public WorkCenter? WorkCenter { get; set; }
    [StringLength(100)][Display(Name = "Công đoạn")] public string? OperationName { get; set; }
    [DataType(DataType.Date)][Display(Name = "Hiệu lực từ")] public DateTime? EffectiveFrom { get; set; }
    [DataType(DataType.Date)][Display(Name = "Hiệu lực đến")] public DateTime? EffectiveTo { get; set; }
    [Display(Name = "Đang áp dụng")] public bool IsActive { get; set; } = true;
    [Display(Name = "Bắt buộc xác nhận đã đọc trước khi bắt đầu")] public bool RequireAck { get; set; }
    public ICollection<SopStep> Steps { get; set; } = new List<SopStep>();
    public bool EffectiveOn(DateTime d) => IsActive && (EffectiveFrom == null || EffectiveFrom <= d) && (EffectiveTo == null || EffectiveTo >= d);
}

public class SopStep
{
    public int Id { get; set; }
    public int SopId { get; set; }
    public Sop? Sop { get; set; }
    public int Seq { get; set; }
    [Required, StringLength(500)] public string Text { get; set; } = string.Empty;
    /// <summary>Bước quan trọng: hiển thị nổi bật (an toàn, chất lượng)</summary>
    public bool IsCritical { get; set; }
}

/// <summary>Công nhân xác nhận đã đọc SOP cho một lệnh việc</summary>
public class SopAck
{
    public int Id { get; set; }
    public int SopId { get; set; }
    public Sop? Sop { get; set; }
    public int WorkJobId { get; set; }
    public WorkJob? WorkJob { get; set; }
    public int? UserId { get; set; }
    [StringLength(100)] public string? UserName { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
    [StringLength(40)] public string? ClientRef { get; set; }
}

/// <summary>Danh mục kỹ năng / chứng chỉ tay nghề</summary>
public class Skill
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(100)][Display(Name = "Kỹ năng / chứng chỉ")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Đang sử dụng")] public bool IsActive { get; set; } = true;
}

public class EmployeeSkill
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public int SkillId { get; set; }
    public Skill? Skill { get; set; }
    [Range(1, 5)] public int Level { get; set; } = 1;
    [StringLength(40)] public string? CertNo { get; set; }
    [DataType(DataType.Date)] public DateTime? IssuedDate { get; set; }
    [DataType(DataType.Date)] public DateTime? ExpiryDate { get; set; }
    [StringLength(200)] public string? Note { get; set; }
    [NotMapped] public bool Expired => ExpiryDate != null && ExpiryDate.Value.Date < DateTime.Today;
}

/// <summary>Điều kiện tay nghề để làm một công đoạn hoặc vận hành một thiết bị / chuyền</summary>
public class SkillRequirement
{
    public int Id { get; set; }
    public int SkillId { get; set; }
    public Skill? Skill { get; set; }
    public int? WorkCenterId { get; set; }
    public WorkCenter? WorkCenter { get; set; }
    [StringLength(100)] public string? OperationName { get; set; }
    [Range(1, 5)] public int MinLevel { get; set; } = 1;
}

/// <summary>Phân công nhân sự vào chuyền theo ngày và ca</summary>
public class ShiftAssignment
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public int WorkCenterId { get; set; }
    public WorkCenter? WorkCenter { get; set; }
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    [Required, StringLength(20)] public string ShiftName { get; set; } = "Ca 1";
    [StringLength(100)] public string? OperationName { get; set; }
    [StringLength(200)] public string? Note { get; set; }
    /// <summary>Phân công dù thiếu kỹ năng (người phân công đã xác nhận)</summary>
    public bool SkillOverride { get; set; }
    [StringLength(100)] public string? CreatedByName { get; set; }
}

/// <summary>Thời gian làm việc của một người theo lệnh việc, kèm sản lượng được tính cho người đó</summary>
public class WorkTimeEntry
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public int WorkJobId { get; set; }
    public WorkJob? WorkJob { get; set; }
    public int ProductionOrderId { get; set; }
    public int? WorkCenterId { get; set; }
    public WorkCenter? WorkCenter { get; set; }
    [StringLength(100)] public string? OperationName { get; set; }
    [StringLength(20)] public string ShiftName { get; set; } = "Ca 1";
    public DateTime StartAt { get; set; } = DateTime.Now;
    public DateTime? EndAt { get; set; }
    public decimal Minutes { get; set; }
    public decimal GoodQty { get; set; }
    public decimal ScrapQty { get; set; }
    [StringLength(20)] public string Source { get; set; } = "Màn hình xưởng";
    [StringLength(40)] public string? ClientRef { get; set; }
}

/// <summary>Đơn giá lương sản phẩm theo mặt hàng và / hoặc công đoạn (cụ thể hơn thì được ưu tiên)</summary>
public class PieceRateRule
{
    public int Id { get; set; }
    public int? ItemId { get; set; }
    public Item? Item { get; set; }
    [StringLength(100)] public string? OperationName { get; set; }
    [Range(0, 100_000_000)] public decimal Rate { get; set; }
    [DataType(DataType.Date)] public DateTime EffectiveFrom { get; set; } = DateTime.Today;
    [StringLength(200)] public string? Note { get; set; }
    public bool IsActive { get; set; } = true;
}

public partial class PieceRateEntry
{
    /// <summary>Dòng lương sản phẩm sinh tự động từ thời gian làm việc theo lệnh việc</summary>
    public int? WorkTimeEntryId { get; set; }
}
