using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services.Reporting;

namespace ERP.Web.Services;

/// <summary>Sản xuất nâng cao: yêu cầu sản xuất, xác nhận sản lượng, lệnh kế hoạch (MRP), lịch làm việc nhà máy, chốt WIP, chuyển lệnh giữa nhà máy, các báo cáo điều độ và giá thành kế hoạch</summary>
public class MfgCenterService
{
    private readonly ErpDbContext _db; private readonly ProductionService _prod; private readonly BomService _boms; private readonly SettingsService _set; private readonly CurrentUser _user; private readonly AccountingService _acc;
    public MfgCenterService(ErpDbContext db, ProductionService prod, BomService boms, SettingsService set, CurrentUser user, AccountingService acc) { _db = db; _prod = prod; _boms = boms; _set = set; _user = user; _acc = acc; }

    // ------------------------------------------------------------------ yêu cầu sản xuất
    public async Task<ProductionRequest> CreateRequestAsync(ProductionRequest r)
    {
        var item = await _db.Items.FindAsync(r.ItemId) ?? throw new BusinessException("Chọn thành phẩm.");
        if (item.Type is not (ItemType.FinishedGood or ItemType.SemiFinished)) throw new BusinessException("Chỉ yêu cầu sản xuất thành phẩm hoặc bán thành phẩm.");
        if (!await _db.Boms.AnyAsync(b => b.FinishedItemId == item.Id && b.IsActive)) throw new BusinessException($"{item.Code} chưa có định mức (BOM) đang áp dụng.");
        if (r.Quantity <= 0) throw new BusinessException("Số lượng phải lớn hơn 0.");
        if (r.RequiredDate.Date < r.Date.Date) throw new BusinessException("Ngày cần hàng không trước ngày yêu cầu.");
        r.Date = r.Date.Date; r.RequiredDate = r.RequiredDate.Date; r.Status = ProdRequestStatus.Pending; r.RequestedBy = _user.Name;
        r.Number = await DocNumbers.NextAsync(_db.ProductionRequests.Select(x => x.Number), "YCSX", r.Date);
        _db.ProductionRequests.Add(r); await _db.SaveChangesAsync(); return r;
    }

    public async Task DecideRequestAsync(int id, bool approve, string? note)
    {
        var r = await _db.ProductionRequests.FindAsync(id) ?? throw new BusinessException("Không tìm thấy yêu cầu.");
        if (r.Status != ProdRequestStatus.Pending) throw new BusinessException("Yêu cầu không ở trạng thái chờ duyệt.");
        if (!approve && string.IsNullOrWhiteSpace(note)) throw new BusinessException("Nhập lý do từ chối.");
        r.Status = approve ? ProdRequestStatus.Approved : ProdRequestStatus.Rejected; r.DecidedBy = _user.Name; r.DecidedAt = DateTime.Now; r.DecisionNote = note; await _db.SaveChangesAsync();
    }

    public async Task CancelRequestAsync(int id)
    {
        var r = await _db.ProductionRequests.FindAsync(id) ?? throw new BusinessException("Không tìm thấy yêu cầu.");
        if (r.Status is ProdRequestStatus.Converted or ProdRequestStatus.Cancelled) throw new BusinessException("Yêu cầu đã lập lệnh hoặc đã hủy.");
        r.Status = ProdRequestStatus.Cancelled; await _db.SaveChangesAsync();
    }

    private async Task<(int Mat, int Fin)> DefaultWarehousesAsync()
    {
        var ws = await _db.Warehouses.Where(w => w.IsActive).OrderBy(w => w.Id).ToListAsync(); if (ws.Count == 0) throw new BusinessException("Chưa có kho.");
        var mat = (int)await _set.DecAsync("Mfg.MaterialWarehouseId", 0); var fin = (int)await _set.DecAsync("Mfg.FinishedWarehouseId", 0);
        return (ws.FirstOrDefault(w => w.Id == mat)?.Id ?? ws.FirstOrDefault(w => w.Code == "KNVL")?.Id ?? ws[0].Id, ws.FirstOrDefault(w => w.Id == fin)?.Id ?? ws.FirstOrDefault(w => w.Code == "KTP")?.Id ?? ws[0].Id);
    }

