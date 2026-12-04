using System.Globalization;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

public record CrudField(string Name, string Label, string Kind, bool Required = false, string? Hint = null);

public class CrudDef
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public string Intro { get; init; } = "";
    public required Type Entity { get; init; }
    public required CrudField[] Fields { get; init; }
    public required string[] ListCols { get; init; }
}

/// <summary>Thiết lập bán hàng: loại bán hàng, cơ cấu tổ chức, nhóm bán hàng; điều kiện giá, nguồn dữ liệu giá, thư viện công thức, chính sách giá; bảng giá chuẩn và chiết khấu</summary>
[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Sales)]
public class SalesSetupController : ErpControllerBase
{
    public SalesSetupController(ErpDbContext db) : base(db) { }
    private bool CanWrite => User.InAny(AppRoles.SalesTeam + "," + AppRoles.Accountant);

    public static readonly Dictionary<string, CrudDef> Defs = new()
    {
        ["types"] = new() { Key = "types", Title = "Loại bán hàng", Intro = "Phân loại nghiệp vụ bán (bán lẻ, bán buôn, bán dự án, xuất khẩu…). Chọn trên đơn bán hàng, dùng để lọc báo cáo và áp chính sách giá.", Entity = typeof(SalesType),
            Fields = new CrudField[] { new("Code", "Mã loại", "text", true), new("Name", "Tên loại bán hàng", "text", true), new("DefaultPaymentDays", "Số ngày được nợ mặc định", "number"), new("Description", "Mô tả", "text"), new("IsActive", "Đang sử dụng", "bool") }, ListCols = new[] { "Code", "Name", "DefaultPaymentDays", "IsActive" } },
        ["org"] = new() { Key = "org", Title = "Cơ cấu tổ chức bán hàng", Intro = "Cây đơn vị bán hàng: công ty → khu vực → chi nhánh / kênh → phòng. Nhóm bán hàng gắn vào đơn vị.", Entity = typeof(SalesOrg),
            Fields = new CrudField[] { new("Code", "Mã đơn vị", "text", true), new("Name", "Tên đơn vị bán hàng", "text", true), new("Level", "Cấp", "enum:" + nameof(SalesOrgLevel)), new("ParentId", "Đơn vị cha", "select:org"), new("ManagerUserId", "Người phụ trách", "select:user"), new("IsActive", "Đang sử dụng", "bool") }, ListCols = new[] { "Code", "Name", "Level", "ParentId", "ManagerUserId", "IsActive" } },
        ["groups"] = new() { Key = "groups", Title = "Nhóm bán hàng", Intro = "Nhóm nhân viên kinh doanh. Đơn bán tự lấy nhóm theo nhân viên kinh doanh nếu không chọn; dùng cho báo cáo doanh số.", Entity = typeof(SalesGroup),
            Fields = new CrudField[] { new("Code", "Mã nhóm", "text", true), new("Name", "Tên nhóm bán hàng", "text", true), new("SalesOrgId", "Đơn vị bán hàng", "select:org"), new("LeaderUserId", "Trưởng nhóm", "select:user"), new("IsActive", "Đang sử dụng", "bool") }, ListCols = new[] { "Code", "Name", "SalesOrgId", "LeaderUserId", "_members", "IsActive" } },
        ["conditions"] = new() { Key = "conditions", Title = "Loại điều kiện giá", Intro = "Các loại thành phần của giá: giá bán, chiết khấu khách hàng, chiết khấu số lượng, phụ phí, thuế… Chính sách giá chọn loại điều kiện để biết cách áp dụng.", Entity = typeof(PriceConditionType),
            Fields = new CrudField[] { new("Code", "Mã điều kiện", "text", true), new("Name", "Tên loại điều kiện giá", "text", true), new("Kind", "Loại", "enum:" + nameof(ConditionKind)), new("Calc", "Cách tính", "enum:" + nameof(ConditionCalc)), new("Sequence", "Thứ tự tính", "number"), new("IsActive", "Đang sử dụng", "bool") }, ListCols = new[] { "Code", "Name", "Kind", "Calc", "Sequence", "IsActive" } },
        ["sources"] = new() { Key = "sources", Title = "Nguồn dữ liệu giá", Intro = "Nơi lấy giá cơ sở (BASE) để tính: giá bán chuẩn của hàng, giá vốn bình quân, giá mua gần nhất hoặc số cố định trên chính sách.", Entity = typeof(PriceDataSource),
            Fields = new CrudField[] { new("Code", "Mã nguồn", "text", true), new("Name", "Tên nguồn dữ liệu giá", "text", true), new("Kind", "Loại nguồn", "enum:" + nameof(PriceSourceKind)), new("Description", "Mô tả", "text"), new("IsActive", "Đang sử dụng", "bool") }, ListCols = new[] { "Code", "Name", "Kind", "IsActive" } },
        ["formulas"] = new() { Key = "formulas", Title = "Thư viện công thức", Intro = "Công thức tính giá dùng biến BASE (giá cơ sở), COST (giá vốn bình quân), QTY (số lượng), DISC (chiết khấu %), MARKUP (giá trị trên chính sách) và hàm MIN, MAX, ROUND, ABS. Ví dụ: ROUND(COST * (1 + MARKUP / 100), -3).", Entity = typeof(PriceFormula),
            Fields = new CrudField[] { new("Code", "Mã công thức", "text", true), new("Name", "Tên công thức", "text", true), new("Expression", "Biểu thức", "text", true, "VD: BASE * (1 - DISC / 100)"), new("Description", "Mô tả", "text"), new("IsActive", "Đang sử dụng", "bool") }, ListCols = new[] { "Code", "Name", "Expression", "IsActive" } },
        ["policies"] = new() { Key = "policies", Title = "Chính sách giá", Intro = "Gắn loại điều kiện giá + nguồn dữ liệu + công thức với phạm vi áp dụng. Chính sách “Giá bán” thay giá chuẩn khi hàng không có bảng giá; chính sách “Chiết khấu” cộng vào % chiết khấu của dòng đơn bán.", Entity = typeof(PricePolicy),
            Fields = new CrudField[] { new("Code", "Mã chính sách", "text", true), new("Name", "Tên chính sách giá", "text", true), new("ConditionTypeId", "Loại điều kiện giá", "select:condition", true), new("DataSourceId", "Nguồn dữ liệu giá", "select:source"), new("FormulaId", "Công thức", "select:formula"), new("Value", "Giá trị cố định / tỷ lệ (MARKUP)", "number"),
                new("PartnerGroup", "Nhóm khách hàng", "text"), new("SalesTypeId", "Loại bán hàng", "select:type"), new("ItemType", "Loại hàng", "enum:" + nameof(ItemType)), new("MinQty", "Từ số lượng", "number"), new("ValidFrom", "Từ ngày", "date"), new("ValidTo", "Đến ngày", "date"), new("Priority", "Ưu tiên", "number"), new("IsActive", "Đang áp dụng", "bool") },
            ListCols = new[] { "Code", "Name", "ConditionTypeId", "DataSourceId", "FormulaId", "PartnerGroup", "Priority", "IsActive" } },
    };

