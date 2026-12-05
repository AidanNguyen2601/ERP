using System.ComponentModel.DataAnnotations;

namespace ERP.Web.Models.Entities;

public enum FollowUpChannel
{
    [Display(Name = "Gọi điện")] Phone = 1,
    [Display(Name = "Gặp trực tiếp")] Visit = 2,
    [Display(Name = "Email")] Email = 3,
    [Display(Name = "Zalo / tin nhắn")] Zalo = 4,
    [Display(Name = "Khác")] Other = 9
}

public enum FollowUpResult
{
    [Display(Name = "Đã liên hệ")] Contacted = 1,
    [Display(Name = "Không liên lạc được")] NoAnswer = 2,
    [Display(Name = "Hẹn thanh toán")] Promised = 3,
    [Display(Name = "Khách tranh chấp")] Disputed = 4
}

public enum PromiseStatus
{
    [Display(Name = "Không hẹn")] None = 0,
    [Display(Name = "Đang chờ")] Open = 1,
    [Display(Name = "Đúng hẹn")] Kept = 2,
    [Display(Name = "Lỡ hẹn")] Broken = 3,
    [Display(Name = "Đã hẹn lại")] Replaced = 4
}

public partial class Partner
{
    /// <summary>Người phụ trách thu nợ của khách hàng (mã người dùng)</summary>
    public int? CollectorId { get; set; }
}

/// <summary>Một lần nhắc nợ / liên hệ khách hàng; kèm hẹn thanh toán nếu khách hứa</summary>
public class DebtFollowUp
{
    public int Id { get; set; }
    public int PartnerId { get; set; }
    public Partner? Partner { get; set; }
    [DataType(DataType.Date)][Display(Name = "Ngày liên hệ")] public DateTime Date { get; set; } = DateTime.Today;
    [Display(Name = "Hình thức")] public FollowUpChannel Channel { get; set; } = FollowUpChannel.Phone;
    [Display(Name = "Kết quả")] public FollowUpResult Result { get; set; } = FollowUpResult.Contacted;
    [StringLength(500)][Display(Name = "Nội dung")] public string? Note { get; set; }
    [DataType(DataType.Date)][Display(Name = "Hẹn thanh toán ngày")] public DateTime? PromiseDate { get; set; }
    [Display(Name = "Số tiền hẹn")] public decimal PromiseAmount { get; set; }
    public PromiseStatus PromiseStatus { get; set; }
    /// <summary>Tiền khách đã trả từ ngày liên hệ đến hạn hẹn (chốt khi đánh giá)</summary>
    public decimal PaidAmount { get; set; }
    public DateTime? JudgedAt { get; set; }
    public int? CreatedById { get; set; }
    [StringLength(100)] public string? CreatedByName { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}
