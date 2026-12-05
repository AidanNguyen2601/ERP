using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.ViewModels;

namespace ERP.Web.Services;

public record DeptCostRow(string Department, string AccountCode, decimal Amount, int Claims);

/// <summary>
/// Chi phí nhân viên: tạm ứng (Nợ 141 / Có tiền), bản kê chi phí kèm chứng từ → quản lý duyệt → kế toán thanh toán.
/// Khi thanh toán: Nợ chi phí (theo bộ phận) / Có 141 toàn bộ; phần vượt tạm ứng được chi thêm bằng tiền, phần tạm ứng còn dư vẫn mở.
/// </summary>
public class ExpenseService
{
    public const string AdvanceAccountCode = "141";
    private readonly ErpDbContext _db; private readonly AccountingService _acc; private readonly CashService _cash; private readonly CurrentUser _user; private readonly SettingsService _set;
    public ExpenseService(ErpDbContext db, AccountingService acc, CashService cash, CurrentUser user, SettingsService set) { _db = db; _acc = acc; _cash = cash; _user = user; _set = set; }

    private async Task<Account> AdvanceAccountAsync() => await _db.Accounts.FirstOrDefaultAsync(a => a.Code == AdvanceAccountCode) ?? throw new BusinessException("Chưa có tài khoản 141 – Tạm ứng.");

    public async Task<decimal> OutstandingAsync(int employeeId) =>
        await _db.ExpenseAdvances.Where(a => a.EmployeeId == employeeId && a.Status == ExpenseAdvanceStatus.Open).SumAsync(a => (decimal?)(a.Amount - a.Settled)) ?? 0;

    public async Task<ExpenseAdvance> AdvanceAsync(int employeeId, DateTime date, decimal amount, string? purpose, int cashAccountId)
    {
        var emp = await _db.Employees.FindAsync(employeeId) ?? throw new BusinessException("Không tìm thấy nhân viên.");
        if (amount <= 0) throw new BusinessException("Số tiền tạm ứng phải lớn hơn 0.");
        var acc141 = await AdvanceAccountAsync();
        var v = await _cash.CreateAsync(new CashVoucherForm
        {
            Type = CashVoucherType.Payment, Date = date, CashAccountId = cashAccountId, Purpose = CashPurpose.Other, CounterAccountId = acc141.Id,
            Amount = amount, Description = $"Tạm ứng chi phí – {emp.FullName}" + (string.IsNullOrWhiteSpace(purpose) ? "" : ": " + purpose.Trim()), PayerPayee = emp.FullName
        });
        var a = new ExpenseAdvance
        {
            EmployeeId = employeeId, Date = date.Date, Amount = Math.Round(amount, 0), Purpose = string.IsNullOrWhiteSpace(purpose) ? null : purpose.Trim(), CashVoucherId = v.Id,
            Number = await DocNumbers.NextAsync(_db.ExpenseAdvances.Select(x => x.Number), "TU", date)
        };
        _db.ExpenseAdvances.Add(a); await _db.SaveChangesAsync(); return a;
    }

    public static decimal TotalOf(IEnumerable<ExpenseClaimLine> lines) => lines.Sum(l => l.Amount);

