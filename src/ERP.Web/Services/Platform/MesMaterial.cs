using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record RequestLineInput(int ItemId, decimal Qty, string? LotNo);

/// <summary>Vật tư tại xưởng: xưởng yêu cầu NVL, duyệt, kho xuất, vận chuyển nội bộ, xưởng xác nhận nhận; trả NVL thừa về kho</summary>
public class MaterialFlowService
{
    private readonly ErpDbContext _db; private readonly CurrentUser _user; private readonly InventoryService _inv; private readonly ManufacturingService _mfg; private readonly NotificationService _notify;
    public MaterialFlowService(ErpDbContext db, CurrentUser user, InventoryService inv, ManufacturingService mfg, NotificationService notify) { _db = db; _user = user; _inv = inv; _mfg = mfg; _notify = notify; }

    private bool IsAdmin => _user.Principal?.IsInRole(AppRoles.Admin) == true;

    private async Task<ProductionOrder> LoadOrderAsync(int id) =>
        await _db.ProductionOrders.Include(p => p.Item).Include(p => p.Lines).ThenInclude(l => l.Item).FirstOrDefaultAsync(p => p.Id == id) ?? throw new BusinessException("Không tìm thấy lệnh sản xuất.");

    private async Task<MaterialRequest> LoadAsync(int id) =>
        await _db.MaterialRequests.Include(r => r.Lines).ThenInclude(l => l.Item).Include(r => r.ProductionOrder).FirstOrDefaultAsync(r => r.Id == id) ?? throw new BusinessException("Không tìm thấy phiếu yêu cầu.");

    /// <summary>Gợi ý số lượng cần xin: phần còn thiếu của từng dòng NVL so với định mức</summary>
    public async Task<List<RequestLineInput>> SuggestAsync(int orderId)
    {
        var po = await LoadOrderAsync(orderId);
        return po.Lines.Where(l => l.RequiredQty > l.IssuedQty).Select(l => new RequestLineInput(l.ItemId, l.RequiredQty - l.IssuedQty, null)).ToList();
    }

    public async Task<MaterialRequest> CreateAsync(MaterialRequestKind kind, int orderId, int? workCenterId, DateTime? neededBy, OrderPriority priority, string? note, IEnumerable<RequestLineInput> input)
    {
        var po = await LoadOrderAsync(orderId);
        if (po.Status is not (ProductionStatus.Released or ProductionStatus.InProgress)) throw new BusinessException("Chỉ lập yêu cầu cho lệnh sản xuất đã phát hoặc đang sản xuất.");
        if (po.MaterialWarehouseId == null) throw new BusinessException("Lệnh chưa có kho nguyên vật liệu.");
        var lines = input.Where(l => l.Qty > 0).GroupBy(l => (l.ItemId, Lot: string.IsNullOrWhiteSpace(l.LotNo) ? null : l.LotNo.Trim())).Select(g => new RequestLineInput(g.Key.ItemId, g.Sum(x => x.Qty), g.Key.Lot)).ToList();
        if (lines.Count == 0) throw new BusinessException("Nhập số lượng cho ít nhất một vật tư.");
        var pending = kind == MaterialRequestKind.Return
            ? (await _db.MaterialRequestLines.Where(l => l.MaterialRequest!.ProductionOrderId == orderId && l.MaterialRequest.Kind == MaterialRequestKind.Return && l.MaterialRequest.Status == MaterialRequestStatus.Pending).GroupBy(l => l.ItemId).Select(g => new { g.Key, Q = g.Sum(x => x.Qty) }).ToListAsync()).ToDictionary(x => x.Key, x => x.Q)
            : new Dictionary<int, decimal>();
        foreach (var l in lines)
        {
            var pl = po.Lines.FirstOrDefault(x => x.ItemId == l.ItemId) ?? throw new BusinessException("Vật tư không thuộc định mức của lệnh sản xuất.");
            if (kind == MaterialRequestKind.Return && l.Qty > pl.IssuedQty - pending.GetValueOrDefault(l.ItemId) + 0.0005m)
                throw new BusinessException($"{pl.Item?.Code}: số lượng trả vượt số đã xuất ({pl.IssuedQty.ToQty()}).");
        }
        var r = new MaterialRequest
        {
            Number = await DocNumbers.NextAsync(_db.MaterialRequests.Select(x => x.Number), kind == MaterialRequestKind.Return ? "TR" : "YC", DateTime.Today), Kind = kind, ProductionOrderId = orderId, WorkCenterId = workCenterId,
            Priority = priority, NeededBy = neededBy, Note = note, RequestedById = _user.Id, RequestedByName = _user.Name
        };
        foreach (var l in lines) r.Lines.Add(new MaterialRequestLine { ItemId = l.ItemId, Qty = l.Qty, LotNo = l.LotNo });
        _db.MaterialRequests.Add(r);
        await _db.SaveChangesAsync();
        var roles = kind == MaterialRequestKind.Return ? new[] { AppRoles.Warehouse, AppRoles.Admin } : new[] { AppRoles.Production, AppRoles.Admin };
        await _notify.NotifyAsync(roles, null, kind == MaterialRequestKind.Return ? $"Xưởng trả NVL thừa {r.Number} chờ kho nhận" : $"Yêu cầu NVL {r.Number} chờ duyệt", $"Lệnh {po.Number} · {lines.Count} vật tư", $"/Material/Details/{r.Id}", priority >= OrderPriority.High ? "warning" : "info", "MES", _user.Id);
        return r;
    }

