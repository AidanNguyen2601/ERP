using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Chi phí nhân viên: bản kê và hoàn ứng, quản lý duyệt, kế toán thanh toán và cấn trừ tạm ứng, báo cáo theo bộ phận</summary>
[Authorize]
public class ExpensesController : ErpControllerBase
{
    private readonly ExpenseService _svc;
    public ExpensesController(ErpDbContext db, ExpenseService svc) : base(db) { _svc = svc; }
    private bool CanApprove => User.InAny(AppRoles.Approvers);
    private bool CanPay => User.InAny(AppRoles.Accounting);

    public async Task<IActionResult> Index(ClaimStatus? status, int? employeeId)
    {
        var q = Db.ExpenseClaims.AsNoTracking().Include(c => c.Employee).AsQueryable();
        if (status != null) q = q.Where(c => c.Status == status);
        if (employeeId != null) q = q.Where(c => c.EmployeeId == employeeId);
        ViewBag.Status = status; ViewBag.EmployeeId = employeeId; ViewBag.CanApprove = CanApprove; ViewBag.CanPay = CanPay;
        ViewBag.Employees = await Db.Employees.Where(e => e.IsActive).OrderBy(e => e.Code).Select(e => new { e.Id, e.Code, e.FullName }).ToListAsync();
        return View(await q.OrderByDescending(c => c.Date).ThenByDescending(c => c.Id).Take(300).ToListAsync());
    }

    private async Task FillAsync()
    {
        ViewBag.Employees = await Db.Employees.Where(e => e.IsActive).OrderBy(e => e.Code).Select(e => new { e.Id, e.Code, e.FullName, e.Department }).ToListAsync();
        ViewBag.Accounts = await Db.Accounts.Where(a => a.Type == AccountType.Expense && a.IsPostable).OrderBy(a => a.Code).Select(a => new { a.Code, a.Name }).ToListAsync();
    }

    public async Task<IActionResult> Edit(int? id)
    {
        await FillAsync();
        if (id == null) return View(new ExpenseClaim { Employee = null });
        var c = await Db.ExpenseClaims.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id); if (c == null) return NotFound();
        if (c.Status is not (ClaimStatus.Draft or ClaimStatus.Rejected)) { Error("Chỉ sửa được bản kê nháp hoặc bị từ chối."); return RedirectToAction(nameof(Details), new { id }); }
        return View(c);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(ExpenseClaim m, string[] desc, string[] account, string[] dept, string[] receipt, decimal[] amount, bool submit = false)
    {
        var lines = new List<ExpenseClaimLine>();
        for (var i = 0; i < desc.Length && i < amount.Length; i++)
            if (amount[i] != 0 || !string.IsNullOrWhiteSpace(desc[i]))
                lines.Add(new ExpenseClaimLine { Date = m.Date, Description = desc[i] ?? "", AccountCode = i < account.Length ? account[i] : "6428", Department = i < dept.Length ? dept[i] : null, ReceiptNo = i < receipt.Length ? receipt[i] : null, Amount = amount[i] });
        var c = await _svc.SaveDraftAsync(m, lines);
        if (submit) { await _svc.SubmitAsync(c.Id); Success($"Đã gửi duyệt bản kê {c.Number}."); } else Success($"Đã lưu bản kê {c.Number}.");
        return RedirectToAction(nameof(Details), new { id = c.Id });
    }

    public async Task<IActionResult> Details(int id)
    {
        var c = await Db.ExpenseClaims.Include(x => x.Lines).Include(x => x.Employee).FirstOrDefaultAsync(x => x.Id == id); if (c == null) return NotFound();
        ViewBag.CanApprove = CanApprove; ViewBag.CanPay = CanPay; ViewBag.Outstanding = await _svc.OutstandingAsync(c.EmployeeId);
        ViewBag.CashAccounts = await CashAccountsAsync();
        return View(c);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Submit(int id) { await _svc.SubmitAsync(id); Success("Đã gửi duyệt."); return RedirectToAction(nameof(Details), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(int id) { if (!CanApprove) return Denied(); await _svc.ApproveAsync(id); Success("Đã duyệt bản kê."); return RedirectToAction(nameof(Details), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(int id, string? reason) { if (!CanApprove) return Denied(); await _svc.RejectAsync(id, reason); Success("Đã từ chối bản kê."); return RedirectToAction(nameof(Details), new { id }); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Pay(int id, int cashAccountId, DateTime? date)
    {
        if (!CanPay) return Denied();
        var c = await _svc.PayAsync(id, cashAccountId, date ?? DateTime.Today);
        Success($"Đã thanh toán {c.Number}: cấn trừ tạm ứng {c.AdvanceOffset.ToMoney()}, chi thêm {c.NetPay.ToMoney()}."); return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id) { await _svc.CancelAsync(id); Success("Đã hủy bản kê."); return RedirectToAction(nameof(Index)); }

    public async Task<IActionResult> Advances()
    {
        ViewBag.CanPay = CanPay; ViewBag.Open = await _svc.OpenAdvancesAsync();
        ViewBag.Employees = await Db.Employees.Where(e => e.IsActive).OrderBy(e => e.Code).Select(e => new { e.Id, e.Code, e.FullName }).ToListAsync();
        ViewBag.CashAccounts = await CashAccountsAsync();
        return View(await Db.ExpenseAdvances.AsNoTracking().Include(a => a.Employee).OrderByDescending(a => a.Date).ThenByDescending(a => a.Id).Take(200).ToListAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Advance(int employeeId, DateTime? date, decimal amount, string? purpose, int cashAccountId)
    {
        if (!CanPay) return Denied();
        var a = await _svc.AdvanceAsync(employeeId, date ?? DateTime.Today, amount, purpose, cashAccountId);
        Success($"Đã chi tạm ứng {a.Number}."); return RedirectToAction(nameof(Advances));
    }

    public async Task<IActionResult> Report(DateTime? from, DateTime? to)
    {
        var f = (from ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)).Date; var t = (to ?? DateTime.Today).Date;
        ViewBag.From = f; ViewBag.To = t;
        return View(await _svc.CostByDepartmentAsync(f, t));
    }
}
