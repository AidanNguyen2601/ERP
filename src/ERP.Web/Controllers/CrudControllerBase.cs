using System.Globalization;
using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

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

/// <summary>Màn hình danh mục dùng chung: danh sách + biểu mẫu sinh từ khai báo (CrudDef) bằng reflection. Lớp con khai báo danh sách, tra cứu và các ràng buộc riêng.</summary>
public abstract class CrudControllerBase : ErpControllerBase
{
    protected CrudControllerBase(ErpDbContext db) : base(db) { }

    protected abstract Dictionary<string, CrudDef> DefsMap { get; }
    protected abstract bool CanWriteCrud { get; }
    protected virtual string NavPartial => "_SalesNav";
    /// <summary>Tên action chọn thành viên (cột đặc biệt "_members")</summary>
    protected virtual string MembersAction => "GroupMembers";
    protected virtual Task<List<(string Value, string Text)>> LookupAsync(string kind) => Task.FromResult(new List<(string, string)>());
    protected virtual Task<Dictionary<int, int>> MemberCountsAsync(string key) => Task.FromResult(new Dictionary<int, int>());
    /// <summary>Lý do không xóa được (đã được dùng), hoặc null</summary>
    protected virtual Task<string?> UsedAsync(string key, int id) => Task.FromResult<string?>(null);
    /// <summary>Kiểm tra nghiệp vụ trước khi lưu; trả thông báo lỗi hoặc null</summary>
    protected virtual Task<string?> ValidateAsync(string key, CrudDef def, object entity, int id) => Task.FromResult<string?>(null);
    protected virtual Task AfterDeleteAsync(string key, int id) => Task.CompletedTask;

    private static Type EnumType(string name) => typeof(SalesOrgLevel).Assembly.GetTypes().First(t => t.IsEnum && t.Name == name);
    private async Task<List<object>> ListAsync<T>() where T : class => (await Db.Set<T>().AsNoTracking().ToListAsync()).Cast<object>().ToList();
    private async Task<object?> FindAsync<T>(int id) where T : class => await Db.Set<T>().FindAsync(id);
    private void AddEntity<T>(object e) where T : class => Db.Set<T>().Add((T)e);
    private void RemoveEntity<T>(object e) where T : class => Db.Set<T>().Remove((T)e);
    private MethodInfo Gen(string name, Type t) => typeof(CrudControllerBase).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.MakeGenericMethod(t);
    protected async Task<List<object>> ListOf(Type t) => await (Task<List<object>>)Gen(nameof(ListAsync), t).Invoke(this, null)!;
    protected async Task<object?> FindOf(Type t, int id) => await (Task<object?>)Gen(nameof(FindAsync), t).Invoke(this, new object[] { id })!;
    protected static object? Get(object e, string prop) => e.GetType().GetProperty(prop)?.GetValue(e);

    public async Task<IActionResult> Crud(string key, int? id)
    {
        if (!DefsMap.TryGetValue(key, out var def)) return NotFound();
        var lk = new Dictionary<string, List<(string Value, string Text)>>();
        foreach (var f in def.Fields.Where(f => f.Kind.StartsWith("select:"))) lk[f.Kind[7..]] = await LookupAsync(f.Kind[7..]);
        var rows = (await ListOf(def.Entity)).OrderBy(e => (string?)Get(e, "Code")).ToList();
        ViewBag.Def = def; ViewBag.Rows = rows; ViewBag.Lookups = lk; ViewBag.Counts = await MemberCountsAsync(key); ViewBag.CanEdit = CanWriteCrud; ViewBag.Nav = NavPartial; ViewBag.MembersAction = MembersAction;
        ViewBag.Edit = id != null ? await FindOf(def.Entity, id.Value) : null;
        ViewBag.Enums = def.Fields.Where(f => f.Kind.StartsWith("enum:")).ToDictionary(f => f.Name, f => Enum.GetValues(EnumType(f.Kind[5..])).Cast<Enum>().Select(e => (Convert.ToInt32(e).ToString(), e.GetDisplayName())).ToList());
        return View("~/Views/Shared/Crud.cshtml");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CrudSave(string key, int id, IFormCollection form)
    {
        if (!CanWriteCrud) return Denied();
        if (!DefsMap.TryGetValue(key, out var def)) return NotFound();
        var entity = id == 0 ? Activator.CreateInstance(def.Entity)! : await FindOf(def.Entity, id);
        if (entity == null) return NotFound();
        var ci = CultureInfo.InvariantCulture;
        IActionResult Back() => RedirectToAction(nameof(Crud), new { key, id = id == 0 ? (int?)null : id });
        foreach (var f in def.Fields)
        {
            var prop = def.Entity.GetProperty(f.Name)!; var pt = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType; var nullable = Nullable.GetUnderlyingType(prop.PropertyType) != null || !prop.PropertyType.IsValueType;
            var raw = form[f.Name].ToString().Trim();
            if (f.Kind == "bool") { prop.SetValue(entity, form[f.Name].Contains("true")); continue; }
            if (raw == "") { if (f.Required) { Error($"{f.Label}: bắt buộc nhập."); return Back(); } if (nullable) prop.SetValue(entity, null); continue; }
            try
            {
                object val = pt == typeof(string) ? raw : pt == typeof(int) ? int.Parse(raw, ci) : pt == typeof(decimal) ? decimal.Parse(raw, NumberStyles.Any, ci) : pt == typeof(DateTime) ? DateTime.Parse(raw, ci) : pt.IsEnum ? Enum.ToObject(pt, int.Parse(raw, ci)) : throw new InvalidOperationException();
                prop.SetValue(entity, val);
            }
            catch (Exception ex) when (ex is FormatException or OverflowException) { Error($"{f.Label}: giá trị không hợp lệ."); return Back(); }
        }
        if (def.Entity.GetProperty("Code") != null)
        {
            var code = ((string)Get(entity, "Code")!).Trim().ToUpperInvariant(); def.Entity.GetProperty("Code")!.SetValue(entity, code);
            if ((await ListOf(def.Entity)).Any(e => (int)Get(e, "Id")! != id && string.Equals((string?)Get(e, "Code"), code, StringComparison.OrdinalIgnoreCase))) { Error($"Mã {code} đã tồn tại."); return Back(); }
        }
        if (await ValidateAsync(key, def, entity, id) is { } err) { Error(err); return Back(); }
        if (id == 0) Gen(nameof(AddEntity), def.Entity).Invoke(this, new[] { entity });
        await Db.SaveChangesAsync(); Success($"Đã lưu {def.Title.ToLowerInvariant()}.");
        return RedirectToAction(nameof(Crud), new { key });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CrudDelete(string key, int id)
    {
        if (!CanWriteCrud) return Denied();
        if (!DefsMap.TryGetValue(key, out var def)) return NotFound();
        var e = await FindOf(def.Entity, id); if (e == null) return NotFound();
        if (await UsedAsync(key, id) is { } used) { Error($"Không xóa được: {used}. Chuyển sang ngừng sử dụng."); return RedirectToAction(nameof(Crud), new { key }); }
        await AfterDeleteAsync(key, id);
        Gen(nameof(RemoveEntity), def.Entity).Invoke(this, new[] { e }); await Db.SaveChangesAsync(); Success("Đã xóa.");
        return RedirectToAction(nameof(Crud), new { key });
    }
}
