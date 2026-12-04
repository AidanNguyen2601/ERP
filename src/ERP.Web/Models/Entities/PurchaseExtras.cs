using System.ComponentModel.DataAnnotations;

namespace ERP.Web.Models.Entities;

/// <summary>Bảng giá mua: giá đã thỏa thuận với nhà cung cấp theo mặt hàng và bậc số lượng, có hiệu lực theo thời gian</summary>
public class PurchasePriceList
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã bảng giá")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(150)][Display(Name = "Tên bảng giá")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Nhà cung cấp")] public int? VendorId { get; set; }
    public Partner? Vendor { get; set; }
    [StringLength(3)][Display(Name = "Loại tiền")] public string CurrencyCode { get; set; } = "VND";
    [DataType(DataType.Date)][Display(Name = "Từ ngày")] public DateTime ValidFrom { get; set; } = DateTime.Today;
    [DataType(DataType.Date)][Display(Name = "Đến ngày")] public DateTime? ValidTo { get; set; }
    [Display(Name = "Đang áp dụng")] public bool IsActive { get; set; } = true;
    [StringLength(300)][Display(Name = "Ghi chú")] public string? Note { get; set; }
    public ICollection<PurchasePriceLine> Lines { get; set; } = new List<PurchasePriceLine>();
}

public class PurchasePriceLine
{
    public int Id { get; set; }
    public int PurchasePriceListId { get; set; }
    public PurchasePriceList? PurchasePriceList { get; set; }
    public int ItemId { get; set; }
    public Item? Item { get; set; }
    [Display(Name = "Từ số lượng")] public decimal MinQty { get; set; }
    [Display(Name = "Đơn giá")] public decimal Price { get; set; }
    [StringLength(200)] public string? Note { get; set; }
}
