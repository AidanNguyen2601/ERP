using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using ERP.Web.Services.Reporting;

namespace ERP.Web.Controllers;

/// <summary>Nạp số dư đầu kỳ (số dư tài khoản + công nợ, tồn kho): xem trước và đối chiếu rồi mới ghi</summary>
[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Accountant)]
public class OpeningBalanceController : ErpControllerBase
{
    private readonly OpeningBalanceService _svc;
    public OpeningBalanceController(ErpDbContext db, OpeningBalanceService svc) : base(db) => _svc = svc;

    public class Pending { public string Kind { get; set; } = ""; public DateTime Date { get; set; } public string Account { get; set; } = ""; public List<Dictionary<string, string>> Rows { get; set; } = new(); }

    public IActionResult Index() => View();

    public IActionResult Template(string kind)
    {
        var gl = kind == OpeningBalanceService.GlKind;
        var cols = (gl ? OpeningBalanceService.GlColumns : OpeningBalanceService.StockColumns).Select(c => new ReportExport.Col(c, FieldKind.Text)).ToList();
        var note = gl ? "Mỗi dòng: một tài khoản chi tiết; tài khoản công nợ (131, 331…) ghi thêm Mã đối tượng. Chỉ nhập Dư Nợ hoặc Dư Có. Tổng Nợ phải bằng tổng Có."
                      : "Mỗi dòng: một mặt hàng trong một kho. Đơn giá là giá vốn đầu kỳ.";
        return File(ReportExport.Xlsx(gl ? "So du tai khoan" : "Ton kho", gl ? "MẪU SỐ DƯ ĐẦU KỲ TÀI KHOẢN" : "MẪU TỒN KHO ĐẦU KỲ", new[] { note, "Giữ nguyên dòng tiêu đề cột, nhập dữ liệu từ dòng ngay dưới." }, cols, Array.Empty<object?[]>(), null),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"Mau_so_du_dau_ky_{kind}.xlsx");
    }

    private static string TempPath(string token) => Path.Combine(Path.GetTempPath(), "erp-opening-" + new string(token.Where(char.IsLetterOrDigit).ToArray()) + ".json");

    private static List<Dictionary<string, string>> ReadRows(IFormFile file, string[] columns)
    {
        using var s = file.OpenReadStream();
        var rows = TabularReader.Read(s, file.FileName);
        var keys = columns.Select(TabularReader.Key).ToHashSet();
        if (rows.Count > 0 && !rows[0].Keys.Any(keys.Contains))
        {
            using var s2 = file.OpenReadStream();
            using var ms = new MemoryStream(); s2.CopyTo(ms); ms.Position = 0;
            var all = TabularReader.Read(ms, file.FileName);
            var idx = all.FindIndex(r => r.Values.Count(v => keys.Contains(TabularReader.Key(v))) >= 2);
            if (idx >= 0)
            {
                var map = all[idx].ToDictionary(x => x.Key, x => TabularReader.Key(x.Value));
                rows = all.Skip(idx + 1).Select(r => r.Where(x => map.ContainsKey(x.Key) && map[x.Key].Length > 0).GroupBy(x => map[x.Key]).ToDictionary(g => g.Key, g => g.First().Value)).ToList();
            }
        }
        return rows;
    }

    [HttpPost, ValidateAntiForgeryToken, RequestSizeLimit(20_000_000)]
    public async Task<IActionResult> Preview(string kind, DateTime? date, string? account, IFormFile? file)
    {
        if (kind is not (OpeningBalanceService.GlKind or OpeningBalanceService.StockKind)) return NotFound();
        if (file == null || file.Length == 0) { Error("Chọn file Excel (.xlsx) hoặc CSV."); return RedirectToAction(nameof(Index)); }
        if (date == null) { Error("Chọn ngày chốt số dư đầu kỳ."); return RedirectToAction(nameof(Index)); }
        List<Dictionary<string, string>> rows;
        try { rows = ReadRows(file, kind == OpeningBalanceService.GlKind ? OpeningBalanceService.GlColumns : OpeningBalanceService.StockColumns); }
        catch (Exception ex) { Error("Không đọc được file: " + ex.Message); return RedirectToAction(nameof(Index)); }
        if (rows.Count > 20000) { Error("Tối đa 20.000 dòng mỗi lần nạp."); return RedirectToAction(nameof(Index)); }
        account = string.IsNullOrWhiteSpace(account) ? (kind == OpeningBalanceService.StockKind ? "4111" : null) : account.Trim();
        var chk = kind == OpeningBalanceService.GlKind ? await _svc.CheckGlAsync(rows, date.Value, account) : await _svc.CheckStockAsync(rows, date.Value, account!);
        var token = Guid.NewGuid().ToString("N");
        await System.IO.File.WriteAllTextAsync(TempPath(token), System.Text.Json.JsonSerializer.Serialize(new Pending { Kind = kind, Date = date.Value, Account = account ?? "", Rows = rows }));
        ViewBag.Kind = kind; ViewBag.Token = token; ViewBag.Date = date.Value; ViewBag.Account = account; ViewBag.FileName = file.FileName;
        return View(chk);
    }

    [HttpPost, ValidateAntiForgeryToken, NoTransaction]
    public async Task<IActionResult> Commit(string token)
    {
        var path = TempPath(token ?? "");
        if (!System.IO.File.Exists(path)) { Error("Phiên nạp đã hết hạn – tải file lên lại."); return RedirectToAction(nameof(Index)); }
        var p = System.Text.Json.JsonSerializer.Deserialize<Pending>(await System.IO.File.ReadAllTextAsync(path))!;
        await using var tx = await Db.Database.BeginTransactionAsync();
        try
        {
            string msg;
            if (p.Kind == OpeningBalanceService.GlKind)
            {
                var j = await _svc.PostGlAsync(p.Rows, p.Date, p.Account);
                msg = $"Đã ghi bút toán số dư đầu kỳ {j.Number} ({j.Lines.Count} dòng).";
                await Db.LogAsync("Nạp số dư đầu kỳ", "OpeningBalance", "Số dư tài khoản", j.Id, j.Number);
            }
            else
            {
                var n = await _svc.PostStockAsync(p.Rows, p.Date, p.Account);
                msg = $"Đã ghi {n} phiếu nhập tồn đầu kỳ ({p.Rows.Count} dòng).";
                await Db.LogAsync("Nạp tồn kho đầu kỳ", "OpeningBalance", "Tồn kho", p.Date.ToString("yyyyMMdd"), null, null);
            }
            await tx.CommitAsync();
            System.IO.File.Delete(path);
            Success(msg);
        }
        catch (BusinessException ex) { await tx.RollbackAsync(); Error(ex.Message); }
        return RedirectToAction(nameof(Index));
    }
}
