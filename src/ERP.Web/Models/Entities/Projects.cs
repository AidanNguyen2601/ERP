using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

// =====================================================================
//  DỊCH VỤ & DỰ ÁN: chấm giờ, thu tiền theo mốc, hợp đồng thuê bao
// =====================================================================
public enum ProjectStatus
{
    [Display(Name = "Đang thực hiện")] Active = 1,
    [Display(Name = "Tạm dừng")] OnHold = 2,
    [Display(Name = "Hoàn thành")] Done = 3,
    [Display(Name = "Hủy")] Cancelled = 4
}

public enum ProjectBilling
{
    [Display(Name = "Theo giờ công (T&M)")] TimeAndMaterial = 1,
    [Display(Name = "Theo mốc nghiệm thu")] Milestone = 2
}

public enum TimeStatus
{
    [Display(Name = "Chờ duyệt")] Draft = 1,
    [Display(Name = "Đã duyệt")] Approved = 2,
    [Display(Name = "Đã lập hóa đơn")] Invoiced = 3,
    [Display(Name = "Từ chối")] Rejected = 4
}

public enum MilestoneStatus
{
    [Display(Name = "Chưa nghiệm thu")] Planned = 1,
    [Display(Name = "Đã nghiệm thu")] Accepted = 2,
    [Display(Name = "Đã lập hóa đơn")] Invoiced = 3
}

public class ServiceProject : IBranchOwned
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã dự án"), StringLength(20)][Display(Name = "Mã dự án")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên dự án"), StringLength(200)][Display(Name = "Tên dự án")] public string Name { get; set; } = string.Empty;
    [Required(ErrorMessage = "Chọn khách hàng")][Display(Name = "Khách hàng")] public int? CustomerId { get; set; }
    public Partner? Customer { get; set; }
    [Display(Name = "Cách thu tiền")] public ProjectBilling Billing { get; set; } = ProjectBilling.TimeAndMaterial;
    [Display(Name = "Trạng thái")] public ProjectStatus Status { get; set; } = ProjectStatus.Active;
    [DataType(DataType.Date)][Display(Name = "Bắt đầu")] public DateTime StartDate { get; set; } = DateTime.Today;
    [DataType(DataType.Date)][Display(Name = "Kết thúc dự kiến")] public DateTime? EndDate { get; set; }
    [Range(0, 1_000_000_000_000)][Display(Name = "Giá trị hợp đồng / ngân sách doanh thu")] public decimal Budget { get; set; }
    [Range(0, 1_000_000_000)][Display(Name = "Đơn giá giờ mặc định")] public decimal DefaultRate { get; set; }
    [Range(0, 100)][Display(Name = "Thuế GTGT (%)")] public int VatRate { get; set; } = 10;
    [Display(Name = "Người phụ trách")] public int? ManagerId { get; set; }
    public Employee? Manager { get; set; }
    [Display(Name = "Chi nhánh")] public int? BranchId { get; set; }
    [StringLength(500)][Display(Name = "Ghi chú")] public string? Note { get; set; }
    public ICollection<ProjectMember> Members { get; set; } = new List<ProjectMember>();
    public ICollection<ProjectMilestone> Milestones { get; set; } = new List<ProjectMilestone>();
}

public class ProjectMember
{
    public int Id { get; set; }
    public int ProjectId { get; set; }
    public ServiceProject? Project { get; set; }
    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    /// <summary>Đơn giá giờ thu của khách (0 = dùng đơn giá mặc định của dự án)</summary>
    [Range(0, 1_000_000_000)][Display(Name = "Đơn giá thu / giờ")] public decimal BillRate { get; set; }
    /// <summary>Giá vốn giờ công (0 = suy từ lương cơ bản / 176 giờ)</summary>
    [Range(0, 1_000_000_000)][Display(Name = "Giá vốn / giờ")] public decimal CostRate { get; set; }
}

