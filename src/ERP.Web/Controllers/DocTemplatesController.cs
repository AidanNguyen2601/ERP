using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

[Authorize]
public sealed class DocTemplatesController : ErpControllerBase
{
    private readonly WordMergeService _merge;
    private readonly ILogger<DocTemplatesController> _logger;
    private static readonly string[] MergeRoles = { AppRoles.Admin, AppRoles.Director, AppRoles.Accountant };

    public DocTemplatesController(ErpDbContext db, WordMergeService merge, ILogger<DocTemplatesController> logger) : base(db)
    { _merge = merge; _logger = logger; }

    private static readonly (string Key, string Label)[] Sources =
    {
        ("SalesOrder", "Đơn bán hàng"), ("PurchaseOrder", "Đơn mua hàng"), ("Invoice", "Hóa đơn"),
        ("CashVoucher", "Phiếu thu / chi"), ("InventoryDoc", "Phiếu kho"), ("ProductionOrder", "Lệnh sản xuất"),
        ("Partner", "Hồ sơ khách hàng / nhà cung cấp"), ("Employee", "Hồ sơ nhân viên"), ("LaborContract", "Hợp đồng lao động"),
        ("Contract", "Hợp đồng thương mại"), ("FixedAsset", "Hồ sơ tài sản"), ("MaintenanceOrder", "Lệnh bảo trì / sửa chữa")
    };

