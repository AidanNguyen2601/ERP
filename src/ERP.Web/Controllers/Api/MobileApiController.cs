using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers.Api;

public record MobileLogin(string Username, string Password, string? Code);
public record MobileDecision(bool Approve, string? Comment);
public record MobileIncident(DateTime Date, IncidentKind Kind, IncidentSeverity Severity, string Location, string Description, int LostDays);
public record MobileTime(int ProjectId, int EmployeeId, DateTime Date, decimal Hours, string Description, bool Billable = true);
public record MobileTrack(TransportStatus Status, string? Location, string? Note);
public record MobilePod(string Receiver, string? Note, decimal? Latitude = null, decimal? Longitude = null, decimal? CodCollected = null, string? Photo = null, string? Signature = null);
public record MobileScan(string Code, decimal Quantity = 1);
public record MobileComplete(bool UseScanned = true);
public record MobilePosition(int TripId, decimal Latitude, decimal Longitude, decimal? Accuracy, decimal? Speed);
public record MobileCheckIn(decimal? Latitude, decimal? Longitude);
public record MobileVisitResult(VisitResult Result, string? Note);
public record MobileOrderLine(int ItemId, decimal Quantity);
public record MobileOrder(List<MobileOrderLine> Lines);
public record MobileOpenShift(decimal OpeningCash);
public record MobileRetailQuote(List<MobileOrderLine>? Lines, string? Phone, int Points);

/// <summary>
/// Token còn hiệu lực chỉ khi tài khoản chưa đổi: khóa tài khoản, đổi mật khẩu, đổi vai trò / chi nhánh / xác thực hai lớp
/// đều làm token cũ mất tác dụng ngay (người dùng phải đăng nhập lại).
/// </summary>
public class MobileSessionFilter : IAsyncActionFilter
{
    public const string StampClaim = "erp:stamp";
    private readonly ErpDbContext _db;
    public MobileSessionFilter(ErpDbContext db) => _db = db;

    public static string Stamp(AppUser u) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{u.PasswordHash}|{u.Role}|{u.BranchId}|{u.AllBranches}|{u.TwoFactorEnabled}")))[..24];

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var principal = context.HttpContext.User;
        if (principal.Identity?.IsAuthenticated == true)
        {
            var id = principal.GetUserId();
            var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id);
            if (user == null || !user.IsActive || Stamp(user) != principal.FindFirstValue(StampClaim)) { context.Result = new UnauthorizedResult(); return; }
        }
        await next();
    }
}

/// <summary>API JSON cho ứng dụng di động. Dùng lại nghiệp vụ và phân quyền của bản web.</summary>
[ApiController]
[Route("api/mobile")]
[Authorize(AuthenticationSchemes = "BearerToken")]
[ServiceFilter(typeof(MobileSessionFilter))]
public class MobileApiController : ControllerBase
{
    private const string DockView = AppRoles.FinanceView + "," + AppRoles.Warehouse + "," + AppRoles.Purchasing + "," + AppRoles.Sales;
    private const string DockEdit = AppRoles.Admin + "," + AppRoles.Warehouse + "," + AppRoles.Purchasing + "," + AppRoles.Sales;
    private const string SafetyView = AppRoles.FinanceView + "," + AppRoles.Production + "," + AppRoles.Maintenance + "," + AppRoles.Warehouse + "," + AppRoles.Quality;
    private const string SafetyEdit = AppRoles.Admin + "," + AppRoles.Production + "," + AppRoles.Maintenance + "," + AppRoles.Quality;
    private const string TimeView = AppRoles.FinanceView + "," + AppRoles.Sales;
    private const string LogiView = AppRoles.FinanceView + "," + AppRoles.Warehouse + "," + AppRoles.Sales;
    private const string SalesView = AppRoles.FinanceView + "," + AppRoles.Sales;

    private readonly ErpDbContext _db; private readonly PermissionService _perm;
    public MobileApiController(ErpDbContext db, PermissionService perm) { _db = db; _perm = perm; }

