using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Controllers;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.ViewComponents;

/// <summary>Nút "In / Xuất Word" trên trang chi tiết chứng từ: liệt kê mẫu Word của loại chứng từ (mẫu mặc định trước) để tạo Word / PDF ngay cho bản ghi đang xem.</summary>
public class WordPrintViewComponent : ViewComponent
{
    public sealed record Item(int Id, string Name, bool IsDefault);
    public sealed record Vm(string SourceType, int RecordId, List<Item> Templates, bool PdfAvailable, bool CanManage);

    private readonly ErpDbContext _db; private readonly IDocxPdfConverter _pdf;
    public WordPrintViewComponent(ErpDbContext db, IDocxPdfConverter pdf) { _db = db; _pdf = pdf; }

    public async Task<IViewComponentResult> InvokeAsync(string sourceType, int recordId)
    {
        var user = HttpContext.User;
        if (user.Identity?.IsAuthenticated != true || !DocTemplatesController.CanAccessSource(user, sourceType)) return Content("");
        var templates = await _db.WordDocumentTemplates.AsNoTracking().Where(t => t.IsActive && t.SourceType == sourceType)
            .OrderByDescending(t => t.IsDefault).ThenBy(t => t.Name).Select(t => new Item(t.Id, t.Name, t.IsDefault)).ToListAsync();
        var canManage = user.IsInRole(AppRoles.Admin) || user.IsInRole(AppRoles.Director) || user.IsInRole(AppRoles.Accountant);
        if (templates.Count == 0 && !canManage) return Content("");
        return View(new Vm(sourceType, recordId, templates, _pdf.IsAvailable, canManage));
    }
}
