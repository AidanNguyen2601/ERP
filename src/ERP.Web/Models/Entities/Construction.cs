using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

/// <summary>Dòng dự toán / bảng khối lượng (BoQ) của công trình: khối lượng và đơn giá hợp đồng, đơn giá chi phí dự kiến</summary>
public class BoqItem
{
    public int Id { get; set; }
    public int ProjectId { get; set; }
    public ServiceProject? Project { get; set; }
    [Required(ErrorMessage = "Nhập mã hạng mục"), StringLength(30)][Display(Name = "Mã hạng mục")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên hạng mục"), StringLength(250)][Display(Name = "Hạng mục")] public string Name { get; set; } = string.Empty;
    [StringLength(20)][Display(Name = "ĐVT")] public string Unit { get; set; } = "m2";
    [Range(0.001, 1_000_000_000)][Display(Name = "Khối lượng hợp đồng")] public decimal Quantity { get; set; } = 1;
    [Range(0, 100_000_000_000)][Display(Name = "Đơn giá hợp đồng")] public decimal UnitPrice { get; set; }
    [Range(0, 100_000_000_000)][Display(Name = "Đơn giá chi phí dự kiến")] public decimal CostPrice { get; set; }
    [Display(Name = "Phát sinh")] public bool IsVariation { get; set; }
    [NotMapped] public decimal Value => Math.Round(Quantity * UnitPrice, 0);
    [NotMapped] public decimal BudgetCost => Math.Round(Quantity * CostPrice, 0);
}

public enum AcceptanceStatus
{
    [Display(Name = "Nháp")] Draft = 1,
    [Display(Name = "Đã duyệt")] Approved = 2,
    [Display(Name = "Đã lập hóa đơn")] Invoiced = 3,
    [Display(Name = "Đã hủy")] Cancelled = 4
}

/// <summary>Biên bản nghiệm thu khối lượng theo đợt: giá trị đợt, giữ lại bảo hành, lập hóa đơn cho chủ đầu tư</summary>
public class SiteAcceptance : IBranchOwned
{
    public int Id { get; set; }
    [Required, StringLength(30)] public string Number { get; set; } = string.Empty;
    public int ProjectId { get; set; }
    public ServiceProject? Project { get; set; }
    public int PeriodNo { get; set; }
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    public decimal RetentionPct { get; set; }
    public AcceptanceStatus Status { get; set; } = AcceptanceStatus.Draft;
    public int? InvoiceId { get; set; }
    [StringLength(300)] public string? Note { get; set; }
    [StringLength(150)] public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public int? BranchId { get; set; }
    public ICollection<SiteAcceptanceLine> Lines { get; set; } = new List<SiteAcceptanceLine>();
    [NotMapped] public decimal Value => Lines.Sum(l => l.Amount);
    [NotMapped] public decimal Retention => Math.Round(Value * RetentionPct / 100m, 0);
}

public class SiteAcceptanceLine
{
    public int Id { get; set; }
    public int SiteAcceptanceId { get; set; }
    public SiteAcceptance? SiteAcceptance { get; set; }
    public int BoqItemId { get; set; }
    public BoqItem? BoqItem { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    [NotMapped] public decimal Amount => Math.Round(Quantity * UnitPrice, 0);
}

/// <summary>Hoàn trả tiền giữ lại bảo hành khi hết thời hạn bảo hành</summary>
public class RetentionRelease
{
    public int Id { get; set; }
    public int ProjectId { get; set; }
    public ServiceProject? Project { get; set; }
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    public decimal Amount { get; set; }
    [StringLength(300)] public string? Note { get; set; }
}

public enum SubcontractStatus
{
    [Display(Name = "Đang thực hiện")] Active = 1,
    [Display(Name = "Đã nghiệm thu xong")] Closed = 2
}

/// <summary>Hợp đồng thầu phụ của công trình: giá trị, tỷ lệ giữ lại, các đợt xác nhận khối lượng và thanh toán</summary>
public class Subcontract : IBranchOwned
{
    public int Id { get; set; }
    [Required, StringLength(30)] public string Number { get; set; } = string.Empty;
    public int ProjectId { get; set; }
    public ServiceProject? Project { get; set; }
    public int VendorId { get; set; }
    public Partner? Vendor { get; set; }
    [StringLength(300)] public string Scope { get; set; } = string.Empty;
    public decimal Value { get; set; }
    public decimal RetentionPct { get; set; }
    public SubcontractStatus Status { get; set; } = SubcontractStatus.Active;
    [StringLength(300)] public string? Note { get; set; }
    public int? BranchId { get; set; }
    public ICollection<SubcontractPayment> Payments { get; set; } = new List<SubcontractPayment>();
    [NotMapped] public decimal Certified => Payments.Sum(p => p.Certified);
    [NotMapped] public decimal RetentionHeld => Payments.Sum(p => p.Retention);
    [NotMapped] public decimal Paid => Payments.Sum(p => p.Paid);
    [NotMapped] public decimal Payable => Certified - RetentionHeld - Paid;
}

public class SubcontractPayment
{
    public int Id { get; set; }
    public int SubcontractId { get; set; }
    public Subcontract? Subcontract { get; set; }
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    [StringLength(250)] public string Description { get; set; } = string.Empty;
    public decimal Certified { get; set; }
    public decimal Retention { get; set; }
    public decimal Paid { get; set; }
    [DataType(DataType.Date)] public DateTime? PaidDate { get; set; }
}

public enum SiteCostKind
{
    [Display(Name = "Vật tư")] Material = 1,
    [Display(Name = "Nhân công")] Labor = 2,
    [Display(Name = "Máy thi công")] Machine = 3,
    [Display(Name = "Chi phí khác")] Other = 4
}

/// <summary>Chi phí phát sinh tại công trình, gắn với hạng mục để so với dự toán</summary>
public class SiteCost
{
    public int Id { get; set; }
    public int ProjectId { get; set; }
    public ServiceProject? Project { get; set; }
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    public SiteCostKind Kind { get; set; } = SiteCostKind.Material;
    [StringLength(250)] public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public int? BoqItemId { get; set; }
    public BoqItem? BoqItem { get; set; }
    [StringLength(150)] public string? CreatedBy { get; set; }
}