    /// <summary>Ghi đè phân quyền theo người / vai trò, giống PermissionFilter của bản web</summary>
    private async Task<bool> AllowedAsync(string menuKey, bool write = false)
    {
        var eff = await _perm.EffectiveAsync(User);
        return !eff.TryGetValue(menuKey, out var mode) || !(mode == PermissionMode.Deny || (write && mode == PermissionMode.ReadOnly));
    }

    private ObjectResult Forbidden() => StatusCode(StatusCodes.Status403Forbidden, new { error = "Bạn không có quyền thực hiện chức năng này." });

    // ------------------------------------------------------------------ Phiên đăng nhập
    [AllowAnonymous, HttpPost("login")]
    public async Task<IActionResult> Login(MobileLogin m, [FromServices] LoginService login)
    {
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var res = await login.CheckAsync((m.Username ?? "").Trim(), m.Password ?? "", m.Code, ip);
        if (res.User is not { } user) return Unauthorized(new { error = res.Error, needTwoFactor = res.NeedTwoFactor });
        var claims = LoginService.ClaimsFor(user);
        claims.Add(new Claim(MobileSessionFilter.StampClaim, MobileSessionFilter.Stamp(user)));
        await login.RecordAsync(user, "Đăng nhập (ứng dụng di động)", ip);
        return SignIn(new ClaimsPrincipal(new ClaimsIdentity(claims, BearerTokenDefaults.AuthenticationScheme)), BearerTokenDefaults.AuthenticationScheme);
    }

    [HttpGet("me")]
    public async Task<IActionResult> Me() => Ok(new
    {
        username = User.Identity!.Name,
        fullName = User.GetFullName(),
        role = User.FindFirstValue(ClaimTypes.Role),
        features = new
        {
            approvals = await AllowedAsync("approvals"),
            stock = await AllowedAsync("stock-levels"),
            dock = User.InAny(DockView) && await AllowedAsync("dock"),
            dockEdit = User.InAny(DockEdit) && await AllowedAsync("dock", true),
            safety = User.InAny(SafetyView) && await AllowedAsync("safety"),
            safetyReport = User.InAny(SafetyEdit) && await AllowedAsync("safety", true),
            timesheet = User.InAny(TimeView) && await AllowedAsync("timesheets"),
            timesheetApprove = User.InAny(AppRoles.FinanceView) && await AllowedAsync("timesheets", true),
            logistics = User.InAny(LogiView) && await AllowedAsync("logi-orders"),
            distribution = User.InAny(SalesView) && await AllowedAsync("dist-visits"),
            retail = User.InAny(RetailSell) && await AllowedAsync("retail-pos"),
            tpl = User.InAny(LogiView) && await AllowedAsync("logi-tpl")
        }
    });

    [HttpGet("today")]
    public async Task<IActionResult> Today([FromServices] TodayService today)
    {
        var tasks = await today.BuildAsync(User, null, await _perm.DeniedKeysAsync(User));
        return Ok(tasks.OrderBy(t => TodayService.Rank(t.Level)).Select(t => new { t.Key, t.Title, t.Count, t.Level }));
    }

    // ------------------------------------------------------------------ Duyệt
    [HttpGet("approvals")]
    public async Task<IActionResult> Approvals([FromServices] WorkflowService wf)
    {
        var documents = await AllowedAsync("approvals")
            ? (await wf.InboxAsync(User)).Select(r => (object)new
            {
                r.Id, type = r.DocType.GetDisplayName(), number = r.DocNumber, r.Summary, r.Amount,
                requestedBy = r.RequestedBy?.FullName, r.RequestedAt
            }).ToList()
            : new List<object>();
        var expenses = User.InAny(AppRoles.Approvers) && await AllowedAsync("expenses")
            ? await _db.ExpenseClaims.AsNoTracking().Where(c => c.Status == ClaimStatus.Submitted).OrderBy(c => c.Date).Take(100)
                .Select(c => (object)new
                {
                    c.Id, c.Number, c.Title, amount = c.Total, employee = c.Employee!.FullName, c.Date,
                    lines = c.Lines.Select(l => new { l.Description, l.Amount }).ToList()
                }).ToListAsync()
            : new List<object>();
        return Ok(new { documents, expenses });
    }

