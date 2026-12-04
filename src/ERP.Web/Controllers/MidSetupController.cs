using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Controllers;

/// <summary>Danh mục thiết lập bổ sung (quy tắc tự hạch toán sao kê ngân hàng, tham số dự báo nhu cầu…)</summary>
[Authorize(Roles = AppRoles.FinanceView)]
public class MidSetupController : CrudControllerBase
{
    public MidSetupController(ErpDbContext db) : base(db) { }
    protected override bool CanWriteCrud => User.InAny(AppRoles.Accounting);
    protected override string NavPartial => "_NoNav";
    protected override Dictionary<string, CrudDef> DefsMap => Defs;

    public static readonly Dictionary<string, CrudDef> Defs = new()
    {
        ["bank-rules"] = new() { Key = "bank-rules", Title = "Quy tắc tự hạch toán sao kê ngân hàng", Intro = "Dòng sao kê chưa khớp phiếu nào mà nội dung có từ khóa (ví dụ PHI, LAI TIEN GUI) sẽ được tự lập phiếu thu / chi với tài khoản đối ứng đã chọn khi bấm Tự khớp hoặc nhập sao kê. Quy tắc ưu tiên số nhỏ trước.", Entity = typeof(BankMatchRule),
            Fields = new CrudField[] { new("Name", "Tên quy tắc", "text", true), new("Keyword", "Từ khóa trong nội dung", "text", true), new("Direction", "Chiều", "enum:BankRuleDirection"), new("Purpose", "Mục đích phiếu", "enum:CashPurpose"), new("CounterAccountId", "Tài khoản đối ứng", "select:account"), new("Priority", "Thứ tự ưu tiên", "number"), new("IsActive", "Đang áp dụng", "bool") },
            ListCols = new[] { "Priority", "Name", "Keyword", "Direction", "Purpose", "IsActive" } },
    };

    protected override async Task<List<(string Value, string Text)>> LookupAsync(string kind) => kind switch
    {
        "account" => (await Db.Accounts.Where(a => a.IsActive).OrderBy(a => a.Code).Select(a => new { a.Id, a.Code, a.Name }).ToListAsync()).Select(a => (a.Id.ToString(), a.Code + " – " + a.Name)).ToList(),
        _ => new()
    };

    protected override Task<string?> ValidateAsync(string key, CrudDef def, object entity, int id)
    {
        if (key == "bank-rules" && entity is BankMatchRule r)
        {
            if (r.Keyword.Trim().Length < 2) return Task.FromResult<string?>("Từ khóa tối thiểu 2 ký tự.");
            if (r.Purpose is CashPurpose.CustomerReceipt or CashPurpose.VendorPayment) return Task.FromResult<string?>("Tự hạch toán chỉ hỗ trợ mục đích Thu / chi khác (không cần chọn khách hàng, nhà cung cấp).");
            if (r.CounterAccountId == null) return Task.FromResult<string?>("Chọn tài khoản đối ứng.");
        }
        return Task.FromResult<string?>(null);
    }
}
