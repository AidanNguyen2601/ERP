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
public sealed partial class DocTemplatesController : ErpControllerBase
{
    private readonly WordMergeService _merge;
    private readonly ILogger<DocTemplatesController> _logger;
    private static readonly string[] MergeRoles = { AppRoles.Admin, AppRoles.Director, AppRoles.Accountant };

    private readonly IDocxPdfConverter _pdf;
    private readonly MailService _mail;

    public DocTemplatesController(ErpDbContext db, WordMergeService merge, ILogger<DocTemplatesController> logger, IDocxPdfConverter pdf, MailService mail) : base(db)
    { _merge = merge; _logger = logger; _pdf = pdf; _mail = mail; }

    private sealed record MergeSource(string Key, string Label, Type EntityType);
    private static readonly MergeSource[] Sources =
    {
        new("SalesOrder", "Đơn bán hàng", typeof(SalesOrder)), new("SalesQuote", "Báo giá bán hàng", typeof(SalesQuote)),
        new("SalesCreditNote", "Phiếu giảm trừ / trả hàng bán", typeof(SalesCreditNote)), new("PurchaseOrder", "Đơn mua hàng", typeof(PurchaseOrder)),
        new("PurchaseRequisition", "Đề nghị mua hàng", typeof(PurchaseRequisition)), new("Rfq", "Yêu cầu báo giá nhà cung cấp", typeof(Rfq)),
        new("PurchaseReturn", "Phiếu trả hàng nhà cung cấp", typeof(PurchaseReturn)), new("Invoice", "Hóa đơn mua / bán", typeof(Invoice)),
        new("CashVoucher", "Phiếu thu / chi", typeof(CashVoucher)), new("BankStatement", "Sao kê ngân hàng", typeof(BankStatement)),
        new("DebtOffset", "Phiếu bù trừ công nợ", typeof(DebtOffset)), new("JournalEntry", "Chứng từ kế toán", typeof(JournalEntry)),
        new("InventoryDoc", "Phiếu nhập / xuất / chuyển kho", typeof(InventoryDoc)), new("Stocktake", "Phiếu kiểm kê kho", typeof(Stocktake)),
        new("ProductionOrder", "Lệnh sản xuất", typeof(ProductionOrder)),
        new("Bom", "Định mức sản xuất (BOM)", typeof(Bom)), new("OutsourceOrder", "Lệnh gia công ngoài", typeof(OutsourceOrder)),
        new("OutsourceReceipt", "Phiếu nhận gia công", typeof(OutsourceReceipt)), new("MpsPlan", "Kế hoạch sản xuất tổng thể", typeof(MpsPlan)),
        new("QcInspection", "Phiếu kiểm tra chất lượng", typeof(QcInspection)), new("QcNonconformance", "Phiếu không phù hợp (NCR)", typeof(QcNonconformance)),
        new("QcPlan", "Kế hoạch kiểm tra chất lượng", typeof(QcPlan)), new("MaintenanceOrder", "Lệnh bảo trì / sửa chữa", typeof(MaintenanceOrder)),
        new("MaintenancePlan", "Kế hoạch bảo trì", typeof(MaintenancePlan)), new("Equipment", "Hồ sơ thiết bị", typeof(Equipment)),
        new("FixedAsset", "Hồ sơ tài sản cố định", typeof(FixedAsset)), new("AssetTransfer", "Biên bản điều chuyển tài sản", typeof(AssetTransfer)),
        new("Partner", "Hồ sơ khách hàng / nhà cung cấp", typeof(Partner)), new("Employee", "Hồ sơ nhân viên", typeof(Employee)),
        new("LaborContract", "Hợp đồng lao động", typeof(LaborContract)), new("LeaveRequest", "Đơn xin nghỉ phép", typeof(LeaveRequest)),
        new("Attendance", "Bảng chấm công", typeof(Attendance)), new("PayrollRun", "Bảng lương", typeof(PayrollRun)),
        new("JobOpening", "Vị trí tuyển dụng", typeof(JobOpening)), new("Candidate", "Hồ sơ ứng viên", typeof(Candidate)),
        new("Appraisal", "Đánh giá nhân viên", typeof(Appraisal)), new("TrainingCourse", "Khóa đào tạo", typeof(TrainingCourse)),
        new("Contract", "Hợp đồng thương mại", typeof(Contract)), new("Lead", "Hồ sơ khách hàng tiềm năng", typeof(Lead)),
        new("Opportunity", "Hồ sơ cơ hội kinh doanh", typeof(Opportunity)), new("CrmActivity", "Nhật ký chăm sóc khách hàng", typeof(CrmActivity)),
        new("Campaign", "Chiến dịch bán hàng", typeof(Campaign)), new("ServiceTicket", "Phiếu yêu cầu dịch vụ", typeof(ServiceTicket)),
        new("ControlledDoc", "Tài liệu kiểm soát", typeof(ControlledDoc)), new("Sop", "Quy trình thao tác chuẩn (SOP)", typeof(Sop)),
        new("EbrApproval", "Hồ sơ lô điện tử (eBR)", typeof(EbrApproval)), new("TaxPortalInvoice", "Dữ liệu hóa đơn từ cổng thuế", typeof(TaxPortalInvoice)),
        new("VatDeclaration", "Tờ khai thuế GTGT", typeof(VatDeclaration)), new("CitDeclaration", "Tờ khai thuế TNDN", typeof(CitDeclaration)),
        new("LandedCost", "Chi phí mua hàng / giá nhập", typeof(LandedCost)), new("SupplierEvaluation", "Đánh giá nhà cung cấp", typeof(SupplierEvaluation)),
        new("EquipmentDocument", "Hồ sơ giấy tờ thiết bị", typeof(EquipmentDocument)), new("DepreciationRun", "Đợt tính khấu hao", typeof(DepreciationRun)),
        new("ScaleTicket", "Phiếu cân hàng", typeof(ScaleTicket)), new("StockLot", "Hồ sơ lô hàng", typeof(StockLot)), new("Pallet", "Hồ sơ pallet", typeof(Pallet)),
        new("Company", "Hồ sơ công ty", typeof(Company)), new("Branch", "Hồ sơ chi nhánh", typeof(Branch))
    };

