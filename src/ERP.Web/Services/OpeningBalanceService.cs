using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record OpenRow(int Line, Dictionary<string, string> Values, List<string> Errors, List<string> Warnings);

/// <summary>Kết quả kiểm tra một file số dư đầu kỳ: lỗi từng dòng, lỗi tổng thể, các con số đối chiếu</summary>
public class OpenCheck
{
    public List<OpenRow> Rows { get; set; } = new();
    public List<string> Problems { get; set; } = new();
    public List<(string Label, decimal Value)> Totals { get; set; } = new();
    public List<(string Account, decimal Ledger, decimal Stock)> Recon { get; set; } = new();
    public bool Ok => !Problems.Any() && Rows.Count > 0 && Rows.All(r => !r.Errors.Any());
}

/// <summary>
/// Nạp số dư đầu kỳ khi bắt đầu dùng hệ thống: số dư tài khoản (kèm đối tượng công nợ) và tồn kho (số lượng, đơn giá).
/// Luôn kiểm tra trước (chạy thử, không ghi), chặn nạp trùng, bắt buộc cân Nợ = Có, đối chiếu tồn kho với sổ cái.
/// </summary>
public class OpeningBalanceService
{
    public const string GlKind = "gl", StockKind = "stock";
    public const string GlRef = "SDDK-NAP", StockReason = "Tồn kho đầu kỳ (nạp từ file)";
    public static readonly string[] GlColumns = { "Số hiệu TK", "Dư Nợ", "Dư Có", "Mã đối tượng", "Diễn giải" };
    public static readonly string[] StockColumns = { "Mã kho", "Mã hàng", "Số lượng", "Đơn giá" };
    /// <summary>Tài khoản hàng tồn kho: số dư nên nạp qua tồn kho để khớp thẻ kho</summary>
    private static readonly string[] InventoryAccounts = { "151", "152", "153", "154", "155", "156", "157" };

    private readonly ErpDbContext _db; private readonly AccountingService _acc; private readonly InventoryService _inv;
    public OpeningBalanceService(ErpDbContext db, AccountingService acc, InventoryService inv) { _db = db; _acc = acc; _inv = inv; }

    private static bool Under(string code, string root) => code == root || code.StartsWith(root);

