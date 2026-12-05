using System.ComponentModel.DataAnnotations;

namespace ERP.Web.Models.Entities;

public enum RebatePeriod
{
    [Display(Name = "Theo quý")] Quarter = 1,
    [Display(Name = "Theo năm")] Year = 2
}

public enum RebateStatus
{
    [Display(Name = "Đã trích trước")] Accrued = 1,
    [Display(Name = "Đã chi trả (giảm trừ công nợ)")] Settled = 2,
    [Display(Name = "Đã hủy")] Cancelled = 3
}

/// <summary>Chương trình chiết khấu doanh số cuối kỳ cho khách hàng / đại lý: mức chiết khấu tăng theo doanh số cả quý hoặc cả năm</summary>
public class RebateProgram
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập tên chương trình"), StringLength(150)][Display(Name = "Tên chương trình")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Kỳ tính")] public RebatePeriod Period { get; set; } = RebatePeriod.Quarter;
    /// <summary>Để trống = áp dụng cho mọi khách hàng</summary>
    [Display(Name = "Khách hàng (trống = mọi khách hàng)")] public int? PartnerId { get; set; }
    public Partner? Partner { get; set; }
    [DataType(DataType.Date)][Display(Name = "Có hiệu lực từ")] public DateTime ValidFrom { get; set; } = new DateTime(DateTime.Today.Year, 1, 1);
    [DataType(DataType.Date)][Display(Name = "Đến ngày")] public DateTime? ValidTo { get; set; }
    [Display(Name = "Đang áp dụng")] public bool IsActive { get; set; } = true;
    public List<RebateTier> Tiers { get; set; } = new();
}

/// <summary>Bậc chiết khấu: doanh số kỳ từ mức này trở lên được hưởng tỷ lệ % trên toàn bộ doanh số kỳ</summary>
public class RebateTier
{
    public int Id { get; set; }
    public int ProgramId { get; set; }
    public RebateProgram? Program { get; set; }
    [Range(0, 1_000_000_000_000)][Display(Name = "Doanh số từ")] public decimal FromAmount { get; set; }
    [Range(0, 100)][Display(Name = "Tỷ lệ chiết khấu (%)")] public decimal RatePct { get; set; }
}

/// <summary>Khoản chiết khấu phải trả cho một khách hàng trong một kỳ: trích trước vào chi phí, khi chi trả thì lập hóa đơn điều chỉnh giảm</summary>
public class RebateAccrual
{
    public int Id { get; set; }
    [StringLength(20)] public string Number { get; set; } = string.Empty;
    public int ProgramId { get; set; }
    public RebateProgram? Program { get; set; }
    public int PartnerId { get; set; }
    public Partner? Partner { get; set; }
    [StringLength(20)] public string PeriodLabel { get; set; } = string.Empty;
    [DataType(DataType.Date)] public DateTime FromDate { get; set; }
    [DataType(DataType.Date)] public DateTime ToDate { get; set; }
    /// <summary>Doanh số thuần chưa thuế trong kỳ (đã trừ hàng trả lại, giảm giá)</summary>
    public decimal Sales { get; set; }
    public decimal RatePct { get; set; }
    public decimal Amount { get; set; }
    public RebateStatus Status { get; set; } = RebateStatus.Accrued;
    public int? AccrualJournalId { get; set; }
    public DateTime? SettledDate { get; set; }
    /// <summary>Số các hóa đơn điều chỉnh giảm đã lập khi chi trả</summary>
    [StringLength(300)] public string? CreditNotes { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}