    public async Task<IActionResult> Index(string? sourceType, int? recordId)
    {
        var allowedSources = Sources.Where(s => CanAccessSource(s.Key)).Select(s => s.Key).ToArray();
        ViewBag.Templates = await Db.WordDocumentTemplates.AsNoTracking().Where(t => allowedSources.Contains(t.SourceType)).OrderByDescending(t => t.CreatedAt)
            .Select(t => new WordTemplateListItem(t.Id, t.Name, t.SourceType, t.OriginalFileName, t.IsActive, t.CreatedAt, t.IsDefault, t.Version)).ToListAsync();
        var sources = Sources.Where(s => CanAccessSource(s.Key)).ToList();
        ViewBag.Sources = new SelectList(sources.Select(s => new { s.Key, s.Label }), "Key", "Label", sourceType);
        ViewBag.PreviewSourceType = sourceType;
        ViewBag.PreviewRecords = new List<SelectListItem>();
        ViewBag.PreviewFields = new List<MergeFieldPreview>();
        ViewBag.PreviewCollections = new List<MergeCollectionPreview>();
        if (!string.IsNullOrWhiteSpace(sourceType) && allowedSources.Contains(sourceType))
        {
            var source = Sources.First(s => s.Key == sourceType);
            var records = await RecordsAsync(sourceType);
            var selectedId = recordId ?? (int.TryParse(records.FirstOrDefault()?.Value, out var firstId) ? firstId : (int?)null);
            ViewBag.PreviewRecords = new SelectList(records, "Value", "Text", selectedId);
            if (selectedId is int selectedRecordId)
            {
                ViewBag.PreviewRecordId = selectedRecordId;
                var data = await DocumentDataAsync(sourceType, selectedRecordId);
                if (data != null)
                {
                    ViewBag.PreviewFields = FieldCatalog(sourceType, await CustomFieldsAsync(sourceType)).Select(field => new MergeFieldPreview(
                        field.Token, field.Description,
                        field.Token.StartsWith("{{QR:") || field.Token.StartsWith("{{Image:") ? "(ảnh được chèn khi tạo tài liệu)" : data.Value.Values.GetValueOrDefault(field.Token.Trim('{', '}')) ?? "",
                        field.Token.StartsWith("{{#", StringComparison.Ordinal) || field.Token.StartsWith("{{/", StringComparison.Ordinal))).ToList();
                    ViewBag.PreviewCollections = data.Value.Collections.Select(pair => new MergeCollectionPreview(pair.Key, pair.Value)).ToList();
                }
            }
            ViewBag.PreviewSourceLabel = source.Label;
        }
        ViewBag.CanManage = CanManage;
        return View();
    }

