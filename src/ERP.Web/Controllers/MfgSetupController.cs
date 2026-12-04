using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Thiết lập sản xuất: danh mục (loại lệnh, trạm, công đoạn, quy trình, quy cách), giá thành (đối tượng và hệ số phân bổ), hoạch định (tham số), nhân công (tổ, tổ hợp), lịch làm việc nhà máy, cấu hình</summary>
[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Production)]
public class MfgSetupController : CrudControllerBase
{
    private readonly SettingsService _set;
    public MfgSetupController(ErpDbContext db, SettingsService set) : base(db) => _set = set;
    private bool CanWrite => User.InAny(AppRoles.ProductionTeam + "," + AppRoles.Accountant);
    protected override bool CanWriteCrud => CanWrite;
    protected override string NavPartial => "_MfgCenterNav";
    protected override string MembersAction => "CrewMembers";
    protected override Dictionary<string, CrudDef> DefsMap => Defs;

    public static readonly Dictionary<string, CrudDef> Defs = new()
    {
        ["order-types"] = new() { Key = "order-types", Title = "Loại lệnh sản xuất", Intro = "Loại lệnh gắn sẵn hình thức sản xuất (theo kho / theo đơn), mức ưu tiên và tự trừ NVL. Chọn khi lập lệnh hoặc yêu cầu sản xuất.", Entity = typeof(MfgOrderType),
            Fields = new CrudField[] { new("Code", "Mã loại lệnh", "text", true), new("Name", "Tên loại lệnh sản xuất", "text", true), new("BaseType", "Hình thức sản xuất", "enum:ProductionType"), new("DefaultPriority", "Mức ưu tiên mặc định", "enum:OrderPriority"), new("AutoBackflush", "Tự trừ NVL theo sản lượng", "bool"), new("Description", "Mô tả", "text"), new("IsActive", "Đang sử dụng", "bool") }, ListCols = new[] { "Code", "Name", "BaseType", "DefaultPriority", "AutoBackflush", "IsActive" } },
        ["station-types"] = new() { Key = "station-types", Title = "Loại trạm sản xuất", Intro = "Phân loại trạm / chuyền / máy (dây chuyền lắp ráp, máy CNC, bàn thao tác, khu đóng gói…). Gán loại trạm khi khai báo trạm sản xuất.", Entity = typeof(WorkCenterType),
            Fields = new CrudField[] { new("Code", "Mã loại trạm", "text", true), new("Name", "Tên loại trạm sản xuất", "text", true), new("Kind", "Loại nguồn lực", "enum:ResourceKind"), new("Description", "Mô tả", "text"), new("IsActive", "Đang sử dụng", "bool") }, ListCols = new[] { "Code", "Name", "Kind", "IsActive" } },
        ["operations"] = new() { Key = "operations", Title = "Công đoạn", Intro = "Công đoạn chuẩn với thời gian chuẩn bị, thời gian chạy và số công nhân định mức. Dùng để dựng quy trình sản xuất mẫu.", Entity = typeof(OperationMaster),
            Fields = new CrudField[] { new("Code", "Mã công đoạn", "text", true), new("Name", "Tên công đoạn", "text", true), new("WorkCenterTypeId", "Loại trạm thực hiện", "select:wctype"), new("SetupMinutes", "Chuẩn bị (phút / lô)", "number"), new("RunMinutesPerUnit", "Chạy (phút / SP)", "number"), new("Workers", "Số công nhân", "number"), new("Description", "Mô tả", "text"), new("IsActive", "Đang sử dụng", "bool") }, ListCols = new[] { "Code", "Name", "WorkCenterTypeId", "SetupMinutes", "RunMinutesPerUnit", "Workers", "IsActive" } },
        ["cost-objects"] = new() { Key = "cost-objects", Title = "Đối tượng nhận phân bổ chi phí", Intro = "Các đối tượng nhận chi phí sản xuất chung (sản phẩm, trạm / chuyền, bộ phận). Hệ số phân bổ khai báo riêng cho từng đối tượng.", Entity = typeof(CostObject),
            Fields = new CrudField[] { new("Code", "Mã đối tượng", "text", true), new("Name", "Tên đối tượng nhận phân bổ", "text", true), new("Kind", "Loại đối tượng", "enum:CostObjectKind"), new("ItemId", "Sản phẩm", "select:item"), new("WorkCenterId", "Trạm sản xuất", "select:wc"), new("IsActive", "Đang sử dụng", "bool") }, ListCols = new[] { "Code", "Name", "Kind", "ItemId", "WorkCenterId", "IsActive" } },
        ["coefficients"] = new() { Key = "coefficients", Title = "Hệ số phân bổ", Intro = "Hệ số của từng đối tượng theo năm / tháng. Khi chạy tính giá thành chọn tiêu thức “Hệ số”, chi phí SXC phân bổ cho lệnh theo hệ số của đối tượng sản phẩm tương ứng (không có hệ số = 1).", Entity = typeof(AllocationCoefficient),
            Fields = new CrudField[] { new("CostObjectId", "Đối tượng nhận phân bổ", "select:costobj", true), new("Year", "Năm", "number"), new("Month", "Tháng (0 = cả năm)", "number"), new("Coefficient", "Hệ số", "number"), new("Note", "Ghi chú", "text") }, ListCols = new[] { "CostObjectId", "Year", "Month", "Coefficient", "Note" } },
        ["planning-params"] = new() { Key = "planning-params", Title = "Tham số hoạch định", Intro = "Tham số hoạch định NVL của từng mặt hàng: thời gian chờ, tồn an toàn, quy tắc cỡ lô, bội số đặt và hao hụt. Dùng khi sinh lệnh kế hoạch từ hoạch định NVL.", Entity = typeof(PlanningParam),
            Fields = new CrudField[] { new("ItemId", "Mặt hàng", "select:item", true), new("LeadDays", "Thời gian chờ (ngày)", "number"), new("SafetyStock", "Tồn an toàn", "number"), new("LotRule", "Quy tắc cỡ lô", "enum:LotRule"), new("LotSize", "Cỡ lô cố định / tối thiểu", "number"), new("Multiple", "Bội số đặt", "number"), new("ScrapPct", "Hao hụt (%)", "number"), new("IsActive", "Đang áp dụng", "bool") }, ListCols = new[] { "ItemId", "LeadDays", "SafetyStock", "LotRule", "LotSize", "Multiple", "ScrapPct", "IsActive" } },
        ["crews"] = new() { Key = "crews", Title = "Tổ nhân công", Intro = "Tổ nhân công sản xuất: tổ trưởng, thành viên, trạm / chuyền phụ trách.", Entity = typeof(WorkCrew),
            Fields = new CrudField[] { new("Code", "Mã tổ", "text", true), new("Name", "Tên tổ nhân công", "text", true), new("WorkCenterId", "Trạm / chuyền", "select:wc"), new("LeaderUserId", "Tổ trưởng", "select:user"), new("MaxMembers", "Số người tối đa", "number"), new("IsActive", "Đang sử dụng", "bool") }, ListCols = new[] { "Code", "Name", "WorkCenterId", "LeaderUserId", "_members", "IsActive" } },
        ["combos"] = new() { Key = "combos", Title = "Tổ hợp sản xuất", Intro = "Tổ hợp máy – khuôn – tổ nhân công hợp lệ cho một sản phẩm, kèm năng suất. Dùng tham chiếu khi lập lịch và điều độ.", Entity = typeof(ProductionCombo),
            Fields = new CrudField[] { new("Code", "Mã tổ hợp", "text", true), new("Name", "Tên tổ hợp sản xuất", "text", true), new("ItemId", "Sản phẩm", "select:item"), new("WorkCenterId", "Máy / chuyền", "select:wc"), new("ToolId", "Khuôn / công cụ", "select:tool"), new("CrewId", "Tổ nhân công", "select:crew"), new("UnitsPerHour", "Năng suất (SP / giờ)", "number"), new("IsActive", "Đang sử dụng", "bool") }, ListCols = new[] { "Code", "Name", "ItemId", "WorkCenterId", "ToolId", "CrewId", "UnitsPerHour", "IsActive" } },
    };

