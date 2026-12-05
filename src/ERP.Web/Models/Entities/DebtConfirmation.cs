using System.ComponentModel.DataAnnotations;

namespace ERP.Web.Models.Entities;

public enum ConfirmStatus
{
    [Display(Name = "Nháp")] Draft = 1,
    [Display(Name = "Đã gửi, chờ khách phản hồi")] Sent = 2,
    [Display(Name = "Khách xác nhận đúng")] Confirmed = 3,
    [Display(Name = "Khách báo chênh lệch")] Disputed = 4,
    [Display(Name = "Đã hủy")] Cancelled = 5
}

/// <summary>Biên bản đối chiếu công nợ phải thu với từng khách hàng tại một ngày chốt; khách xác nhận hoặc báo chênh lệch, kế toán xử lý tiếp</summary>
public class DebtConfirmation
{
    public int Id { get; set; }
    [StringLength(20)] public string Number { get; set; } = string.Empty;
    public int PartnerId { get; set; }
    public Partner? Partner { get; set; }
    [DataType(DataType.Date)][Display(Name = "Chốt đến ngày")] public DateTime AsOfDate { get; set; } = DateTime.Today;
    /// <summary>Số dư phải thu theo sổ sách của mình tại ngày chốt (Nợ 131 − Có 131)</summary>
    public decimal OurBalance { get; set; }
    public ConfirmStatus Status { get; set; } = ConfirmStatus.Draft;
    [StringLength(40)] public string Token { get; set; } = Guid.NewGuid().ToString("N");
    [StringLength(150)] public string? SentTo { get; set; }
    public DateTime? SentAt { get; set; }
    public DateTime? RespondedAt { get; set; }
    /// <summary>Số dư khách ghi nhận (khi báo chênh lệch)</summary>
    public decimal? CustomerBalance { get; set; }
    /// <summary>Số dư của mình − số dư khách</summary>
    public decimal Difference { get; set; }
    [StringLength(500)] public string? ResponseNote { get; set; }
    [StringLength(120)] public string? RespondedBy { get; set; }
    [StringLength(60)] public string? ResponseChannel { get; set; }
    /// <summary>Kế toán đã xử lý xong chênh lệch</summary>
    public bool Resolved { get; set; }
    [StringLength(500)] public string? ResolveNote { get; set; }
    public int? CreatedById { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}