    public async Task<ExpenseClaim> SaveDraftAsync(ExpenseClaim c, IList<ExpenseClaimLine> lines)
    {
        var emp = await _db.Employees.FindAsync(c.EmployeeId) ?? throw new BusinessException("Chọn nhân viên.");
        if (string.IsNullOrWhiteSpace(c.Title)) throw new BusinessException("Nhập nội dung bản kê.");
        lines = lines.Where(l => l.Amount > 0 || !string.IsNullOrWhiteSpace(l.Description)).ToList();
        if (lines.Count == 0) throw new BusinessException("Nhập ít nhất một khoản chi.");
        var codes = lines.Select(l => (l.AccountCode ?? "").Trim()).Distinct().ToList();
        var valid = await _db.Accounts.Where(a => codes.Contains(a.Code)).Select(a => a.Code).ToListAsync();
        foreach (var l in lines)
        {
            if (l.Amount <= 0) throw new BusinessException($"Khoản \"{l.Description}\" phải có số tiền lớn hơn 0.");
            if (string.IsNullOrWhiteSpace(l.Description)) throw new BusinessException("Mỗi khoản chi cần có diễn giải.");
            l.AccountCode = string.IsNullOrWhiteSpace(l.AccountCode) ? "6428" : l.AccountCode.Trim();
            if (!valid.Contains(l.AccountCode)) throw new BusinessException($"Tài khoản chi phí {l.AccountCode} không tồn tại.");
            l.Amount = Math.Round(l.Amount, 0);
            if (string.IsNullOrWhiteSpace(l.Department)) l.Department = emp.Department; l.Id = 0;
        }
        ExpenseClaim target;
        if (c.Id > 0)
        {
            target = await _db.ExpenseClaims.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == c.Id) ?? throw new BusinessException("Không tìm thấy bản kê.");
            if (target.Status is not (ClaimStatus.Draft or ClaimStatus.Rejected)) throw new BusinessException("Chỉ sửa được bản kê ở trạng thái nháp hoặc bị từ chối.");
            _db.ExpenseClaimLines.RemoveRange(target.Lines); target.Lines = new();
            target.EmployeeId = c.EmployeeId; target.Title = c.Title.Trim(); target.Date = c.Date.Date; target.Status = ClaimStatus.Draft; target.RejectReason = null;
        }
        else
        {
            target = new ExpenseClaim { EmployeeId = c.EmployeeId, Title = c.Title.Trim(), Date = c.Date.Date, CreatedById = _user.Id, Number = await DocNumbers.NextAsync(_db.ExpenseClaims.Select(x => x.Number), "CP", c.Date) };
            _db.ExpenseClaims.Add(target);
        }
        foreach (var l in lines) target.Lines.Add(l);
        target.Total = TotalOf(lines);
        await _db.SaveChangesAsync(); return target;
    }

    private async Task<ExpenseClaim> GetAsync(int id) => await _db.ExpenseClaims.Include(x => x.Lines).Include(x => x.Employee).FirstOrDefaultAsync(x => x.Id == id) ?? throw new BusinessException("Không tìm thấy bản kê.");

    public async Task SubmitAsync(int id)
    {
        var c = await GetAsync(id);
        if (c.Status is not (ClaimStatus.Draft or ClaimStatus.Rejected)) throw new BusinessException("Chỉ gửi duyệt được bản kê nháp.");
        if (c.Lines.Count == 0 || c.Total <= 0) throw new BusinessException("Bản kê chưa có khoản chi.");
        c.Status = ClaimStatus.Submitted; c.SubmittedAt = DateTime.Now; c.RejectReason = null; await _db.SaveChangesAsync();
    }

    public async Task ApproveAsync(int id)
    {
        var c = await GetAsync(id);
        if (c.Status != ClaimStatus.Submitted) throw new BusinessException("Bản kê không ở trạng thái chờ duyệt.");
        if (await _set.BoolAsync("Expense.SeparateApprover", false) && c.CreatedById != null && c.CreatedById == _user.Id) throw new BusinessException("Người lập bản kê không được tự duyệt (Cài đặt: Expense.SeparateApprover).");
        c.Status = ClaimStatus.Approved; c.ApprovedById = _user.Id; c.ApprovedByName = _user.Name; c.ApprovedAt = DateTime.Now; await _db.SaveChangesAsync();
    }

    public async Task RejectAsync(int id, string? reason)
    {
        var c = await GetAsync(id);
        if (c.Status != ClaimStatus.Submitted) throw new BusinessException("Bản kê không ở trạng thái chờ duyệt.");
        if (string.IsNullOrWhiteSpace(reason)) throw new BusinessException("Nhập lý do từ chối.");
        c.Status = ClaimStatus.Rejected; c.RejectReason = reason.Trim(); await _db.SaveChangesAsync();
    }

    public async Task CancelAsync(int id)
    {
        var c = await GetAsync(id);
        if (c.Status == ClaimStatus.Paid) throw new BusinessException("Bản kê đã thanh toán, không hủy được.");
        c.Status = ClaimStatus.Cancelled; await _db.SaveChangesAsync();
    }

    /// <summary>Thanh toán bản kê đã duyệt: cấn trừ tạm ứng cũ nhất trước, phần còn lại chi thêm từ quỹ</summary>
    public async Task<ExpenseClaim> PayAsync(int id, int cashAccountId, DateTime date)
    {
        var c = await GetAsync(id);
        if (c.Status != ClaimStatus.Approved) throw new BusinessException("Chỉ thanh toán bản kê đã được duyệt.");
        var acc141 = await AdvanceAccountAsync();
        var advances = await _db.ExpenseAdvances.Where(a => a.EmployeeId == c.EmployeeId && a.Status == ExpenseAdvanceStatus.Open).OrderBy(a => a.Date).ThenBy(a => a.Id).ToListAsync();
        var left = c.Total; decimal offset = 0;
        foreach (var a in advances)
        {
            if (left <= 0) break;
            var take = Math.Min(left, a.Remaining); a.Settled += take; left -= take; offset += take;
            if (a.Remaining <= 0) a.Status = ExpenseAdvanceStatus.Settled;
        }
        var net = c.Total - offset;
        if (net > 0)
        {
            var v = await _cash.CreateAsync(new CashVoucherForm
            {
                Type = CashVoucherType.Payment, Date = date, CashAccountId = cashAccountId, Purpose = CashPurpose.Other, CounterAccountId = acc141.Id,
                Amount = net, Description = $"Thanh toán chi phí {c.Number} – {c.Employee?.FullName}", PayerPayee = c.Employee?.FullName
            });
            c.CashVoucherId = v.Id;
        }
        await _acc.EnsurePeriodOpenAsync(date);
        var codes = c.Lines.Select(l => l.AccountCode).Distinct().ToList();
        var accs = await _db.Accounts.Where(a => codes.Contains(a.Code)).ToDictionaryAsync(a => a.Code);
        var jl = c.Lines.Select(l => new JLine(accs[l.AccountCode].Id, l.Amount, 0, null, $"{c.Number}: {l.Description}", l.Department)).ToList();
        jl.Add(new JLine(acc141.Id, 0, c.Total, null, $"Hoàn ứng / chi phí {c.Number}"));
        var je = await _acc.PostAsync(date, $"Chi phí nhân viên {c.Number}: {c.Title}", JournalSource.Expense, c.Number, c.Id, jl);
        c.JournalEntryId = je.Id; c.AdvanceOffset = offset; c.NetPay = net; c.Status = ClaimStatus.Paid; c.PaidAt = date.Date;
        await _db.SaveChangesAsync(); return c;
    }

    /// <summary>Chi phí theo bộ phận và tài khoản của các bản kê đã duyệt / đã thanh toán trong kỳ</summary>
    public async Task<List<DeptCostRow>> CostByDepartmentAsync(DateTime from, DateTime to)
    {
        var rows = await _db.ExpenseClaimLines.AsNoTracking().Where(l => l.Claim!.Date >= from && l.Claim.Date <= to && (l.Claim.Status == ClaimStatus.Approved || l.Claim.Status == ClaimStatus.Paid))
            .Select(l => new { l.Department, l.AccountCode, l.Amount, l.ClaimId }).ToListAsync();
        return rows.GroupBy(r => new { D = string.IsNullOrWhiteSpace(r.Department) ? "(chưa phân bộ phận)" : r.Department!, r.AccountCode })
            .Select(g => new DeptCostRow(g.Key.D, g.Key.AccountCode, g.Sum(x => x.Amount), g.Select(x => x.ClaimId).Distinct().Count())).OrderBy(x => x.Department).ThenBy(x => x.AccountCode).ToList();
    }

    /// <summary>Tạm ứng còn nợ theo nhân viên (nhân viên chưa hoàn ứng)</summary>
    public async Task<List<(Employee Emp, decimal Amount, DateTime Oldest)>> OpenAdvancesAsync()
    {
        var list = await _db.ExpenseAdvances.Include(a => a.Employee).Where(a => a.Status == ExpenseAdvanceStatus.Open).ToListAsync();
        return list.GroupBy(a => a.EmployeeId).Select(g => (g.First().Employee!, g.Sum(x => x.Remaining), g.Min(x => x.Date))).OrderByDescending(x => x.Item2).ToList();
    }
}