    protected override async Task<List<(string Value, string Text)>> LookupAsync(string kind) => kind switch
    {
        "wctype" => (await Db.WorkCenterTypes.OrderBy(o => o.Code).Select(o => new { o.Id, o.Code, o.Name }).ToListAsync()).Select(o => (o.Id.ToString(), $"{o.Code} – {o.Name}")).ToList(),
        "item" => (await Db.Items.Where(i => i.IsActive && i.Type != ItemType.Service).OrderBy(i => i.Code).Select(i => new { i.Id, i.Code, i.Name }).ToListAsync()).Select(i => (i.Id.ToString(), $"{i.Code} – {i.Name}")).ToList(),
        "wc" => (await Db.WorkCenters.Where(w => w.Kind != ResourceKind.Tool && w.Kind != ResourceKind.Mold).OrderBy(w => w.Code).Select(w => new { w.Id, w.Code, w.Name }).ToListAsync()).Select(w => (w.Id.ToString(), $"{w.Code} – {w.Name}")).ToList(),
        "tool" => (await Db.WorkCenters.Where(w => w.Kind == ResourceKind.Tool || w.Kind == ResourceKind.Mold).OrderBy(w => w.Code).Select(w => new { w.Id, w.Code, w.Name }).ToListAsync()).Select(w => (w.Id.ToString(), $"{w.Code} – {w.Name}")).ToList(),
        "user" => (await Db.Users.Where(u => u.IsActive).OrderBy(u => u.FullName).Select(u => new { u.Id, u.FullName }).ToListAsync()).Select(u => (u.Id.ToString(), u.FullName)).ToList(),
        "costobj" => (await Db.CostObjects.OrderBy(o => o.Code).Select(o => new { o.Id, o.Code, o.Name }).ToListAsync()).Select(o => (o.Id.ToString(), $"{o.Code} – {o.Name}")).ToList(),
        "crew" => (await Db.WorkCrews.OrderBy(o => o.Code).Select(o => new { o.Id, o.Code, o.Name }).ToListAsync()).Select(o => (o.Id.ToString(), $"{o.Code} – {o.Name}")).ToList(),
        _ => new()
    };

