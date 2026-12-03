using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Cấu hình tài khoản hạch toán cho từng loại giao dịch tự động: cấu hình chung, cấu hình theo điều kiện (chi nhánh / kho / đối tượng) và lịch sử thay đổi</summary>
[Authorize(Roles = AppRoles.FinanceView)]
public class PostingRulesController : ErpControllerBase
{
    private readonly AccountingService _acc;
    public PostingRulesController(ErpDbContext db, AccountingService acc) : base(db) => _acc = acc;

    public record RuleRow(PostingLineDef Def, Account? Default, Account Effective, PostingRule? Saved, List<Account> Options);
    public record TxRow(PostingTxDef Tx, List<(PostingLineDef Def, RuleRow? Rule)> Lines)
    {
        public int ChangedCount => Lines.Count(l => l.Rule != null && l.Rule.Default != null && l.Rule.Effective.Id != l.Rule.Default.Id);
    }

    public async Task<IActionResult> Index(string? module)
    {
        var accounts = await Db.Accounts.Where(a => a.IsPostable && a.IsActive).OrderBy(a => a.Code).ToListAsync();
        var byCode = await Db.Accounts.ToDictionaryAsync(a => a.Code);
        var saved = await Db.PostingRules.Include(r => r.Account).ToDictionaryAsync(r => r.Key);
        var rows = new List<TxRow>();
        foreach (var tx in PostingCatalog.Transactions.Where(t => string.IsNullOrEmpty(module) || t.Module == module))
        {
            var lines = new List<(PostingLineDef, RuleRow?)>();
            foreach (var l in tx.Lines)
            {
                if (!l.Configurable) { lines.Add((l, null)); continue; }
                lines.Add((l, new RuleRow(l, byCode.GetValueOrDefault(l.DefaultCode!), await _acc.RuleAccountAsync(l.Key!), saved.GetValueOrDefault(l.Key!),
                    accounts.Where(a => PostingCatalog.Allows(l, a.Code)).ToList())));
            }
            rows.Add(new TxRow(tx, lines));
        }
        ViewBag.Modules = PostingCatalog.Transactions.Select(t => t.Module).Distinct().ToList();
        ViewBag.Module = module;
        ViewBag.CanEdit = User.CanAccounting();
        // cấu hình theo điều kiện
        var conds = await Db.PostingRuleConditions.AsNoTracking().Include(c => c.Account).OrderBy(c => c.Scope).ThenBy(c => c.ScopeId).ToListAsync();
        ViewBag.Conditions = conds.GroupBy(c => c.Key).ToDictionary(g => g.Key, g => g.ToList());
        ViewBag.ScopeNames = await ScopeNamesAsync(conds);
        ViewBag.Branches = await Db.Branches.IgnoreQueryFilters().Where(b => b.IsActive).OrderBy(b => b.Code).Select(b => new ScopeOption(b.Id, b.Code + " – " + b.Name)).ToListAsync();
        ViewBag.Warehouses = await Db.Warehouses.IgnoreQueryFilters().Where(w => w.IsActive).OrderBy(w => w.Code).Select(w => new ScopeOption(w.Id, w.Code + " – " + w.Name)).ToListAsync();
        ViewBag.Departments = await Db.CatalogItems.AsNoTracking().Where(x => x.Type == CatalogType.Department && x.IsActive).OrderBy(x => x.SortOrder).ThenBy(x => x.Name).Select(x => new ScopeOption(x.Id, x.Name)).ToListAsync();
        ViewBag.Partners = await Db.Partners.IgnoreQueryFilters().Where(p => p.IsActive).OrderBy(p => p.Code).Take(600).Select(p => new ScopeOption(p.Id, p.Code + " – " + p.Name)).ToListAsync();
        ViewBag.AllAccounts = accounts;
        return View(rows);
    }

    public record ScopeOption(int Id, string Label);

