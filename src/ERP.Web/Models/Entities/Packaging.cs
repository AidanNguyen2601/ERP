using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

public enum PaperRole
{
    [Display(Name = "Giấy mặt / đáy (liner)")] Liner = 1,
    [Display(Name = "Giấy sóng (medium)")] Medium = 2
}

/// <summary>Loại giấy dùng làm thùng carton: định lượng và đơn giá mua theo kg; có thể gắn mặt hàng kho để sinh định mức</summary>
public class PackPaper
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(30)][Display(Name = "Mã giấy")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(150)][Display(Name = "Tên giấy")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Vai trò")] public PaperRole Role { get; set; } = PaperRole.Liner;
    [Range(40, 600)][Display(Name = "Định lượng (g/m²)")] public decimal Gsm { get; set; } = 120;
    [Range(0, 10_000_000)][Display(Name = "Đơn giá mua (đ/kg)")] public decimal PricePerKg { get; set; }
    [Display(Name = "Mặt hàng kho (để sinh định mức)")] public int? ItemId { get; set; }
    public Item? Item { get; set; }
    [DataType(DataType.Date)][Display(Name = "Cập nhật giá ngày")] public DateTime PriceDate { get; set; } = DateTime.Today;
    [Display(Name = "Đang dùng")] public bool IsActive { get; set; } = true;
}

/// <summary>Kiểu sóng carton: số lớp sóng và hệ số cuốn sóng (chiều dài giấy sóng / chiều dài tấm)</summary>
public class PackFlute
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(10)][Display(Name = "Mã sóng")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(100)][Display(Name = "Tên")] public string Name { get; set; } = string.Empty;
    [Range(1, 3)][Display(Name = "Số lớp giấy sóng")] public int MediumLayers { get; set; } = 1;
    [Range(1, 2.5)][Display(Name = "Hệ số cuốn sóng")] public decimal TakeUp { get; set; } = 1.4m;
    [Display(Name = "Đang dùng")] public bool IsActive { get; set; } = true;
    [NotMapped] public int TotalLayers => MediumLayers * 2 + 1;
}

public enum PackQuoteStatus
{
    [Display(Name = "Nháp")] Draft = 1,
    [Display(Name = "Đã gửi khách")] Sent = 2,
    [Display(Name = "Khách chấp nhận")] Won = 3,
    [Display(Name = "Không thành")] Lost = 4,
    [Display(Name = "Đã tạo đơn bán")] Converted = 5
}

/// <summary>Báo giá bao bì theo quy cách: kích thước, loại giấy, sóng, số màu in, gia công → tấm, trọng lượng, giá thành và giá chào</summary>
public partial class PackQuote
{
    public int Id { get; set; }
    [StringLength(30)][Display(Name = "Số báo giá")] public string Number { get; set; } = string.Empty;
    [DataType(DataType.Date)][Display(Name = "Ngày")] public DateTime Date { get; set; } = DateTime.Today;
    [DataType(DataType.Date)][Display(Name = "Hiệu lực đến")] public DateTime ValidUntil { get; set; } = DateTime.Today.AddDays(15);
    [Required(ErrorMessage = "Chọn khách hàng")][Display(Name = "Khách hàng")] public int? CustomerId { get; set; }
    public Partner? Customer { get; set; }
    [Required(ErrorMessage = "Nhập tên sản phẩm"), StringLength(200)][Display(Name = "Tên sản phẩm")] public string ProductName { get; set; } = string.Empty;
    [Range(10, 5000)][Display(Name = "Dài (mm)")] public decimal LengthMm { get; set; } = 400;
    [Range(10, 5000)][Display(Name = "Rộng (mm)")] public decimal WidthMm { get; set; } = 300;
    [Range(0, 5000)][Display(Name = "Cao (mm)")] public decimal HeightMm { get; set; } = 250;
    [Required(ErrorMessage = "Chọn kiểu sóng")][Display(Name = "Kiểu sóng")] public int? FluteId { get; set; }
    public PackFlute? Flute { get; set; }
    [Required(ErrorMessage = "Chọn giấy mặt")][Display(Name = "Giấy mặt / đáy")] public int? LinerPaperId { get; set; }
    public PackPaper? LinerPaper { get; set; }
    [Required(ErrorMessage = "Chọn giấy sóng")][Display(Name = "Giấy sóng")] public int? MediumPaperId { get; set; }
    public PackPaper? MediumPaper { get; set; }
    [Range(0, 8)][Display(Name = "Số màu in")] public int Colors { get; set; }
    [Display(Name = "Bế")] public bool DieCut { get; set; }
    [Display(Name = "Dán / ghim thành hộp")] public bool Glued { get; set; } = true;
    [Range(1, 100_000_000)][Display(Name = "Số lượng")] public decimal Quantity { get; set; } = 1000;
    [Display(Name = "Tính hao hụt theo công đoạn")] public bool UseStageWaste { get; set; }
    [Range(0, 100)][Display(Name = "Hao hụt vật tư (%)")] public decimal WastePct { get; set; } = 5;
    /// <summary>Hao hụt thực tế áp dụng khi tính (theo công đoạn hoặc nhập tay)</summary>
    public decimal EffectiveWastePct { get; set; }
    [Range(0, 500)][Display(Name = "Lợi nhuận mong muốn (%)")] public decimal MarginPct { get; set; } = 15;
    [Range(0, 100_000_000_000)][Display(Name = "Chi phí khuôn, bản in một lần")] public decimal ToolingCost { get; set; }
    [Display(Name = "Trạng thái")] public PackQuoteStatus Status { get; set; } = PackQuoteStatus.Draft;
    [StringLength(500)][Display(Name = "Ghi chú")] public string? Note { get; set; }