    [HttpPost("approvals/{id:int}")]
    public async Task<IActionResult> Act(int id, MobileDecision m, [FromServices] ApprovalActionService action)
    {
        if (!await AllowedAsync("approvals", true)) return Forbidden();
        if (!m.Approve && string.IsNullOrWhiteSpace(m.Comment)) return BadRequest(new { error = "Nhập lý do từ chối." });
        var msg = await action.ActAsync(id, m.Approve, m.Comment?.Trim(), User);
        return msg == null ? NotFound(new { error = "Không tìm thấy yêu cầu duyệt." }) : Ok(new { message = msg });
    }

    [HttpPost("expenses/{id:int}")]
    public async Task<IActionResult> Expense(int id, MobileDecision m, [FromServices] ExpenseService expenses)
    {
        if (!User.InAny(AppRoles.Approvers) || !await AllowedAsync("expenses", true)) return Forbidden();
        if (m.Approve) await expenses.ApproveAsync(id); else await expenses.RejectAsync(id, m.Comment);
        return Ok(new { message = m.Approve ? "Đã duyệt bản kê." : "Đã từ chối bản kê." });
    }

    // ------------------------------------------------------------------ Tồn kho (chỉ số lượng, không trả giá vốn)
    [HttpGet("stock")]
    public async Task<IActionResult> Stock(string? q)
    {
        if (!await AllowedAsync("stock-levels")) return Forbidden();
        var query = _db.Items.AsNoTracking().Where(i => i.IsActive && i.Type != ItemType.Service);
        if (!string.IsNullOrWhiteSpace(q)) { var s = q.Trim(); query = query.Where(i => i.Code.Contains(s) || i.Name.Contains(s)); }
        var items = await query.OrderBy(i => i.Code).Take(50).Select(i => new { i.Id, i.Code, i.Name, i.Unit, i.MinStock }).ToListAsync();
        var ids = items.Select(i => i.Id).ToList();
        var levels = await _db.StockLevels.AsNoTracking().Where(l => ids.Contains(l.ItemId) && l.Quantity != 0)
            .Select(l => new { l.ItemId, Warehouse = l.Warehouse!.Name, l.Quantity }).ToListAsync();
        return Ok(items.Select(i =>
        {
            var by = levels.Where(l => l.ItemId == i.Id).GroupBy(l => l.Warehouse).Select(g => new { warehouse = g.Key, quantity = g.Sum(x => x.Quantity) }).OrderBy(x => x.warehouse).ToList();
            return new { i.Code, i.Name, i.Unit, i.MinStock, total = by.Sum(x => x.quantity), warehouses = by };
        }));
    }

    // ------------------------------------------------------------------ Cửa kho
    [HttpGet("dock")]
    public async Task<IActionResult> Dock(DateTime? day)
    {
        if (!User.InAny(DockView) || !await AllowedAsync("dock")) return Forbidden();
        var from = (day ?? DateTime.Today).Date; var to = from.AddDays(1);
        var list = await _db.DockAppointments.AsNoTracking().Include(a => a.Door).Include(a => a.Partner)
            .Where(a => a.Start >= from && a.Start < to && a.Status != DockStatus.Cancelled).OrderBy(a => a.Start).ToListAsync();
        return Ok(list.Select(a => new
        {
            a.Id, a.Number, door = a.Door?.Code, inbound = a.Direction == DockDirection.Inbound, partner = a.Partner?.Name,
            a.Start, a.End, a.Plate, a.Driver, status = (int)a.Status, statusName = a.Status.GetDisplayName()
        }));
    }