    public sealed record MergeFieldPreview(string Token, string Description, string Value, bool IsCollectionMarker);
    public sealed record MergeCollectionPreview(string Name, IReadOnlyList<IReadOnlyDictionary<string, string>> Rows);

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Upload(string name, string sourceType, IFormFile? file)
    {
        if (!CanManage) return Forbid();
        if (!CanAccessSource(sourceType)) { TempData["Error"] = "Bạn không có quyền sử dụng loại hồ sơ hoặc chứng từ này."; return RedirectToAction(nameof(Index)); }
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
            TempData["Success"] = "Đã lưu mẫu Word. Hãy mở mục Trường dữ liệu trong trang tạo tài liệu để chèn merge field vào biểu mẫu." + await UnknownNoteAsync(sourceType, content);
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
        if (template != null && !CanAccessSource(template.SourceType)) return Forbid();
        return template == null ? NotFound() : File(template.Content,
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document", SafeName(template.OriginalFileName));
    }

    public async Task<IActionResult> Edit(int id)
    {
        if (!CanManage) return Forbid();
        var template = await Db.WordDocumentTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id && t.IsActive);
        if (template == null) return NotFound();
        if (!CanAccessSource(template.SourceType)) return Forbid();
        ViewBag.SourceLabel = Sources.FirstOrDefault(s => s.Key == template.SourceType)?.Label ?? template.SourceType;
        ViewBag.Analysis = await AnalyzeAsync(template.SourceType, template.Content);
        ViewBag.Versions = await Db.WordTemplateVersions.AsNoTracking().Where(v => v.TemplateId == id).OrderByDescending(v => v.Version).ThenByDescending(v => v.Id).Select(v => new VersionRow(v.Id, v.Version, v.FileName, v.Note, v.CreatedAt, v.Content.Length)).ToListAsync();
        return View(template);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Replace(int id, IFormFile? file)
    {
        if (!CanManage) return Forbid();
        var template = await Db.WordDocumentTemplates.FirstOrDefaultAsync(t => t.Id == id && t.IsActive);
        if (template == null) return NotFound();
        if (!CanAccessSource(template.SourceType)) return Forbid();
        if (file == null || file.Length == 0 || file.Length > WordMergeService.MaxUploadBytes || !WordMergeService.IsDocx(file.FileName))
        {
            TempData["Error"] = "Chọn tệp DOCX đã chỉnh sửa, dung lượng tối đa 10 MB.";
            return RedirectToAction(nameof(Edit), new { id });
        }

        try
        {
            await using var ms = new MemoryStream();
            await file.CopyToAsync(ms);
            var content = ms.ToArray();
            WordMergeService.Validate(content);
            var previousFileName = template.OriginalFileName;
            Db.WordTemplateVersions.Add(new WordTemplateVersion { TemplateId = template.Id, Version = Math.Max(1, template.Version), FileName = template.OriginalFileName, Content = template.Content, CreatedById = Me, Note = "Trước khi thay bằng " + Path.GetFileName(file.FileName) });
            template.Content = content;
            template.OriginalFileName = Path.GetFileName(file.FileName);
            template.Version = Math.Max(1, template.Version) + 1; template.UpdatedAt = DateTime.Now;
            await Db.SaveChangesAsync();
            await Db.LogAsync("Cập nhật mẫu Word", nameof(WordDocumentTemplate), template.Name, template.Id, $"{previousFileName} → {template.OriginalFileName}");
            TempData["Success"] = $"Đã thay nội dung mẫu (phiên bản {template.Version}). Các lần tạo Word tiếp theo sẽ dùng tệp DOCX mới." + await UnknownNoteAsync(template.SourceType, content);
            return RedirectToAction(nameof(Index));
        }
        catch (InvalidDataException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction(nameof(Edit), new { id });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Không cập nhật được mẫu Word {TemplateId}", id);
            TempData["Error"] = "Không thể đọc hoặc lưu tệp DOCX này.";
            return RedirectToAction(nameof(Edit), new { id });
        }
    }

    public async Task<IActionResult> Generate(int templateId)
    {
        var template = await Db.WordDocumentTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == templateId && t.IsActive);
        if (template == null) return NotFound();
        if (!CanAccessSource(template.SourceType)) return Forbid();
        ViewBag.Template = template;
        ViewBag.SourceLabel = Sources.FirstOrDefault(s => s.Key == template.SourceType)?.Label ?? template.SourceType;
        ViewBag.Fields = FieldCatalog(template.SourceType, await CustomFieldsAsync(template.SourceType));
        ViewBag.PdfAvailable = _pdf.IsAvailable;
        ViewBag.Records = await RecordsAsync(template.SourceType);
        return View();
    }

