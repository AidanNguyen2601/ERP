using System.ComponentModel.DataAnnotations;

namespace ERP.Web.Models.Entities;

/// <summary>A customer supplied DOCX layout used to produce ERP documents.</summary>
public class WordDocumentTemplate
{
    public int Id { get; set; }
    [Required, StringLength(160)] public string Name { get; set; } = string.Empty;
    [Required, StringLength(40)] public string SourceType { get; set; } = string.Empty;
    [Required, StringLength(255)] public string OriginalFileName { get; set; } = string.Empty;
    [Required] public byte[] Content { get; set; } = Array.Empty<byte>();
    /// <summary>Mẫu mặc định của loại chứng từ: dùng cho nút In / Xuất Word trên trang chi tiết (mỗi loại tối đa một mẫu mặc định).</summary>
    public bool IsDefault { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? UpdatedAt { get; set; }
    public int Version { get; set; } = 1;
    public int? CreatedById { get; set; }
    public AppUser? CreatedBy { get; set; }
}

public enum MergeFieldKind
{
    [Display(Name = "Văn bản / ghép trường")] Text = 0,
    [Display(Name = "Công thức số học")] Formula = 1,
    [Display(Name = "Tổng một cột của bảng chi tiết")] Sum = 2,
    [Display(Name = "Đếm số dòng của bảng chi tiết")] Count = 3
}

/// <summary>Trường merge do người dùng tự cấu hình: ghép văn bản từ các trường có sẵn, công thức, tổng / đếm dòng chi tiết; dùng được ngay trong mẫu Word.</summary>
public class WordMergeField
{
    public int Id { get; set; }
    /// <summary>Loại chứng từ áp dụng; để trống = mọi loại.</summary>
    [StringLength(40)] public string SourceType { get; set; } = string.Empty;
    /// <summary>Tên dùng trong mẫu Word: {{Name}}</summary>
    [Required, StringLength(60)] public string Name { get; set; } = string.Empty;
    [Required, StringLength(160)] public string Label { get; set; } = string.Empty;
    public MergeFieldKind Kind { get; set; }
    [StringLength(600)] public string Expression { get; set; } = string.Empty;
    /// <summary>none, number0, number2, money, date, upper, lower, words</summary>
    [StringLength(20)] public string Format { get; set; } = "none";
    /// <summary>Nếu có: trường được tính cho từng dòng của bảng chi tiết này (Lines, Steps...).</summary>
    [StringLength(60)] public string Collection { get; set; } = string.Empty;
    [StringLength(200)] public string DefaultValue { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>Bản tài liệu Word / PDF đã phát hành từ một mẫu cho một chứng từ: lưu lại để tra cứu, tải lại và biết đã gửi cho ai.</summary>
public class WordIssuedDocument
{
    public int Id { get; set; }
    public int? TemplateId { get; set; }
    [StringLength(160)] public string TemplateName { get; set; } = string.Empty;
    [Required, StringLength(40)] public string SourceType { get; set; } = string.Empty;
    public int RecordId { get; set; }
    [StringLength(60)] public string RecordNumber { get; set; } = string.Empty;
    /// <summary>docx hoặc pdf</summary>
    [Required, StringLength(10)] public string Format { get; set; } = "docx";
    [Required, StringLength(255)] public string FileName { get; set; } = string.Empty;
    [Required] public byte[] Content { get; set; } = Array.Empty<byte>();
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public int? CreatedById { get; set; }
    public AppUser? CreatedBy { get; set; }
    [StringLength(500)] public string? EmailedTo { get; set; }
    public DateTime? EmailedAt { get; set; }
    public int? EmailId { get; set; }
    [StringLength(20)] public string? EmailStatus { get; set; }
}

/// <summary>Bản cũ của một mẫu Word (lưu mỗi lần thay tệp) để xem lại, tải về và khôi phục.</summary>
public class WordTemplateVersion
{
    public int Id { get; set; }
    public int TemplateId { get; set; }
    public int Version { get; set; }
    [Required, StringLength(255)] public string FileName { get; set; } = string.Empty;
    [Required] public byte[] Content { get; set; } = Array.Empty<byte>();
    [StringLength(200)] public string? Note { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public int? CreatedById { get; set; }
}

/// <summary>Ảnh dùng chung trong mẫu Word: logo, con dấu, chữ ký. Chèn bằng {{Image:Tên}}.</summary>
public class WordAsset
{
    public int Id { get; set; }
    [Required, StringLength(60)] public string Name { get; set; } = string.Empty;
    [StringLength(100)] public string? Description { get; set; }
    [Required, StringLength(40)] public string ContentType { get; set; } = "image/png";
    [Required] public byte[] Content { get; set; } = Array.Empty<byte>();
    public int Width { get; set; }
    public int Height { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public int? CreatedById { get; set; }
}
