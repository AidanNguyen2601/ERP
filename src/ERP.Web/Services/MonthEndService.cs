using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public enum CloseState { Done, Pending, Warning, NotApplicable }

/// <summary>Một việc trong danh sách chốt kỳ: trạng thái, diễn giải, nơi xử lý; Blocking = phải xong mới được khóa kỳ</summary>
public record CloseItem(string Key, string Title, CloseState State, string Detail, string? Url, bool Blocking);

/// <summary>Danh sách việc cuối tháng toàn hệ thống: kiểm tra từng bước chốt kỳ ở các phân hệ và cho biết có được khóa kỳ hay chưa</summary>
public class MonthEndService
{
    public const string EnforceKey = "Close.EnforceChecklist";
    private readonly ErpDbContext _db; private readonly AccountingService _acc; private readonly PeriodService _periods; private readonly CostingService _costing; private readonly SettingsService _set;
    public MonthEndService(ErpDbContext db, AccountingService acc, PeriodService periods, CostingService costing, SettingsService set) { _db = db; _acc = acc; _periods = periods; _costing = costing; _set = set; }

    public async Task<List<CloseItem>> ChecklistAsync(int year, int month)
    {
        if (month is < 1 or > 12) throw new BusinessException("Tháng không hợp lệ.");
        var from = new DateTime(year, month, 1); var end = from.AddMonths(1).AddDays(-1); var yy = $"{month:00}{year % 100:00}";
        var items = new List<CloseItem>();

        // 1. Chứng từ nháp trong kỳ
        var draftDocs = await _db.InventoryDocs.CountAsync(d => d.Status == DocStatus.Draft && d.Date >= from && d.Date <= end);
        var draftInv = await _db.Invoices.CountAsync(i => i.Status == InvoiceStatus.Draft && i.Date >= from && i.Date <= end);
        var drafts = draftDocs + draftInv;
        items.Add(new("drafts", "Không còn chứng từ nháp trong kỳ", drafts == 0 ? CloseState.Done : CloseState.Pending,
            drafts == 0 ? "Không có phiếu kho hoặc hóa đơn nháp." : $"Còn {draftDocs} phiếu kho nháp và {draftInv} hóa đơn nháp — ghi sổ hoặc hủy.", drafts == 0 ? null : "/Inventory/Docs", true));

        // 2. Giá trung bình tháng của kho
        var hasMoves = await _db.InventoryDocs.AnyAsync(d => d.Status == DocStatus.Posted && d.Date >= from && d.Date <= end);
        var avg = await _db.AvgCostRuns.AnyAsync(r => r.Year == year && r.Month == month);
        items.Add(new("avgcost", "Chạy job giá trung bình tháng (kho)", !hasMoves ? CloseState.NotApplicable : avg ? CloseState.Done : CloseState.Pending,
            !hasMoves ? "Không có phát sinh kho trong kỳ." : avg ? "Đã chạy job giá trung bình tháng." : "Chưa chạy job giá trung bình của kỳ.", "/StockCenter/AvgCostJob", true));

        // 3. Phân bổ chi phí sản xuất chung
        var pool = await _costing.OverheadPoolAsync(year, month); var allocated = await _db.JournalEntries.AnyAsync(j => j.SourceRef == "PBSXC" + yy);
        var running = await _db.ProductionOrders.AnyAsync(p => p.Status == ProductionStatus.InProgress);
        items.Add(new("overhead", "Phân bổ chi phí sản xuất chung", allocated ? CloseState.Done : (pool <= 0 || !running) ? CloseState.NotApplicable : CloseState.Pending,
            allocated ? "Đã phân bổ chi phí sản xuất chung." : (pool <= 0 || !running) ? "Không có chi phí chung hoặc không có lệnh đang sản xuất." : $"Còn {pool:N0} đ chi phí sản xuất chung chưa phân bổ.", "/Costing", true));

        // 4. WIP: chốt và kết chuyển
        var snaps = await _db.WipSnapshots.Where(w => w.Year == year && w.Month == month).ToListAsync();
        var carried = await _db.JournalEntries.AnyAsync(j => j.SourceRef == "WIP" + yy);
        items.Add(new("wip", "Chốt WIP cuối tháng", snaps.Count > 0 ? CloseState.Done : running ? CloseState.Pending : CloseState.NotApplicable,
            snaps.Count > 0 ? $"Đã chốt WIP {snaps.Count} lệnh." : running ? "Có lệnh đang sản xuất nhưng chưa chốt WIP." : "Không có lệnh đang sản xuất.", $"/MfgWorkflow/Wip?year={year}&month={month}", true));
        if (snaps.Count > 0)
        {
            var diff = await _acc.BalanceAsync("154", end) - snaps.Sum(s => s.Total);
            var ok = carried || Math.Abs(diff) < 1;
            items.Add(new("wipgl", "Kết chuyển WIP vào sổ cái", ok ? CloseState.Done : CloseState.Pending, ok ? "TK 154 khớp WIP theo lệnh." : $"TK 154 lệch WIP theo lệnh {diff:N0} đ.", $"/MfgWorkflow/Wip?year={year}&month={month}", true));
        }

        // 5. Khấu hao tài sản cố định
        var hasAssets = await _db.FixedAssets.AnyAsync(a => a.Status == AssetStatus.InUse && a.DepreciationStartDate <= end);
        var dep = await _db.DepreciationRuns.AnyAsync(d => d.Year == year && d.Month == month);
        items.Add(new("depreciation", "Tính khấu hao tài sản cố định", dep ? CloseState.Done : hasAssets ? CloseState.Pending : CloseState.NotApplicable,
            dep ? "Đã tính khấu hao tháng." : hasAssets ? "Chưa tính khấu hao cho các tài sản đang sử dụng." : "Không có tài sản đang khấu hao.", "/Assets/Depreciation", true));

        // 6. Đối chiếu công nợ với sổ cái (số liệu tại thời điểm hiện tại, chỉ cảnh báo)
        var ar = await _db.Invoices.Where(i => i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued).SumAsync(i => (decimal?)(i.Total - i.PaidAmount)) ?? 0;
        var ap = await _db.Invoices.Where(i => i.Direction == InvoiceDirection.Purchase && i.Status == InvoiceStatus.Issued).SumAsync(i => (decimal?)(i.Total - i.PaidAmount)) ?? 0;
        var glAr = await _acc.BalanceAsync("131", end); var glAp = Math.Abs(await _acc.BalanceAsync("331", end));
        var arDiff = Math.Round(ar - glAr, 0); var apDiff = Math.Round(ap - glAp, 0);
        items.Add(new("recon", "Đối chiếu công nợ phải thu / phải trả với sổ cái", arDiff == 0 && apDiff == 0 ? CloseState.Done : CloseState.Warning,
            arDiff == 0 && apDiff == 0 ? "Công nợ chi tiết khớp TK 131 và 331." : $"Chênh lệch phải thu {arDiff:N0} đ, phải trả {apDiff:N0} đ (so với số hiện tại; có thể do khoản chưa gắn hóa đơn).", "/Reconciliation", false));

        // 7. Kết chuyển kết quả kinh doanh và khóa kỳ
        var kc = await _periods.HasClosingEntryAsync(year, month);
        items.Add(new("closing", "Kết chuyển xác định kết quả kinh doanh", kc ? CloseState.Done : CloseState.Pending, kc ? "Đã có bút toán kết chuyển." : "Chưa kết chuyển (có thể làm cùng lúc khóa kỳ).", "/Reports/Periods", false));
        var locked = await _db.FiscalPeriods.AnyAsync(p => p.Year == year && p.Month == month && p.IsClosed);
        items.Add(new("locked", "Khóa sổ kỳ kế toán", locked ? CloseState.Done : CloseState.Pending, locked ? "Kỳ đã khóa." : "Kỳ chưa khóa.", "/Reports/Periods", false));
        return items;
    }

    /// <summary>Các việc bắt buộc còn dở (không tính bước khóa kỳ)</summary>
    public static List<CloseItem> Blockers(IEnumerable<CloseItem> items) => items.Where(i => i.Blocking && i.State == CloseState.Pending).ToList();

    public Task<bool> EnforcedAsync() => _set.BoolAsync(EnforceKey, false);

    /// <summary>Ném lỗi nếu bật chế độ bắt buộc và còn việc dở</summary>
    public async Task EnsureReadyAsync(int year, int month)
    {
        if (!await EnforcedAsync()) return;
        var b = Blockers(await ChecklistAsync(year, month));
        if (b.Count > 0) throw new BusinessException($"Chưa thể khóa kỳ {month:00}/{year}: còn {b.Count} việc bắt buộc — " + string.Join("; ", b.Select(x => x.Title)) + ". Xem Kế toán → Danh sách chốt kỳ.");
    }
}
