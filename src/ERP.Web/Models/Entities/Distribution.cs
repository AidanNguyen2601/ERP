using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

/// <summary>Tuyến bán hàng: nhóm khách hàng do một nhân viên bán hàng phụ trách, đi theo thứ tự trong từng thứ của tuần</summary>
public class SalesRoute : IBranchOwned
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã tuyến"), StringLength(20)][Display(Name = "Mã tuyến")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên tuyến"), StringLength(150)][Display(Name = "Tên tuyến")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Nhân viên bán hàng")] public int? RepUserId { get; set; }
    public AppUser? RepUser { get; set; }
    [Display(Name = "Đang dùng")] public bool IsActive { get; set; } = true;
    public int? BranchId { get; set; }
    public ICollection<RouteCustomer> Customers { get; set; } = new List<RouteCustomer>();
}

public class RouteCustomer
{
    public int Id { get; set; }
    public int RouteId { get; set; }
    public SalesRoute? Route { get; set; }
    public int CustomerId { get; set; }
    public Partner? Customer { get; set; }
    /// <summary>Thứ trong tuần viếng thăm (0 = Chủ nhật … 6 = Thứ bảy)</summary>
    public DayOfWeek Weekday { get; set; } = DayOfWeek.Monday;
    public int Sequence { get; set; } = 1;
}

public enum VisitResult
{
    [Display(Name = "Chờ viếng thăm")] Planned = 1,
    [Display(Name = "Đang ở cửa hàng")] InProgress = 2,
    [Display(Name = "Đã lên đơn")] Ordered = 3,
    [Display(Name = "Không đặt hàng")] NoOrder = 4,
    [Display(Name = "Cửa hàng đóng cửa")] Closed = 5
}

/// <summary>Lượt viếng thăm khách hàng theo tuyến: giờ đến, vị trí, kết quả và đơn hàng phát sinh</summary>
public class CustomerVisit : IBranchOwned
{
    public int Id { get; set; }
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    public int? RouteId { get; set; }
    public SalesRoute? Route { get; set; }
    public int CustomerId { get; set; }
    public Partner? Customer { get; set; }
    public int? UserId { get; set; }
    public AppUser? User { get; set; }
    public int Sequence { get; set; }
    public VisitResult Result { get; set; } = VisitResult.Planned;
    public DateTime? CheckInAt { get; set; }
    public DateTime? CheckOutAt { get; set; }
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
    [StringLength(300)] public string? Note { get; set; }
    public int? SalesOrderId { get; set; }
    public SalesOrder? SalesOrder { get; set; }
    public int? BranchId { get; set; }
}

/// <summary>Quy tắc mua X tặng Y: mua đủ số lượng tối thiểu thì tặng hàng, cộng dồn theo từng bội số; giảm giá % và bảng giá dùng chương trình sẵn có ở mục Giá bán</summary>
public class FreeGoodsPromo
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã chương trình"), StringLength(20)][Display(Name = "Mã")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên chương trình"), StringLength(200)][Display(Name = "Tên chương trình")] public string Name { get; set; } = string.Empty;
    [DataType(DataType.Date)][Display(Name = "Từ ngày")] public DateTime FromDate { get; set; } = DateTime.Today;
    [DataType(DataType.Date)][Display(Name = "Đến ngày")] public DateTime ToDate { get; set; } = DateTime.Today.AddMonths(1);
    [Display(Name = "Hàng mua")] public int ItemId { get; set; }
    public Item? Item { get; set; }
    [Range(0.001, 1_000_000)][Display(Name = "Mua tối thiểu")] public decimal MinQty { get; set; } = 1;
    [Display(Name = "Hàng tặng")] public int FreeItemId { get; set; }
    public Item? FreeItem { get; set; }
    [Range(0.001, 1_000_000)][Display(Name = "Số lượng tặng")] public decimal FreeQty { get; set; } = 1;
    [Display(Name = "Đang chạy")] public bool IsActive { get; set; } = true;
    public bool RunningOn(DateTime d) => IsActive && FromDate.Date <= d.Date && ToDate.Date >= d.Date;
}
