using System.ComponentModel.DataAnnotations;

namespace ERP.Web.Models.Entities;

public enum LicenseKind
{
    [Display(Name = "Đăng ký kinh doanh")] Business = 1,
    [Display(Name = "Phòng cháy chữa cháy")] Fire = 2,
    [Display(Name = "Môi trường")] Environment = 3,
    [Display(Name = "Chứng nhận ISO / tiêu chuẩn")] Iso = 4,
    [Display(Name = "Thuế / hải quan")] Tax = 5,
    [Display(Name = "Lao động / an toàn")] Labor = 6,
    [Display(Name = "Khác")] Other = 9
}

public enum LicenseStatus
{
    [Display(Name = "Còn hiệu lực")] Active = 1,
    [Display(Name = "Đang gia hạn / xin cấp lại")] Renewing = 2,
    [Display(Name = "Hết hiệu lực / thu hồi")] Ended = 3
}

/// <summary>Hồ sơ pháp lý và giấy phép của công ty: số, cơ quan cấp, hạn, người phụ trách và cảnh báo trước khi hết hạn</summary>
public class CompanyLicense
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập tên giấy phép"), StringLength(200)][Display(Name = "Tên giấy phép / chứng nhận")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Loại")] public LicenseKind Kind { get; set; } = LicenseKind.Business;
    [StringLength(80)][Display(Name = "Số")] public string? Number { get; set; }
    [StringLength(200)][Display(Name = "Cơ quan cấp")] public string? Authority { get; set; }
    [DataType(DataType.Date)][Display(Name = "Ngày cấp")] public DateTime? IssuedDate { get; set; }
    /// <summary>Để trống = không thời hạn</summary>
    [DataType(DataType.Date)][Display(Name = "Ngày hết hạn")] public DateTime? ExpiryDate { get; set; }
    [Display(Name = "Người phụ trách")] public int? OwnerId { get; set; }
    public AppUser? Owner { get; set; }
    [Range(0, 730)][Display(Name = "Cảnh báo trước (ngày)")] public int AlertDays { get; set; } = 60;
    public LicenseStatus Status { get; set; } = LicenseStatus.Active;
    [StringLength(500)][Display(Name = "Ghi chú / nơi lưu bản gốc")] public string? Note { get; set; }
    [StringLength(300)] public string? FileLink { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public int? DaysLeft(DateTime today) => ExpiryDate == null ? null : (int)(ExpiryDate.Value.Date - today.Date).TotalDays;
}