    private static Type EnumType(string name) => typeof(SalesOrgLevel).Assembly.GetTypes().First(t => t.IsEnum && t.Name == name);

    private async Task<List<(string Value, string Text)>> LookupAsync(string kind) => kind switch
    {
        "org" => (await Db.SalesOrgs.OrderBy(o => o.Code).Select(o => new { o.Id, o.Code, o.Name }).ToListAsync()).Select(o => (o.Id.ToString(), $"{o.Code} – {o.Name}")).ToList(),
        "user" => (await Db.Users.Where(u => u.IsActive).OrderBy(u => u.FullName).Select(u => new { u.Id, u.FullName }).ToListAsync()).Select(u => (u.Id.ToString(), u.FullName)).ToList(),
        "condition" => (await Db.PriceConditionTypes.OrderBy(o => o.Code).Select(o => new { o.Id, o.Code, o.Name }).ToListAsync()).Select(o => (o.Id.ToString(), $"{o.Code} – {o.Name}")).ToList(),
        "source" => (await Db.PriceDataSources.OrderBy(o => o.Code).Select(o => new { o.Id, o.Code, o.Name }).ToListAsync()).Select(o => (o.Id.ToString(), $"{o.Code} – {o.Name}")).ToList(),
        "formula" => (await Db.PriceFormulas.OrderBy(o => o.Code).Select(o => new { o.Id, o.Code, o.Name }).ToListAsync()).Select(o => (o.Id.ToString(), $"{o.Code} – {o.Name}")).ToList(),
        "type" => (await Db.SalesTypes.OrderBy(o => o.Code).Select(o => new { o.Id, o.Code, o.Name }).ToListAsync()).Select(o => (o.Id.ToString(), $"{o.Code} – {o.Name}")).ToList(),
        _ => new()
    };