    private async Task<ProductionOrder> NewOrderAsync(int itemId, decimal qty, DateTime due, int? salesOrderId, OrderPriority? priority, int? typeId, string? note)
    {
        var bom = await _db.Boms.Where(b => b.FinishedItemId == itemId && b.IsActive).OrderByDescending(b => b.VersionNo).FirstOrDefaultAsync() ?? throw new BusinessException("Mặt hàng chưa có định mức (BOM) đang áp dụng.");
        var (mat, fin) = await DefaultWarehousesAsync(); var type = typeId == null ? null : await _db.MfgOrderTypes.FindAsync(typeId);
        var po = new ProductionOrder { BomId = bom.Id, Quantity = qty, MaterialWarehouseId = mat, FinishedWarehouseId = fin, StartDate = DateTime.Today, DueDate = due < DateTime.Today ? DateTime.Today.AddDays(7) : due, SalesOrderId = salesOrderId, Note = note, MfgOrderTypeId = typeId };
        if (type != null) { po.OrderType = type.BaseType; po.Priority = priority ?? type.DefaultPriority; po.AutoBackflush = type.AutoBackflush; } else if (priority != null) po.Priority = priority.Value;
        return await _prod.CreateAsync(po);
    }

    public async Task<ProductionOrder> ConvertRequestAsync(int id)
    {
        var r = await _db.ProductionRequests.FindAsync(id) ?? throw new BusinessException("Không tìm thấy yêu cầu.");
        if (r.Status != ProdRequestStatus.Approved) throw new BusinessException("Chỉ lập lệnh từ yêu cầu đã duyệt.");
        var po = await NewOrderAsync(r.ItemId, r.Quantity, r.RequiredDate, r.SalesOrderId, r.Priority, r.MfgOrderTypeId, $"Theo yêu cầu sản xuất {r.Number}" + (string.IsNullOrWhiteSpace(r.Reason) ? "" : ": " + r.Reason));
        r.Status = ProdRequestStatus.Converted; r.ProductionOrderId = po.Id; await _db.SaveChangesAsync(); return po;
    }

    // ------------------------------------------------------------------ xác nhận sản lượng
    public async Task<int> ConfirmOutputsAsync(IEnumerable<int> ids)
    {
        var list = ids.ToList(); var outs = await _db.ProductionOutputs.Where(o => list.Contains(o.Id) && !o.Confirmed).ToListAsync();
        foreach (var o in outs) { o.Confirmed = true; o.ConfirmedAt = DateTime.Now; o.ConfirmedBy = _user.Name; }
        await _db.SaveChangesAsync(); return outs.Count;
    }

