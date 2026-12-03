using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

/// <summary>Đề nghị thanh lý tài sản (từ kiểm kê hoặc do bộ phận đề nghị), chờ lập chứng từ thanh lý</summary>
public partial class FixedAsset
{
    public bool DisposalProposed { get; set; }
    [DataType(DataType.Date)] public DateTime? DisposalProposalDate { get; set; }
    [StringLength(500)] public string? DisposalProposalReason { get; set; }
}

/// <summary>Chi tiết phân bổ CCDC của từng kỳ (phục vụ bảng tính / bảng chi tiết phân bổ)</summary>
public class ToolAllocationLine
{
    public int Id { get; set; }
    public int ToolAllocationRunId { get; set; }
    public int ToolItemId { get; set; }
    public ToolItem? ToolItem { get; set; }
    public decimal Amount { get; set; }
}

public enum AssetCountStatus
{
    [Display(Name = "Đang kiểm kê")] Draft = 1,
    [Display(Name = "Đã hoàn tất")] Completed = 2
}

public enum AssetCountResult
{
    [Display(Name = "Đủ, đúng hiện trạng")] Found = 1,
    [Display(Name = "Hư hỏng")] Damaged = 2,
    [Display(Name = "Mất / không tìm thấy")] Missing = 3,
    [Display(Name = "Sai bộ phận sử dụng")] Relocated = 4
}

/// <summary>Biên bản kiểm kê tài sản cố định</summary>
public class AssetCount : IBranchOwned
{
    public int Id { get; set; }
    [Required, StringLength(30)][Display(Name = "Số biên bản")] public string Number { get; set; } = string.Empty;
    [DataType(DataType.Date)][Display(Name = "Ngày kiểm kê")] public DateTime Date { get; set; } = DateTime.Today;
    [Required(ErrorMessage = "Nhập tên đợt kiểm kê"), StringLength(200)][Display(Name = "Nội dung kiểm kê")] public string Title { get; set; } = string.Empty;
    [StringLength(100)][Display(Name = "Phạm vi bộ phận")] public string? Department { get; set; }
    [Display(Name = "Trạng thái")] public AssetCountStatus Status { get; set; } = AssetCountStatus.Draft;
    [StringLength(150)] public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public int? BranchId { get; set; }
    public ICollection<AssetCountLine> Lines { get; set; } = new List<AssetCountLine>();
}

public class AssetCountLine
{
    public int Id { get; set; }
    public int AssetCountId { get; set; }
    public AssetCount? AssetCount { get; set; }
    public int FixedAssetId { get; set; }
    public FixedAsset? FixedAsset { get; set; }
    /// <summary>Bộ phận theo sổ tại thời điểm kiểm kê</summary>
    [StringLength(100)] public string? BookDepartment { get; set; }
    public decimal BookCost { get; set; }
    public decimal BookNetValue { get; set; }
    public AssetCountResult Result { get; set; } = AssetCountResult.Found;
    /// <summary>Bộ phận thực tế đang dùng (khi sai bộ phận)</summary>
    [StringLength(100)] public string? ActualDepartment { get; set; }
    [StringLength(300)] public string? Note { get; set; }
}