    private async Task<List<object>> ListAsync<T>() where T : class => (await Db.Set<T>().AsNoTracking().ToListAsync()).Cast<object>().ToList();
    private async Task<object?> FindAsync<T>(int id) where T : class => await Db.Set<T>().FindAsync(id);
    private void AddEntity<T>(object e) where T : class => Db.Set<T>().Add((T)e);
    private void RemoveEntity<T>(object e) where T : class => Db.Set<T>().Remove((T)e);
    private MethodInfo Gen(string name, Type t) => typeof(SalesSetupController).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.MakeGenericMethod(t);
    private async Task<List<object>> ListOf(Type t) => await (Task<List<object>>)Gen(nameof(ListAsync), t).Invoke(this, null)!;
    private async Task<object?> FindOf(Type t, int id) => await (Task<object?>)Gen(nameof(FindAsync), t).Invoke(this, new object[] { id })!;

    private static object? Get(object e, string prop) => e.GetType().GetProperty(prop)!.GetValue(e);
    private static string Fmt(object? v, CrudField f, Dictionary<string, List<(string Value, string Text)>> lk)
    {
        if (v == null) return "";
        if (f.Kind == "bool") return (bool)v ? "✓" : "";
        if (f.Kind.StartsWith("select:")) return lk[f.Kind[7..]].FirstOrDefault(x => x.Value == v.ToString()).Text ?? "";
        if (v is Enum en) return en.GetDisplayName();
        if (v is DateTime d) return d.ToString("dd/MM/yyyy");
        if (v is decimal m) return m.ToString("#,##0.##");
        return v.ToString() ?? "";
    }