    // Kết quả tính (lưu lại tại thời điểm lập để báo giá không đổi khi giá giấy đổi)
    public decimal SheetLengthMm { get; set; }
    public decimal SheetWidthMm { get; set; }
    public decimal AreaM2 { get; set; }
    public decimal WeightKg { get; set; }
    public decimal MaterialCost { get; set; }
    public decimal InkCost { get; set; }
    public decimal ConversionCost { get; set; }
    public decimal ToolingPerUnit { get; set; }
    public decimal UnitCost { get; set; }
    public decimal UnitPrice { get; set; }
    public int? ItemId { get; set; }
    public Item? Item { get; set; }
    public int? SalesOrderId { get; set; }
    public int? CreatedById { get; set; }
    [NotMapped] public decimal TotalPrice => Math.Round(UnitPrice * Quantity, 0);
}

/// <summary>Lịch sử giá mua giấy: mỗi lần đổi đơn giá ở danh mục giấy ghi một dòng để theo dõi biến động</summary>
public class PackPaperPrice
{
    public int Id { get; set; }
    public int PaperId { get; set; }
    public PackPaper? Paper { get; set; }
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    public decimal OldPrice { get; set; }
    public decimal NewPrice { get; set; }
    [StringLength(100)] public string? ChangedBy { get; set; }
}

public enum OutsourceStage
{
    [Display(Name = "Không phân loại")] None = 0,
    [Display(Name = "In")] Print = 1,
    [Display(Name = "Cán màng / phủ")] Laminate = 2,
    [Display(Name = "Bế")] DieCut = 3,
    [Display(Name = "Dán / ghim")] Glue = 4,
    [Display(Name = "Khác")] Other = 9
}

/// <summary>Bổ sung cho phiếu gia công ngoài: công đoạn thuê ngoài và mức hao hụt vật tư cho phép của đơn vị gia công</summary>
public partial class OutsourceOrder
{
    [Display(Name = "Công đoạn thuê ngoài")] public OutsourceStage Stage { get; set; }
    [Range(0, 100)][Display(Name = "Hao hụt cho phép (%)")] public decimal AllowedWastePct { get; set; } = 3;
}

/// <summary>Vật tư đã nhận lại từ đơn vị gia công (dư không dùng hết)</summary>
public partial class OutsourceMaterial
{
    public decimal ReturnedQty { get; set; }
    public decimal ReturnedCost { get; set; }
}

public enum PackToolKind
{
    [Display(Name = "Khuôn bế")] DieCut = 1,
    [Display(Name = "Bản in / kẽm in")] Plate = 2,
    [Display(Name = "Khác")] Other = 9
}

public enum PackToolStatus
{
    [Display(Name = "Chờ làm")] Planned = 1,
    [Display(Name = "Đang dùng")] Active = 2,
    [Display(Name = "Đang sửa")] Repair = 3,
    [Display(Name = "Ngừng dùng")] Retired = 4
}

/// <summary>Khuôn bế, bản in của từng sản phẩm / khách hàng: giá trị, tuổi thọ (số tấm), số tấm đã chạy, vị trí lưu</summary>
public class PackTool
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã"), StringLength(30)][Display(Name = "Mã khuôn")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên"), StringLength(200)][Display(Name = "Tên khuôn / bản in")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Loại")] public PackToolKind Kind { get; set; } = PackToolKind.DieCut;
    [Display(Name = "Khách hàng")] public int? CustomerId { get; set; }
    public Partner? Customer { get; set; }
    [Display(Name = "Sản phẩm dùng khuôn")] public int? ItemId { get; set; }
    public Item? Item { get; set; }
    public int? QuoteId { get; set; }
    [Range(0, 100_000_000_000)][Display(Name = "Giá trị khuôn (đ)")] public decimal Cost { get; set; }
    [Range(0, 100_000_000_000)][Display(Name = "Khách đã trả tiền khuôn (đ)")] public decimal ChargedToCustomer { get; set; }
    [Range(0, 1_000_000_000)][Display(Name = "Tuổi thọ (số tấm, 0 = không giới hạn)")] public decimal LifeQty { get; set; }
    public decimal UsedQty { get; set; }
    [StringLength(100)][Display(Name = "Vị trí lưu")] public string? Location { get; set; }
    [Display(Name = "Trạng thái")] public PackToolStatus Status { get; set; } = PackToolStatus.Active;
    [DataType(DataType.Date)][Display(Name = "Ngày làm xong")] public DateTime? MadeDate { get; set; } = DateTime.Today;
    public DateTime? LastUsedAt { get; set; }
    [StringLength(500)][Display(Name = "Ghi chú")] public string? Note { get; set; }
    [NotMapped] public decimal LifeUsedPct => LifeQty <= 0 ? 0 : Math.Round(UsedQty / LifeQty * 100m, 1);
    [NotMapped] public decimal UncollectedCost => Math.Max(0, Cost - ChargedToCustomer);
}

public class PackToolUse
{
    public int Id { get; set; }
    public int ToolId { get; set; }
    public PackTool? Tool { get; set; }
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    public decimal Qty { get; set; }
    public int? ProductionOrderId { get; set; }
    [StringLength(30)] public string? OrderNumber { get; set; }
    [StringLength(200)] public string? Note { get; set; }
    [StringLength(100)] public string? CreatedBy { get; set; }
}

public partial class PackQuote
{
    [Display(Name = "Dùng lại khuôn / bản in đã có")] public int? ToolId { get; set; }
}
