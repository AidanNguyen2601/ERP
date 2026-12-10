using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

public enum RecallClass
{
    [Display(Name = "Loại I – nguy hiểm đến sức khỏe")] ClassI = 1,
    [Display(Name = "Loại II – ảnh hưởng tạm thời")] ClassII = 2,
    [Display(Name = "Loại III – không gây hại, sai quy cách")] ClassIII = 3
}

public enum RecallStatus
{
    [Display(Name = "Đang thu hồi")] Open = 1,
    [Display(Name = "Đã đóng")] Closed = 2
}

public enum RecallLineKind
{
    [Display(Name = "Tồn trong kho")] OnHand = 1,
    [Display(Name = "Đã giao khách")] Shipped = 2,
    [Display(Name = "Lô liên quan (sản xuất từ lô này)")] Related = 3
}

/// <summary>Vụ thu hồi theo lô: giữ lô, liệt kê hàng còn trong kho, khách đã nhận và các lô làm từ nó; theo dõi thông báo và hàng trả về</summary>
public class RecallCase : IBranchOwned
{
    public int Id { get; set; }
    [Required, StringLength(30)] public string Number { get; set; } = string.Empty;
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    public int ItemId { get; set; }
    public Item? Item { get; set; }
    [Required, StringLength(40)] public string LotNo { get; set; } = string.Empty;
    [Required, StringLength(300)] public string Reason { get; set; } = string.Empty;
    public RecallClass Class { get; set; } = RecallClass.ClassII;
    public RecallStatus Status { get; set; } = RecallStatus.Open;
    [StringLength(300)] public string? Outcome { get; set; }
    [StringLength(150)] public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? ClosedAt { get; set; }
    public int? BranchId { get; set; }
    public ICollection<RecallLine> Lines { get; set; } = new List<RecallLine>();
}

public class RecallLine
{
    public int Id { get; set; }
    public int RecallCaseId { get; set; }
    public RecallCase? RecallCase { get; set; }
    public RecallLineKind Kind { get; set; }
    [StringLength(200)] public string Target { get; set; } = string.Empty;
    public int? PartnerId { get; set; }
    [StringLength(30)] public string? DocNumber { get; set; }
    [StringLength(40)] public string LotNo { get; set; } = string.Empty;
    [StringLength(30)] public string? ItemCode { get; set; }
    public decimal Quantity { get; set; }
    public bool Notified { get; set; }
    public DateTime? NotifiedAt { get; set; }
    public decimal ReturnedQty { get; set; }
    [StringLength(200)] public string? Note { get; set; }
}

/// <summary>Khu bảo quản có nhiệt độ yêu cầu (kho mát, kho lạnh, kho đông) thuộc một kho</summary>
public class StorageZone
{
    public int Id { get; set; }
    public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    [Required(ErrorMessage = "Nhập tên khu"), StringLength(100)][Display(Name = "Tên khu")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Nhiệt độ thấp nhất (°C)")] public decimal MinTemp { get; set; }
    [Display(Name = "Nhiệt độ cao nhất (°C)")] public decimal MaxTemp { get; set; }
    [Range(1, 168)][Display(Name = "Đo mỗi (giờ)")] public int CheckEveryHours { get; set; } = 4;
    [Display(Name = "Đang dùng")] public bool IsActive { get; set; } = true;
}

/// <summary>Số đo nhiệt độ của khu bảo quản; số đo vượt giới hạn là sai lệch cần xử lý</summary>
public class TempLog
{
    public int Id { get; set; }
    public int ZoneId { get; set; }
    public StorageZone? Zone { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
    public decimal Temperature { get; set; }
    public bool InRange { get; set; } = true;
    [StringLength(150)] public string? RecordedBy { get; set; }
    [StringLength(300)] public string? Action { get; set; }
    public bool Resolved { get; set; }
    public int HeldLots { get; set; }
}

/// <summary>Yêu cầu bảo quản của mặt hàng: khoảng nhiệt độ cho phép và hạn dùng chuẩn</summary>
public class ItemStorage
{
    public int Id { get; set; }
    public int ItemId { get; set; }
    public Item? Item { get; set; }
    public decimal? MinTemp { get; set; }
    public decimal? MaxTemp { get; set; }
    public int? ShelfLifeDays { get; set; }
    [StringLength(200)] public string? Note { get; set; }
}

/// <summary>Định mức hiệu suất của thành phẩm: tỷ lệ thu hồi chuẩn so với nguyên liệu chính và sản phẩm phụ thu được</summary>
public class YieldStandard
{
    public int Id { get; set; }
    public int ItemId { get; set; }
    public Item? Item { get; set; }
    [Range(1, 100)] public decimal StdYieldPct { get; set; } = 90;
    [Range(0, 50)] public decimal TolerancePct { get; set; } = 2;
    public int? ByProductItemId { get; set; }
    public Item? ByProductItem { get; set; }
}

/// <summary>Hiệu suất thực tế của một lệnh sản xuất: nguyên liệu đưa vào, thành phẩm đạt, sản phẩm phụ, hao hụt</summary>
public class YieldRecord
{
    public int Id { get; set; }
    public int ProductionOrderId { get; set; }
    public ProductionOrder? ProductionOrder { get; set; }
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    public decimal InputQty { get; set; }
    public decimal OutputQty { get; set; }
    public decimal ByProductQty { get; set; }
    public int? ByProductItemId { get; set; }
    public Item? ByProductItem { get; set; }
    public int? ReceiptDocId { get; set; }
    [StringLength(300)] public string? Note { get; set; }
    [StringLength(150)] public string? CreatedBy { get; set; }
    [NotMapped] public decimal WasteQty => InputQty - OutputQty - ByProductQty;
    [NotMapped] public decimal YieldPct => InputQty == 0 ? 0 : Math.Round(OutputQty * 100 / InputQty, 1);
}