    public async Task ApproveAsync(int id)
    {
        var r = await LoadAsync(id);
        if (r.Kind != MaterialRequestKind.Issue || r.Status != MaterialRequestStatus.Pending) throw new BusinessException("Chỉ duyệt phiếu xin cấp đang chờ duyệt.");
        if (r.RequestedById != null && r.RequestedById == _user.Id && !IsAdmin) throw new BusinessException("Người lập phiếu không được tự duyệt phiếu của mình.");
        r.Status = MaterialRequestStatus.Approved; r.ApprovedById = _user.Id; r.ApprovedByName = _user.Name; r.ApprovedAt = DateTime.Now;
        await _db.SaveChangesAsync();
        await _notify.NotifyAsync(new[] { AppRoles.Warehouse, AppRoles.Admin }, null, $"Phiếu {r.Number} đã duyệt – chờ kho xuất NVL", $"Lệnh {r.ProductionOrder?.Number}", $"/Material/Details/{r.Id}", "info", "MES", _user.Id);
    }

    public async Task RejectAsync(int id, string? reason)
    {
        var r = await LoadAsync(id);
        if (r.Status is not (MaterialRequestStatus.Pending or MaterialRequestStatus.Approved)) throw new BusinessException("Phiếu không còn ở trạng thái có thể từ chối.");
        if (string.IsNullOrWhiteSpace(reason)) throw new BusinessException("Nhập lý do từ chối.");
        r.Status = MaterialRequestStatus.Rejected; r.RejectReason = reason.Trim(); r.ApprovedById = _user.Id; r.ApprovedByName = _user.Name; r.ApprovedAt = DateTime.Now;
        await _db.SaveChangesAsync();
        if (r.RequestedById != null) await _notify.NotifyAsync(Array.Empty<string?>(), r.RequestedById, $"Phiếu {r.Number} bị từ chối", r.RejectReason, $"/Material/Details/{r.Id}", "warning", "MES");
    }

    public async Task CancelAsync(int id)
    {
        var r = await LoadAsync(id);
        if (r.Status is not (MaterialRequestStatus.Pending or MaterialRequestStatus.Approved)) throw new BusinessException("Chỉ hủy được phiếu chưa xuất kho.");
        if (r.RequestedById != _user.Id && !IsAdmin) throw new BusinessException("Chỉ người lập phiếu hoặc quản trị được hủy.");
        r.Status = MaterialRequestStatus.Cancelled;
        await _db.SaveChangesAsync();
    }

