using System.ComponentModel.DataAnnotations;

namespace ERP.Web.Models.Entities;

public enum SampleStatus
{
    [Display(Name = "Chờ làm mẫu")] Requested = 1,
    [Display(Name = "Đã làm xong")] Made = 2,
    [Display(Name = "Đã gửi khách")] Sent = 3,
    [Display(Name = "Khách duyệt")] Approved = 4,
    [Display(Name = "Khách không duyệt")] Rejected = 5,
    [Display(Name = "Hủy")] Cancelled = 6
}

/// <summary>Mẫu / chạy thử gửi khách duyệt trước khi sản xuất hàng loạt. Khách không duyệt thì làm lại thành lần mẫu mới (Revision + 1).</summary>
public class PackSample
{
    public int Id { get; set; }
    [StringLength(30)][Display(Name = "Số phiếu mẫu")] public string Number { get; set; } = string.Empty;
    [DataType(DataType.Date)][Display(Name = "Ngày yêu cầu")] public DateTime Date { get; set; } = DateTime.Today;
    [DataType(DataType.Date)][Display(Name = "Hạn gửi mẫu")] public DateTime DueDate { get; set; } = DateTime.Today.AddDays(5);
    [Required(ErrorMessage = "Chọn khách hàng")][Display(Name = "Khách hàng")] public int? CustomerId { get; set; }
    public Partner? Customer { get; set; }
    [Display(Name = "Báo giá bao bì")] public int? QuoteId { get; set; }
    public PackQuote? Quote { get; set; }
    [Required(ErrorMessage = "Nhập tên sản phẩm"), StringLength(200)][Display(Name = "Sản phẩm")] public string ProductName { get; set; } = string.Empty;
    [Range(1, 1_000_000)][Display(Name = "Số lượng mẫu")] public decimal Qty { get; set; } = 5;
    [Display(Name = "Lần làm mẫu")] public int Revision { get; set; } = 1;
    public int? ParentId { get; set; }
    [Display(Name = "Trạng thái")] public SampleStatus Status { get; set; } = SampleStatus.Requested;
    [Range(0, 100_000_000_000)][Display(Name = "Chi phí làm mẫu")] public decimal Cost { get; set; }
    [Range(0, 100_000_000_000)][Display(Name = "Phí mẫu thu khách")] public decimal Fee { get; set; }
    [DataType(DataType.Date)] public DateTime? MadeDate { get; set; }
    [DataType(DataType.Date)] public DateTime? SentDate { get; set; }
    [DataType(DataType.Date)] public DateTime? DecisionDate { get; set; }
    [StringLength(100)][Display(Name = "Người duyệt phía khách")] public string? ApprovedBy { get; set; }
    [StringLength(1000)][Display(Name = "Thông số chuẩn khách đã duyệt")] public string? SpecNote { get; set; }
    [StringLength(1000)][Display(Name = "Lý do không duyệt / góp ý")] public string? Feedback { get; set; }
    [StringLength(500)][Display(Name = "Ghi chú")] public string? Note { get; set; }
    public int? CreatedById { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    [System.ComponentModel.DataAnnotations.Schema.NotMapped] public bool Open => Status is SampleStatus.Requested or SampleStatus.Made or SampleStatus.Sent;
    [System.ComponentModel.DataAnnotations.Schema.NotMapped] public bool Late => Status is SampleStatus.Requested or SampleStatus.Made && DueDate.Date < DateTime.Today;
}
