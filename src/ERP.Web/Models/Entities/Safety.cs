using System.ComponentModel.DataAnnotations;

namespace ERP.Web.Models.Entities;

public enum IncidentKind
{
    [Display(Name = "Suýt xảy ra (near miss)")] NearMiss = 1,
    [Display(Name = "Tai nạn sơ cứu tại chỗ")] FirstAid = 2,
    [Display(Name = "Tai nạn nghỉ việc")] LostTime = 3,
    [Display(Name = "Cháy nổ")] Fire = 4,
    [Display(Name = "Hư hỏng tài sản")] Property = 5,
    [Display(Name = "Khác")] Other = 9
}

public enum IncidentSeverity
{
    [Display(Name = "Nhẹ")] Minor = 1,
    [Display(Name = "Trung bình")] Moderate = 2,
    [Display(Name = "Nghiêm trọng")] Serious = 3,
    [Display(Name = "Chết người")] Fatal = 4
}

public enum IncidentStatus
{
    [Display(Name = "Đang xử lý")] Open = 1,
    [Display(Name = "Đã khắc phục, đóng")] Closed = 2
}

public enum FireEquipmentKind
{
    [Display(Name = "Bình chữa cháy")] Extinguisher = 1,
    [Display(Name = "Họng nước chữa cháy")] Hydrant = 2,
    [Display(Name = "Báo cháy")] Alarm = 3,
    [Display(Name = "Hệ thống phun nước")] Sprinkler = 4,
    [Display(Name = "Đèn chiếu sáng sự cố / chỉ dẫn")] EmergencyLight = 5,
    [Display(Name = "Khác")] Other = 9
}

/// <summary>Sổ tai nạn, sự cố an toàn lao động và cháy nổ</summary>
public class SafetyIncident
{
    public int Id { get; set; }
    [StringLength(20)] public string Number { get; set; } = string.Empty;
    [DataType(DataType.Date)][Display(Name = "Ngày xảy ra")] public DateTime Date { get; set; } = DateTime.Today;
    [Display(Name = "Loại sự cố")] public IncidentKind Kind { get; set; } = IncidentKind.NearMiss;
    [Display(Name = "Mức độ")] public IncidentSeverity Severity { get; set; } = IncidentSeverity.Minor;
    [Required(ErrorMessage = "Nhập địa điểm"), StringLength(150)][Display(Name = "Địa điểm")] public string Location { get; set; } = string.Empty;
    [Display(Name = "Người liên quan")] public int? EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    [Required(ErrorMessage = "Mô tả sự cố"), StringLength(1000)][Display(Name = "Mô tả")] public string Description { get; set; } = string.Empty;
    [StringLength(500)][Display(Name = "Nguyên nhân")] public string? Cause { get; set; }
    [Range(0, 3650)][Display(Name = "Số ngày nghỉ việc")] public int LostDays { get; set; }
    [StringLength(500)][Display(Name = "Biện pháp khắc phục")] public string? Corrective { get; set; }
    public IncidentStatus Status { get; set; } = IncidentStatus.Open;
    [DataType(DataType.Date)] public DateTime? ClosedDate { get; set; }
    [StringLength(150)] public string? ReportedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>Thiết bị phòng cháy chữa cháy: lịch kiểm tra định kỳ và hạn nạp / thay thế</summary>
public class FireEquipment
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(30)][Display(Name = "Mã thiết bị")] public string Code { get; set; } = string.Empty;
    [Display(Name = "Loại")] public FireEquipmentKind Kind { get; set; } = FireEquipmentKind.Extinguisher;
    [Required(ErrorMessage = "Nhập vị trí"), StringLength(150)][Display(Name = "Vị trí")] public string Location { get; set; } = string.Empty;
    [Range(1, 3650)][Display(Name = "Kiểm tra mỗi (ngày)")] public int InspectEveryDays { get; set; } = 30;
    [DataType(DataType.Date)][Display(Name = "Kiểm tra gần nhất")] public DateTime? LastInspected { get; set; }
    [DataType(DataType.Date)][Display(Name = "Hạn nạp / thay thế")] public DateTime? ExpiryDate { get; set; }
    [Display(Name = "Kiểm tra gần nhất đạt")] public bool LastPassed { get; set; } = true;
    [DataType(DataType.Date)] public DateTime InstalledDate { get; set; } = DateTime.Today;
    public bool IsActive { get; set; } = true;
    [StringLength(300)] public string? Note { get; set; }
    public DateTime? NextDue => LastInspected == null ? InstalledDate.AddDays(InspectEveryDays) : LastInspected.Value.AddDays(InspectEveryDays);
}

public class FireInspection
{
    public int Id { get; set; }
    public int EquipmentId { get; set; }
    public FireEquipment? Equipment { get; set; }
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    public bool Passed { get; set; } = true;
    [StringLength(300)] public string? Note { get; set; }
    [StringLength(150)] public string? Inspector { get; set; }
}

/// <summary>Cấp phát trang bị bảo hộ lao động cho nhân viên và hạn thay</summary>
public class PpeIssue
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    [Required(ErrorMessage = "Nhập tên trang bị"), StringLength(150)][Display(Name = "Trang bị")] public string Item { get; set; } = string.Empty;
    [Range(0.001, 10000)] public decimal Quantity { get; set; } = 1;
    [DataType(DataType.Date)] public DateTime IssuedDate { get; set; } = DateTime.Today;
    [DataType(DataType.Date)][Display(Name = "Hạn thay")] public DateTime? ExpiryDate { get; set; }
    [DataType(DataType.Date)] public DateTime? ReturnedDate { get; set; }
    [StringLength(300)] public string? Note { get; set; }
}

/// <summary>Huấn luyện an toàn vệ sinh lao động, PCCC của nhân viên và hạn huấn luyện lại</summary>
public class SafetyTraining
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    [Required(ErrorMessage = "Nhập tên khóa huấn luyện"), StringLength(150)][Display(Name = "Khóa huấn luyện")] public string Course { get; set; } = string.Empty;
    [DataType(DataType.Date)] public DateTime TrainedDate { get; set; } = DateTime.Today;
    [DataType(DataType.Date)][Display(Name = "Hết hạn / huấn luyện lại")] public DateTime? ExpiryDate { get; set; }
    [StringLength(60)] public string? CertificateNo { get; set; }
    [StringLength(300)] public string? Note { get; set; }
}