    protected override async Task<Dictionary<int, int>> MemberCountsAsync(string key) => key == "crews" ? await Db.WorkCrewMembers.GroupBy(m => m.WorkCrewId).ToDictionaryAsync(g => g.Key, g => g.Count()) : new Dictionary<int, int>();

    protected override Task<string?> ValidateAsync(string key, CrudDef def, object entity, int id)
    {
        string? err = null;
        if (key == "coefficients") { var m = (int)Get(entity, "Month")!; var y = (int)Get(entity, "Year")!; if (m is < 0 or > 12) err = "Tháng từ 0 đến 12."; else if (y is < 2000 or > 2100) err = "Năm không hợp lệ."; else if ((decimal)Get(entity, "Coefficient")! <= 0) err = "Hệ số phải lớn hơn 0."; }
        if (key == "planning-params") { if ((int)Get(entity, "LeadDays")! < 0 || (decimal)Get(entity, "ScrapPct")! < 0 || (decimal)Get(entity, "SafetyStock")! < 0) err = "Thời gian chờ, tồn an toàn và hao hụt không âm."; else if (Db.PlanningParams.Any(p => p.ItemId == (int)Get(entity, "ItemId")! && p.Id != id)) err = "Mặt hàng đã có tham số hoạch định."; }
        if (key == "operations" && ((decimal)Get(entity, "SetupMinutes")! < 0 || (decimal)Get(entity, "RunMinutesPerUnit")! < 0 || (int)Get(entity, "Workers")! < 1)) err = "Thời gian không âm, số công nhân tối thiểu 1.";
        return Task.FromResult(err);
    }