    [HttpPost("dock/{id:int}/{what}")]
    public async Task<IActionResult> DockAction(int id, string what, [FromServices] DockService dock)
    {
        if (!User.InAny(DockEdit) || !await AllowedAsync("dock", true)) return Forbidden();
        switch (what)
        {
            case "checkin": await dock.CheckInAsync(id); return Ok(new { message = "Đã ghi xe đến." });
            case "start": await dock.StartAsync(id); return Ok(new { message = "Đã bắt đầu bốc dỡ." });
            case "done": await dock.CompleteAsync(id); return Ok(new { message = "Đã hoàn thành." });
            default: return NotFound(new { error = "Thao tác không hợp lệ." });
        }
    }

    // ------------------------------------------------------------------ An toàn lao động
    [HttpGet("safety")]
    public async Task<IActionResult> Incidents()
    {
        if (!User.InAny(SafetyView) || !await AllowedAsync("safety")) return Forbidden();
        var list = await _db.SafetyIncidents.AsNoTracking().OrderByDescending(i => i.Date).ThenByDescending(i => i.Id).Take(50).ToListAsync();
        return Ok(list.Select(i => new
        {
            i.Number, i.Date, kind = i.Kind.GetDisplayName(), severity = i.Severity.GetDisplayName(), i.Location, i.Description,
            open = i.Status == IncidentStatus.Open
        }));
    }

    [HttpPost("safety")]
    public async Task<IActionResult> Report(MobileIncident m, [FromServices] SafetyService safety)
    {
        if (!User.InAny(SafetyEdit) || !await AllowedAsync("safety", true)) return Forbidden();
        if (!Enum.IsDefined(m.Kind) || !Enum.IsDefined(m.Severity)) return BadRequest(new { error = "Chọn loại sự cố và mức độ." });
        if (m.Location?.Length > 150 || m.Description?.Length > 1000) return BadRequest(new { error = "Địa điểm tối đa 150 ký tự, mô tả tối đa 1000 ký tự." });
        var i = await safety.ReportAsync(new SafetyIncident
        {
            Date = m.Date, Kind = m.Kind, Severity = m.Severity, Location = (m.Location ?? "").Trim(), Description = (m.Description ?? "").Trim(), LostDays = m.LostDays
        });
        return Ok(new { message = $"Đã ghi sự cố {i.Number}." });
    }

    // ------------------------------------------------------------------ Chấm giờ dự án
    private static object TimeRow(ProjectTime t) => new
    {
        t.Id, t.Date, t.Hours, t.Description, t.Billable, project = t.Project?.Code, employee = t.Employee?.FullName, status = t.Status.GetDisplayName(), pending = t.Status == TimeStatus.Draft
    };

    [HttpGet("timesheet")]
    public async Task<IActionResult> Timesheet()
    {
        if (!User.InAny(TimeView) || !await AllowedAsync("timesheets")) return Forbidden();
        var projects = await _db.ServiceProjects.AsNoTracking().Include(p => p.Members).ThenInclude(m => m.Employee)
            .Where(p => p.Status == ProjectStatus.Active).OrderBy(p => p.Code).ToListAsync();
        var canApprove = User.InAny(AppRoles.FinanceView) && await AllowedAsync("timesheets", true);
        var q = _db.ProjectTimes.AsNoTracking().Include(t => t.Project).Include(t => t.Employee).AsQueryable();
        var recent = await q.OrderByDescending(t => t.Date).ThenByDescending(t => t.Id).Take(30).ToListAsync();
        var pending = canApprove ? await q.Where(t => t.Status == TimeStatus.Draft).OrderBy(t => t.Date).Take(50).ToListAsync() : new List<ProjectTime>();
        return Ok(new
        {
            projects = projects.Select(p => new { p.Id, p.Code, p.Name, members = p.Members.OrderBy(m => m.Employee!.Code).Select(m => new { id = m.EmployeeId, name = m.Employee!.FullName }) }),
            recent = recent.Select(TimeRow),
            pending = pending.Select(TimeRow)
        });
    }