public class ProjectTime
{
    public int Id { get; set; }
    public int ProjectId { get; set; }
    public ServiceProject? Project { get; set; }
    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    [DataType(DataType.Date)][Display(Name = "Ngày")] public DateTime Date { get; set; } = DateTime.Today;
    [Range(0.25, 24, ErrorMessage = "Số giờ từ 0,25 đến 24")][Display(Name = "Số giờ")] public decimal Hours { get; set; }
    [Required(ErrorMessage = "Nhập nội dung công việc"), StringLength(300)][Display(Name = "Công việc")] public string Description { get; set; } = string.Empty;
    [Display(Name = "Tính tiền khách")] public bool Billable { get; set; } = true;
    public TimeStatus Status { get; set; } = TimeStatus.Draft;
    /// <summary>Đơn giá thu và giá vốn chốt tại lúc ghi giờ</summary>
    public decimal BillRate { get; set; }
    public decimal CostRate { get; set; }
    public int? InvoiceId { get; set; }
    [NotMapped] public decimal BillAmount => Billable ? Math.Round(Hours * BillRate, 0) : 0;
    [NotMapped] public decimal CostAmount => Math.Round(Hours * CostRate, 0);
}

public class ProjectMilestone
{
    public int Id { get; set; }
    public int ProjectId { get; set; }
    public ServiceProject? Project { get; set; }
    [Required(ErrorMessage = "Nhập tên mốc"), StringLength(200)][Display(Name = "Mốc nghiệm thu")] public string Name { get; set; } = string.Empty;
    [DataType(DataType.Date)][Display(Name = "Hạn")] public DateTime? DueDate { get; set; }
    [Range(0, 1_000_000_000_000)][Display(Name = "Số tiền (chưa VAT)")] public decimal Amount { get; set; }
    public MilestoneStatus Status { get; set; } = MilestoneStatus.Planned;
    public DateTime? AcceptedOn { get; set; }
    public int? InvoiceId { get; set; }
}

public class Subscription : IBranchOwned
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã hợp đồng")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên dịch vụ"), StringLength(200)][Display(Name = "Dịch vụ thuê bao")] public string Name { get; set; } = string.Empty;
    [Required(ErrorMessage = "Chọn khách hàng")][Display(Name = "Khách hàng")] public int? CustomerId { get; set; }
    public Partner? Customer { get; set; }
    [Display(Name = "Hàng hóa / dịch vụ")] public int? ItemId { get; set; }
    public Item? Item { get; set; }
    [Range(0, 1_000_000_000_000)][Display(Name = "Phí mỗi kỳ (chưa VAT)")] public decimal Amount { get; set; }
    [Range(0, 100)][Display(Name = "Thuế GTGT (%)")] public int VatRate { get; set; } = 10;
    [Range(1, 24)][Display(Name = "Chu kỳ (tháng)")] public int PeriodMonths { get; set; } = 1;
    [DataType(DataType.Date)][Display(Name = "Bắt đầu")] public DateTime StartDate { get; set; } = DateTime.Today;
    [DataType(DataType.Date)][Display(Name = "Kết thúc")] public DateTime? EndDate { get; set; }
    [Display(Name = "Đang hiệu lực")] public bool IsActive { get; set; } = true;
    [Display(Name = "Chi nhánh")] public int? BranchId { get; set; }
    [StringLength(500)][Display(Name = "Ghi chú")] public string? Note { get; set; }
    public ICollection<SubscriptionBill> Bills { get; set; } = new List<SubscriptionBill>();
}

/// <summary>Mỗi kỳ thuê bao chỉ lập hóa đơn một lần (khóa duy nhất theo hợp đồng + số kỳ)</summary>
public class SubscriptionBill
{
    public int Id { get; set; }
    public int SubscriptionId { get; set; }
    public Subscription? Subscription { get; set; }
    public int PeriodIndex { get; set; }
    public DateTime PeriodStart { get; set; }
    public int InvoiceId { get; set; }
}
