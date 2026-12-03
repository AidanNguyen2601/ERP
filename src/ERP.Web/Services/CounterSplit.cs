using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Tách đối ứng: ghép từng dòng Nợ với các dòng Có của cùng bút toán (và ngược lại) theo số tiền</summary>
public static class CounterSplit
{
    public record Part(int JournalLineId, int AccountId, int CounterAccountId, decimal Amount);

    /// <summary>
    /// Ghép lần lượt theo số tiền giảm dần: bút toán 1 Nợ – n Có (hoặc n Nợ – 1 Có) tách chính xác từng dòng; n – m ghép nối tiếp nên tổng đối ứng của mỗi dòng
    /// luôn bằng đúng số tiền của dòng đó, không có sai số làm tròn. Các dòng cùng (dòng, TK đối ứng) được cộng gộp.
    /// </summary>
    public static List<Part> Compute(IEnumerable<(int LineId, int AccountId, decimal Debit, decimal Credit)> lines)
    {
        var all = lines.ToList();
        var deb = all.Where(l => l.Debit > 0).OrderByDescending(l => l.Debit).ThenBy(l => l.LineId).Select(l => (l.LineId, l.AccountId, Left: l.Debit)).ToList();
        var cre = all.Where(l => l.Credit > 0).OrderByDescending(l => l.Credit).ThenBy(l => l.LineId).Select(l => (l.LineId, l.AccountId, Left: l.Credit)).ToList();
        var map = new Dictionary<(int, int), Part>();
        void Add(int line, int acc, int counter, decimal amt)
        {
            if (map.TryGetValue((line, counter), out var p)) map[(line, counter)] = p with { Amount = p.Amount + amt };
            else map[(line, counter)] = new Part(line, acc, counter, amt);
        }
        int i = 0, j = 0;
        while (i < deb.Count && j < cre.Count)
        {
            var a = Math.Min(deb[i].Left, cre[j].Left);
            if (a > 0) { Add(deb[i].LineId, deb[i].AccountId, cre[j].AccountId, a); Add(cre[j].LineId, cre[j].AccountId, deb[i].AccountId, a); }
            deb[i] = deb[i] with { Left = deb[i].Left - a }; cre[j] = cre[j] with { Left = cre[j].Left - a };
            if (deb[i].Left <= 0) i++;
            if (cre[j].Left <= 0) j++;
        }
        return map.Values.OrderBy(p => p.JournalLineId).ThenBy(p => p.CounterAccountId).ToList();
    }
}

/// <summary>Bổ sung tài khoản đối ứng đã tách cho các bút toán đã ghi sổ trước khi có tính năng này (chạy khi khởi động, an toàn khi chạy lại)</summary>
public static class CounterBackfill
{
    public static async Task<int> RunAsync(ErpDbContext db, ILogger log)
    {
        var total = 0; var last = 0;
        try
        {
            for (; ; )
            {
                var ids = await db.JournalEntries.IgnoreQueryFilters().AsNoTracking().Where(j => j.Status == DocStatus.Posted && j.Id > last && !db.JournalLineCounters.Any(c => c.JournalEntryId == j.Id))
                    .OrderBy(j => j.Id).Select(j => j.Id).Take(300).ToListAsync();
                if (ids.Count == 0) break;
                last = ids[^1];
                var lines = await db.JournalLines.IgnoreQueryFilters().AsNoTracking().Where(l => ids.Contains(l.JournalEntryId)).Select(l => new { l.Id, l.JournalEntryId, l.AccountId, l.Debit, l.Credit }).ToListAsync();
                foreach (var g in lines.GroupBy(l => l.JournalEntryId))
                    db.JournalLineCounters.AddRange(CounterSplit.Compute(g.Select(l => (l.Id, l.AccountId, l.Debit, l.Credit)))
                        .Select(p => new JournalLineCounter { JournalEntryId = g.Key, JournalLineId = p.JournalLineId, AccountId = p.AccountId, CounterAccountId = p.CounterAccountId, Amount = p.Amount }));
                total += await db.SaveChangesAsync();
                db.ChangeTracker.Clear();
            }
            if (total > 0) log.LogInformation("Đã tách tài khoản đối ứng cho các bút toán cũ ({Rows} dòng đối ứng)", total);
        }
        catch (Exception ex) { log.LogWarning(ex, "Không bổ sung được tài khoản đối ứng cho bút toán cũ (ứng dụng vẫn chạy bình thường)"); db.ChangeTracker.Clear(); }
        return total;
    }
}