    protected override async Task<string?> UsedAsync(string key, int id) => key switch
    {
        "order-types" => await Db.ProductionOrders.AnyAsync(p => p.MfgOrderTypeId == id) || await Db.ProductionRequests.AnyAsync(p => p.MfgOrderTypeId == id) ? "đã dùng trên lệnh hoặc yêu cầu sản xuất" : null,
        "station-types" => await Db.WorkCenters.AnyAsync(w => w.TypeId == id) || await Db.OperationMasters.AnyAsync(o => o.WorkCenterTypeId == id) ? "đã dùng cho trạm sản xuất hoặc công đoạn" : null,
        "operations" => await Db.RoutingTemplateLines.AnyAsync(l => l.OperationMasterId == id) ? "đã dùng trong quy trình mẫu" : null,
        "cost-objects" => await Db.AllocationCoefficients.AnyAsync(c => c.CostObjectId == id) ? "đã có hệ số phân bổ" : null,
        "crews" => await Db.ProductionCombos.AnyAsync(c => c.CrewId == id) ? "đã dùng trong tổ hợp sản xuất" : null,
        _ => null
    };

    protected override async Task AfterDeleteAsync(string key, int id) { if (key == "crews") await Db.WorkCrewMembers.Where(m => m.WorkCrewId == id).ExecuteDeleteAsync(); }