    [HttpPost("timesheet")]
    public async Task<IActionResult> LogTime(MobileTime m, [FromServices] ProjectService svc)
    {
        if (!User.InAny(TimeView) || !await AllowedAsync("timesheets", true)) return Forbidden();
        if (m.Description?.Length > 300) return BadRequest(new { error = "Nội dung công việc tối đa 300 ký tự." });
        await svc.LogTimeAsync(new ProjectTime { ProjectId = m.ProjectId, EmployeeId = m.EmployeeId, Date = m.Date, Hours = m.Hours, Description = (m.Description ?? "").Trim(), Billable = m.Billable });
        return Ok(new { message = "Đã ghi giờ công, chờ duyệt." });
    }

    [HttpPost("timesheet/{id:int}/{what}")]
    public async Task<IActionResult> ApproveTime(int id, string what, [FromServices] ProjectService svc)
    {
        if (!User.InAny(AppRoles.FinanceView) || !await AllowedAsync("timesheets", true)) return Forbidden();
        if (what is not ("approve" or "reject")) return NotFound();
        var n = await svc.ApproveTimesAsync(new[] { id }, what == "approve");
        return n == 0 ? BadRequest(new { error = "Dòng giờ công không còn ở trạng thái chờ duyệt." }) : Ok(new { message = what == "approve" ? "Đã duyệt giờ công." : "Đã từ chối giờ công." });
    }

    // ------------------------------------------------------------------ Tài xế: đơn vận chuyển, mốc hành trình, POD
    [HttpGet("driver")]
    public async Task<IActionResult> Driver()
    {
        if (!User.InAny(LogiView) || !await AllowedAsync("logi-orders")) return Forbidden();
        var active = new[] { TransportStatus.Assigned, TransportStatus.PickedUp, TransportStatus.InTransit };
        var list = await _db.TransportOrders.AsNoTracking().Include(o => o.Customer).Include(o => o.Trip).ThenInclude(t => t!.Vehicle)
            .Where(o => active.Contains(o.Status)).OrderBy(o => o.RequiredBy ?? DateTime.MaxValue).ThenBy(o => o.Id).Take(60).ToListAsync();
        return Ok(list.Select(o => new
        {
            o.Id, o.Number, customer = o.Customer?.Name, o.Origin, o.Destination, o.Cargo, o.WeightKg, o.VolumeCbm, o.Pallets, o.RequiredBy,
            trip = o.Trip?.Number, tripId = o.TripId, plate = o.Trip?.Vehicle?.Plate, codAmount = o.CodAmount, status = o.Status.GetDisplayName(), canPickUp = o.Status == TransportStatus.Assigned,
            canDeliver = o.Status is TransportStatus.PickedUp or TransportStatus.InTransit
        }));
    }

    /// <summary>Vị trí xe do ứng dụng tài xế gửi lên khi bật chia sẻ vị trí của chuyến</summary>
    [HttpPost("driver/location")]
    public async Task<IActionResult> DriverLocation(MobilePosition m, [FromServices] LogisticsPlusService svc)
    {
        if (!User.InAny(LogiView) || !await AllowedAsync("logi-orders", true)) return Forbidden();
        await svc.RecordPositionAsync(m.TripId, m.Latitude, m.Longitude, m.Accuracy, m.Speed);
        return Ok(new { message = "Đã ghi vị trí." });
    }

    [HttpPost("driver/{id:int}/track")]
    public async Task<IActionResult> DriverTrack(int id, MobileTrack m, [FromServices] LogisticsService svc)
    {
        if (!User.InAny(LogiView) || !await AllowedAsync("logi-orders", true)) return Forbidden();
        if (m.Location?.Length > 250 || m.Note?.Length > 500) return BadRequest(new { error = "Vị trí tối đa 250 ký tự, ghi chú tối đa 500 ký tự." });
        await svc.TrackAsync(id, m.Status, m.Location, m.Note);
        return Ok(new { message = "Đã ghi mốc hành trình." });
    }

