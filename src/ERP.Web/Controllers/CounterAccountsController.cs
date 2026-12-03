using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Tách đối ứng: xem tài khoản đối ứng đã tách của từng dòng bút toán và tách lại theo kỳ</summary>
[Authorize(Roles = AppRoles.FinanceView)]
public class CounterAccountsController : ErpControllerBase
{
    public CounterAccountsController(ErpDbContext db) : base(db) { }

    public record Row(JournalEntry Entry, int Lines, int Counters, bool Split);

    public async Task<IActionResult> Index(DateTime? from, DateTime? to, string? status, string? q, int? entryId)
    {
        var t = (to ?? DateTime.Today).Date; var f = (from ?? new DateTime(t.Year, t.Month, 1)).Date;
        var query = Db.JournalEntries.AsNoTracking().Where(j => j.Status == DocStatus.Posted && j.Date >= f && j.Date <= t);
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(j => j.Number.Contains(q) || j.Description.Contains(q));
        var withCounters = Db.JournalLineCounters.Select(c => c.JournalEntryId);
        if (status == "unsplit") query = query.Where(j => !withCounters.Contains(j.Id));
        else if (status == "split") query = query.Where(j => withCounters.Contains(j.Id));
        var total = await query.CountAsync();
        var entries = await query.OrderByDescending(j => j.Date).ThenByDescending(j => j.Id).Take(200).ToListAsync();
        var ids = entries.Select(e => e.Id).ToList();
        var lineCounts = await Db.JournalLines.AsNoTracking().Where(l => ids.Contains(l.JournalEntryId)).GroupBy(l => l.JournalEntryId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
        var counterCounts = await Db.JournalLineCounters.AsNoTracking().Where(c => ids.Contains(c.JournalEntryId)).GroupBy(c => c.JournalEntryId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
        ViewBag.From = f; ViewBag.To = t; ViewBag.Status = status; ViewBag.Q = q; ViewBag.Total = total; ViewBag.EntryId = entryId;
        ViewBag.Unsplit = await Db.JournalEntries.AsNoTracking().CountAsync(j => j.Status == DocStatus.Posted && j.Date >= f && j.Date <= t && !withCounters.Contains(j.Id));
        ViewBag.CanSplit = User.CanAccounting();
        if (entryId != null)
        {
            var je = await Db.JournalEntries.AsNoTracking().Include(j => j.Lines).ThenInclude(l => l.Account).FirstOrDefaultAsync(j => j.Id == entryId);
            if (je != null)
            {
                var counters = await Db.JournalLineCounters.AsNoTracking().Where(c => c.JournalEntryId == je.Id).ToListAsync();
                ViewBag.Detail = je; ViewBag.DetailCounters = counters; ViewBag.Codes = await Db.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Code + " – " + a.Name);
            }
        }
        return View(entries.Select(e => new Row(e, lineCounts.GetValueOrDefault(e.Id), counterCounts.GetValueOrDefault(e.Id), counterCounts.ContainsKey(e.Id))).ToList());
    }

    /// <summary>Tách (hoặc tách lại) đối ứng cho các bút toán đã ghi sổ trong kỳ; onlyMissing = chỉ bút toán chưa tách</summary>
    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting), NoTransaction]
    public async Task<IActionResult> Split(DateTime from, DateTime to, bool onlyMissing = true)
    {
        var f = from.Date; var t = to.Date; var done = 0; var parts = 0; var last = 0;
        for (; ; )
        {
            var q = Db.JournalEntries.Where(j => j.Status == DocStatus.Posted && j.Date >= f && j.Date <= t && j.Id > last);
            if (onlyMissing) q = q.Where(j => !Db.JournalLineCounters.Any(c => c.JournalEntryId == j.Id));
            var ids = await q.OrderBy(j => j.Id).Select(j => j.Id).Take(200).ToListAsync();
            if (ids.Count == 0) break;
            last = ids[^1];
            if (!onlyMissing) await Db.JournalLineCounters.Where(c => ids.Contains(c.JournalEntryId)).ExecuteDeleteAsync();
            var lines = await Db.JournalLines.AsNoTracking().Where(l => ids.Contains(l.JournalEntryId)).Select(l => new { l.Id, l.JournalEntryId, l.AccountId, l.Debit, l.Credit }).ToListAsync();
            foreach (var g in lines.GroupBy(l => l.JournalEntryId))
            {
                var split = CounterSplit.Compute(g.Select(l => (l.Id, l.AccountId, l.Debit, l.Credit)));
                Db.JournalLineCounters.AddRange(split.Select(p => new JournalLineCounter { JournalEntryId = g.Key, JournalLineId = p.JournalLineId, AccountId = p.AccountId, CounterAccountId = p.CounterAccountId, Amount = p.Amount }));
                parts += split.Count; done++;
            }
            await Db.SaveChangesAsync(); Db.ChangeTracker.Clear();
        }
        await Db.LogAsync("Tách đối ứng", "JournalEntry", $"{f:dd/MM/yyyy}–{t:dd/MM/yyyy}", 0, $"{done} bút toán, {parts} dòng đối ứng");
        Success(done == 0 ? "Không có bút toán nào cần tách trong khoảng ngày này." : $"Đã tách đối ứng cho {done} bút toán ({parts} dòng đối ứng).");
        return RedirectToAction(nameof(Index), new { from = f, to = t });
    }
}