    // ------------------------------------------------------------------ Số dư tài khoản
    public async Task<OpenCheck> CheckGlAsync(List<Dictionary<string, string>> rows, DateTime date, string? balanceAccount)
    {
        var res = new OpenCheck();
        var accounts = await _db.Accounts.ToListAsync(); var partners = await _db.Partners.ToListAsync();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        decimal debit = 0, credit = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i]; var err = new List<string>(); var warn = new List<string>();
            string? G(params string[] n) => TabularReader.Get(r, n);
            var code = G("Số hiệu TK", "Số hiệu", "Tài khoản");
            var a = code == null ? null : accounts.FirstOrDefault(x => x.Code == code);
            var d = TabularReader.Dec(G("Dư Nợ", "Nợ")); var c = TabularReader.Dec(G("Dư Có", "Có"));
            if (code == null) err.Add("Thiếu số hiệu tài khoản");
            else if (a == null) err.Add($"Tài khoản {code} không có trong hệ thống tài khoản");
            else
            {
                if (!a.IsPostable) err.Add($"Tài khoản {code} là tài khoản tổng hợp, hãy nhập theo tài khoản chi tiết");
                else if (!a.IsActive) err.Add($"Tài khoản {code} đã ngưng sử dụng");
            }
            if (d < 0 || c < 0) err.Add("Số tiền không được âm");
            if (d > 0 && c > 0) err.Add("Mỗi dòng chỉ nhập Dư Nợ hoặc Dư Có, không nhập cả hai");
            if (d == 0 && c == 0) warn.Add("Dòng không có số tiền – bỏ qua");
            if (decimal.Round(d, 0) != d || decimal.Round(c, 0) != c) warn.Add("Số tiền lẻ sẽ được làm tròn đến đồng");
            var pc = G("Mã đối tượng", "Đối tượng")?.ToUpperInvariant();
            var partner = pc == null ? null : partners.FirstOrDefault(p => p.Code.ToUpperInvariant() == pc);
            if (pc != null && partner == null) err.Add($"Không có đối tượng mã {pc}");
            if (a != null && a.TrackPartner && partner == null && (d > 0 || c > 0)) err.Add($"Tài khoản công nợ {code} phải có Mã đối tượng");
            if (a != null && !a.TrackPartner && partner != null) warn.Add("Tài khoản không theo dõi công nợ – đối tượng sẽ được ghi nhưng không lên báo cáo công nợ");
            if (a != null && InventoryAccounts.Any(x => Under(a.Code, x))) warn.Add("Hàng tồn kho nên nạp ở mục Tồn kho đầu kỳ để khớp thẻ kho; nạp ở đây sổ cái sẽ lệch thẻ kho");
            if (code != null && !seen.Add(code + "|" + pc)) warn.Add("Trùng tài khoản + đối tượng trong file (sẽ cộng gộp)");
            if (!err.Any()) { debit += decimal.Round(d, 0); credit += decimal.Round(c, 0); }
            res.Rows.Add(new OpenRow(i + 2, r, err, warn));
        }
        if (rows.Count == 0) res.Problems.Add("File không có dòng dữ liệu.");
        res.Totals.Add(("Tổng Dư Nợ", debit)); res.Totals.Add(("Tổng Dư Có", credit)); res.Totals.Add(("Chênh lệch", debit - credit));
        if (debit != credit)
        {
            if (string.IsNullOrWhiteSpace(balanceAccount)) res.Problems.Add($"Số dư không cân: Nợ {debit.ToMoney()} ≠ Có {credit.ToMoney()} (chênh {(debit - credit).ToMoney()}). Sửa file, hoặc chọn tài khoản cân đối (VD 4111) nếu chủ đích để chênh lệch vào đó.");
            else
            {
                var b = accounts.FirstOrDefault(x => x.Code == balanceAccount.Trim());
                if (b == null || !b.IsPostable || !b.IsActive) res.Problems.Add($"Tài khoản cân đối {balanceAccount} không hợp lệ.");
                else if (b.TrackPartner) res.Problems.Add("Tài khoản cân đối không được là tài khoản công nợ.");
            }
        }
        if (await _db.JournalEntries.AnyAsync(j => j.Source == JournalSource.Opening && j.SourceRef == GlRef && j.Status == DocStatus.Posted))
            res.Problems.Add("Đã nạp số dư tài khoản từ file trước đó. Hủy bút toán đó ở Sổ nhật ký (nguồn Số dư đầu kỳ) rồi mới nạp lại, tránh tính trùng.");
        if (await _db.FiscalPeriods.AnyAsync(p => p.Year == date.Year && p.Month == date.Month && p.IsClosed))
            res.Problems.Add($"Kỳ {date:MM/yyyy} đã khóa sổ.");
        var later = await _db.JournalEntries.CountAsync(j => j.Date < date && j.Status == DocStatus.Posted && j.Source != JournalSource.Opening);
        if (later > 0) res.Problems.Add($"Đã có {later} bút toán phát sinh trước ngày {date:dd/MM/yyyy}; số dư đầu kỳ phải đứng trước mọi phát sinh.");
        return res;
    }

    public async Task<JournalEntry> PostGlAsync(List<Dictionary<string, string>> rows, DateTime date, string? balanceAccount)
    {
        var chk = await CheckGlAsync(rows, date, balanceAccount);
        if (!chk.Ok) throw new BusinessException("File số dư còn lỗi: " + string.Join("; ", chk.Problems.Concat(chk.Rows.SelectMany(r => r.Errors.Select(e => $"dòng {r.Line}: {e}"))).Take(5)));
        var accounts = (await _db.Accounts.ToListAsync()).ToDictionary(a => a.Code);
        var partners = (await _db.Partners.ToListAsync()).ToDictionary(p => p.Code.ToUpperInvariant());
        var lines = new List<JLine>();
        foreach (var r in chk.Rows)
        {
            string? G(params string[] n) => TabularReader.Get(r.Values, n);
            var d = decimal.Round(TabularReader.Dec(G("Dư Nợ", "Nợ")), 0); var c = decimal.Round(TabularReader.Dec(G("Dư Có", "Có")), 0);
            if (d == 0 && c == 0) continue;
            var pc = G("Mã đối tượng", "Đối tượng")?.ToUpperInvariant();
            lines.Add(new JLine(accounts[G("Số hiệu TK", "Số hiệu", "Tài khoản")!].Id, d, c, pc == null ? null : partners[pc].Id, G("Diễn giải")));
        }
        var diff = lines.Sum(l => l.Debit - l.Credit);
        if (diff != 0) lines.Add(diff > 0 ? new JLine(accounts[balanceAccount!.Trim()].Id, 0, diff) : new JLine(accounts[balanceAccount!.Trim()].Id, -diff, 0));
        return await _acc.PostAsync(date, "Số dư đầu kỳ (nạp từ file)", JournalSource.Opening, GlRef, null, lines);
    }

    // ------------------------------------------------------------------ Tồn kho đầu kỳ
    public async Task<OpenCheck> CheckStockAsync(List<Dictionary<string, string>> rows, DateTime date, string counterAccount)
    {
        var res = new OpenCheck();
        var whs = await _db.Warehouses.ToListAsync(); var items = await _db.Items.ToListAsync();
        var counter = await _db.Accounts.FirstOrDefaultAsync(a => a.Code == counterAccount.Trim());
        if (counter == null || !counter.IsPostable || !counter.IsActive) res.Problems.Add($"Tài khoản đối ứng {counterAccount} không hợp lệ (phải là tài khoản chi tiết đang dùng, VD 4111).");
        else if (counter.TrackPartner) res.Problems.Add("Tài khoản đối ứng không được là tài khoản công nợ.");
        var seen = new HashSet<string>(); decimal total = 0;
        var byAccount = new Dictionary<string, decimal>();
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i]; var err = new List<string>(); var warn = new List<string>();
            string? G(params string[] n) => TabularReader.Get(r, n);
            var wc = G("Mã kho", "Kho")?.ToUpperInvariant(); var ic = G("Mã hàng", "Mã")?.ToUpperInvariant();
            var w = wc == null ? null : whs.FirstOrDefault(x => x.Code.ToUpperInvariant() == wc);
            var it = ic == null ? null : items.FirstOrDefault(x => x.Code.ToUpperInvariant() == ic);
            if (w == null) err.Add(wc == null ? "Thiếu mã kho" : $"Không có kho mã {wc}"); else if (!w.IsActive) err.Add("Kho đã ngưng sử dụng");
            if (it == null) err.Add(ic == null ? "Thiếu mã hàng" : $"Không có hàng mã {ic}");
            else
            {
                if (!it.IsStocked) err.Add("Hàng dịch vụ không quản lý tồn kho");
                if (it.TrackMode != TrackMode.None) warn.Add("Hàng quản lý theo lô / số serial: tồn đầu kỳ nạp ở đây chưa có thông tin lô – bổ sung lô qua phiếu kiểm kê");
            }
            var qty = TabularReader.Dec(G("Số lượng", "SL")); var cost = TabularReader.Dec(G("Đơn giá", "Giá vốn"));
            if (qty <= 0) err.Add("Số lượng phải > 0");
            if (cost < 0) err.Add("Đơn giá không được âm");
            if (qty > 0 && cost == 0) warn.Add("Đơn giá bằng 0 – giá vốn bình quân sẽ bị kéo thấp");
            if (wc != null && ic != null && !seen.Add(wc + "|" + ic)) err.Add("Trùng cặp kho + hàng trong file");
            if (w != null && it != null && await _db.StockLevels.AnyAsync(s => s.ItemId == it.Id && s.WarehouseId == w.Id && s.Quantity != 0))
                err.Add("Kho đã có tồn của mặt hàng này – nạp tồn đầu kỳ chỉ dùng khi chưa phát sinh");
            if (!err.Any() && it != null)
            {
                var amt = Math.Round(qty * cost, 0); total += amt;
                var acc = InventoryAccountCode(it.Type); byAccount[acc] = byAccount.GetValueOrDefault(acc) + amt;
            }
            res.Rows.Add(new OpenRow(i + 2, r, err, warn));
        }
        if (rows.Count == 0) res.Problems.Add("File không có dòng dữ liệu.");
        res.Totals.Add(("Số dòng hợp lệ", res.Rows.Count(x => !x.Errors.Any()))); res.Totals.Add(("Tổng giá trị tồn", total));
        if (await _db.FiscalPeriods.AnyAsync(p => p.Year == date.Year && p.Month == date.Month && p.IsClosed)) res.Problems.Add($"Kỳ {date:MM/yyyy} đã khóa sổ.");
        // Đối chiếu: giá trị tồn sắp nạp theo tài khoản kho và số dư sổ cái hiện có của tài khoản đó tại ngày đầu kỳ
        foreach (var kv in byAccount.OrderBy(k => k.Key))
        {
            var ledger = await _db.JournalLines.Where(l => l.JournalEntry!.Status == DocStatus.Posted && l.JournalEntry.Date <= date && l.Account!.Code.StartsWith(kv.Key)).SumAsync(l => (decimal?)(l.Debit - l.Credit)) ?? 0;
            res.Recon.Add((kv.Key, ledger, kv.Value));
        }
        return res;
    }

    private static string InventoryAccountCode(ItemType t) => AccountingService.InventoryAccount(t);

    public async Task<int> PostStockAsync(List<Dictionary<string, string>> rows, DateTime date, string counterAccount)
    {
        var chk = await CheckStockAsync(rows, date, counterAccount);
        if (!chk.Ok) throw new BusinessException("File tồn kho còn lỗi: " + string.Join("; ", chk.Problems.Concat(chk.Rows.SelectMany(r => r.Errors.Select(e => $"dòng {r.Line}: {e}"))).Take(5)));
        var whs = (await _db.Warehouses.ToListAsync()).ToDictionary(w => w.Code.ToUpperInvariant());
        var items = (await _db.Items.ToListAsync()).ToDictionary(i => i.Code.ToUpperInvariant());
        var counter = await _db.Accounts.FirstAsync(a => a.Code == counterAccount.Trim());
        var docs = 0;
        foreach (var g in chk.Rows.GroupBy(r => TabularReader.Get(r.Values, "Mã kho", "Kho")!.ToUpperInvariant()))
        {
            var doc = new InventoryDoc { Type = InvDocType.Receipt, Date = date.Date, WarehouseId = whs[g.Key].Id, CounterAccountId = counter.Id, Reason = StockReason, Number = await _inv.NextNumberAsync(InvDocType.Receipt, date) };
            foreach (var r in g)
                doc.Lines.Add(new InventoryDocLine { ItemId = items[TabularReader.Get(r.Values, "Mã hàng", "Mã")!.ToUpperInvariant()].Id, Quantity = TabularReader.Dec(TabularReader.Get(r.Values, "Số lượng", "SL")), UnitCost = TabularReader.Dec(TabularReader.Get(r.Values, "Đơn giá", "Giá vốn")) });
            await _inv.PostAsync(doc); docs++;
        }
        return docs;
    }
}
