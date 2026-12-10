using System.ComponentModel.DataAnnotations;

namespace ERP.Web.Models.Entities;

public enum WaveStatus
{
    [Display(Name = "Đang soạn")] Open = 1,
    [Display(Name = "Hoàn thành")] Done = 2,
    [Display(Name = "Đã hủy")] Cancelled = 3
}

/// <summary>Đợt lấy hàng: gom nhiều phiếu xuất của một kho thành một danh sách soạn hàng theo thứ tự vị trí</summary>
public class PickWave : IBranchOwned
{
    public int Id { get; set; }
    [Required, StringLength(30)] public string Number { get; set; } = string.Empty;
    public DateTime Date { get; set; } = DateTime.Today;
    public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public WaveStatus Status { get; set; } = WaveStatus.Open;
    [StringLength(300)] public string? Note { get; set; }
    [StringLength(150)] public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? DoneAt { get; set; }
    public int? BranchId { get; set; }
    public ICollection<PickWaveDoc> Docs { get; set; } = new List<PickWaveDoc>();
}

public class PickWaveDoc
{
    public int Id { get; set; }
    public int PickWaveId { get; set; }
    public PickWave? PickWave { get; set; }
    public int InventoryDocId { get; set; }
    public InventoryDoc? InventoryDoc { get; set; }
}

public enum CrossDockStatus
{
    [Display(Name = "Đã lên kế hoạch")] Planned = 1,
    [Display(Name = "Đã chuyển thẳng")] Done = 2,
    [Display(Name = "Đã hủy")] Cancelled = 3
}

/// <summary>Cross-dock: hàng vừa nhập được dành sẵn cho phiếu xuất, không cất vào vị trí lưu kho</summary>
public class CrossDock : IBranchOwned
{
    public int Id { get; set; }
    [Required, StringLength(30)] public string Number { get; set; } = string.Empty;
    public DateTime Date { get; set; } = DateTime.Today;
    public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public int ItemId { get; set; }
    public Item? Item { get; set; }
    public decimal Quantity { get; set; }
    public int ReceiptDocId { get; set; }
    public InventoryDoc? ReceiptDoc { get; set; }
    public int IssueDocId { get; set; }
    public InventoryDoc? IssueDoc { get; set; }
    public CrossDockStatus Status { get; set; } = CrossDockStatus.Planned;
    [StringLength(300)] public string? Note { get; set; }
    [StringLength(150)] public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? DoneAt { get; set; }
    public int? BranchId { get; set; }
}

public enum PackKind
{
    [Display(Name = "Thùng")] Carton = 1,
    [Display(Name = "Pallet")] Pallet = 2
}

public enum PackStatus
{
    [Display(Name = "Đang đóng")] Open = 1,
    [Display(Name = "Đã niêm phong")] Sealed = 2,
    [Display(Name = "Đã hủy")] Cancelled = 3
}

/// <summary>Kiện hàng đóng gói theo phiếu xuất: mã kiện (SSCC 18 số) để in tem và quét khi giao</summary>
public class PackUnit : IBranchOwned
{
    public int Id { get; set; }
    [Required, StringLength(20)] public string Code { get; set; } = string.Empty;
    public PackKind Kind { get; set; } = PackKind.Carton;
    public int InventoryDocId { get; set; }
    public InventoryDoc? InventoryDoc { get; set; }
    public decimal WeightKg { get; set; }
    public PackStatus Status { get; set; } = PackStatus.Open;
    [StringLength(300)] public string? Note { get; set; }
    [StringLength(150)] public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public int? BranchId { get; set; }
    public ICollection<PackLine> Lines { get; set; } = new List<PackLine>();
}

public class PackLine
{
    public int Id { get; set; }
    public int PackUnitId { get; set; }
    public PackUnit? PackUnit { get; set; }
    public int ItemId { get; set; }
    public Item? Item { get; set; }
    public decimal Quantity { get; set; }
}