    // ------------------------------------------------------------------ thành viên tổ nhân công
    public async Task<IActionResult> CrewMembers(int id)
    {
        var c = await Db.WorkCrews.FindAsync(id); if (c == null) return NotFound();
        ViewBag.Crew = c; ViewBag.CanEdit = CanWrite; ViewBag.Members = (await Db.WorkCrewMembers.Where(m => m.WorkCrewId == id).Select(m => m.UserId).ToListAsync()).ToHashSet();
        ViewBag.Users = await Db.Users.Where(u => u.IsActive).OrderBy(u => u.FullName).Select(u => new { u.Id, u.FullName, u.Role }).ToListAsync();
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveCrewMembers(int id, int[] userId)
    {
        if (!CanWrite) return Denied();
        var c = await Db.WorkCrews.FindAsync(id); if (c == null) return NotFound();
        var ids = userId.Distinct().ToList(); if (ids.Count > c.MaxMembers) { Error($"Tổ chỉ tối đa {c.MaxMembers} người."); return RedirectToAction(nameof(CrewMembers), new { id }); }
        await Db.WorkCrewMembers.Where(m => m.WorkCrewId == id).ExecuteDeleteAsync(); foreach (var u in ids) Db.WorkCrewMembers.Add(new WorkCrewMember { WorkCrewId = id, UserId = u });
        await Db.SaveChangesAsync(); Success("Đã lưu thành viên tổ."); return RedirectToAction(nameof(Crud), new { key = "crews" });
    }

    // ------------------------------------------------------------------ quy cách sản phẩm
    public async Task<IActionResult> Specs(int? itemId)
    {
        ViewBag.CanEdit = CanWrite; ViewBag.ItemId = itemId;
        ViewBag.Items = (await Db.Items.Where(i => i.IsActive && (i.Type == ItemType.FinishedGood || i.Type == ItemType.SemiFinished || i.Type == ItemType.Merchandise)).OrderBy(i => i.Code).Select(i => new { i.Id, i.Code, i.Name }).ToListAsync()).Select(i => (i.Id, $"{i.Code} – {i.Name}")).ToList();
        ViewBag.Edit = itemId != null ? await Db.ProductSpecs.Include(s => s.Lines).FirstOrDefaultAsync(s => s.ItemId == itemId && s.IsActive) : null;
        return View(await Db.ProductSpecs.AsNoTracking().Include(s => s.Item).Include(s => s.Lines).OrderBy(s => s.Item!.Code).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveSpec(int itemId, string? version, string? description, string?[] name, string?[] value, string?[] unit, string?[] min, string?[] max)
    {
        if (!CanWrite) return Denied();
        if (await Db.Items.FindAsync(itemId) == null) { Error("Chọn sản phẩm."); return RedirectToAction(nameof(Specs)); }
        var ci = System.Globalization.CultureInfo.InvariantCulture; var lines = new List<ProductSpecLine>();
        for (var i = 0; i < name.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(name[i])) continue;
            decimal? mn = decimal.TryParse(min.ElementAtOrDefault(i), System.Globalization.NumberStyles.Any, ci, out var a) ? a : null; decimal? mx = decimal.TryParse(max.ElementAtOrDefault(i), System.Globalization.NumberStyles.Any, ci, out var b) ? b : null;
            if (mn != null && mx != null && mn > mx) { Error($"Thông số “{name[i]}”: giá trị nhỏ nhất lớn hơn lớn nhất."); return RedirectToAction(nameof(Specs), new { itemId }); }
            lines.Add(new ProductSpecLine { Name = name[i]!.Trim(), Value = value.ElementAtOrDefault(i), Unit = unit.ElementAtOrDefault(i), Min = mn, Max = mx });
        }
        if (lines.Count == 0) { Error("Nhập ít nhất một thông số."); return RedirectToAction(nameof(Specs), new { itemId }); }
        var spec = await Db.ProductSpecs.Include(s => s.Lines).FirstOrDefaultAsync(s => s.ItemId == itemId && s.IsActive);
        if (spec == null) { spec = new ProductSpec { ItemId = itemId }; Db.ProductSpecs.Add(spec); } else { Db.ProductSpecLines.RemoveRange(spec.Lines.ToList()); spec.Lines.Clear(); }
        spec.Version = string.IsNullOrWhiteSpace(version) ? "1.0" : version.Trim(); spec.Description = description; spec.UpdatedAt = DateTime.Now; foreach (var l in lines) spec.Lines.Add(l);
        await Db.SaveChangesAsync(); Success($"Đã lưu quy cách ({lines.Count} thông số)."); return RedirectToAction(nameof(Specs), new { itemId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteSpec(int id)
    {
        if (!CanWrite) return Denied();
        await Db.ProductSpecLines.Where(l => l.ProductSpecId == id).ExecuteDeleteAsync(); await Db.ProductSpecs.Where(s => s.Id == id).ExecuteDeleteAsync(); Success("Đã xóa quy cách."); return RedirectToAction(nameof(Specs));
    }

    // ------------------------------------------------------------------ quy trình sản xuất mẫu
    public async Task<IActionResult> Routings(int? id)
    {
        ViewBag.CanEdit = CanWrite;
        ViewBag.Ops = (await Db.OperationMasters.Where(o => o.IsActive).OrderBy(o => o.Code).Select(o => new { o.Id, o.Code, o.Name }).ToListAsync()).Select(o => (o.Id, $"{o.Code} – {o.Name}")).ToList();
        ViewBag.Wcs = (await Db.WorkCenters.Where(w => w.IsActive && w.Kind != ResourceKind.Tool && w.Kind != ResourceKind.Mold).OrderBy(w => w.Code).Select(w => new { w.Id, w.Code, w.Name }).ToListAsync()).Select(w => (w.Id, $"{w.Code} – {w.Name}")).ToList();
        ViewBag.Items = (await Db.Items.Where(i => i.IsActive && (i.Type == ItemType.FinishedGood || i.Type == ItemType.SemiFinished)).OrderBy(i => i.Code).Select(i => new { i.Id, i.Code, i.Name }).ToListAsync()).Select(i => (i.Id, $"{i.Code} – {i.Name}")).ToList();
        ViewBag.Boms = (await Db.Boms.Where(b => b.IsActive).OrderBy(b => b.Code).Select(b => new { b.Id, b.Code, b.VersionNo }).ToListAsync()).Select(b => (b.Id, $"{b.Code} v{b.VersionNo}")).ToList();
        ViewBag.Edit = id != null ? await Db.RoutingTemplates.Include(r => r.Lines).FirstOrDefaultAsync(r => r.Id == id) : null;
        return View(await Db.RoutingTemplates.AsNoTracking().Include(r => r.Lines).OrderBy(r => r.Code).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveRouting(int id, string code, string name, int? itemId, string? description, bool isActive, int[] opId, int[] wcId, string?[] setup, string?[] run, string?[] workers)
    {
        if (!CanWrite) return Denied();
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name)) { Error("Nhập mã và tên quy trình."); return RedirectToAction(nameof(Routings), new { id = id == 0 ? (int?)null : id }); }
        code = code.Trim().ToUpperInvariant(); if (await Db.RoutingTemplates.AnyAsync(r => r.Code == code && r.Id != id)) { Error($"Mã {code} đã tồn tại."); return RedirectToAction(nameof(Routings)); }
        var ci = System.Globalization.CultureInfo.InvariantCulture; decimal? D(string? s) => decimal.TryParse(s, System.Globalization.NumberStyles.Any, ci, out var v) ? v : null;
        var lines = new List<RoutingTemplateLine>(); for (var i = 0; i < opId.Length; i++) if (opId[i] > 0) lines.Add(new RoutingTemplateLine { Seq = (lines.Count + 1) * 10, OperationMasterId = opId[i], WorkCenterId = wcId.ElementAtOrDefault(i) > 0 ? wcId[i] : null, SetupMinutes = D(setup.ElementAtOrDefault(i)), RunMinutesPerUnit = D(run.ElementAtOrDefault(i)), Workers = int.TryParse(workers.ElementAtOrDefault(i), out var w) && w > 0 ? w : null });
        if (lines.Count == 0) { Error("Chọn ít nhất một công đoạn."); return RedirectToAction(nameof(Routings), new { id = id == 0 ? (int?)null : id }); }
        var r = id == 0 ? new RoutingTemplate() : await Db.RoutingTemplates.Include(x => x.Lines).FirstAsync(x => x.Id == id);
        if (id == 0) Db.RoutingTemplates.Add(r); else { Db.RoutingTemplateLines.RemoveRange(r.Lines.ToList()); r.Lines.Clear(); }
        r.Code = code; r.Name = name.Trim(); r.ItemId = itemId; r.Description = description; r.IsActive = isActive; foreach (var l in lines) r.Lines.Add(l);
        await Db.SaveChangesAsync(); Success($"Đã lưu quy trình {code} ({lines.Count} công đoạn)."); return RedirectToAction(nameof(Routings));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteRouting(int id)
    {
        if (!CanWrite) return Denied();
        await Db.RoutingTemplateLines.Where(l => l.RoutingTemplateId == id).ExecuteDeleteAsync(); await Db.RoutingTemplates.Where(r => r.Id == id).ExecuteDeleteAsync(); Success("Đã xóa quy trình."); return RedirectToAction(nameof(Routings));
    }

    /// <summary>Áp quy trình mẫu vào BOM: sao chép các công đoạn (BOM chưa có công đoạn nào)</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ApplyRouting(int id, int bomId)
    {
        if (!CanWrite) return Denied();
        var r = await Db.RoutingTemplates.Include(x => x.Lines).ThenInclude(l => l.OperationMaster).FirstOrDefaultAsync(x => x.Id == id); if (r == null) return NotFound();
        var bom = await Db.Boms.Include(b => b.Operations).FirstOrDefaultAsync(b => b.Id == bomId); if (bom == null) { Error("Chọn BOM."); return RedirectToAction(nameof(Routings), new { id }); }
        if (bom.Operations.Any()) { Error($"BOM {bom.Code} đã có công đoạn – xóa công đoạn cũ hoặc dùng phiên bản mới của BOM."); return RedirectToAction(nameof(Routings), new { id }); }
        foreach (var l in r.Lines.OrderBy(x => x.Seq)) { var m = l.OperationMaster!; bom.Operations.Add(new BomOperation { Seq = l.Seq, Name = m.Name, WorkCenterId = l.WorkCenterId, SetupMinutes = l.SetupMinutes ?? m.SetupMinutes, RunMinutesPerUnit = l.RunMinutesPerUnit ?? m.RunMinutesPerUnit, Workers = l.Workers ?? m.Workers, Note = "Từ quy trình " + r.Code }); }
        await Db.SaveChangesAsync(); Success($"Đã áp quy trình {r.Code} vào BOM {bom.Code} ({r.Lines.Count} công đoạn)."); return RedirectToAction("Details", "Boms", new { id = bomId });
    }

    // ------------------------------------------------------------------ lịch làm việc nhà máy
    public async Task<IActionResult> Calendar(int? year, int? month, [FromServices] MfgCenterService svc)
    {
        var y = year ?? DateTime.Today.Year; var m = month ?? DateTime.Today.Month; var first = new DateTime(y, m, 1); var last = first.AddMonths(1).AddDays(-1);
        ViewBag.Year = y; ViewBag.Month = m; ViewBag.CanEdit = CanWrite; ViewBag.Hours = await svc.WorkingHoursAsync(first, last);
        ViewBag.Exceptions = await Db.FactoryDays.AsNoTracking().Where(d => d.Date >= first && d.Date <= last).ToDictionaryAsync(d => d.Date.Date);
        ViewBag.WorkDays = (await _set.GetAsync("Mfg.WorkDays", "1,2,3,4,5,6")); ViewBag.DefaultHours = await _set.DecAsync("Mfg.DefaultHours", 8);
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveDay(DateTime date, bool isWorking, decimal hours, string? note, bool reset)
    {
        if (!CanWrite) return Denied();
        var d = date.Date; var ex = await Db.FactoryDays.FirstOrDefaultAsync(x => x.Date == d);
        if (reset) { if (ex != null) Db.FactoryDays.Remove(ex); }
        else
        {
            if (isWorking && (hours <= 0 || hours > 24)) { Error("Số giờ làm việc từ 0 đến 24."); return RedirectToAction(nameof(Calendar), new { year = d.Year, month = d.Month }); }
            if (ex == null) Db.FactoryDays.Add(ex = new FactoryDay { Date = d }); ex.IsWorking = isWorking; ex.Hours = isWorking ? hours : 0; ex.Note = note;
        }
        await Db.SaveChangesAsync(); Success(reset ? $"Đã bỏ ngoại lệ ngày {d:dd/MM/yyyy}." : $"Đã lưu ngày {d:dd/MM/yyyy}."); return RedirectToAction(nameof(Calendar), new { year = d.Year, month = d.Month });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SavePattern(int[] day, decimal hours)
    {
        if (!CanWrite) return Denied();
        if (hours <= 0 || hours > 24) { Error("Số giờ làm việc mặc định từ 0 đến 24."); return RedirectToAction(nameof(Calendar)); }
        await _set.SetAsync("Mfg.WorkDays", string.Join(",", day.Where(d => d is >= 0 and <= 6).Distinct().OrderBy(d => d))); await _set.SetAsync("Mfg.DefaultHours", hours.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Success("Đã lưu lịch làm việc mặc định."); return RedirectToAction(nameof(Calendar));
    }

    // ------------------------------------------------------------------ cấu hình sản xuất
    public async Task<IActionResult> Config()
    {
        ViewBag.CanEdit = CanWrite; ViewBag.Require = await _set.BoolAsync("Mfg.RequireConfirmation");
        ViewBag.Mat = (int)await _set.DecAsync("Mfg.MaterialWarehouseId", 0); ViewBag.Fin = (int)await _set.DecAsync("Mfg.FinishedWarehouseId", 0);
        ViewBag.Whs = await Db.Warehouses.Where(w => w.IsActive).OrderBy(w => w.Code).Select(w => new { w.Id, w.Code, w.Name }).ToListAsync();
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveConfig(bool requireConfirmation, int? materialWarehouseId, int? finishedWarehouseId)
    {
        if (!CanWrite) return Denied();
        await _set.SetAsync("Mfg.RequireConfirmation", requireConfirmation ? "true" : "false"); await _set.SetAsync("Mfg.MaterialWarehouseId", (materialWarehouseId ?? 0).ToString()); await _set.SetAsync("Mfg.FinishedWarehouseId", (finishedWarehouseId ?? 0).ToString());
        Success("Đã lưu cấu hình sản xuất."); return RedirectToAction(nameof(Config));
    }
}
