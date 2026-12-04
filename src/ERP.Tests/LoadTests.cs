using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using Xunit;
using Xunit.Abstractions;

namespace ERP.Tests;

/// <summary>
/// Thử tải (chỉ chạy khi đặt biến môi trường ERP_LOAD_ROWS, VD 200000 = số dòng bút toán): nạp khối lượng lớn vào cơ sở dữ liệu thử,
/// rồi đo thời gian các báo cáo tổng hợp và trang danh sách. Ngưỡng tối đa mỗi trang đặt bằng ERP_LOAD_MAX_MS (mặc định 15000).
/// Chạy:  ERP_LOAD_ROWS=200000 dotnet test --filter "FullyQualifiedName~LoadTests"
/// Dữ liệu nạp được ghi thật vào cơ sở dữ liệu thử của lần chạy này (bị xóa khi kết thúc), nên không chạy chung với bộ kiểm thử khác.
/// </summary>
[Collection("erp")]
public class LoadTests
{
    private readonly ErpFixture _f; private readonly ITestOutputHelper _out;
    public LoadTests(ErpFixture f, ITestOutputHelper o) { _f = f; _out = o; }

    [Fact]
    public async Task Reports_StayResponsive_UnderLargeVolume()
    {
        var rowsEnv = Environment.GetEnvironmentVariable("ERP_LOAD_ROWS");
        if (!_f.Enabled || !int.TryParse(rowsEnv, out var lines) || lines <= 0) return;
        var maxMs = int.TryParse(Environment.GetEnvironmentVariable("ERP_LOAD_MAX_MS"), out var m) ? m : 15000;
        var admin = await _f.LoginAsync("admin");

        // ---- Nạp dữ liệu: mỗi bút toán 2 dòng (Nợ 131 theo khách hàng / Có 5111), rải trong 3 năm
        var sw = Stopwatch.StartNew();
        using (var scope = _f.Factory!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>();
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            var ar = await db.Accounts.FirstAsync(a => a.Code == "131"); var rev = await db.Accounts.FirstAsync(a => a.Code == "5111");
            var custs = await db.Partners.Where(p => p.IsCustomer).Select(p => p.Id).ToListAsync();
            if (custs.Count == 0) throw new InvalidOperationException("Không có khách hàng mẫu.");
            var start = DateTime.Today.AddYears(-3); var rnd = new Random(7); var n = lines / 2;
            for (var b = 0; b < n; b += 2000)
            {
                for (var i = b; i < Math.Min(n, b + 2000); i++)
                {
                    var amt = rnd.Next(1, 500) * 10_000m; var date = start.AddDays(rnd.Next(0, 3 * 365 - 1)); var cust = custs[rnd.Next(custs.Count)];
                    var j = new JournalEntry { Number = $"LT{i:D8}", Date = date, Description = "Tải thử", Source = JournalSource.Manual, Status = DocStatus.Posted, PostedAt = date };
                    j.Lines.Add(new JournalLine { AccountId = ar.Id, Debit = amt, PartnerId = cust }); j.Lines.Add(new JournalLine { AccountId = rev.Id, Credit = amt });
                    db.JournalEntries.Add(j);
                }
                await db.SaveChangesAsync(); db.ChangeTracker.Clear();
            }
        }
        _out.WriteLine($"Nạp {lines:N0} dòng bút toán: {sw.Elapsed.TotalSeconds:F1} giây");

        // ---- Đo các trang
        var f = DateTime.Today.AddYears(-1).ToString("yyyy-MM-dd"); var t = DateTime.Today.ToString("yyyy-MM-dd");
        var pages = new[]
        {
            $"/Reports/TrialBalance?from={f}&to={t}", $"/Reports/Ledger?account=131&from={f}&to={t}", "/Journals", "/Journals?page=50",
            "/Reports/TrialBalance?export=true", "/Receivables/Summary", "/Debts?kind=ar", "/Dashboard", "/Reports/FinancialStatements", "/Reports/BalanceSheet", "/Reports/IncomeStatement", "/StandardReports/GeneralJournal"
        };
        var slow = new List<string>();
        foreach (var p in pages)
        {
            var s = Stopwatch.StartNew(); var r = await admin.GetAsync(p); var ms = s.ElapsedMilliseconds;
            _out.WriteLine($"{(int)r.StatusCode} {ms,7} ms  {p}");
            if ((int)r.StatusCode >= 500) slow.Add($"{p} → HTTP {(int)r.StatusCode}");
            else if (ms > maxMs) slow.Add($"{p} mất {ms} ms (> {maxMs})");
        }
        Assert.True(!slow.Any(), "Trang chậm hoặc lỗi dưới tải: " + string.Join("; ", slow));
    }
}
