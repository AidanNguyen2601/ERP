using System.ComponentModel.DataAnnotations;

namespace ERP.Web.Models.Entities;

/// <summary>Ủy quyền duyệt khi vắng mặt: người nhận ủy quyền được duyệt thay các bước của người ủy quyền trong khoảng thời gian</summary>
public class ApprovalDelegation
{
    public int Id { get; set; }
    [Display(Name = "Người ủy quyền")] public int FromUserId { get; set; }
    public AppUser? FromUser { get; set; }
    [Display(Name = "Người được ủy quyền")] public int ToUserId { get; set; }
    public AppUser? ToUser { get; set; }
    [DataType(DataType.Date)][Display(Name = "Từ ngày")] public DateTime FromDate { get; set; } = DateTime.Today;
    [DataType(DataType.Date)][Display(Name = "Đến ngày")] public DateTime ToDate { get; set; } = DateTime.Today.AddDays(7);
    [StringLength(300)][Display(Name = "Lý do")] public string? Note { get; set; }
    [Display(Name = "Đang áp dụng")] public bool IsActive { get; set; } = true;
}

public enum BankRuleDirection
{
    [Display(Name = "Tiền vào và tiền ra")] Both = 0,
    [Display(Name = "Chỉ tiền vào")] In = 1,
    [Display(Name = "Chỉ tiền ra")] Out = 2
}

/// <summary>Quy tắc tự hạch toán dòng sao kê ngân hàng chưa có phiếu (phí ngân hàng, lãi tiền gửi…) theo từ khóa trong nội dung</summary>
public class BankMatchRule
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập tên quy tắc"), StringLength(100)][Display(Name = "Tên quy tắc")] public string Name { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập từ khóa"), StringLength(100)][Display(Name = "Từ khóa trong nội dung (không phân biệt hoa thường)")] public string Keyword { get; set; } = string.Empty;
    [Display(Name = "Chiều")] public BankRuleDirection Direction { get; set; } = BankRuleDirection.Both;
    [Display(Name = "Mục đích phiếu")] public CashPurpose Purpose { get; set; } = CashPurpose.Other;
    [Display(Name = "Tài khoản đối ứng")] public int? CounterAccountId { get; set; }
    [Display(Name = "Đối tượng")] public int? PartnerId { get; set; }
    [Range(1, 999)][Display(Name = "Thứ tự ưu tiên")] public int Priority { get; set; } = 100;
    [Display(Name = "Đang áp dụng")] public bool IsActive { get; set; } = true;
}

/// <summary>Dòng giá khung của hợp đồng: mặt hàng, đơn giá cố định và hạn mức số lượng / giá trị được đặt hàng theo hợp đồng (blanket order)</summary>
public partial class ContractLine
{
    public int Id { get; set; }
    public int ContractId { get; set; }
    public Contract? Contract { get; set; }
    [Display(Name = "Mặt hàng")] public int ItemId { get; set; }
    public Item? Item { get; set; }
    [Range(0, 1_000_000_000_000)][Display(Name = "Đơn giá khung")] public decimal UnitPrice { get; set; }
    [Range(0, 1_000_000_000)][Display(Name = "Hạn mức số lượng (0 = không giới hạn)")] public decimal MaxQty { get; set; }
    [StringLength(200)][Display(Name = "Ghi chú")] public string? Note { get; set; }
}