    public async Task<IActionResult> Crud(string key, int? id)
    {
        if (!Defs.TryGetValue(key, out var def)) return NotFound();
        var lk = new Dictionary<string, List<(string Value, string Text)>>();
        foreach (var f in def.Fields.Where(f => f.Kind.StartsWith("select:"))) lk[f.Kind[7..]] = await LookupAsync(f.Kind[7..]);
        foreach (var k in new[] { "org", "user" }) if (!lk.ContainsKey(k)) lk[k] = await LookupAsync(k);
        var rows = (await ListOf(def.Entity)).OrderBy(e => (string?)Get(e, "Code")).ToList();
        var counts = key == "groups" ? await Db.SalesGroupMembers.GroupBy(m => m.SalesGroupId).ToDictionaryAsync(g => g.Key, g => g.Count()) : new Dictionary<int, int>();
        ViewBag.Def = def; ViewBag.Rows = rows; ViewBag.Lookups = lk; ViewBag.Counts = counts; ViewBag.CanEdit = CanWrite;
        ViewBag.Edit = id != null ? await FindOf(def.Entity, id.Value) : null;
        ViewBag.Enums = def.Fields.Where(f => f.Kind.StartsWith("enum:")).ToDictionary(f => f.Name, f => Enum.GetValues(EnumType(f.Kind[5..])).Cast<Enum>().Select(e => (Convert.ToInt32(e).ToString(), e.GetDisplayName())).ToList());
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CrudSave(string key, int id, IFormCollection form)
    {
        if (!CanWrite) return Denied();
        if (!Defs.TryGetValue(key, out var def)) return NotFound();
        var entity = id == 0 ? Activator.CreateInstance(def.Entity)! : await FindOf(def.Entity, id);
        if (entity == null) return NotFound();
        var ci = CultureInfo.InvariantCulture;
        foreach (var f in def.Fields)
        {
            var prop = def.Entity.GetProperty(f.Name)!; var pt = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType; var nullable = Nullable.GetUnderlyingType(prop.PropertyType) != null || !prop.PropertyType.IsValueType;
            var raw = form[f.Name].ToString().Trim();
            if (f.Kind == "bool") { prop.SetValue(entity, form[f.Name].Contains("true")); continue; }
            if (raw == "") { if (f.Required) { Error($"{f.Label}: bắt buộc nhập."); return RedirectToAction(nameof(Crud), new { key, id = id == 0 ? (int?)null : id }); } if (nullable) prop.SetValue(entity, null); continue; }
            try
            {
                object val = pt == typeof(string) ? raw : pt == typeof(int) ? int.Parse(raw, ci) : pt == typeof(decimal) ? decimal.Parse(raw, NumberStyles.Any, ci) : pt == typeof(DateTime) ? DateTime.Parse(raw, ci) : pt.IsEnum ? Enum.ToObject(pt, int.Parse(raw, ci)) : throw new InvalidOperationException();
                prop.SetValue(entity, val);
            }
            catch (Exception ex) when (ex is FormatException or OverflowException) { Error($"{f.Label}: giá trị không hợp lệ."); return RedirectToAction(nameof(Crud), new { key, id = id == 0 ? (int?)null : id }); }
        }
        if (def.Entity.GetProperty("Code") != null)
        {
            var code = ((string)Get(entity, "Code")!).Trim().ToUpperInvariant(); def.Entity.GetProperty("Code")!.SetValue(entity, code);
            if ((await ListOf(def.Entity)).Any(e => (int)Get(e, "Id")! != id && string.Equals((string?)Get(e, "Code"), code, StringComparison.OrdinalIgnoreCase))) { Error($"Mã {code} đã tồn tại."); return RedirectToAction(nameof(Crud), new { key, id = id == 0 ? (int?)null : id }); }
        }
        if (key == "formulas" && PriceFormulaEngine.Validate((string)Get(entity, "Expression")!) is { } err) { Error("Công thức sai: " + err); return RedirectToAction(nameof(Crud), new { key, id = id == 0 ? (int?)null : id }); }
        if (key == "policies" && Get(entity, "ValidTo") is DateTime vt && vt < (DateTime)Get(entity, "ValidFrom")!) { Error("Ngày kết thúc không trước ngày bắt đầu."); return RedirectToAction(nameof(Crud), new { key, id = id == 0 ? (int?)null : id }); }
        if (key == "org" && id != 0 && Get(entity, "ParentId") is int pid && await IsDescendantAsync(id, pid)) { Error("Đơn vị cha không được là chính đơn vị hoặc đơn vị con của nó."); return RedirectToAction(nameof(Crud), new { key, id }); }
        if (id == 0) Gen(nameof(AddEntity), def.Entity).Invoke(this, new[] { entity });
        await Db.SaveChangesAsync(); Success($"Đã lưu {def.Title.ToLowerInvariant()}.");
        return RedirectToAction(nameof(Crud), new { key });
    }

    private async Task<bool> IsDescendantAsync(int id, int candidateParent)
    {
        if (id == candidateParent) return true;
        var all = await Db.SalesOrgs.AsNoTracking().ToDictionaryAsync(o => o.Id, o => o.ParentId); var cur = (int?)candidateParent; var guard = 0;
        while (cur != null && guard++ < 50) { if (cur == id) return true; cur = all.GetValueOrDefault(cur.Value); }
        return false;
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CrudDelete(string key, int id)
    {
        if (!CanWrite) return Denied();
        if (!Defs.TryGetValue(key, out var def)) return NotFound();
        var e = await FindOf(def.Entity, id); if (e == null) return NotFound();
        string? used = key switch
        {
            "types" => await Db.SalesOrders.AnyAsync(o => o.SalesTypeId == id) || await Db.PricePolicies.AnyAsync(p => p.SalesTypeId == id) ? "đã dùng trên đơn bán hoặc chính sách giá" : null,
            "org" => await Db.SalesOrgs.AnyAsync(o => o.ParentId == id) || await Db.SalesGroups.AnyAsync(g => g.SalesOrgId == id) ? "còn đơn vị con hoặc nhóm bán hàng trực thuộc" : null,
            "groups" => await Db.SalesOrders.AnyAsync(o => o.SalesGroupId == id) ? "đã dùng trên đơn bán hàng" : null,
            "conditions" => await Db.PricePolicies.AnyAsync(p => p.ConditionTypeId == id) ? "đã dùng trong chính sách giá" : null,
            "sources" => await Db.PricePolicies.AnyAsync(p => p.DataSourceId == id) ? "đã dùng trong chính sách giá" : null,
            "formulas" => await Db.PricePolicies.AnyAsync(p => p.FormulaId == id) ? "đã dùng trong chính sách giá" : null,
            _ => null
        };
        if (used != null) { Error($"Không xóa được: {used}. Chuyển sang ngừng sử dụng."); return RedirectToAction(nameof(Crud), new { key }); }
        if (key == "groups") await Db.SalesGroupMembers.Where(m => m.SalesGroupId == id).ExecuteDeleteAsync();
        Gen(nameof(RemoveEntity), def.Entity).Invoke(this, new[] { e }); await Db.SaveChangesAsync(); Success("Đã xóa.");
        return RedirectToAction(nameof(Crud), new { key });
    }

    // ------------------------------------------------------------------ thành viên nhóm bán hàng
    public async Task<IActionResult> GroupMembers(int id)
    {
        var g = await Db.SalesGroups.FindAsync(id); if (g == null) return NotFound();
        ViewBag.Group = g; ViewBag.CanEdit = CanWrite;
        ViewBag.Members = (await Db.SalesGroupMembers.Where(m => m.SalesGroupId == id).Select(m => m.UserId).ToListAsync()).ToHashSet();
        ViewBag.Users = await Db.Users.Where(u => u.IsActive).OrderBy(u => u.FullName).Select(u => new { u.Id, u.FullName, u.Role }).ToListAsync();
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveMembers(int id, int[] userId)
    {
        if (!CanWrite) return Denied();
        if (await Db.SalesGroups.FindAsync(id) == null) return NotFound();
        await Db.SalesGroupMembers.Where(m => m.SalesGroupId == id).ExecuteDeleteAsync();
        foreach (var u in userId.Distinct()) Db.SalesGroupMembers.Add(new SalesGroupMember { SalesGroupId = id, UserId = u });
        await Db.SaveChangesAsync(); Success("Đã lưu thành viên nhóm."); return RedirectToAction(nameof(Crud), new { key = "groups" });
    }

    // ------------------------------------------------------------------ thử công thức
    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult FormulaTest(string expression, decimal @base, decimal cost, decimal qty, decimal disc, decimal markup)
    {
        try { return Json(new { ok = true, value = PriceFormulaEngine.Evaluate(expression, new Dictionary<string, decimal> { ["BASE"] = @base, ["COST"] = cost, ["QTY"] = qty, ["DISC"] = disc, ["MARKUP"] = markup }) }); }
        catch (BusinessException ex) { return Json(new { ok = false, error = ex.Message }); }
    }

    // ------------------------------------------------------------------ bảng giá chuẩn
    public async Task<IActionResult> StandardPrices(string? q, ItemType? type)
    {
        var items = Db.Items.AsNoTracking().Where(i => i.Type != ItemType.Service || i.SalePrice > 0);
        if (type != null) items = items.Where(i => i.Type == type);
        if (!string.IsNullOrWhiteSpace(q)) items = items.Where(i => i.Code.Contains(q) || i.Name.Contains(q));
        ViewBag.Q = q; ViewBag.Type = type; ViewBag.CanEdit = CanWrite;
        ViewBag.Log = await Db.PriceChangeLogs.AsNoTracking().Include(l => l.Item).OrderByDescending(l => l.ChangedAt).Take(30).ToListAsync();
        return View(await items.OrderBy(i => i.Code).Take(500).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SavePrices(int[] itemId, string?[] price, string? reason)
    {
        if (!CanWrite) return Denied();
        var ids = itemId.Distinct().ToList(); var items = await Db.Items.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id); var n = 0;
        for (var i = 0; i < itemId.Length; i++)
        {
            if (!items.TryGetValue(itemId[i], out var it) || !decimal.TryParse(price.ElementAtOrDefault(i), NumberStyles.Any, CultureInfo.InvariantCulture, out var p) || p < 0) continue;
            p = Math.Round(p, 0); if (p == it.SalePrice) continue;
            Db.PriceChangeLogs.Add(new PriceChangeLog { ItemId = it.Id, OldPrice = it.SalePrice, NewPrice = p, Reason = reason, ChangedBy = User.Identity?.Name }); it.SalePrice = p; n++;
        }
        await Db.SaveChangesAsync(); if (n > 0) Success($"Đã cập nhật giá bán chuẩn của {n} mặt hàng."); else Error("Không có giá nào thay đổi.");
        return RedirectToAction(nameof(StandardPrices));
    }

    // ------------------------------------------------------------------ chiết khấu
    public async Task<IActionResult> Discounts(int? id)
    {
        ViewBag.CanEdit = CanWrite; ViewBag.Edit = id != null ? await Db.Promotions.FindAsync(id) : null;
        ViewBag.Items = (await Db.Items.Where(i => i.IsActive).OrderBy(i => i.Code).Select(i => new { i.Id, i.Code, i.Name }).ToListAsync()).Select(i => (i.Id, $"{i.Code} – {i.Name}")).ToList();
        ViewBag.Groups = await Db.Partners.Where(p => p.PartnerGroup != null && p.PartnerGroup != "").Select(p => p.PartnerGroup!).Distinct().OrderBy(x => x).ToListAsync();
        return View(await Db.Promotions.Include(p => p.Item).OrderByDescending(p => p.IsActive).ThenByDescending(p => p.ValidFrom).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DiscountSave(Promotion m)
    {
        if (!CanWrite) return Denied();
        if (string.IsNullOrWhiteSpace(m.Name)) { Error("Nhập tên chương trình chiết khấu."); return RedirectToAction(nameof(Discounts)); }
        if (m.DiscountPct <= 0 || m.DiscountPct > 100) { Error("Chiết khấu từ 0 đến 100%."); return RedirectToAction(nameof(Discounts), new { id = m.Id == 0 ? (int?)null : m.Id }); }
        if (m.ValidTo != null && m.ValidTo < m.ValidFrom) { Error("Ngày kết thúc không trước ngày bắt đầu."); return RedirectToAction(nameof(Discounts)); }
        Promotion p; if (m.Id == 0) { p = new Promotion(); Db.Promotions.Add(p); } else p = await Db.Promotions.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy chiết khấu.");
        p.Name = m.Name.Trim(); p.ItemId = m.ItemId; p.PartnerGroup = string.IsNullOrWhiteSpace(m.PartnerGroup) ? null : m.PartnerGroup.Trim(); p.MinQty = m.MinQty; p.DiscountPct = m.DiscountPct; p.ValidFrom = m.ValidFrom.Date; p.ValidTo = m.ValidTo?.Date; p.IsActive = m.IsActive;
        await Db.SaveChangesAsync(); Success("Đã lưu chương trình chiết khấu."); return RedirectToAction(nameof(Discounts));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DiscountDelete(int id)
    {
        if (!CanWrite) return Denied();
        await Db.Promotions.Where(p => p.Id == id).ExecuteDeleteAsync(); Success("Đã xóa chương trình chiết khấu."); return RedirectToAction(nameof(Discounts));
    }
}
