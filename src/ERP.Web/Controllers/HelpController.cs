using Microsoft.AspNetCore.Mvc;

namespace ERP.Web.Controllers;

/// <summary>Hướng dẫn sử dụng ERP dành cho người dùng đã đăng nhập.</summary>
public class HelpController : Controller
{
    public IActionResult Index() => View();
}
