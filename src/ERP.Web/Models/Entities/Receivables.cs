using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

public enum AdjustmentKind
{
    [Display(Name = "Tăng công nợ phải thu")] Increase = 1,
    [Display(Name = "Giảm công nợ phải thu")] Decrease = 2
}

/// <summary>Giao dịch tăng / giảm công nợ phải thu của khách hàng không qua hóa đơn (ghi nhận thêm nợ, xóa nợ, chiết khấu thanh toán, điều chỉnh số dư…)</summary>
public class ReceivableAdjustment : IBranchOwned
{
    public int Id { get; set; }
    [Required, StringLength(30)][Display(Name = "Số chứng từ")] public string Number { get; set; } = string.Empty;
    [DataType(DataType.Date)][Display(Name = "Ngày")] public DateTime Date { get; set; } = DateTime.Today;
    [Display(Name = "Khách hàng")] public int PartnerId { get; set; }
    public Partner? Partner { get; set; }
    [Display(Name = "Loại")] public AdjustmentKind Kind { get; set; } = AdjustmentKind.Decrease;
    [Display(Name = "Số tiền")] public decimal Amount { get; set; }
    /// <summary>Giảm công nợ cho hóa đơn ngoại tệ: số tiền nhập theo nguyên tệ, quy đổi theo tỷ giá của hóa đơn (không phát sinh chênh lệch tỷ giá)</summary>
    [StringLength(3)] public string CurrencyCode { get; set; } = "VND";
    public decimal ExchangeRate { get; set; } = 1;
    public decimal FcAmount { get; set; }
    [NotMapped] public bool IsForeign => CurrencyCode != "VND";
    [Display(Name = "TK đối ứng")] public int CounterAccountId { get; set; }
    public Account? CounterAccount { get; set; }
    /// <summary>Giảm công nợ cho một hóa đơn cụ thể (làm giảm số còn nợ của hóa đơn đó)</summary>
    [Display(Name = "Hóa đơn")] public int? InvoiceId { get; set; }
    public Invoice? Invoice { get; set; }
    [Required, StringLength(500)][Display(Name = "Lý do / diễn giải")] public string Reason { get; set; } = string.Empty;
    public DocStatus Status { get; set; } = DocStatus.Posted;
    public int? JournalEntryId { get; set; }
    public int? CreatedById { get; set; }
    public AppUser? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public int? BranchId { get; set; }
}

public class AdjustmentForm
{
    [Required(ErrorMessage = "Chọn khách hàng")][Display(Name = "Khách hàng")] public int? PartnerId { get; set; }
    [Display(Name = "Loại")] public AdjustmentKind Kind { get; set; } = AdjustmentKind.Decrease;
    [DataType(DataType.Date)][Display(Name = "Ngày")] public DateTime Date { get; set; } = DateTime.Today;
    [Range(0.01, 1_000_000_000_000, ErrorMessage = "Số tiền phải lớn hơn 0")][Display(Name = "Số tiền")] public decimal Amount { get; set; }
    [Required(ErrorMessage = "Chọn tài khoản đối ứng")][Display(Name = "TK đối ứng")] public int? CounterAccountId { get; set; }
    [Display(Name = "Hóa đơn")] public int? InvoiceId { get; set; }
    [Required(ErrorMessage = "Nhập lý do"), StringLength(500)][Display(Name = "Lý do / diễn giải")] public string Reason { get; set; } = string.Empty;
}
