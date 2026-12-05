using System.ComponentModel.DataAnnotations;

namespace ERP.Web.Models.Entities;

public enum ClaimStatus
{
    [Display(Name = "Nháp")] Draft = 1,
    [Display(Name = "Chờ duyệt")] Submitted = 2,
    [Display(Name = "Đã duyệt")] Approved = 3,
    [Display(Name = "Từ chối")] Rejected = 4,
    [Display(Name = "Đã thanh toán")] Paid = 5,
    [Display(Name = "Đã hủy")] Cancelled = 6
}

public enum ExpenseAdvanceStatus
{
    [Display(Name = "Chưa hoàn ứng hết")] Open = 1,
    [Display(Name = "Đã hoàn ứng hết")] Settled = 2,
    [Display(Name = "Đã hủy")] Cancelled = 3
}

/// <summary>Tạm ứng chi phí cho nhân viên đi công tác, mua hàng (Nợ 141 / Có tiền). Khác với tạm ứng lương.</summary>
public class ExpenseAdvance
{
    public int Id { get; set; }
    [StringLength(20)] public string Number { get; set; } = string.Empty;
    [Required(ErrorMessage = "Chọn nhân viên")][Display(Name = "Nhân viên")] public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    [DataType(DataType.Date)][Display(Name = "Ngày chi")] public DateTime Date { get; set; } = DateTime.Today;
    [Range(1, 10_000_000_000, ErrorMessage = "Số tiền phải lớn hơn 0")][Display(Name = "Số tiền")] public decimal Amount { get; set; }
    /// <summary>Phần đã hoàn ứng bằng các bản kê chi phí đã thanh toán</summary>
    public decimal Settled { get; set; }
    [StringLength(300)][Display(Name = "Mục đích")] public string? Purpose { get; set; }
    public int? CashVoucherId { get; set; }
    public ExpenseAdvanceStatus Status { get; set; } = ExpenseAdvanceStatus.Open;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public decimal Remaining => Amount - Settled;
}

/// <summary>Bản kê chi phí / hoàn ứng của nhân viên kèm chứng từ: nhân viên lập, quản lý duyệt, kế toán thanh toán và cấn trừ tạm ứng</summary>
public class ExpenseClaim
{
    public int Id { get; set; }
    [StringLength(20)] public string Number { get; set; } = string.Empty;
    [Required(ErrorMessage = "Chọn nhân viên")][Display(Name = "Nhân viên")] public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    [DataType(DataType.Date)][Display(Name = "Ngày lập")] public DateTime Date { get; set; } = DateTime.Today;
    [Required(ErrorMessage = "Nhập nội dung"), StringLength(200)][Display(Name = "Nội dung")] public string Title { get; set; } = string.Empty;
    public ClaimStatus Status { get; set; } = ClaimStatus.Draft;
    public decimal Total { get; set; }
    /// <summary>Phần cấn trừ vào tạm ứng đã nhận (ghi khi thanh toán)</summary>
    public decimal AdvanceOffset { get; set; }
    /// <summary>Số tiền kế toán chi thêm cho nhân viên (Total − AdvanceOffset)</summary>
    public decimal NetPay { get; set; }
    [StringLength(300)] public string? RejectReason { get; set; }
    public int? CreatedById { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public int? ApprovedById { get; set; }
    [StringLength(150)] public string? ApprovedByName { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public DateTime? PaidAt { get; set; }
    public int? CashVoucherId { get; set; }
    public int? JournalEntryId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public List<ExpenseClaimLine> Lines { get; set; } = new();
}

public class ExpenseClaimLine
{
    public int Id { get; set; }
    public int ClaimId { get; set; }
    public ExpenseClaim? Claim { get; set; }
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    [Required, StringLength(300)] public string Description { get; set; } = string.Empty;
    /// <summary>Tài khoản chi phí (mặc định 6428)</summary>
    [StringLength(10)] public string AccountCode { get; set; } = "6428";
    /// <summary>Bộ phận chịu chi phí; để trống thì lấy bộ phận của nhân viên</summary>
    [StringLength(100)] public string? Department { get; set; }
    [StringLength(60)] public string? ReceiptNo { get; set; }
    [Range(0, 10_000_000_000)] public decimal Amount { get; set; }
}