    [HttpPost("driver/{id:int}/pod")]
    public async Task<IActionResult> DriverPod(int id, MobilePod m, [FromServices] LogisticsOpsService svc)
    {
        if (!User.InAny(LogiView) || !await AllowedAsync("logi-orders", true)) return Forbidden();
        if (m.Receiver?.Length > 100 || m.Note?.Length > 500) return BadRequest(new { error = "Tên người nhận tối đa 100 ký tự, ghi chú tối đa 500 ký tự." });
        byte[]? Decode(string? b64, string what)
        {
            if (string.IsNullOrWhiteSpace(b64)) return null;
            var s = b64.Contains(",") ? b64[(b64.IndexOf(",") + 1)..] : b64;   // bỏ tiền tố data:image/...;base64,
            try { return Convert.FromBase64String(s); } catch (FormatException) { throw new BusinessException($"{what} không đúng định dạng."); }
        }
        await svc.ConfirmPodAsync(id, new PodInput(m.Receiver ?? "", m.Note, m.Latitude, m.Longitude, m.CodCollected, Decode(m.Photo, "Ảnh giao hàng"), Decode(m.Signature, "Chữ ký")));
        return Ok(new { message = "Đã xác nhận giao hàng." });
    }

    // ------------------------------------------------------------------ Bán hàng theo tuyến (phân phối)
    [HttpGet("route")]
    public async Task<IActionResult> RouteToday([FromServices] DistributionService svc, DateTime? date)
    {
        if (!User.InAny(SalesView) || !await AllowedAsync("dist-visits")) return Forbidden();
        var day = (date ?? DateTime.Today).Date; var me = User.GetUserId();
        await svc.PlanVisitsAsync(day);
        var list = await _db.CustomerVisits.AsNoTracking().Include(v => v.Customer).Include(v => v.Route).Include(v => v.SalesOrder).Where(v => v.Date == day && v.UserId == me).OrderBy(v => v.Sequence).ToListAsync();
        return Ok(list.Select(v => new
        {
            v.Id, v.Sequence, customer = v.Customer?.Name, address = v.Customer?.Address, phone = v.Customer?.Phone, route = v.Route?.Name, result = v.Result.GetDisplayName(), resultCode = v.Result.ToString(),
            v.CheckInAt, order = v.SalesOrder?.Number, orderTotal = v.SalesOrder?.Total, v.Note, canCheckIn = v.Result == VisitResult.Planned, canAct = v.Result is VisitResult.Planned or VisitResult.InProgress
        }));
    }

    [HttpPost("route/{id:int}/checkin")]
    public async Task<IActionResult> RouteCheckIn(int id, MobileCheckIn m, [FromServices] DistributionService svc)
    {
        if (!User.InAny(SalesView) || !await AllowedAsync("dist-visits", true)) return Forbidden();
        await svc.CheckInAsync(id, m.Latitude, m.Longitude); return Ok(new { message = "Đã ghi nhận giờ đến cửa hàng." });
    }

    [HttpPost("route/{id:int}/result")]
    public async Task<IActionResult> RouteResult(int id, MobileVisitResult m, [FromServices] DistributionService svc)
    {
        if (!User.InAny(SalesView) || !await AllowedAsync("dist-visits", true)) return Forbidden();
        if (m.Note?.Length > 300) return BadRequest(new { error = "Ghi chú tối đa 300 ký tự." });
        await svc.CompleteAsync(id, m.Result, m.Note); return Ok(new { message = "Đã ghi kết quả viếng thăm." });
    }

    [HttpGet("route/catalog")]
    public async Task<IActionResult> RouteCatalog()
    {
        if (!User.InAny(SalesView) || !await AllowedAsync("dist-visits")) return Forbidden();
        var items = await _db.Items.AsNoTracking().Where(i => i.IsActive && i.Type != ItemType.Service && i.SalePrice > 0).OrderBy(i => i.Code).Take(300).Select(i => new { i.Id, i.Code, i.Name, i.Unit, price = i.SalePrice }).ToListAsync();
        return Ok(items);
    }