    // ------------------------------------------------------------------ lịch làm việc nhà máy
    /// <summary>Số giờ làm việc từng ngày: theo thứ trong tuần mặc định (Mfg.WorkDays, Mfg.DefaultHours) và các ngày ngoại lệ đã khai báo</summary>
    public async Task<Dictionary<DateTime, decimal>> WorkingHoursAsync(DateTime from, DateTime to)
    {
        var days = (await _set.GetAsync("Mfg.WorkDays", "1,2,3,4,5,6")).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => int.TryParse(x, out var v) ? v : -1).ToHashSet();
        var hours = await _set.DecAsync("Mfg.DefaultHours", 8);
        var ex = await _db.FactoryDays.AsNoTracking().Where(d => d.Date >= from && d.Date <= to).ToDictionaryAsync(d => d.Date.Date);
        var res = new Dictionary<DateTime, decimal>();
        for (var d = from.Date; d <= to.Date; d = d.AddDays(1))
            res[d] = ex.TryGetValue(d, out var o) ? (o.IsWorking ? o.Hours : 0) : days.Contains((int)d.DayOfWeek) ? hours : 0;
        return res;
    }

    // ------------------------------------------------------------------ lệnh kế hoạch (MRP)
    public async Task<int> GeneratePlannedOrdersAsync()
    {
        var statuses = new[] { ProductionStatus.Draft, ProductionStatus.PendingApproval, ProductionStatus.Approved, ProductionStatus.Released, ProductionStatus.InProgress };
        var open = await _db.ProductionOrders.Include(p => p.Lines).Where(p => statuses.Contains(p.Status)).ToListAsync();
        var need = new Dictionary<int, (decimal Qty, DateTime Due, HashSet<string> Src)>();
        void Add(int itemId, decimal qty, DateTime due, string label) { if (qty <= 0) return; var c = need.TryGetValue(itemId, out var x) ? x : (0m, DateTime.MaxValue, new HashSet<string>()); c.Item3.Add(label); need[itemId] = (c.Item1 + qty, due < c.Item2 ? due : c.Item2, c.Item3); }
        foreach (var p in open) foreach (var l in p.Lines.Where(l => l.RequiredQty > l.IssuedQty)) Add(l.ItemId, l.RequiredQty - l.IssuedQty, p.StartDate, p.Number);
        var items = await _db.Items.ToDictionaryAsync(i => i.Id);
        var stock = (await _db.StockLevels.GroupBy(s => s.ItemId).Select(g => new { g.Key, Q = g.Sum(x => x.Quantity) }).ToListAsync()).ToDictionary(x => x.Key, x => x.Q);
        var making = open.Where(p => p.Status != ProductionStatus.Draft).GroupBy(p => p.ItemId).ToDictionary(g => g.Key, g => g.Sum(p => p.Quantity - p.CompletedQty));
        foreach (var semi in need.Keys.Where(k => items[k].Type == ItemType.SemiFinished).ToList())
        {
            var shortage = need[semi].Qty - stock.GetValueOrDefault(semi) - making.GetValueOrDefault(semi); if (shortage <= 0) continue;
            var (mats, semis) = await _boms.ExplodeAsync(semi, shortage, DateTime.Today);
            foreach (var m in mats) Add(m.Key, m.Value, need[semi].Due, "BTP " + items[semi].Code);
            foreach (var s in semis.Where(s => s.Key != semi)) Add(s.Key, s.Value, need[semi].Due, "BTP " + items[semi].Code);
        }
        var ids = need.Keys.ToList();
        var incoming = (await _db.PurchaseOrderLines.Where(l => ids.Contains(l.ItemId) && (l.PurchaseOrder!.Status == PoStatus.Approved || l.PurchaseOrder.Status == PoStatus.PartiallyReceived)).ToListAsync()).GroupBy(l => l.ItemId).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity - l.ReceivedQty));
        var existing = (await _db.PlannedOrders.Where(p => (p.Status == PlannedOrderStatus.Planned || p.Status == PlannedOrderStatus.Firmed) && ids.Contains(p.ItemId)).ToListAsync()).GroupBy(p => p.ItemId).ToDictionary(g => g.Key, g => g.Sum(p => p.Quantity));
        var pars = (await _db.PlanningParams.Where(p => p.IsActive).ToListAsync()).GroupBy(p => p.ItemId).ToDictionary(g => g.Key, g => g.First());
        var haveBom = (await _db.Boms.Where(b => b.IsActive && b.FinishedItemId != null).Select(b => b.FinishedItemId!.Value).Distinct().ToListAsync()).ToHashSet();
        var created = 0;
        foreach (var id in ids)
        {
            var it = items[id]; pars.TryGetValue(id, out var par);
            var safety = par?.SafetyStock > 0 ? par.SafetyStock : it.MinStock;
            var avail = stock.GetValueOrDefault(id) + incoming.GetValueOrDefault(id) + (haveBom.Contains(id) ? making.GetValueOrDefault(id) : 0) + existing.GetValueOrDefault(id);
            var shortage = need[id].Qty + safety - avail; if (shortage <= 0) continue;
            var qty = shortage * (1 + (par?.ScrapPct ?? 0) / 100m);
            if (par != null) { if (par.LotRule == LotRule.Fixed && par.LotSize > 0) qty = Math.Ceiling(qty / par.LotSize) * par.LotSize; else if (par.LotRule == LotRule.MinLot) qty = Math.Max(qty, par.LotSize); if (par.Multiple > 0) qty = Math.Ceiling(qty / par.Multiple) * par.Multiple; }
            qty = Math.Round(qty, 3); var lead = par?.LeadDays ?? 3; var due = need[id].Due == DateTime.MaxValue ? DateTime.Today.AddDays(lead) : need[id].Due.Date; if (due < DateTime.Today) due = DateTime.Today.AddDays(lead);
            _db.PlannedOrders.Add(new PlannedOrder { Kind = haveBom.Contains(id) && it.Type != ItemType.Material && it.Type != ItemType.Merchandise ? PlannedOrderKind.Make : PlannedOrderKind.Buy, ItemId = id, Quantity = qty, DueDate = due, StartDate = due.AddDays(-lead), Source = "MRP: " + string.Join(", ", need[id].Src.Take(6)), CreatedBy = _user.Name,
                Number = await DocNumbers.NextAsync(_db.PlannedOrders.Select(x => x.Number).Concat(_db.ChangeTracker.Entries<PlannedOrder>().Select(e => e.Entity.Number)), "LKH", DateTime.Today) });
            await _db.SaveChangesAsync(); created++;
        }
        return created;
    }

    public async Task FirmPlannedAsync(int id)
    {
        var p = await _db.PlannedOrders.FindAsync(id) ?? throw new BusinessException("Không tìm thấy lệnh kế hoạch.");
        if (p.Status != PlannedOrderStatus.Planned) throw new BusinessException("Chỉ chốt lệnh ở trạng thái kế hoạch."); p.Status = PlannedOrderStatus.Firmed; await _db.SaveChangesAsync();
    }

    public async Task CancelPlannedAsync(int id)
    {
        var p = await _db.PlannedOrders.FindAsync(id) ?? throw new BusinessException("Không tìm thấy lệnh kế hoạch.");
        if (p.Status is PlannedOrderStatus.Released or PlannedOrderStatus.Cancelled) throw new BusinessException("Lệnh đã phát hoặc đã hủy."); p.Status = PlannedOrderStatus.Cancelled; await _db.SaveChangesAsync();
    }

    /// <summary>Phát lệnh kế hoạch: Sản xuất → lệnh sản xuất nháp; Mua hàng → đề nghị mua hàng nháp</summary>
    public async Task<string> ReleasePlannedAsync(int id)
    {
        var p = await _db.PlannedOrders.Include(x => x.Item).FirstOrDefaultAsync(x => x.Id == id) ?? throw new BusinessException("Không tìm thấy lệnh kế hoạch.");
        if (p.Status is not (PlannedOrderStatus.Planned or PlannedOrderStatus.Firmed)) throw new BusinessException("Lệnh đã phát hoặc đã hủy.");
        if (p.Kind == PlannedOrderKind.Make)
        {
            var po = await NewOrderAsync(p.ItemId, p.Quantity, p.DueDate, null, null, null, $"Từ lệnh kế hoạch {p.Number}"); p.ReleasedDoc = po.Number; p.ReleasedDocId = po.Id;
        }
        else
        {
            var price = await _db.PurchaseOrderLines.Where(l => l.ItemId == p.ItemId && l.PurchaseOrder!.Status != PoStatus.Cancelled && l.PurchaseOrder.Status != PoStatus.Draft).OrderByDescending(l => l.PurchaseOrder!.Date).Select(l => (decimal?)l.UnitPrice).FirstOrDefaultAsync() ?? p.Item!.AvgCost;
            var pr = new PurchaseRequisition { Date = DateTime.Today, RequiredDate = p.DueDate, Number = await DocNumbers.NextAsync(_db.PurchaseRequisitions.Select(x => x.Number), "DNM", DateTime.Today), Source = "Lệnh kế hoạch " + p.Number, Purpose = "Theo hoạch định NVL" };
            pr.Lines.Add(new PurchaseRequisitionLine { ItemId = p.ItemId, Quantity = p.Quantity, EstimatedPrice = price }); _db.PurchaseRequisitions.Add(pr); await _db.SaveChangesAsync(); p.ReleasedDoc = pr.Number; p.ReleasedDocId = pr.Id;
        }
        p.Status = PlannedOrderStatus.Released; await _db.SaveChangesAsync(); return p.ReleasedDoc!;
    }

    // ------------------------------------------------------------------ chốt WIP cuối tháng
    public async Task<(int Orders, decimal Total, decimal Gl)> RunWipAsync(int year, int month)
    {
        if (month is < 1 or > 12) throw new BusinessException("Tháng không hợp lệ.");
        var end = new DateTime(year, month, 1).AddMonths(1).AddDays(-1);
        if (end > DateTime.Today) throw new BusinessException("Chỉ chốt WIP cho tháng đã kết thúc.");
        await _db.WipSnapshots.Where(w => w.Year == year && w.Month == month).ExecuteDeleteAsync();
        var orders = await _db.ProductionOrders.Where(p => p.Status == ProductionStatus.InProgress && p.StartDate <= end).ToListAsync(); decimal total = 0;
        foreach (var o in orders) { _db.WipSnapshots.Add(new WipSnapshot { Year = year, Month = month, ProductionOrderId = o.Id, Material = o.MaterialCost, Labor = o.LaborCost, Overhead = o.OverheadCost, CompletedQty = o.CompletedQty, Quantity = o.Quantity, CreatedBy = _user.Name }); total += o.MaterialCost + o.LaborCost + o.OverheadCost; }
        await _db.SaveChangesAsync();
        return (orders.Count, total, await _acc.BalanceAsync("154", end));
    }

    /// <summary>Kết chuyển WIP: điều chỉnh số dư TK 154 trên sổ cái về đúng giá trị dở dang theo lệnh đã chốt (chênh lệch đi vào TK 632); mỗi tháng một lần</summary>
    public async Task<decimal> CarryOverWipAsync(int year, int month)
    {
        if (month is < 1 or > 12) throw new BusinessException("Tháng không hợp lệ.");
        var end = new DateTime(year, month, 1).AddMonths(1).AddDays(-1);
        var snaps = await _db.WipSnapshots.Where(w => w.Year == year && w.Month == month).ToListAsync();
        if (snaps.Count == 0) throw new BusinessException("Chưa chốt WIP tháng này — hãy chốt WIP trước khi kết chuyển.");
        var refNo = $"WIP{month:00}{year % 100:00}";
        if (await _db.JournalEntries.AnyAsync(j => j.SourceRef == refNo && j.Source == JournalSource.Production)) throw new BusinessException("Tháng này đã kết chuyển WIP.");
        var diff = await _acc.BalanceAsync("154", end) - snaps.Sum(s => s.Total);
        if (Math.Abs(diff) < 1) throw new BusinessException("Số dư TK 154 đã khớp WIP theo lệnh, không cần kết chuyển.");
        var wip = await _acc.RuleAsync(PostingCatalog.PrdWip); var cogs = await _acc.RuleAsync(PostingCatalog.SdCogs);
        var amt = Math.Abs(Math.Round(diff, 0));
        var lines = diff > 0 ? new[] { new JLine(cogs, amt, 0, null, "Kết chuyển chi phí dở dang"), new JLine(wip, 0, amt, null, "Kết chuyển chi phí dở dang") }
                             : new[] { new JLine(wip, amt, 0, null, "Điều chỉnh WIP"), new JLine(cogs, 0, amt, null, "Điều chỉnh WIP") };
        await _acc.PostAsync(end, $"Kết chuyển WIP tháng {month:00}/{year}: điều chỉnh TK 154 về giá trị dở dang theo lệnh", JournalSource.Production, refNo, null, lines);
        await _db.SaveChangesAsync();
        return diff;
    }

    // ------------------------------------------------------------------ liên nhà máy
    public async Task TransferOrderAsync(int orderId, int toBranchId, string? reason)
    {
        var po = await _db.ProductionOrders.Include(p => p.Lines).FirstOrDefaultAsync(p => p.Id == orderId) ?? throw new BusinessException("Không tìm thấy lệnh sản xuất.");
        if (po.Status is not (ProductionStatus.Draft or ProductionStatus.PendingApproval or ProductionStatus.Approved or ProductionStatus.Released)) throw new BusinessException("Chỉ chuyển lệnh chưa bắt đầu sản xuất (chưa xuất NVL).");
        if (po.Lines.Any(l => l.IssuedQty > 0) || await _db.ProductionOutputs.AnyAsync(o => o.ProductionOrderId == orderId)) throw new BusinessException("Lệnh đã xuất NVL hoặc ghi nhận sản lượng, không chuyển được.");
        if (po.BranchId == toBranchId) throw new BusinessException("Lệnh đã thuộc nhà máy này.");
        if (!await _db.Branches.AnyAsync(b => b.Id == toBranchId)) throw new BusinessException("Chọn nhà máy nhận.");
        _db.InterPlantTransfers.Add(new InterPlantTransfer { ProductionOrderId = orderId, FromBranchId = po.BranchId, ToBranchId = toBranchId, Reason = reason, CreatedBy = _user.Name });
        po.BranchId = toBranchId; await _db.SaveChangesAsync();
    }
}