    private bool CanManage => MergeRoles.Any(User.IsInRole);

    private bool CanAccessSource(string sourceType) => CanAccessSource(User, sourceType);

    /// <summary>Quyền dùng mẫu Word theo loại hồ sơ / chứng từ (dùng chung cho controller và nút In / Xuất Word trên các trang chi tiết).</summary>
    public static bool CanAccessSource(System.Security.Claims.ClaimsPrincipal User, string sourceType)
    {
        if (User.InAny(AppRoles.FinanceView)) return true;
        bool Has(params string[] roles) => roles.Any(User.IsInRole);
        return sourceType switch
        {
            "SalesOrder" or "SalesQuote" or "SalesCreditNote" or "Lead" or "Opportunity" or "CrmActivity" or "Campaign" or "ServiceTicket" => Has(AppRoles.Sales),
            "Partner" => Has(AppRoles.Sales, AppRoles.Purchasing, AppRoles.Warehouse, AppRoles.Production),
            "PurchaseOrder" or "PurchaseRequisition" or "Rfq" or "PurchaseReturn" or "LandedCost" or "SupplierEvaluation" => Has(AppRoles.Purchasing),
            "InventoryDoc" or "Stocktake" or "StockLot" or "Pallet" or "ScaleTicket" => Has(AppRoles.Warehouse, AppRoles.Purchasing, AppRoles.Production),
            "ProductionOrder" or "Bom" or "OutsourceOrder" or "OutsourceReceipt" or "MpsPlan" or "EbrApproval" => Has(AppRoles.Production),
            "QcInspection" or "QcNonconformance" or "QcPlan" or "ControlledDoc" or "Sop" => Has(AppRoles.Quality, AppRoles.Production, AppRoles.Warehouse),
            "MaintenanceOrder" or "MaintenancePlan" or "Equipment" or "EquipmentDocument" => Has(AppRoles.Maintenance, AppRoles.Production),
            "Company" or "Branch" => User.IsInRole(AppRoles.Admin),
            _ => false
        };
    }

    private async Task<List<SelectListItem>> RecordsAsync(string sourceType)
    {
        var source = Sources.FirstOrDefault(x => x.Key == sourceType);
        if (source == null) return new List<SelectListItem>();
        var records = await LoadRecordsAsync(source.EntityType);
        return records.Select(record => new SelectListItem(RecordLabel(record),
            ReadProperty(record, "Id")?.ToString() ?? "")).ToList();
    }

    private async Task<List<object>> LoadRecordsAsync(Type entityType)
    {
        var method = GetType().GetMethod(nameof(LoadRecordsTypedAsync), BindingFlags.NonPublic | BindingFlags.Instance)!.MakeGenericMethod(entityType);
        var task = (Task)method.Invoke(this, null)!;
        await task;
        return ((System.Collections.IEnumerable)task.GetType().GetProperty("Result")!.GetValue(task)!).Cast<object>().ToList();
    }

    private async Task<List<TEntity>> LoadRecordsTypedAsync<TEntity>() where TEntity : class =>
        await Db.Set<TEntity>().AsNoTracking().OrderByDescending(entity => EF.Property<int>(entity, "Id")).Take(500).ToListAsync();

