using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

public enum WhRequestType
{
    [Display(Name = "Yêu cầu nhập kho")] Receipt = 1,
    [Display(Name = "Yêu cầu xuất kho")] Issue = 2,
    [Display(Name = "Yêu cầu điều chuyển")] Transfer = 3,
    [Display(Name = "Yêu cầu kiểm kê")] Stocktake = 4
}

public enum WhRequestStatus
{
    [Display(Name = "Chờ duyệt")] Pending = 1,
    [Display(Name = "Đã duyệt")] Approved = 2,
    [Display(Name = "Đã thực hiện")] Fulfilled = 3,
    [Display(Name = "Từ chối")] Rejected = 4,
    [Display(Name = "Đã hủy")] Cancelled = 5
}

/// <summary>Yêu cầu nhập / xuất / điều chuyển / kiểm kê kho do bộ phận khác gửi cho kho; được duyệt rồi kho thực hiện thành phiếu kho hoặc đợt kiểm kê</summary>
public class WarehouseRequest : IBranchOwned
{
    public int Id { get; set; }
    [Required, StringLength(30)][Display(Name = "Số yêu cầu")] public string Number { get; set; } = string.Empty;
    [Display(Name = "Loại yêu cầu")] public WhRequestType Type { get; set; }
    [DataType(DataType.Date)][Display(Name = "Ngày yêu cầu")] public DateTime Date { get; set; } = DateTime.Today;
    [DataType(DataType.Date)][Display(Name = "Cần trước ngày")] public DateTime? RequiredDate { get; set; }
    [Display(Name = "Kho")] public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    [Display(Name = "Kho nhận")] public int? ToWarehouseId { get; set; }
    public Warehouse? ToWarehouse { get; set; }
    [Display(Name = "Đối tượng")] public int? PartnerId { get; set; }
    public Partner? Partner { get; set; }
    [StringLength(500)][Display(Name = "Lý do / diễn giải")] public string? Reason { get; set; }
    [Display(Name = "Trạng thái")] public WhRequestStatus Status { get; set; } = WhRequestStatus.Pending;
    [StringLength(150)] public string? RequestedBy { get; set; }
    [StringLength(150)] public string? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    [StringLength(300)] public string? DecisionNote { get; set; }
    /// <summary>Phiếu kho đã tạo khi thực hiện yêu cầu nhập / xuất / điều chuyển</summary>
    public int? ResultDocId { get; set; }
    /// <summary>Đợt kiểm kê đã tạo khi thực hiện yêu cầu kiểm kê</summary>
    public int? ResultStocktakeId { get; set; }
    public int? BranchId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public ICollection<WarehouseRequestLine> Lines { get; set; } = new List<WarehouseRequestLine>();
}

public class WarehouseRequestLine
{
    public int Id { get; set; }
    public int WarehouseRequestId { get; set; }
    public WarehouseRequest? WarehouseRequest { get; set; }
    public int ItemId { get; set; }
    public Item? Item { get; set; }
    public decimal Quantity { get; set; }
    [StringLength(40)] public string? LotNo { get; set; }
    [StringLength(200)] public string? Note { get; set; }
}

public enum WhTaskKind
{
    [Display(Name = "Cất hàng")] Putaway = 1,
    [Display(Name = "Lấy hàng")] Pick = 2
}

public enum WhTaskStatus
{
    [Display(Name = "Chờ thực hiện")] Open = 1,
    [Display(Name = "Hoàn thành")] Done = 2,
    [Display(Name = "Đã hủy")] Cancelled = 3
}

/// <summary>Công việc thực thi kho: cất hàng (đưa hàng mới nhập vào vị trí) và lấy hàng (soạn hàng theo phiếu xuất)</summary>
public class WarehouseTask : IBranchOwned
{
    public int Id { get; set; }
    [Required, StringLength(30)] public string Number { get; set; } = string.Empty;
    public WhTaskKind Kind { get; set; }
    public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public int ItemId { get; set; }
    public Item? Item { get; set; }
    [StringLength(40)] public string? LotNo { get; set; }
    public decimal Quantity { get; set; }
    /// <summary>Cất hàng: vị trí cất đề xuất / thực tế</summary>
    public int? ToBinId { get; set; }
    public BinLocation? ToBin { get; set; }
    /// <summary>Lấy hàng: vị trí lấy đề xuất / thực tế</summary>
    public int? FromBinId { get; set; }
    public BinLocation? FromBin { get; set; }
    public int? InventoryDocId { get; set; }
    public InventoryDoc? InventoryDoc { get; set; }
    public int? InventoryDocLineId { get; set; }
    public WhTaskStatus Status { get; set; } = WhTaskStatus.Open;
    [StringLength(300)] public string? Note { get; set; }
    [StringLength(150)] public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    [StringLength(150)] public string? DoneBy { get; set; }
    public DateTime? DoneAt { get; set; }
    public int? BranchId { get; set; }
}