    /// <summary>Xem trước đơn: giá theo bảng giá của khách, khuyến mại giảm % và hàng tặng</summary>
    [HttpPost("route/{id:int}/quote")]
    public async Task<IActionResult> RouteQuote(int id, MobileOrder m, [FromServices] DistributionService svc)
    {
        if (!User.InAny(SalesView) || !await AllowedAsync("dist-visits")) return Forbidden();
        var v = await _db.CustomerVisits.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id); if (v == null) return NotFound();
        var lines = await svc.PriceAsync(m.Lines.Select(l => (l.ItemId, l.Quantity)), v.CustomerId, DateTime.Today);
        return Ok(new { lines = lines.Select(l => new { l.ItemId, l.ItemCode, l.ItemName, l.Unit, l.Quantity, l.UnitPrice, l.DiscountPct, l.Amount, l.Promo }), total = lines.Sum(l => l.Amount) });
    }

    [HttpPost("route/{id:int}/order")]
    public async Task<IActionResult> RouteOrder(int id, MobileOrder m, [FromServices] DistributionService svc)
    {
        if (!User.InAny(SalesView) || !await AllowedAsync("dist-visits", true)) return Forbidden();
        var r = await svc.CreateOrderAsync(id, m.Lines.Select(l => (l.ItemId, l.Quantity)));
        return Ok(new { message = $"Đã lên đơn {r.Order.Number}, tổng {r.Order.Total:N0}.", number = r.Order.Number, total = r.Order.Total, warning = r.Warning });
    }

    // ------------------------------------------------------------------ Bán lẻ tại quầy (máy bán hàng cầm tay); bán được khi mất mạng, gửi lại không ghi trùng
    private const string RetailSell = AppRoles.SalesTeam + "," + AppRoles.Director;

    [HttpGet("retail/stores")]
    public async Task<IActionResult> RetailStores()
    {
        if (!User.InAny(RetailSell) || !await AllowedAsync("retail-pos")) return Forbidden();
        var stores = await _db.RetailStores.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.Code).ToListAsync();
        var shifts = await _db.PosShifts.AsNoTracking().Where(s => s.Status == ShiftStatus.Open).ToListAsync();
        return Ok(stores.Select(s => { var sh = shifts.FirstOrDefault(x => x.StoreId == s.Id); return new { s.Id, s.Code, s.Name, includeVat = s.PricesIncludeVat, shift = sh == null ? null : new { sh.Id, sh.Number, sh.OpenedAt } }; }));
    }

    /// <summary>Danh mục để máy lưu lại và bán khi mất mạng (giá tại quầy theo giá bán cơ bản)</summary>
    [HttpGet("retail/{storeId:int}/catalog")]
    public async Task<IActionResult> RetailCatalog(int storeId, [FromServices] RetailService svc)
    {
        if (!User.InAny(RetailSell) || !await AllowedAsync("retail-pos")) return Forbidden();
        var st = await _db.RetailStores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId && s.IsActive); if (st == null) return NotFound();
        var shift = await _db.PosShifts.AsNoTracking().FirstOrDefaultAsync(s => s.StoreId == storeId && s.Status == ShiftStatus.Open);
        return Ok(new { store = new { st.Id, st.Code, st.Name, includeVat = st.PricesIncludeVat, footer = st.ReceiptFooter }, shiftId = shift?.Id, shiftNumber = shift?.Number, at = DateTime.Now, items = await svc.CatalogAsync(st) });
    }

    [HttpPost("retail/{storeId:int}/open")]
    public async Task<IActionResult> RetailOpen(int storeId, MobileOpenShift m, [FromServices] RetailService svc)
    {
        if (!User.InAny(RetailSell) || !await AllowedAsync("retail-pos", true)) return Forbidden();
        var s = await svc.OpenShiftAsync(storeId, m.OpeningCash); return Ok(new { s.Id, s.Number, message = $"Đã mở ca {s.Number}." });
    }

    [HttpPost("retail/{storeId:int}/quote")]
    public async Task<IActionResult> RetailQuote(int storeId, MobileRetailQuote m, [FromServices] RetailService svc)
    {
        if (!User.InAny(RetailSell) || !await AllowedAsync("retail-pos")) return Forbidden();
        var member = await svc.FindMemberAsync(m.Phone);
        if (!string.IsNullOrWhiteSpace(m.Phone) && member == null) return BadRequest(new { error = "Không tìm thấy thành viên có số điện thoại này." });
        return Ok(RetailController.QuoteJson(await svc.QuoteAsync(storeId, (m.Lines ?? new()).Select(l => new PosLineIn(l.ItemId, l.Quantity)), member?.Id, m.Points)));
    }

    [HttpPost("retail/checkout")]
    public async Task<IActionResult> RetailCheckout(PosCheckoutIn m, [FromServices] RetailService svc)
    {
        if (!User.InAny(RetailSell) || !await AllowedAsync("retail-pos", true)) return Forbidden();
        var r = await svc.CheckoutAsync(m);
        return Ok(new { id = r.Sale.Id, number = r.Sale.Number, total = r.Sale.Total, change = r.Change, duplicate = r.Duplicate, warning = r.Warning });
    }

    // ------------------------------------------------------------------ Kho 3PL: thực hiện lệnh nhập / xuất, quét mã
    [HttpGet("tpl/orders")]
    public async Task<IActionResult> TplOrders()
    {
        if (!User.InAny(LogiView) || !await AllowedAsync("logi-tpl")) return Forbidden();
        var list = await _db.ThirdPartyOrders.AsNoTracking().Include(o => o.Owner).Include(o => o.Lines).Where(o => o.Status == TplOrderStatus.Open).OrderBy(o => o.Date).ThenBy(o => o.Id).Take(100).ToListAsync();
        return Ok(list.Select(o => new { o.Id, o.Number, kind = o.Kind.GetDisplayName(), isIn = o.Kind == TplOrderKind.In, owner = o.Owner?.Name, o.Date, o.Ref, lines = o.Lines.Count, quantity = o.Lines.Sum(l => l.Quantity), scanned = o.Lines.Sum(l => l.Scanned) }));
    }

    [HttpGet("tpl/orders/{id:int}")]
    public async Task<IActionResult> TplOrder(int id)
    {
        if (!User.InAny(LogiView) || !await AllowedAsync("logi-tpl")) return Forbidden();
        var o = await _db.ThirdPartyOrders.AsNoTracking().Include(x => x.Owner).Include(x => x.Lines).ThenInclude(l => l.Goods).FirstOrDefaultAsync(x => x.Id == id);
        if (o == null) return NotFound();
        return Ok(new { o.Id, o.Number, kind = o.Kind.GetDisplayName(), owner = o.Owner?.Name, status = o.Status.GetDisplayName(), open = o.Status == TplOrderStatus.Open,
            lines = o.Lines.OrderBy(l => l.Id).Select(l => new { l.Id, sku = l.Goods?.Sku, name = l.Goods?.Name, barcode = l.Goods?.Barcode, unit = l.Goods?.Unit, l.Quantity, l.Scanned, l.LotNo, l.ExpiryDate, bin = l.Bin ?? l.Goods?.Location }) });
    }

    [HttpPost("tpl/orders/{id:int}/scan")]
    public async Task<IActionResult> TplScan(int id, MobileScan m, [FromServices] LogisticsOpsService svc)
    {
        if (!User.InAny(LogiView) || !await AllowedAsync("logi-tpl", true)) return Forbidden();
        var l = await svc.ScanAsync(id, m.Code ?? "", m.Quantity <= 0 ? 1 : m.Quantity);
        return Ok(new { message = $"{l.Goods?.Sku}: {l.Scanned:0.##} / {l.Quantity:0.##}", lineId = l.Id, scanned = l.Scanned, quantity = l.Quantity });
    }

    [HttpPost("tpl/orders/{id:int}/complete")]
    public async Task<IActionResult> TplComplete(int id, MobileComplete m, [FromServices] LogisticsOpsService svc)
    {
        if (!User.InAny(LogiView) || !await AllowedAsync("logi-tpl", true)) return Forbidden();
        var o = await svc.CompleteTplOrderAsync(id, m.UseScanned);
        return Ok(new { message = $"Đã hoàn thành lệnh {o.Number}." });
    }
}