    public async Task<IActionResult> Index()
    {
        ViewBag.Templates = await Db.WordDocumentTemplates.AsNoTracking().OrderByDescending(t => t.CreatedAt)
            .Select(t => new WordTemplateListItem(t.Id, t.Name, t.SourceType, t.OriginalFileName, t.IsActive, t.CreatedAt)).ToListAsync();
        ViewBag.Sources = new SelectList(Sources.Select(s => new { s.Key, s.Label }), "Key", "Label");
        ViewBag.CanManage = CanManage;
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Upload(string name, string sourceType, IFormFile? file)
    {
        if (!CanManage) return Forbid();
        if (!Sources.Any(x => x.Key == sourceType)) { TempData["Error"] = "Hãy chọn đúng loại hồ sơ hoặc chứng từ."; return RedirectToAction(nameof(Index)); }
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 160) { TempData["Error"] = "Tên mẫu không được để trống và tối đa 160 ký tự."; return RedirectToAction(nameof(Index)); }
        if (file == null || file.Length == 0 || file.Length > WordMergeService.MaxUploadBytes || !WordMergeService.IsDocx(file.FileName))
        { TempData["Error"] = "Chỉ nhận tệp .docx, dung lượng tối đa 10 MB."; return RedirectToAction(nameof(Index)); }

        try
        {
            await using var ms = new MemoryStream(); await file.CopyToAsync(ms);
            var content = ms.ToArray(); WordMergeService.Validate(content);
            var template = new WordDocumentTemplate { Name = name.Trim(), SourceType = sourceType, OriginalFileName = Path.GetFileName(file.FileName), Content = content, CreatedById = Me };
            Db.WordDocumentTemplates.Add(template); await Db.SaveChangesAsync();
            await Db.LogAsync("Tải mẫu Word", nameof(WordDocumentTemplate), template.Name, template.Id, template.OriginalFileName);
            TempData["Success"] = "Đã lưu mẫu Word. Hãy mở mục Trường dữ liệu trong trang tạo tài liệu để chèn merge field vào biểu mẫu.";
        }
        catch (InvalidDataException ex) { TempData["Error"] = ex.Message; }
        catch (Exception ex) { _logger.LogError(ex, "Không lưu được mẫu Word"); TempData["Error"] = "Không thể đọc hoặc lưu tệp DOCX này."; }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id)
    {
        if (!CanManage) return Forbid();
        var template = await Db.WordDocumentTemplates.FindAsync(id);
        if (template != null) { Db.WordDocumentTemplates.Remove(template); await Db.SaveChangesAsync(); await Db.LogAsync("Xóa mẫu Word", nameof(WordDocumentTemplate), template.Name, id, template.OriginalFileName); TempData["Success"] = "Đã xóa mẫu Word."; }
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> DownloadSource(int id)
    {
        var template = await Db.WordDocumentTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id && t.IsActive);
        return template == null ? NotFound() : File(template.Content,
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document", SafeName(template.OriginalFileName));
    }

    public async Task<IActionResult> Generate(int templateId)
    {
        var template = await Db.WordDocumentTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == templateId && t.IsActive);
        if (template == null) return NotFound();
        ViewBag.Template = template;
        ViewBag.Fields = FieldCatalog(template.SourceType);
        ViewBag.Records = await RecordsAsync(template.SourceType);
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateDocument(int templateId, int recordId)
    {
        var template = await Db.WordDocumentTemplates.FirstOrDefaultAsync(t => t.Id == templateId && t.IsActive);
        if (template == null) return NotFound();
        try
        {
            var data = await DocumentDataAsync(template.SourceType, recordId);
            if (data == null) return NotFound();
            var output = _merge.Merge(template.Content, data.Value.Values, data.Value.Lines);
            var fileName = SafeName($"{template.Name}_{data.Value.Number}") + ".docx";
            await Db.LogAsync("Tạo tài liệu từ mẫu Word", nameof(WordDocumentTemplate), template.Name, template.Id, data.Value.Number);
            return File(output, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", fileName);
        }
        catch (InvalidDataException ex) { TempData["Error"] = ex.Message; return RedirectToAction(nameof(Generate), new { templateId }); }
        catch (Exception ex) { _logger.LogError(ex, "Không ghép được mẫu Word {TemplateId} cho bản ghi {RecordId}", templateId, recordId); TempData["Error"] = "Không thể tạo tài liệu từ hồ sơ đã chọn. Hãy kiểm tra lại mẫu và dữ liệu."; return RedirectToAction(nameof(Generate), new { templateId }); }
    }

    private bool CanManage => MergeRoles.Any(User.IsInRole);

    private async Task<List<SelectListItem>> RecordsAsync(string sourceType)
    {
        return sourceType switch
        {
            "SalesOrder" => await Db.SalesOrders.OrderByDescending(x => x.Date).Take(500).Select(x => new SelectListItem(x.Number + " · " + (x.Customer == null ? "" : x.Customer.Name), x.Id.ToString())).ToListAsync(),
            "PurchaseOrder" => await Db.PurchaseOrders.OrderByDescending(x => x.Date).Take(500).Select(x => new SelectListItem(x.Number + " · " + (x.Vendor == null ? "" : x.Vendor.Name), x.Id.ToString())).ToListAsync(),
            "Invoice" => await Db.Invoices.OrderByDescending(x => x.Date).Take(500).Select(x => new SelectListItem((x.InvoiceNo ?? x.Number) + " · " + (x.Partner == null ? "" : x.Partner.Name), x.Id.ToString())).ToListAsync(),
            "CashVoucher" => await Db.CashVouchers.OrderByDescending(x => x.Date).Take(500).Select(x => new SelectListItem(x.Number + " · " + x.Description, x.Id.ToString())).ToListAsync(),
            "InventoryDoc" => await Db.InventoryDocs.OrderByDescending(x => x.Date).Take(500).Select(x => new SelectListItem(x.Number + " · " + x.Reason, x.Id.ToString())).ToListAsync(),
            "ProductionOrder" => await Db.ProductionOrders.OrderByDescending(x => x.Id).Take(500).Select(x => new SelectListItem(x.Number, x.Id.ToString())).ToListAsync(),
            "Partner" => await Db.Partners.OrderBy(x => x.Code).Take(500).Select(x => new SelectListItem(x.Code + " · " + x.Name, x.Id.ToString())).ToListAsync(),
            "Employee" => await Db.Employees.OrderBy(x => x.Code).Take(500).Select(x => new SelectListItem(x.Code + " · " + x.FullName, x.Id.ToString())).ToListAsync(),
            "LaborContract" => await Db.LaborContracts.Include(x => x.Employee).OrderByDescending(x => x.SignedDate).Take(500).Select(x => new SelectListItem(x.Number + " · " + (x.Employee == null ? "" : x.Employee.FullName), x.Id.ToString())).ToListAsync(),
            "Contract" => await Db.Contracts.OrderByDescending(x => x.SignDate).Take(500).Select(x => new SelectListItem(x.Number + " · " + x.Title, x.Id.ToString())).ToListAsync(),
            "FixedAsset" => await Db.FixedAssets.OrderBy(x => x.Code).Take(500).Select(x => new SelectListItem(x.Code + " · " + x.Name, x.Id.ToString())).ToListAsync(),
            "MaintenanceOrder" => await Db.MaintenanceOrders.OrderByDescending(x => x.CreatedAt).Take(500).Select(x => new SelectListItem(x.Number + " · " + x.Title, x.Id.ToString())).ToListAsync(),
            _ => new List<SelectListItem>()
        };
    }

    private static IReadOnlyList<(string Token, string Description)> FieldCatalog(string sourceType)
    {
        var baseFields = new List<(string Token, string Description)> { ("{{CurrentDate}}", "Ngày tạo bản Word"), ("{{CurrentUser}}", "Người tạo bản Word") };
        var mainType = sourceType switch
        {
            "SalesOrder" => typeof(SalesOrder), "PurchaseOrder" => typeof(PurchaseOrder), "Invoice" => typeof(Invoice),
            "CashVoucher" => typeof(CashVoucher), "InventoryDoc" => typeof(InventoryDoc), "ProductionOrder" => typeof(ProductionOrder),
            "Partner" => typeof(Partner), "Employee" => typeof(Employee), "LaborContract" => typeof(LaborContract),
            "Contract" => typeof(Contract), "FixedAsset" => typeof(FixedAsset), "MaintenanceOrder" => typeof(MaintenanceOrder), _ => null
        };
        if (mainType != null) AddCatalogFields(baseFields, mainType, "", "");
        var related = sourceType switch
        {
            "SalesOrder" or "PurchaseOrder" or "Invoice" or "Contract" => new[] { (typeof(Partner), "Partner.", "Đối tác") },
            "CashVoucher" => new[] { (typeof(Partner), "Partner.", "Đối tác"), (typeof(CashAccount), "CashAccount.", "Quỹ / tài khoản") },
            "InventoryDoc" => new[] { (typeof(Partner), "Partner.", "Đối tác"), (typeof(Warehouse), "Warehouse.", "Kho") },
            "ProductionOrder" => new[] { (typeof(Item), "Item.", "Sản phẩm") },
            "LaborContract" => new[] { (typeof(Employee), "Employee.", "Nhân viên") },
            "MaintenanceOrder" => new[] { (typeof(Equipment), "Equipment.", "Thiết bị") },
            "Employee" => new[] { (typeof(Employee), "Employee.", "Nhân viên") },
            _ => Array.Empty<(Type, string, string)>()
        };
        foreach (var group in related) AddCatalogFields(baseFields, group.Item1, group.Item2, group.Item3 + " · ");
        baseFields.Add(("{{TotalInWords}}", "Tổng tiền bằng chữ"));
        if (sourceType == "CashVoucher") baseFields.Add(("{{AmountInWords}}", "Số tiền bằng chữ"));
        baseFields.Add(("{{Lines}}", "Dòng hàng; dùng bảng lặp {{#Lines}} ... {{/Lines}} và các trường dòng bên dưới"));
        baseFields.AddRange(new[] { ("{{ItemCode}}", "Mã hàng trong dòng"), ("{{ItemName}}", "Tên hàng trong dòng"), ("{{Unit}}", "Đơn vị tính"), ("{{Quantity}}", "Số lượng dòng"), ("{{UnitPrice}}", "Đơn giá dòng"), ("{{LineAmount}}", "Thành tiền dòng"), ("{{VatRate}}", "Thuế suất dòng") });
        return baseFields.GroupBy(x => x.Token, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
    }

    private static void AddCatalogFields(List<(string Token, string Description)> fields, Type type, string prefix, string label)
    {
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var propertyType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (!property.CanRead || property.Name == "Id" || property.Name.EndsWith("Id", StringComparison.Ordinal) || property.Name is "CreatedById" or "BranchId" ||
                propertyType.IsClass && propertyType != typeof(string) || typeof(System.Collections.IEnumerable).IsAssignableFrom(propertyType) && propertyType != typeof(string)) continue;
            var display = property.GetCustomAttribute<System.ComponentModel.DataAnnotations.DisplayAttribute>()?.GetName() ?? property.Name;
            fields.Add(("{{" + prefix + property.Name + "}}", label + display));
        }
    }

    private async Task<(Dictionary<string, string> Values, List<IReadOnlyDictionary<string, string>> Lines, string Number)?> DocumentDataAsync(string type, int id)
    {
        object? document = null; object? partner = null; object? employee = null; object? item = null; object? warehouse = null; object? equipment = null; object? cashAccount = null; IEnumerable<object> rawLines = Array.Empty<object>();
        switch (type)
        {
            case "SalesOrder":
                var so = await Db.SalesOrders.Include(x => x.Customer).Include(x => x.Lines).ThenInclude(x => x.Item).FirstOrDefaultAsync(x => x.Id == id); if (so == null) return null; document = so; partner = so.Customer; rawLines = so.Lines.Cast<object>(); break;
            case "PurchaseOrder":
                var po = await Db.PurchaseOrders.Include(x => x.Vendor).Include(x => x.Lines).ThenInclude(x => x.Item).FirstOrDefaultAsync(x => x.Id == id); if (po == null) return null; document = po; partner = po.Vendor; rawLines = po.Lines.Cast<object>(); break;
            case "Invoice":
                var invoice = await Db.Invoices.Include(x => x.Partner).Include(x => x.Lines).ThenInclude(x => x.Item).FirstOrDefaultAsync(x => x.Id == id); if (invoice == null) return null; document = invoice; partner = invoice.Partner; rawLines = invoice.Lines.Cast<object>(); break;
            case "CashVoucher":
                var cash = await Db.CashVouchers.Include(x => x.Partner).Include(x => x.CashAccount).FirstOrDefaultAsync(x => x.Id == id); if (cash == null) return null; document = cash; partner = cash.Partner; cashAccount = cash.CashAccount; break;
            case "InventoryDoc":
                var inv = await Db.InventoryDocs.Include(x => x.Partner).Include(x => x.Warehouse).Include(x => x.Lines).ThenInclude(x => x.Item).FirstOrDefaultAsync(x => x.Id == id); if (inv == null) return null; document = inv; partner = inv.Partner; warehouse = inv.Warehouse; rawLines = inv.Lines.Cast<object>(); break;
            case "ProductionOrder":
                var order = await Db.ProductionOrders.Include(x => x.Item).Include(x => x.Lines).ThenInclude(x => x.Item).FirstOrDefaultAsync(x => x.Id == id); if (order == null) return null; document = order; item = order.Item; rawLines = order.Lines.Cast<object>(); break;
            case "Partner": document = await Db.Partners.FirstOrDefaultAsync(x => x.Id == id); if (document == null) return null; partner = document; break;
            case "Employee": document = await Db.Employees.FirstOrDefaultAsync(x => x.Id == id); if (document == null) return null; employee = document; break;
            case "LaborContract":
                var labor = await Db.LaborContracts.Include(x => x.Employee).FirstOrDefaultAsync(x => x.Id == id); if (labor == null) return null; document = labor; employee = labor.Employee; break;
            case "Contract":
                var contract = await Db.Contracts.Include(x => x.Partner).FirstOrDefaultAsync(x => x.Id == id); if (contract == null) return null; document = contract; partner = contract.Partner; break;
            case "FixedAsset": document = await Db.FixedAssets.FirstOrDefaultAsync(x => x.Id == id); if (document == null) return null; break;
            case "MaintenanceOrder":
                var maintenance = await Db.MaintenanceOrders.Include(x => x.Equipment).FirstOrDefaultAsync(x => x.Id == id); if (maintenance == null) return null; document = maintenance; equipment = maintenance.Equipment; break;
            default: return null;
        }
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        AddProperties(values, document, ""); AddProperties(values, document, "Document.");
        AddProperties(values, partner, "Partner."); AddProperties(values, employee, "Employee."); AddProperties(values, item, "Item."); AddProperties(values, warehouse, "Warehouse."); AddProperties(values, equipment, "Equipment."); AddProperties(values, cashAccount, "CashAccount.");
        if (document is CashVoucher voucher) values["AmountInWords"] = VietnameseNumber.ToWords(voucher.Amount);
        if (values.TryGetValue("Total", out var totalText) && decimal.TryParse(totalText, NumberStyles.Number, CultureInfo.GetCultureInfo("vi-VN"), out var total)) values["TotalInWords"] = VietnameseNumber.ToWords(total);
        values["CurrentDate"] = DateTime.Today.ToString("dd/MM/yyyy"); values["CurrentUser"] = User.Identity?.Name ?? "";
        var lines = rawLines.Select(ToLine).ToList();
        values["LineCount"] = lines.Count.ToString(CultureInfo.InvariantCulture);
        return (values, lines, ReadProperty(document, "Number")?.ToString() ?? ReadProperty(document, "Code")?.ToString() ?? id.ToString(CultureInfo.InvariantCulture));
    }

    private static IReadOnlyDictionary<string, string> ToLine(object line)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        AddProperties(map, ReadProperty(line, "Item"), "Item.");
        map["ItemCode"] = ReadProperty(ReadProperty(line, "Item"), "Code")?.ToString() ?? "";
        map["ItemName"] = ReadProperty(ReadProperty(line, "Item"), "Name")?.ToString() ?? "";
        map["Unit"] = ReadProperty(ReadProperty(line, "Item"), "Unit")?.ToString() ?? "";
        foreach (var key in new[] { "Quantity", "UnitPrice", "VatRate", "Note", "Amount", "LineTotal" })
        {
            var value = ReadProperty(line, key);
            if (value != null) map[key == "Amount" || key == "LineTotal" ? "LineAmount" : key] = Format(value);
        }
        if (!map.ContainsKey("UnitPrice") && ReadProperty(line, "UnitCost") is { } unitCost) map["UnitPrice"] = Format(unitCost);
        return map;
    }

    private static object? ReadProperty(object? obj, string name) => obj?.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)?.GetValue(obj);
    private static void AddProperties(IDictionary<string, string> target, object? obj, string prefix)
    {
        if (obj == null) return;
        foreach (var property in obj.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || property.Name is "CreatedBy" or "ApprovedBy" or "Owner" or "Branch" or "Employee" or "Partner" or "Lines") continue;
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (type.IsClass && type != typeof(string) || typeof(System.Collections.IEnumerable).IsAssignableFrom(type) && type != typeof(string)) continue;
            object? value; try { value = property.GetValue(obj); } catch { continue; }
            if (value != null) target[prefix + property.Name] = Format(value);
        }
    }
    private static string Format(object value) => value switch
    {
        DateTime d => d.ToString("dd/MM/yyyy", CultureInfo.GetCultureInfo("vi-VN")),
        decimal d => d.ToString("N2", CultureInfo.GetCultureInfo("vi-VN")),
        bool b => b ? "Có" : "Không",
        _ when value.GetType().IsEnum => value.GetType().GetField(value.ToString() ?? "")?.GetCustomAttribute<System.ComponentModel.DataAnnotations.DisplayAttribute>()?.GetName() ?? value.ToString() ?? "",
        _ => Convert.ToString(value, CultureInfo.GetCultureInfo("vi-VN")) ?? ""
    };
    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var safe = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().Trim('.', '_');
        return string.IsNullOrWhiteSpace(safe) ? "TaiLieu" : safe[..Math.Min(safe.Length, 140)];
    }
    public sealed record WordTemplateListItem(int Id, string Name, string SourceType, string OriginalFileName, bool IsActive, DateTime CreatedAt)
    { public string SourceLabel => Sources.FirstOrDefault(x => x.Key == SourceType).Label ?? SourceType; }
}
