using Microsoft.AspNetCore.Mvc;
using ERP.Web.Controllers;

namespace ERP.Web.ViewComponents;

/// <summary>Nút “Bút toán dự kiến” trên trang chi tiết chứng từ: mở cửa sổ xem trước bút toán sẽ sinh ra khi ghi sổ (hoặc bút toán thực tế nếu đã ghi sổ)</summary>
public class PostingPreviewViewComponent : ViewComponent
{
    public IViewComponentResult Invoke(string type, int id) =>
        PostingController.CanPreview(HttpContext.User, type) ? View(new PostingPreviewVm(type, id)) : Content("");
    public sealed record PostingPreviewVm(string Type, int Id);
}
