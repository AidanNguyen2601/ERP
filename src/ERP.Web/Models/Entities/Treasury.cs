using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

public enum CreditContractStatus
{
    [Display(Name = "Đang hiệu lực")] Active = 1,
    [Display(Name = "Đã tất toán / hết hạn")] Closed = 2
}

/// <summary>Hợp đồng tín dụng (hạn mức vay) ký với ngân hàng / tổ chức tín dụng</summary>
public class CreditContract : IBranchOwned
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập số hợp đồng"), StringLength(50)][Display(Name = "Số hợp đồng")] public string Number { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập ngân hàng"), StringLength(150)][Display(Name = "Ngân hàng / tổ chức tín dụng")] public string BankName { get; set; } = string.Empty;
    [DataType(DataType.Date)][Display(Name = "Ngày ký")] public DateTime SignDate { get; set; } = DateTime.Today;
    [DataType(DataType.Date)][Display(Name = "Ngày hết hạn")] public DateTime ExpiryDate { get; set; } = DateTime.Today.AddYears(1);
    [Range(1, 1_000_000_000_000_000, ErrorMessage = "Nhập hạn mức")][Display(Name = "Hạn mức tín dụng")] public decimal LimitAmount { get; set; }
    [Range(0, 100)][Display(Name = "Lãi suất (%/năm)")] public decimal InterestRate { get; set; }
    [StringLength(300)][Display(Name = "Mục đích vay")] public string? Purpose { get; set; }
    [StringLength(300)][Display(Name = "Tài sản bảo đảm")] public string? Collateral { get; set; }
    [Display(Name = "Trạng thái")] public CreditContractStatus Status { get; set; } = CreditContractStatus.Active;
    [StringLength(500)][Display(Name = "Ghi chú")] public string? Note { get; set; }
    public int? BranchId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public enum FinanceKind
{
    [Display(Name = "Khoản vay")] Loan = 1,
    [Display(Name = "Tiền gửi có kỳ hạn")] Deposit = 2
}

public enum FinanceStatus
{
    [Display(Name = "Chưa giải ngân / chưa gửi")] Draft = 1,
    [Display(Name = "Đang hoạt động")] Active = 2,
    [Display(Name = "Đã tất toán")] Settled = 3
}

/// <summary>Hồ sơ khoản vay hoặc khoản tiền gửi có kỳ hạn</summary>
public class FinanceFile : IBranchOwned
{
    public int Id { get; set; }
    [Required, StringLength(30)][Display(Name = "Số hồ sơ")] public string Number { get; set; } = string.Empty;
    [Display(Name = "Loại")] public FinanceKind Kind { get; set; } = FinanceKind.Loan;
    [Display(Name = "Hợp đồng tín dụng")] public int? CreditContractId { get; set; }
    public CreditContract? CreditContract { get; set; }
    [Required(ErrorMessage = "Nhập ngân hàng"), StringLength(150)][Display(Name = "Ngân hàng / tổ chức")] public string BankName { get; set; } = string.Empty;
    [StringLength(50)][Display(Name = "Số khế ước / sổ tiết kiệm")] public string? Reference { get; set; }
    [DataType(DataType.Date)][Display(Name = "Ngày bắt đầu")] public DateTime StartDate { get; set; } = DateTime.Today;
    [DataType(DataType.Date)][Display(Name = "Ngày đáo hạn")] public DateTime MaturityDate { get; set; } = DateTime.Today.AddMonths(12);
    [Range(1, 1_000_000_000_000_000, ErrorMessage = "Nhập số tiền")][Display(Name = "Số tiền vay / gửi")] public decimal Principal { get; set; }
    [Range(0, 100)][Display(Name = "Lãi suất (%/năm)")] public decimal InterestRate { get; set; }
    [Display(Name = "Quỹ / TK ngân hàng mặc định")] public int? CashAccountId { get; set; }
    public CashAccount? CashAccount { get; set; }
    [StringLength(300)][Display(Name = "Mục đích / ghi chú")] public string? Note { get; set; }
    [Display(Name = "Trạng thái")] public FinanceStatus Status { get; set; } = FinanceStatus.Draft;
    /// <summary>Đã giải ngân (vay) / đã gửi (tiền gửi)</summary>
    public decimal Disbursed { get; set; }
    /// <summary>Gốc đã trả (vay) / đã rút (tiền gửi)</summary>
    public decimal Repaid { get; set; }
    public decimal InterestPaid { get; set; }
    public int? BranchId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    [NotMapped] public decimal Outstanding => Disbursed - Repaid;
    [NotMapped] public bool IsLoan => Kind == FinanceKind.Loan;
}

public enum FinanceTxType
{
    [Display(Name = "Giải ngân / gửi tiền")] Disbursement = 1,
    [Display(Name = "Thanh toán gốc, lãi / tất toán")] Payment = 2
}

/// <summary>Giao dịch của hồ sơ vay / tiền gửi: giải ngân – gửi tiền, trả gốc lãi – rút tiền nhận lãi</summary>
public class FinanceTransaction
{
    public int Id { get; set; }
    [Required, StringLength(30)] public string Number { get; set; } = string.Empty;
    public int FinanceFileId { get; set; }
    public FinanceFile? FinanceFile { get; set; }
    public FinanceTxType Type { get; set; }
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    public int CashAccountId { get; set; }
    public CashAccount? CashAccount { get; set; }
    public decimal Principal { get; set; }
    public decimal Interest { get; set; }
    [StringLength(300)] public string? Note { get; set; }
    public DocStatus Status { get; set; } = DocStatus.Posted;
    public int? JournalEntryId { get; set; }
    [StringLength(150)] public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    [NotMapped] public decimal Total => Principal + Interest;
}

public enum ForecastDirection
{
    [Display(Name = "Thu")] In = 1,
    [Display(Name = "Chi")] Out = 2
}

/// <summary>Khoản thu / chi dự kiến khai báo thủ công cho dự báo dòng tiền (có thể lặp hàng tháng)</summary>
public class CashForecastItem
{
    public int Id { get; set; }
    [Display(Name = "Thu / chi")] public ForecastDirection Direction { get; set; } = ForecastDirection.Out;
    [Required(ErrorMessage = "Nhập khoản mục"), StringLength(150)][Display(Name = "Khoản mục")] public string Category { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập diễn giải"), StringLength(300)][Display(Name = "Diễn giải")] public string Description { get; set; } = string.Empty;
    [DataType(DataType.Date)][Display(Name = "Ngày dự kiến")] public DateTime Date { get; set; } = DateTime.Today;
    [Range(1, 1_000_000_000_000_000, ErrorMessage = "Nhập số tiền")][Display(Name = "Số tiền")] public decimal Amount { get; set; }
    /// <summary>Lặp lại hàng tháng thêm N tháng (0: một lần)</summary>
    [Range(0, 60)][Display(Name = "Lặp hàng tháng (số tháng)")] public int RepeatMonths { get; set; }
    [Display(Name = "Đang áp dụng")] public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public IEnumerable<DateTime> Occurrences() => Enumerable.Range(0, RepeatMonths + 1).Select(i => Date.AddMonths(i));
}