    private static string RecordLabel(object record)
    {
        var label = new[] { "Number", "InvoiceNo", "Code", "FullName", "Name", "Title", "DocumentNo", "Reference" }
            .Select(name => ReadProperty(record, name)).FirstOrDefault(value => value != null && !string.IsNullOrWhiteSpace(value.ToString()));
        var date = new[] { "Date", "SignedDate", "StartDate", "CreatedAt", "Period", "Month" }
            .Select(name => ReadProperty(record, name)).FirstOrDefault(value => value != null);
        var text = label == null ? record.GetType().Name : Format(label);
        return date == null ? text : $"{text} · {Format(date)}";
    }

    private static IReadOnlyList<(string Token, string Description)> FieldCatalog(string sourceType, IEnumerable<WordMergeField>? custom = null)
    {
        var baseFields = new List<(string Token, string Description)> { ("{{CurrentDate}}", "Ngày tạo bản Word"), ("{{CurrentUser}}", "Người tạo bản Word"), ("{{QR:Number}}", "Mã QR chứa nội dung của một trường (đổi Number thành trường khác) hoặc văn bản tự do; thêm |w=90 để chỉnh rộng"), ("{{Image:Logo}}", "Ảnh trong Thư viện ảnh (logo, chữ ký, con dấu): thay Logo bằng tên ảnh; thêm |w=120 để chỉnh rộng") };
        var source = Sources.FirstOrDefault(x => x.Key == sourceType);
        if (source == null) return baseFields;
        AddCatalogFields(baseFields, source.EntityType, "", "");
        AddCatalogFields(baseFields, source.EntityType, "Document.", "Chứng từ · ");
        foreach (var property in source.EntityType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var relatedType = NavigationType(property.PropertyType);
            if (relatedType == null || relatedType == typeof(AppUser)) continue;
            if (typeof(System.Collections.IEnumerable).IsAssignableFrom(property.PropertyType) && property.PropertyType != typeof(string))
            {
                if (!IsLineCollection(property.Name)) continue;
                AddCatalogFields(baseFields, relatedType, "", "Dòng · ");
                foreach (var lineProperty in relatedType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    var lineRelatedType = NavigationType(lineProperty.PropertyType);
                    if (lineRelatedType != null && lineRelatedType != typeof(AppUser)) AddCatalogFields(baseFields, lineRelatedType, lineProperty.Name + ".", lineProperty.Name + " · ");
                }
                continue;
            }
            var prefix = property.Name + ".";
            AddCatalogFields(baseFields, relatedType, prefix, property.Name + " · ");
            if (property.Name is "Customer" or "Vendor" or "Counterparty") AddCatalogFields(baseFields, relatedType, "Partner.", "Đối tác · ");
            if (property.Name == "Employee") AddCatalogFields(baseFields, relatedType, "Employee.", "Nhân viên · ");
            if (property.Name == "Equipment") AddCatalogFields(baseFields, relatedType, "Equipment.", "Thiết bị · ");
            if (property.Name == "Item") AddCatalogFields(baseFields, relatedType, "Item.", "Mặt hàng · ");
        }
        baseFields.Add(("{{TotalInWords}}", "Tổng tiền bằng chữ"));
        if (sourceType == "CashVoucher") baseFields.Add(("{{AmountInWords}}", "Số tiền bằng chữ"));
        baseFields.Add(("{{LineCount}}", "Số dòng chi tiết"));
        var collectionProperties = source.EntityType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => IsLineCollection(p.Name) && NavigationType(p.PropertyType) != null).ToList();
        foreach (var collection in collectionProperties)
        {
            baseFields.Add(("{{#" + collection.Name + "}}", $"Bắt đầu dòng lặp của {collection.Name}"));
            baseFields.Add(("{{/" + collection.Name + "}}", $"Kết thúc dòng lặp của {collection.Name}"));
        }
        if (collectionProperties.Count > 0)
            baseFields.AddRange(new[] { ("{{ItemCode}}", "Mã hàng trong dòng"), ("{{ItemName}}", "Tên hàng trong dòng"), ("{{Unit}}", "Đơn vị tính"), ("{{Quantity}}", "Số lượng dòng"), ("{{UnitPrice}}", "Đơn giá dòng"), ("{{LineAmount}}", "Thành tiền dòng"), ("{{VatRate}}", "Thuế suất dòng") });
        foreach (var c in (custom ?? Enumerable.Empty<WordMergeField>()).Where(c => c.IsActive).OrderBy(c => c.SortOrder))
            baseFields.Insert(2, ("{{" + c.Name + "}}", "Tùy chỉnh · " + c.Label + (c.Collection.Length > 0 ? " (từng dòng " + c.Collection + ")" : "")));
        return baseFields.GroupBy(x => x.Token, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
    }

