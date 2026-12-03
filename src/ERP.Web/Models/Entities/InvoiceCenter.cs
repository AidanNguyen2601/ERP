using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

/// <summary>Loại giao dịch của hóa đơn: trong nước, nhập khẩu (mua hàng nhập khẩu), xuất khẩu (bán hàng xuất khẩu). Giá trị 0 = trong nước để dữ liệu cũ tự đúng.</summary>
public enum InvoiceTrade
{
    [Display(Name = "Trong nước")] Domestic = 0,
    [Display(Name = "Nhập khẩu")] Import = 1,
    [Display(Name = "Xuất khẩu")] Export = 2
}

public partial class Invoice
{
    [Display(Name = "Loại giao dịch")] public InvoiceTrade TradeType { get; set; }
    /// <summary>Số tờ khai hải quan (hóa đơn nhập khẩu / xuất khẩu)</summary>
    [StringLength(40)][Display(Name = "Số tờ khai hải quan")] public string? CustomsDeclarationNo { get; set; }
    [DataType(DataType.Date)][Display(Name = "Ngày tờ khai")] public DateTime? CustomsDate { get; set; }
    [StringLength(100)][Display(Name = "Quốc gia")] public string? TradeCountry { get; set; }
    [StringLength(30)][Display(Name = "Điều kiện giao hàng (Incoterms)")] public string? Incoterms { get; set; }
}

public enum SeriesStatus
{
    [Display(Name = "Đang sử dụng")] Active = 1,
    [Display(Name = "Ngừng sử dụng")] Stopped = 2
}

/// <summary>Khai báo ký hiệu, mẫu số hóa đơn bán ra và dải số được cấp (thông báo phát hành hóa đơn)</summary>
public class InvoiceSeriesDecl
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập ký hiệu hóa đơn"), StringLength(20)][Display(Name = "Ký hiệu hóa đơn")] public string Series { get; set; } = string.Empty;
    [StringLength(20)][Display(Name = "Ký hiệu mẫu số")] public string? TemplateCode { get; set; } = "1";
    [Required(ErrorMessage = "Nhập tên mẫu"), StringLength(150)][Display(Name = "Tên mẫu hóa đơn")] public string Name { get; set; } = "Hóa đơn giá trị gia tăng";
    [Display(Name = "Số bắt đầu")] public int FromNo { get; set; } = 1;
    /// <summary>0 = không giới hạn</summary>
    [Display(Name = "Số kết thúc (0 = không giới hạn)")] public int ToNo { get; set; }
    [DataType(DataType.Date)][Display(Name = "Hiệu lực từ ngày")] public DateTime ValidFrom { get; set; } = DateTime.Today;
    [Display(Name = "Mặc định")] public bool IsDefault { get; set; }
    [Display(Name = "Trạng thái")] public SeriesStatus Status { get; set; } = SeriesStatus.Active;
    [StringLength(300)][Display(Name = "Ghi chú")] public string? Note { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>Một lần nhập hóa đơn từ cổng thuế / nhà cung cấp (file Excel, CSV hoặc cổng tích hợp)</summary>
public class InvoiceImportBatch
{
    public int Id { get; set; }
    public InvoiceDirection Direction { get; set; }
    [StringLength(20)] public string Source { get; set; } = "file";
    [StringLength(200)] public string? FileName { get; set; }
    public DateTime? PeriodFrom { get; set; }
    public DateTime? PeriodTo { get; set; }
    public int TotalRows { get; set; }
    public int NewRows { get; set; }
    public int UpdatedRows { get; set; }
    public int SkippedRows { get; set; }
    [StringLength(1000)] public string? Message { get; set; }
    [StringLength(150)] public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public bool IsDeleted { get; set; }
}