/// <summary>Lịch sử dịch chuyển hàng hóa giữa các vị trí lưu kho</summary>
public class BinMoveLog
{
    public int Id { get; set; }
    public DateTime Date { get; set; } = DateTime.Now;
    public int ItemId { get; set; }
    public Item? Item { get; set; }
    public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    [StringLength(40)] public string? LotNo { get; set; }
    public int? FromBinId { get; set; }
    public BinLocation? FromBin { get; set; }
    public int? ToBinId { get; set; }
    public BinLocation? ToBin { get; set; }
    public decimal Quantity { get; set; }
    /// <summary>Nguồn phát sinh: số phiếu kho, mã công việc hoặc "Chuyển vị trí"</summary>
    [StringLength(60)] public string Source { get; set; } = string.Empty;
    [StringLength(150)] public string? CreatedBy { get; set; }
}

/// <summary>Lần chạy tính giá trung bình tháng: giá bình quân gia quyền theo tháng của từng mặt hàng so với giá xuất đã ghi sổ</summary>
public class AvgCostRun
{
    public int Id { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public int ItemCount { get; set; }
    public decimal IssueBooked { get; set; }
    public decimal IssueAtAvg { get; set; }
    [StringLength(150)] public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    [NotMapped] public decimal Variance => IssueBooked - IssueAtAvg;
}

public class AvgCostLine
{
    public int Id { get; set; }
    public int AvgCostRunId { get; set; }
    public int ItemId { get; set; }
    public Item? Item { get; set; }
    public decimal OpeningQty { get; set; }
    public decimal OpeningValue { get; set; }
    public decimal InQty { get; set; }
    public decimal InValue { get; set; }
    public decimal AvgCost { get; set; }
    public decimal IssueQty { get; set; }
    public decimal IssueBooked { get; set; }
    public decimal IssueAtAvg { get; set; }
    [NotMapped] public decimal Variance => IssueBooked - IssueAtAvg;
}

public enum HandoverStatus
{
    [Display(Name = "Chờ nhận ca")] Handed = 1,
    [Display(Name = "Đã nhận ca")] Received = 2
}

/// <summary>Biên bản bàn giao ca kho: tình hình trong ca, công việc còn dở, tồn kho tại thời điểm bàn giao</summary>
public class ShiftHandover : IBranchOwned
{
    public int Id { get; set; }
    [Required, StringLength(30)][Display(Name = "Số biên bản")] public string Number { get; set; } = string.Empty;
    [Display(Name = "Kho")] public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    [DataType(DataType.Date)][Display(Name = "Ngày")] public DateTime Date { get; set; } = DateTime.Today;
    [Required, StringLength(30)][Display(Name = "Ca")] public string Shift { get; set; } = "Ca sáng";
    [StringLength(150)][Display(Name = "Người giao ca")] public string FromUser { get; set; } = string.Empty;
    [StringLength(150)][Display(Name = "Người nhận ca")] public string ToUser { get; set; } = string.Empty;
    public DateTime PeriodStart { get; set; }
    public DateTime HandedAt { get; set; } = DateTime.Now;
    public int DocsPosted { get; set; }
    public int TasksDone { get; set; }
    public int TasksOpen { get; set; }
    public int RequestsOpen { get; set; }
    [StringLength(1000)][Display(Name = "Nội dung bàn giao / ghi chú")] public string? Note { get; set; }
    public HandoverStatus Status { get; set; } = HandoverStatus.Handed;
    public DateTime? ReceivedAt { get; set; }
    [StringLength(300)] public string? ReceiveNote { get; set; }
    public int? BranchId { get; set; }
    public ICollection<ShiftHandoverLine> Lines { get; set; } = new List<ShiftHandoverLine>();
}

public class ShiftHandoverLine
{
    public int Id { get; set; }
    public int ShiftHandoverId { get; set; }
    public ShiftHandover? ShiftHandover { get; set; }
    public int ItemId { get; set; }
    public Item? Item { get; set; }
    public decimal Quantity { get; set; }
    /// <summary>Số lượng ghi nhận khi nhận ca (kiểm đếm bàn giao)</summary>
    public decimal? ReceivedQty { get; set; }
}
