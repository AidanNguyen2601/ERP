using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

/// <summary>Loại bán hàng (bán lẻ, bán buôn, bán dự án, xuất khẩu…) gắn với đơn bán hàng</summary>
public class SalesType
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã loại")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(150)][Display(Name = "Tên loại bán hàng")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Số ngày được nợ mặc định")] public int DefaultPaymentDays { get; set; } = 30;
    [StringLength(300)][Display(Name = "Mô tả")] public string? Description { get; set; }
    [Display(Name = "Đang sử dụng")] public bool IsActive { get; set; } = true;
}

public enum SalesOrgLevel
{
    [Display(Name = "Công ty")] Company = 1,
    [Display(Name = "Khu vực / vùng")] Region = 2,
    [Display(Name = "Chi nhánh / cửa hàng")] Branch = 3,
    [Display(Name = "Kênh bán hàng")] Channel = 4,
    [Display(Name = "Phòng / bộ phận")] Department = 5
}

/// <summary>Cơ cấu tổ chức bán hàng (cây: công ty → khu vực → chi nhánh / kênh → phòng)</summary>
public class SalesOrg
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã đơn vị")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(150)][Display(Name = "Tên đơn vị bán hàng")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Cấp")] public SalesOrgLevel Level { get; set; } = SalesOrgLevel.Branch;
    [Display(Name = "Đơn vị cha")] public int? ParentId { get; set; }
    [Display(Name = "Người phụ trách")] public int? ManagerUserId { get; set; }
    [Display(Name = "Đang sử dụng")] public bool IsActive { get; set; } = true;
}

/// <summary>Nhóm bán hàng: tập nhân viên kinh doanh thuộc một đơn vị bán hàng</summary>
public class SalesGroup
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã nhóm")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(150)][Display(Name = "Tên nhóm bán hàng")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Đơn vị bán hàng")] public int? SalesOrgId { get; set; }
    [Display(Name = "Trưởng nhóm")] public int? LeaderUserId { get; set; }
    [Display(Name = "Đang sử dụng")] public bool IsActive { get; set; } = true;
}

public class SalesGroupMember
{
    public int Id { get; set; }
    public int SalesGroupId { get; set; }
    public int UserId { get; set; }
    public AppUser? User { get; set; }
}

public partial class SalesOrder
{
    [Display(Name = "Loại bán hàng")] public int? SalesTypeId { get; set; }
    [Display(Name = "Nhóm bán hàng")] public int? SalesGroupId { get; set; }
}

public enum ConditionKind
{
    [Display(Name = "Giá bán")] Price = 1,
    [Display(Name = "Chiết khấu")] Discount = 2,
    [Display(Name = "Phụ phí")] Surcharge = 3,
    [Display(Name = "Thuế")] Tax = 4
}

public enum ConditionCalc
{
    [Display(Name = "Số tiền cố định")] Amount = 1,
    [Display(Name = "Phần trăm")] Percent = 2
}

/// <summary>Loại điều kiện giá: giá bán, chiết khấu khách hàng, chiết khấu số lượng, phụ phí vận chuyển…</summary>
public class PriceConditionType
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã điều kiện")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(150)][Display(Name = "Tên loại điều kiện giá")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Loại")] public ConditionKind Kind { get; set; } = ConditionKind.Price;
    [Display(Name = "Cách tính")] public ConditionCalc Calc { get; set; } = ConditionCalc.Amount;
    [Display(Name = "Thứ tự tính")] public int Sequence { get; set; } = 10;
    [Display(Name = "Đang sử dụng")] public bool IsActive { get; set; } = true;
}

public enum PriceSourceKind
{
    [Display(Name = "Giá bán chuẩn của hàng")] StandardPrice = 1,
    [Display(Name = "Giá vốn bình quân")] AverageCost = 2,
    [Display(Name = "Giá mua gần nhất")] LastPurchase = 3,
    [Display(Name = "Nhập tay trên chính sách")] Fixed = 4
}

/// <summary>Nguồn dữ liệu giá: nơi lấy giá cơ sở để tính (giá bán chuẩn, giá vốn, giá mua gần nhất, số cố định)</summary>
public class PriceDataSource
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã nguồn")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(150)][Display(Name = "Tên nguồn dữ liệu giá")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Loại nguồn")] public PriceSourceKind Kind { get; set; } = PriceSourceKind.StandardPrice;
    [StringLength(300)][Display(Name = "Mô tả")] public string? Description { get; set; }
    [Display(Name = "Đang sử dụng")] public bool IsActive { get; set; } = true;
}

/// <summary>Công thức tính giá: biểu thức số học với biến BASE (giá cơ sở), COST (giá vốn), QTY (số lượng), DISC (chiết khấu %), MARKUP (tỷ lệ cộng thêm)</summary>
public class PriceFormula
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã công thức")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(150)][Display(Name = "Tên công thức")] public string Name { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập biểu thức"), StringLength(300)][Display(Name = "Biểu thức")] public string Expression { get; set; } = "BASE";
    [StringLength(300)][Display(Name = "Mô tả")] public string? Description { get; set; }
    [Display(Name = "Đang sử dụng")] public bool IsActive { get; set; } = true;
}

/// <summary>Chính sách giá: gắn điều kiện giá + nguồn dữ liệu + công thức và phạm vi áp dụng (nhóm khách hàng, loại bán hàng, nhóm hàng, thời gian)</summary>
public class PricePolicy
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(20)][Display(Name = "Mã chính sách")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(150)][Display(Name = "Tên chính sách giá")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Loại điều kiện giá")] public int ConditionTypeId { get; set; }
    [Display(Name = "Nguồn dữ liệu giá")] public int? DataSourceId { get; set; }
    [Display(Name = "Công thức")] public int? FormulaId { get; set; }
    [Display(Name = "Giá trị cố định / tỷ lệ")] public decimal Value { get; set; }
    [StringLength(50)][Display(Name = "Nhóm khách hàng")] public string? PartnerGroup { get; set; }
    [Display(Name = "Loại bán hàng")] public int? SalesTypeId { get; set; }
    [Display(Name = "Loại hàng")] public ItemType? ItemType { get; set; }
    [Display(Name = "Từ số lượng")] public decimal MinQty { get; set; }
    [DataType(DataType.Date)][Display(Name = "Từ ngày")] public DateTime ValidFrom { get; set; } = DateTime.Today;
    [DataType(DataType.Date)][Display(Name = "Đến ngày")] public DateTime? ValidTo { get; set; }
    [Display(Name = "Ưu tiên (số lớn áp dụng trước)")] public int Priority { get; set; }
    [Display(Name = "Đang áp dụng")] public bool IsActive { get; set; } = true;
}

/// <summary>Lịch sử thay đổi giá bán chuẩn</summary>
public class PriceChangeLog
{
    public int Id { get; set; }
    public int ItemId { get; set; }
    public Item? Item { get; set; }
    public decimal OldPrice { get; set; }
    public decimal NewPrice { get; set; }
    [StringLength(200)] public string? Reason { get; set; }
    [StringLength(150)] public string? ChangedBy { get; set; }
    public DateTime ChangedAt { get; set; } = DateTime.Now;
}