    private async Task<Dictionary<(PostingScope, int), string>> ScopeNamesAsync(IEnumerable<PostingRuleCondition> conds)
    {
        var res = new Dictionary<(PostingScope, int), string>();
        foreach (var g in conds.GroupBy(c => c.Scope))
        {
            var ids = g.Select(c => c.ScopeId).Distinct().ToList();
            var names = g.Key switch
            {
                PostingScope.Branch => await Db.Branches.IgnoreQueryFilters().Where(b => ids.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Code + " – " + b.Name),
                PostingScope.Warehouse => await Db.Warehouses.IgnoreQueryFilters().Where(w => ids.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.Code + " – " + w.Name),
                PostingScope.Department => await Db.CatalogItems.Where(x => x.Type == CatalogType.Department && ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name),
                _ => await Db.Partners.IgnoreQueryFilters().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Code + " – " + p.Name)
            };
            foreach (var kv in names) res[(g.Key, kv.Key)] = kv.Value;
        }
        return res;
    }

    private void Log(string? tx, string key, string title, string scope, string? oldAcc, string? newAcc, string action) =>
        Db.PostingRuleHistories.Add(new PostingRuleHistory { TxCode = tx, Key = key, Title = title, ScopeText = scope, OldAccount = oldAcc, NewAccount = newAcc, Action = action, UserName = User.GetFullName() });

    /// <summary>Lưu cấu hình một giao dịch. accounts[key] = Id tài khoản; chọn lại tài khoản mặc định = xóa cấu hình riêng.</summary>
    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> Save(string tx, Dictionary<string, int?> accounts, string? module)
    {
        var def = PostingCatalog.Transactions.FirstOrDefault(t => t.Code == tx);
        if (def == null) return NotFound();
        var byId = await Db.Accounts.ToDictionaryAsync(a => a.Id);
        var byCode = byId.Values.ToDictionary(a => a.Code);
        var saved = await Db.PostingRules.ToDictionaryAsync(r => r.Key);
        var changes = new List<string>();
        foreach (var l in def.Lines.Where(x => x.Configurable))
        {
            var key = l.Key!;
            if (!accounts.TryGetValue(key, out var id) || id == null) continue;
            if (!byId.TryGetValue(id.Value, out var acc)) { Error("Tài khoản không tồn tại."); return Back(module); }
            if (!acc.IsPostable || !acc.IsActive) { Error($"{l.Title}: TK {acc.Code} là tài khoản tổng hợp hoặc ngưng sử dụng."); return Back(module); }
            if (!PostingCatalog.Allows(l, acc.Code)) { Error($"{l.Title}: chỉ được chọn TK đầu {string.Join(", ", l.Prefixes!)}."); return Back(module); }

            var isDefault = byCode.TryGetValue(l.DefaultCode!, out var d) && d.Id == acc.Id;
            saved.TryGetValue(key, out var rule);
            var oldCode = rule != null && byId.TryGetValue(rule.AccountId, out var oa) ? oa.Code : l.DefaultCode;
            if (isDefault)
            {
                if (rule != null) { Db.PostingRules.Remove(rule); changes.Add($"{l.Title} → {acc.Code} (mặc định)"); Log(tx, key, l.Title, "Chung", oldCode, acc.Code, "Về mặc định"); }
                continue;
            }
            if (rule == null) { rule = new PostingRule { Key = key }; Db.PostingRules.Add(rule); }
            else if (rule.AccountId == acc.Id) continue;
            rule.AccountId = acc.Id; rule.UpdatedBy = User.GetFullName(); rule.UpdatedAt = DateTime.Now;
            changes.Add($"{l.Title} → {acc.Code}");
            Log(tx, key, l.Title, "Chung", oldCode, acc.Code, "Đổi");
        }
        await Db.SaveChangesAsync();
        _acc.ResetRuleCache();
        if (changes.Any()) Success($"Đã lưu cấu hình \"{def.Title}\": {string.Join("; ", changes)}. Áp dụng cho chứng từ ghi sổ từ bây giờ.");
        else TempData["Warning"] = "Không có thay đổi.";
        return Back(module, tx);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> Reset(string tx, string? module)
    {
        var def = PostingCatalog.Transactions.FirstOrDefault(t => t.Code == tx);
        if (def == null) return NotFound();
        var keys = def.Lines.Where(l => l.Configurable).Select(l => l.Key!).ToList();
        var rules = await Db.PostingRules.Include(r => r.Account).Where(r => keys.Contains(r.Key)).ToListAsync();
        foreach (var r in rules) { var l = def.Lines.First(x => x.Key == r.Key); Log(tx, r.Key, l.Title, "Chung", r.Account?.Code, l.DefaultCode, "Về mặc định"); }
        Db.PostingRules.RemoveRange(rules);
        await Db.SaveChangesAsync();
        _acc.ResetRuleCache();
        Success($"Đã khôi phục tài khoản mặc định cho \"{def.Title}\".");
        return Back(module, tx);
    }

    // ---------------------------------------------------------------- cấu hình theo điều kiện
    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> AddCondition(string tx, string key, PostingScope scope, int scopeId, int accountId, string? module)
    {
        var def = PostingCatalog.Transactions.FirstOrDefault(t => t.Code == tx);
        var line = def?.Lines.FirstOrDefault(l => l.Key == key);
        if (def == null || line == null) return NotFound();
        var acc = await Db.Accounts.FindAsync(accountId);
        if (acc == null || !acc.IsPostable || !acc.IsActive) { Error("Chọn tài khoản chi tiết đang sử dụng."); return Back(module, tx); }
        if (!PostingCatalog.Allows(line, acc.Code)) { Error($"{line.Title}: chỉ được chọn TK đầu {string.Join(", ", line.Prefixes!)}."); return Back(module, tx); }
        string? scopeName = scope switch
        {
            PostingScope.Branch => (await Db.Branches.IgnoreQueryFilters().FirstOrDefaultAsync(b => b.Id == scopeId)) is { } b ? b.Code + " – " + b.Name : null,
            PostingScope.Warehouse => (await Db.Warehouses.IgnoreQueryFilters().FirstOrDefaultAsync(w => w.Id == scopeId)) is { } w ? w.Code + " – " + w.Name : null,
            PostingScope.Department => (await Db.CatalogItems.FirstOrDefaultAsync(x => x.Type == CatalogType.Department && x.Id == scopeId))?.Name,
            _ => (await Db.Partners.IgnoreQueryFilters().FirstOrDefaultAsync(p => p.Id == scopeId)) is { } p ? p.Code + " – " + p.Name : null
        };
        if (scopeName == null) { Error("Chọn chi nhánh / kho / đối tượng áp dụng."); return Back(module, tx); }
        var existing = await Db.PostingRuleConditions.Include(c => c.Account).FirstOrDefaultAsync(c => c.Key == key && c.Scope == scope && c.ScopeId == scopeId);
        var oldCode = existing?.Account?.Code;
        if (existing == null) Db.PostingRuleConditions.Add(existing = new PostingRuleCondition { Key = key, Scope = scope, ScopeId = scopeId });
        else if (existing.AccountId == accountId) { TempData["Warning"] = "Điều kiện này đã được cấu hình với tài khoản đó."; return Back(module, tx); }
        existing.AccountId = accountId; existing.UpdatedBy = User.GetFullName(); existing.UpdatedAt = DateTime.Now;
        Log(tx, key, line.Title, $"{scope.GetDisplayName()}: {scopeName}", oldCode, acc.Code, "Thêm điều kiện");
        await Db.SaveChangesAsync(); _acc.ResetRuleCache();
        Success($"Đã lưu điều kiện: {line.Title} → TK {acc.Code} khi {scope.GetDisplayName().ToLowerInvariant()} là {scopeName}.");
        return Back(module, tx);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Accounting)]
    public async Task<IActionResult> DeleteCondition(int id, string? module)
    {
        var c = await Db.PostingRuleConditions.Include(x => x.Account).FirstOrDefaultAsync(x => x.Id == id);
        if (c == null) return NotFound();
        var line = PostingCatalog.Find(c.Key); var tx = PostingCatalog.Transactions.FirstOrDefault(t => t.Lines.Any(l => l.Key == c.Key));
        var names = await ScopeNamesAsync(new[] { c });
        Log(tx?.Code, c.Key, line?.Title ?? c.Key, $"{c.Scope.GetDisplayName()}: {names.GetValueOrDefault((c.Scope, c.ScopeId)) ?? c.ScopeId.ToString()}", c.Account?.Code, line?.DefaultCode, "Xóa điều kiện");
        Db.PostingRuleConditions.Remove(c); await Db.SaveChangesAsync(); _acc.ResetRuleCache();
        Success("Đã xóa điều kiện.");
        return Back(module, tx?.Code);
    }

    // ---------------------------------------------------------------- lịch sử thay đổi
    public async Task<IActionResult> History(string? tx, DateTime? from, DateTime? to, int page = 1)
    {
        var q = Db.PostingRuleHistories.AsNoTracking().AsQueryable();
        if (!string.IsNullOrEmpty(tx)) q = q.Where(h => h.TxCode == tx);
        if (from != null) q = q.Where(h => h.At >= from.Value.Date);
        if (to != null) q = q.Where(h => h.At < to.Value.Date.AddDays(1));
        var total = await q.CountAsync();
        ViewBag.Total = total; ViewBag.Page = Math.Max(1, page); ViewBag.Tx = tx; ViewBag.From = from; ViewBag.To = to;
        ViewBag.Txs = PostingCatalog.Transactions.Select(t => (t.Code, t.Title)).ToList();
        var rows = await q.OrderByDescending(h => h.At).ThenByDescending(h => h.Id).Skip((Math.Max(1, page) - 1) * 50).Take(50).ToListAsync();
        return View(rows);
    }

    private IActionResult Back(string? module, string? tx = null) =>
        Redirect(Url.Action(nameof(Index), new { module }) + (tx != null ? "#tx-" + tx : ""));
}
