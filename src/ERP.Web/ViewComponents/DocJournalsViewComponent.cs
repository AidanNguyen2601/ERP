using Microsoft.AspNetCore.Mvc;
using ERP.Web.Infrastructure;
using ERP.Web.Services;

namespace ERP.Web.ViewComponents;

/// <summary>Khối “Bút toán của giao dịch này” trên trang chi tiết chứng từ (chỉ khối tài chính xem được sổ kế toán)</summary>
public class DocJournalsViewComponent : ViewComponent
{
    private readonly JournalLookupService _lookup;
    public DocJournalsViewComponent(JournalLookupService lookup) => _lookup = lookup;
    public sealed record Vm(string Kind, int Id, List<DocJournalGroup> Groups);

    public async Task<IViewComponentResult> InvokeAsync(string kind, int id)
    {
        if (!HttpContext.User.SeesFinance()) return Content("");
        var (_, groups) = await _lookup.ForDocumentAsync(kind, id);
        return View(new Vm(kind, id, groups));
    }
}