    /// <summary>Kho xuất NVL theo phiếu đã duyệt (có thể xuất ít hơn số xin). Phiếu xuất kho ghi Nợ 154 / Có 152 như xuất cho lệnh; tồn theo lô tự chọn FEFO / FIFO hoặc theo lô chỉ định.</summary>
    public async Task<InventoryDoc> IssueAsync(int id, IDictionary<int, decimal>? qtyByLine = null)
    {
        var r = await LoadAsync(id);
        if (r.Kind != MaterialRequestKind.Issue || r.Status != MaterialRequestStatus.Approved) throw new BusinessException("Chỉ xuất kho cho phiếu đã duyệt.");
        var po = await LoadOrderAsync(r.ProductionOrderId);
        if (po.Status is not (ProductionStatus.Released or ProductionStatus.InProgress)) throw new BusinessException("Lệnh sản xuất đã kết thúc hoặc chưa phát.");
        var wh = po.MaterialWarehouseId!.Value;
        var take = new List<(int, decimal, decimal)>(); var lotInfo = new Dictionary<int, (string? Lot, DateTime? Expiry)>();
        foreach (var l in r.Lines)
        {
            var q = qtyByLine != null && qtyByLine.TryGetValue(l.Id, out var x) ? x : l.Qty;
            if (q < 0 || q > l.Qty) throw new BusinessException($"{l.Item?.Code}: số lượng xuất phải từ 0 đến {l.Qty.ToQty()}.");
            l.IssuedQty = q;
            if (q == 0) continue;
            var avail = await _mfg.AvailableAsync(l.Item!, wh);
            if (avail < q) throw new BusinessException($"{l.Item!.Code} chỉ còn {avail.ToQty()} trong kho (cần {q.ToQty()}).");
            take.Add((l.ItemId, q, 0m));
            if (!string.IsNullOrWhiteSpace(l.LotNo)) lotInfo[l.ItemId] = (l.LotNo, null);
        }
        if (take.Count == 0) throw new BusinessException("Không có vật tư nào để xuất.");
        var doc = await _inv.CreateAndPostAsync(InvDocType.Issue, DateTime.Today, wh, DocOrigin.Production, po.Number, po.Id, null, $"Cấp NVL theo phiếu {r.Number} cho lệnh sản xuất {po.Number}", take, _user.Id, lotInfo.Count > 0 ? lotInfo : null);
        foreach (var pl in po.Lines)
        {
            var dl = doc.Lines.Where(x => x.ItemId == pl.ItemId).ToList();
            if (dl.Count == 0) continue;
            pl.IssuedQty += dl.Sum(x => x.Quantity); pl.Cost += dl.Sum(x => x.Amount);
        }
        po.MaterialCost = po.Lines.Sum(x => x.Cost);
        if (po.Status == ProductionStatus.Released) po.Status = ProductionStatus.InProgress;
        r.Status = MaterialRequestStatus.Issued; r.IssuedAt = DateTime.Now; r.IssuedByName = _user.Name; r.InventoryDocId = doc.Id;
        await _db.SaveChangesAsync();
        await _notify.NotifyAsync(new[] { AppRoles.Production, AppRoles.Admin }, r.RequestedById, $"Phiếu {r.Number}: kho đã xuất NVL, đang vận chuyển về xưởng", $"Lệnh {po.Number} · phiếu kho {doc.Number} – xưởng xác nhận khi nhận hàng", $"/Material/Details/{r.Id}", "info", "MES", _user.Id);
        return doc;
    }

    /// <summary>Xưởng xác nhận đã nhận; chênh lệch so với số kho xuất được ghi lại</summary>
    public async Task ReceiveAsync(int id, IDictionary<int, decimal>? qtyByLine = null)
    {
        var r = await LoadAsync(id);
        if (r.Kind != MaterialRequestKind.Issue || r.Status != MaterialRequestStatus.Issued) throw new BusinessException("Chỉ xác nhận nhận cho phiếu kho đã xuất.");
        var diff = new List<string>();
        foreach (var l in r.Lines)
        {
            var q = qtyByLine != null && qtyByLine.TryGetValue(l.Id, out var x) ? x : l.IssuedQty;
            if (q < 0 || q > l.IssuedQty) throw new BusinessException($"{l.Item?.Code}: số nhận phải từ 0 đến {l.IssuedQty.ToQty()}.");
            l.ReceivedQty = q;
            if (q != l.IssuedQty) diff.Add($"{l.Item?.Code} nhận {q.ToQty()}/{l.IssuedQty.ToQty()}");
        }
        r.Status = MaterialRequestStatus.Received; r.ReceivedAt = DateTime.Now; r.ReceivedByName = _user.Name;
        if (diff.Count > 0) r.Note = string.Join("; ", new[] { r.Note, "Chênh lệch khi nhận: " + string.Join(", ", diff) }.Where(s => !string.IsNullOrWhiteSpace(s)));
        await _db.SaveChangesAsync();
        if (diff.Count > 0) await _notify.NotifyAsync(new[] { AppRoles.Warehouse, AppRoles.Admin }, null, $"Phiếu {r.Number}: xưởng nhận thiếu so với kho xuất", string.Join(", ", diff), $"/Material/Details/{r.Id}", "warning", "MES", _user.Id);
    }

