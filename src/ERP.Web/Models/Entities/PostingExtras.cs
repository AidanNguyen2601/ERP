using System.ComponentModel.DataAnnotations;

namespace ERP.Web.Models.Entities;

public enum PostingScope
{
    [Display(Name = "Chi nhánh")] Branch = 1,
    [Display(Name = "Kho")] Warehouse = 2,
    [Display(Name = "Đối tượng (khách hàng / nhà cung cấp)")] Partner = 3,
    [Display(Name = "Bộ phận / phòng ban")] Department = 4
}

/// <summary>Tài khoản hạch toán riêng cho một dòng định khoản khi giao dịch thuộc một chi nhánh / kho / đối tượng cụ thể (ưu tiên: đối tượng → kho → bộ phận → chi nhánh → cấu hình chung → mặc định; với bộ phận, ScopeId là mã trong danh mục Phòng ban / bộ phận)</summary>
public class PostingRuleCondition
{
    public int Id { get; set; }
    [Required, StringLength(60)] public string Key { get; set; } = string.Empty;
    public PostingScope Scope { get; set; }
    public int ScopeId { get; set; }
    public int AccountId { get; set; }
    public Account? Account { get; set; }
    [StringLength(150)] public string? UpdatedBy { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

/// <summary>Lịch sử thay đổi cấu hình bút toán: ai đổi dòng định khoản nào, từ tài khoản nào sang tài khoản nào, áp dụng cho phạm vi nào</summary>
public class PostingRuleHistory
{
    public int Id { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
    [StringLength(150)] public string? UserName { get; set; }
    [StringLength(60)] public string? TxCode { get; set; }
    [StringLength(60)] public string Key { get; set; } = string.Empty;
    [StringLength(200)] public string Title { get; set; } = string.Empty;
    /// <summary>Chung / Chi nhánh X / Kho Y / Đối tượng Z</summary>
    [StringLength(200)] public string ScopeText { get; set; } = "Chung";
    [StringLength(100)] public string? OldAccount { get; set; }
    [StringLength(100)] public string? NewAccount { get; set; }
    /// <summary>Đổi / Về mặc định / Thêm điều kiện / Xóa điều kiện</summary>
    [StringLength(30)] public string Action { get; set; } = "Đổi";
}

/// <summary>
/// Tài khoản đối ứng đã tách của từng dòng bút toán: mỗi dòng Nợ được ghép với các dòng Có (và ngược lại) theo số tiền, lưu khi ghi sổ.
/// Dùng cho sổ cái (TK đối ứng kèm số tiền), báo cáo lưu chuyển tiền tệ… để không phải tính lại từ toàn bộ bút toán.
/// Không khai báo khóa ngoại để việc xóa chứng từ nháp / dữ liệu thử không bị chặn.
/// </summary>
public class JournalLineCounter
{
    public long Id { get; set; }
    public int JournalEntryId { get; set; }
    public int JournalLineId { get; set; }
    public int AccountId { get; set; }
    public int CounterAccountId { get; set; }
    public decimal Amount { get; set; }
}