    private static Type? NavigationType(Type type)
    {
        if (type == typeof(string)) return null;
        if (typeof(System.Collections.IEnumerable).IsAssignableFrom(type) && type.IsGenericType) type = type.GetGenericArguments().FirstOrDefault() ?? type;
        return type.IsClass && type.Namespace == typeof(Partner).Namespace ? type : null;
    }

    private static bool IsLineCollection(string name) => new[] { "Line", "Part", "Task", "Step", "Milestone", "Output", "Operation", "Material", "Action", "Item", "Document", "Version" }
        .Any(part => name.Contains(part, StringComparison.OrdinalIgnoreCase));

    private static void AddCatalogFields(List<(string Token, string Description)> fields, Type type, string prefix, string label)
    {
        if (type == typeof(AppUser)) return;
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var propertyType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (!property.CanRead || property.Name == "Id" || property.Name.EndsWith("Id", StringComparison.Ordinal) || property.Name is "CreatedById" or "BranchId" ||
                propertyType.IsClass && propertyType != typeof(string) || typeof(System.Collections.IEnumerable).IsAssignableFrom(propertyType) && propertyType != typeof(string)) continue;
            var display = property.GetCustomAttribute<System.ComponentModel.DataAnnotations.DisplayAttribute>()?.GetName() ?? property.Name;
            fields.Add(("{{" + prefix + property.Name + "}}", label + display));
        }
    }

    private async Task<(Dictionary<string, string> Values, Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>> Collections, string Number)?> DocumentDataAsync(string type, int id)
    {
        var source = Sources.FirstOrDefault(x => x.Key == type);
        if (source == null) return null;
        var document = await FindRecordAsync(source.EntityType, id);
        if (document == null) return null;
        var entityEntry = Db.Entry(document);
        foreach (var navigation in entityEntry.Navigations.ToList())
        {
            if (SkipNavigation(navigation.Metadata.Name) || navigation.Metadata.TargetEntityType.ClrType == typeof(AppUser)) continue;
            if (!navigation.Metadata.IsCollection || IsLineCollection(navigation.Metadata.Name)) await navigation.LoadAsync();
        }
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        AddProperties(values, document, ""); AddProperties(values, document, "Document.");
        if (source.EntityType == typeof(Partner)) AddProperties(values, document, "Partner.");
        if (source.EntityType == typeof(Employee)) AddProperties(values, document, "Employee.");
        var collections = new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>(StringComparer.OrdinalIgnoreCase);
        foreach (var navigation in entityEntry.Navigations.Where(n => n.Metadata.IsCollection && IsLineCollection(n.Metadata.Name)))
        {
            if (navigation.CurrentValue is not System.Collections.IEnumerable children) continue;
            var rows = new List<IReadOnlyDictionary<string, string>>();
            foreach (var child in children.Cast<object>()) rows.Add(await LineDataAsync(child));
            collections[navigation.Metadata.Name] = rows;
        }
        foreach (var navigation in entityEntry.References)
        {
            if (SkipNavigation(navigation.Metadata.Name) || navigation.Metadata.TargetEntityType.ClrType == typeof(AppUser) || navigation.CurrentValue == null) continue;
            var related = navigation.CurrentValue;
            var prefix = navigation.Metadata.Name + ".";
            AddProperties(values, related, prefix);
            if (navigation.Metadata.Name is "Customer" or "Vendor" or "Counterparty") AddProperties(values, related, "Partner.");
        }
        if (values.TryGetValue("Amount", out var amountText) && decimal.TryParse(amountText, NumberStyles.Number, CultureInfo.GetCultureInfo("vi-VN"), out var amount)) values["AmountInWords"] = VietnameseNumber.ToWords(amount);
        var totalText = new[] { "Total", "TotalAmount", "TotalGross" }.Select(key => values.GetValueOrDefault(key)).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        if (decimal.TryParse(totalText, NumberStyles.Number, CultureInfo.GetCultureInfo("vi-VN"), out var total)) values["TotalInWords"] = VietnameseNumber.ToWords(total);
        values["CurrentDate"] = DateTime.Today.ToString("dd/MM/yyyy"); values["CurrentUser"] = User.Identity?.Name ?? "";
        values["LineCount"] = collections.Values.Sum(rows => rows.Count).ToString(CultureInfo.InvariantCulture);
        collections = MergeFieldEngine.Apply(await CustomFieldsAsync(type), values, collections);
        return (values, collections, ReadProperty(document, "Number")?.ToString() ?? ReadProperty(document, "Code")?.ToString() ?? id.ToString(CultureInfo.InvariantCulture));
    }

    private async Task<IReadOnlyDictionary<string, string>> LineDataAsync(object line)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var entry = Db.Entry(line);
        AddProperties(map, line, "");
        foreach (var navigation in entry.References)
        {
            if (SkipNavigation(navigation.Metadata.Name) || navigation.Metadata.TargetEntityType.ClrType == typeof(AppUser) || navigation.Metadata.TargetEntityType.ClrType == line.GetType()) continue;
            await navigation.LoadAsync();
            var related = navigation.CurrentValue;
            if (related == null) continue;
            AddProperties(map, related, navigation.Metadata.Name + ".");
            if (navigation.Metadata.Name is "Item" or "Product")
            {
                map["ItemCode"] = ReadProperty(related, "Code")?.ToString() ?? "";
                map["ItemName"] = ReadProperty(related, "Name")?.ToString() ?? "";
                map["Unit"] = ReadProperty(related, "Unit")?.ToString() ?? "";
            }
        }
        if (!map.ContainsKey("ItemName")) map["ItemName"] = ReadProperty(line, "Description")?.ToString() ?? ReadProperty(line, "Name")?.ToString() ?? "";
        if (!map.ContainsKey("UnitPrice") && ReadProperty(line, "UnitCost") is { } unitCost) map["UnitPrice"] = Format(unitCost);
        foreach (var amountName in new[] { "Amount", "LineTotal", "Total" })
            if (ReadProperty(line, amountName) is { } amount) { map["LineAmount"] = Format(amount); break; }
        return map;
    }

    private static bool SkipNavigation(string name) => name is "CreatedBy" or "ApprovedBy" or "Owner" or "Branch" or "Requester" or "User" or "EmployeeUser";

    private async Task<object?> FindRecordAsync(Type entityType, int id)
    {
        var method = GetType().GetMethod(nameof(FindRecordTypedAsync), BindingFlags.NonPublic | BindingFlags.Instance)!.MakeGenericMethod(entityType);
        var task = (Task)method.Invoke(this, new object[] { id })!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task);
    }

    private async Task<object?> FindRecordTypedAsync<TEntity>(int id) where TEntity : class =>
        await Db.Set<TEntity>().FirstOrDefaultAsync(entity => EF.Property<int>(entity, "Id") == id);

    private static object? ReadProperty(object? obj, string name) => obj?.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)?.GetValue(obj);
    private static void AddProperties(IDictionary<string, string> target, object? obj, string prefix)
    {
        if (obj == null) return;
        foreach (var property in obj.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || property.Name is "PasswordHash" or "Secret" or "ApiKey" or "CreatedBy" or "ApprovedBy" or "Owner" or "Branch" or "Requester" or "User" ||
                property.Name == "Id" || property.Name.EndsWith("Id", StringComparison.Ordinal)) continue;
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
    public sealed record WordTemplateListItem(int Id, string Name, string SourceType, string OriginalFileName, bool IsActive, DateTime CreatedAt, bool IsDefault = false, int Version = 1)
    { public string SourceLabel => Sources.FirstOrDefault(x => x.Key == SourceType)?.Label ?? SourceType; }
}