    /// <summary>Kho nhận NVL xưởng trả về: nhập kho, giảm số đã xuất của lệnh và giá trị NVL tính vào giá thành</summary>
    public async Task AcceptReturnAsync(int id)
    {
        var r = await LoadAsync(id);
        if (r.Kind != MaterialRequestKind.Return || r.Status != MaterialRequestStatus.Pending) throw new BusinessException("Chỉ nhận phiếu trả đang chờ kho xác nhận.");
        var po = await LoadOrderAsync(r.ProductionOrderId);
        InventoryDoc? last = null;
        foreach (var l in r.Lines)
        {
            var pl = po.Lines.First(x => x.ItemId == l.ItemId);
            last = await _mfg.ReturnMaterialAsync(po, pl.Id, l.Qty, DateTime.Today);
            l.IssuedQty = l.Qty; l.ReceivedQty = l.Qty;
        }
        r.Status = MaterialRequestStatus.Received; r.ReceivedAt = DateTime.Now; r.ReceivedByName = _user.Name; r.InventoryDocId = last?.Id;
        await _db.SaveChangesAsync();
    }
}

public record WasteLine(ProductionOrder Order, Item Item, decimal Norm, decimal Net, decimal Variance, decimal VariancePct, bool Over);
public record ScrapRow(string Name, decimal Good, decimal Scrap, int Count)
{
    public decimal Rate => Good + Scrap == 0 ? 0 : Scrap / (Good + Scrap);
}
public record WasteReport(List<WasteLine> Materials, List<ScrapRow> ByReason, List<ScrapRow> ByOperation, decimal Tolerance);

/// <summary>Hao hụt và phế phẩm: NVL thực tế so với định mức theo sản lượng đạt, phế phẩm theo công đoạn và nguyên nhân</summary>
public class WasteService
{
    public const decimal DefaultTolerancePct = 5;
    private readonly ErpDbContext _db;
    public WasteService(ErpDbContext db) => _db = db;

    public async Task<WasteReport> ReportAsync(DateTime from, DateTime to, decimal tolerancePct = DefaultTolerancePct)
    {
        var end = to.Date.AddDays(1);
        var done = new[] { ProductionStatus.Completed, ProductionStatus.Closed };
        var orders = await _db.ProductionOrders.AsNoTracking().Include(p => p.Item).Include(p => p.Lines).ThenInclude(l => l.Item)
            .Where(p => done.Contains(p.Status) && p.CompletedDate >= from.Date && p.CompletedDate < end).OrderBy(p => p.CompletedDate).ToListAsync();
        var mats = new List<WasteLine>();
        foreach (var po in orders.Where(o => o.Quantity > 0 && o.CompletedQty > 0))
            foreach (var l in po.Lines)
            {
                var norm = Math.Round(l.RequiredQty / po.Quantity * po.CompletedQty, 3);
                var variance = l.IssuedQty - norm;
                var pct = norm == 0 ? 0 : Math.Round(variance / norm * 100, 1);
                mats.Add(new WasteLine(po, l.Item!, norm, l.IssuedQty, variance, pct, pct > tolerancePct));
            }
        var outs = await _db.ProductionOutputs.AsNoTracking().Include(o => o.ScrapReason).Include(o => o.Operation).Where(o => o.Date >= from.Date && o.Date < end).ToListAsync();
        var byReason = outs.Where(o => o.ScrapQty > 0).GroupBy(o => o.ScrapReason?.Name ?? "(chưa ghi nguyên nhân)").Select(g => new ScrapRow(g.Key, 0, g.Sum(o => o.ScrapQty), g.Count())).OrderByDescending(r => r.Scrap).ToList();
        var byOp = outs.GroupBy(o => o.Operation?.Name ?? "(không theo công đoạn)").Select(g => new ScrapRow(g.Key, g.Sum(o => o.GoodQty), g.Sum(o => o.ScrapQty), g.Count())).Where(r => r.Scrap > 0).OrderByDescending(r => r.Scrap).ToList();
        return new WasteReport(mats.OrderByDescending(m => m.Over).ThenByDescending(m => m.VariancePct).ToList(), byReason, byOp, tolerancePct);
    }
}
