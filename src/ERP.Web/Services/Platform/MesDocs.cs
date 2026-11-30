using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Kiểm soát tài liệu: bản vẽ, SOP, công thức, tiêu chuẩn có phiên bản, soạn – gửi duyệt – phê duyệt, hiệu lực theo ngày</summary>
public class DocControlService
{
    private readonly ErpDbContext _db; private readonly CurrentUser _user; private readonly NotificationService _notify;
    public DocControlService(ErpDbContext db, CurrentUser user, NotificationService notify) { _db = db; _user = user; _notify = notify; }
    private bool IsAdmin => _user.Principal?.IsInRole(AppRoles.Admin) == true;

    private async Task<ControlledDoc> LoadAsync(int id) => await _db.ControlledDocs.FindAsync(id) ?? throw new BusinessException("Không tìm thấy tài liệu.");

    private static void Validate(ControlledDoc d)
    {
        d.Code = (d.Code ?? "").Trim().ToUpperInvariant(); d.Title = (d.Title ?? "").Trim();
        if (d.Code.Length == 0 || d.Title.Length == 0) throw new BusinessException("Nhập mã và tiêu đề tài liệu.");
        if (d.Version < 1) d.Version = 1;
        if (d.EffectiveFrom != null && d.EffectiveTo != null && d.EffectiveTo < d.EffectiveFrom) throw new BusinessException("Hiệu lực đến phải sau hiệu lực từ.");
    }

    public async Task<ControlledDoc> SaveAsync(int? id, ControlledDoc input)
    {
        Validate(input);
        var d = id == null ? new ControlledDoc { AuthorId = _user.Id, AuthorName = _user.Name } : await LoadAsync(id.Value);
        if (d.Status is not (ControlledDocStatus.Draft or ControlledDocStatus.Rejected)) throw new BusinessException("Chỉ sửa tài liệu đang soạn thảo hoặc bị từ chối; muốn thay đổi hãy tạo phiên bản mới.");
        if (await _db.ControlledDocs.AnyAsync(x => x.Code == input.Code && x.Version == input.Version && x.Id != (id ?? 0))) throw new BusinessException("Mã tài liệu và phiên bản đã tồn tại.");
        d.Code = input.Code; d.Title = input.Title; d.Kind = input.Kind; d.Version = input.Version; d.ItemId = input.ItemId; d.SopId = input.SopId; d.BomId = input.BomId; d.Link = input.Link; d.Note = input.Note;
        d.EffectiveFrom = input.EffectiveFrom; d.EffectiveTo = input.EffectiveTo;
        if (id == null) _db.ControlledDocs.Add(d);
        await _db.SaveChangesAsync();
        return d;
    }

    public async Task<ControlledDoc> NewVersionAsync(int fromId)
    {
        var o = await LoadAsync(fromId);
        var max = await _db.ControlledDocs.Where(x => x.Code == o.Code).MaxAsync(x => x.Version);
        if (await _db.ControlledDocs.AnyAsync(x => x.Code == o.Code && x.Version == max && (x.Status == ControlledDocStatus.Draft || x.Status == ControlledDocStatus.Pending))) throw new BusinessException("Đã có phiên bản đang soạn thảo hoặc chờ duyệt.");
        var n = new ControlledDoc { Code = o.Code, Title = o.Title, Kind = o.Kind, Version = max + 1, ItemId = o.ItemId, SopId = o.SopId, BomId = o.BomId, Link = o.Link, Note = null, AuthorId = _user.Id, AuthorName = _user.Name };
        _db.ControlledDocs.Add(n);
        await _db.SaveChangesAsync();
        return n;
    }

    public async Task SubmitAsync(int id)
    {
        var d = await LoadAsync(id);
        if (d.Status is not (ControlledDocStatus.Draft or ControlledDocStatus.Rejected)) throw new BusinessException("Chỉ gửi duyệt tài liệu đang soạn thảo.");
        if (string.IsNullOrWhiteSpace(d.Link) && string.IsNullOrWhiteSpace(d.Note)) throw new BusinessException("Ghi đường dẫn tệp hoặc nội dung thay đổi trước khi gửi duyệt.");
        d.Status = ControlledDocStatus.Pending; d.SubmittedAt = DateTime.Now; d.RejectReason = null;
        await _db.SaveChangesAsync();
        await _notify.NotifyAsync(new[] { AppRoles.Quality, AppRoles.Director, AppRoles.Admin }, null, $"Tài liệu {d.Code} v{d.Version} chờ phê duyệt", d.Title, $"/Docs/Details/{d.Id}", "info", "MES", _user.Id);
    }

    /// <summary>Phê duyệt: người soạn không tự duyệt (trừ quản trị); phiên bản đang hiệu lực trước đó hết hiệu lực từ ngày liền trước</summary>
    public async Task ApproveAsync(int id, DateTime? effectiveFrom)
    {
        var d = await LoadAsync(id);
        if (d.Status != ControlledDocStatus.Pending) throw new BusinessException("Chỉ phê duyệt tài liệu đang chờ duyệt.");
        if (d.AuthorId != null && d.AuthorId == _user.Id && !IsAdmin) throw new BusinessException("Người soạn tài liệu không được tự phê duyệt.");
        var from = (effectiveFrom ?? d.EffectiveFrom ?? DateTime.Today).Date;
        d.Status = ControlledDocStatus.Approved; d.ApprovedAt = DateTime.Now; d.ApprovedById = _user.Id; d.ApprovedByName = _user.Name; d.EffectiveFrom = from;
        foreach (var o in await _db.ControlledDocs.Where(x => x.Code == d.Code && x.Id != d.Id && x.Status == ControlledDocStatus.Approved).ToListAsync())
        {
            o.EffectiveTo = from.AddDays(-1) < (o.EffectiveFrom ?? DateTime.MinValue) ? o.EffectiveFrom : from.AddDays(-1);
            if (o.EffectiveTo < DateTime.Today) o.Status = ControlledDocStatus.Obsolete;
        }
        await _db.SaveChangesAsync();
        if (d.AuthorId != null) await _notify.NotifyAsync(Array.Empty<string?>(), d.AuthorId, $"Tài liệu {d.Code} v{d.Version} đã được phê duyệt", $"Hiệu lực từ {from:dd/MM/yyyy}", $"/Docs/Details/{d.Id}", "info", "MES");
    }

    public async Task RejectAsync(int id, string? reason)
    {
        var d = await LoadAsync(id);
        if (d.Status != ControlledDocStatus.Pending) throw new BusinessException("Chỉ từ chối tài liệu đang chờ duyệt.");
        if (string.IsNullOrWhiteSpace(reason)) throw new BusinessException("Nhập lý do từ chối.");
        d.Status = ControlledDocStatus.Rejected; d.RejectReason = reason.Trim();
        await _db.SaveChangesAsync();
        if (d.AuthorId != null) await _notify.NotifyAsync(Array.Empty<string?>(), d.AuthorId, $"Tài liệu {d.Code} v{d.Version} bị từ chối", d.RejectReason, $"/Docs/Details/{d.Id}", "warning", "MES");
    }

    public async Task ObsoleteAsync(int id)
    {
        var d = await LoadAsync(id);
        if (d.Status != ControlledDocStatus.Approved) throw new BusinessException("Chỉ ngừng hiệu lực tài liệu đã phê duyệt.");
        d.Status = ControlledDocStatus.Obsolete; d.EffectiveTo = DateTime.Today;
        await _db.SaveChangesAsync();
    }

    /// <summary>Phiên bản đang hiệu lực của một mã tài liệu tại một ngày</summary>
    public async Task<ControlledDoc?> EffectiveAsync(string code, DateTime? on = null)
    {
        var d = (on ?? DateTime.Today).Date;
        return (await _db.ControlledDocs.AsNoTracking().Where(x => x.Code == code && (x.Status == ControlledDocStatus.Approved || x.Status == ControlledDocStatus.Obsolete)).ToListAsync())
            .Where(x => x.ApprovedAt != null && (x.EffectiveFrom == null || x.EffectiveFrom <= d) && (x.EffectiveTo == null || x.EffectiveTo >= d)).OrderByDescending(x => x.Version).FirstOrDefault();
    }
}

public record EbrMaterial(string ItemCode, string ItemName, string? Lot, decimal Qty, string Source, string? Supplier, string? Doc);
public record EbrCheck(bool Ok, bool Blocking, string Text);
public class EbrRecord
{
    public ProductionOrder Order = null!; public Bom? Bom; public string? BomCode; public int? BomVersion;
    public List<ProductionOrderLine> Lines = new(); public List<EbrMaterial> Materials = new();
    public List<ProductionOperation> Operations = new(); public List<WorkJob> Jobs = new(); public List<ProductionOutput> Outputs = new();
    public List<ProcessReading> Readings = new(); public List<QcInspection> Inspections = new(); public List<QcNonconformance> Ncrs = new();
    public List<CcpDeviation> Deviations = new(); public List<LotHold> Holds = new(); public List<ResourceStatusLog> Downtime = new();
    public List<WorkTimeEntry> Crew = new(); public List<SopAck> Acks = new(); public List<MaterialRequest> Requests = new();
    public List<EbrCheck> Checks = new(); public EbrApproval? Approval; public string Hash = ""; public bool ChangedAfterSign;
}

/// <summary>Hồ sơ lô điện tử (eBR): gom toàn bộ dữ liệu của một lệnh sản xuất, kiểm tra đủ điều kiện ký duyệt và ký bằng dấu vân tay dữ liệu</summary>
public class EbrService
{
    private readonly ErpDbContext _db; private readonly CurrentUser _user;
    public EbrService(ErpDbContext db, CurrentUser user) { _db = db; _user = user; }

    public async Task<EbrRecord> CompileAsync(int orderId)
    {
        var po = await _db.ProductionOrders.AsNoTracking().Include(p => p.Item).Include(p => p.SalesOrder).Include(p => p.Lines).ThenInclude(l => l.Item).Include(p => p.Operations).ThenInclude(o => o.WorkCenter)
            .AsSplitQuery().FirstOrDefaultAsync(p => p.Id == orderId) ?? throw new BusinessException("Không tìm thấy lệnh sản xuất.");
        var r = new EbrRecord { Order = po, Lines = po.Lines.ToList(), Operations = po.Operations.OrderBy(o => o.Seq).ToList() };
        if (po.BomId != null) { r.Bom = await _db.Boms.AsNoTracking().FirstOrDefaultAsync(b => b.Id == po.BomId); r.BomCode = r.Bom?.Code; r.BomVersion = r.Bom?.VersionNo; }
        r.Jobs = await _db.WorkJobs.AsNoTracking().Include(j => j.Operation).Include(j => j.WorkCenter).Where(j => j.ProductionOrderId == orderId && j.Status != WorkJobStatus.Cancelled).OrderBy(j => j.Operation!.Seq).ThenBy(j => j.BatchNo).ToListAsync();
        r.Outputs = await _db.ProductionOutputs.AsNoTracking().Include(o => o.WorkCenter).Include(o => o.Operation).Include(o => o.ScrapReason).Where(o => o.ProductionOrderId == orderId).OrderBy(o => o.Date).ThenBy(o => o.Id).ToListAsync();
        r.Readings = await _db.ProcessReadings.AsNoTracking().Include(x => x.WorkCenter).Where(x => x.ProductionOrderId == orderId).OrderBy(x => x.At).ToListAsync();
        r.Inspections = await _db.QcInspections.AsNoTracking().Where(i => i.Origin == DocOrigin.Production && i.OriginId == orderId).OrderBy(i => i.Date).ThenBy(i => i.Id).ToListAsync();
        var inspIds = r.Inspections.Select(i => i.Id).ToList();
        r.Ncrs = await _db.QcNonconformances.AsNoTracking().Where(n => n.InspectionId != null && inspIds.Contains(n.InspectionId.Value)).ToListAsync();
        r.Deviations = await _db.CcpDeviations.AsNoTracking().Include(d => d.WorkCenter).Where(d => d.ProductionOrderId == orderId).OrderBy(d => d.OpenedAt).ToListAsync();
        var lots = r.Jobs.Where(j => j.LotNo != null).Select(j => j.LotNo!).Distinct().ToList();
        r.Holds = await _db.LotHolds.AsNoTracking().Where(h => lots.Contains(h.LotNo)).OrderBy(h => h.HeldAt).ToListAsync();
        r.Crew = await _db.WorkTimeEntries.AsNoTracking().Include(w => w.Employee).Where(w => w.ProductionOrderId == orderId).OrderBy(w => w.StartAt).ToListAsync();
        var jobIds = r.Jobs.Select(j => j.Id).ToList();
        r.Acks = await _db.SopAcks.AsNoTracking().Include(a => a.Sop).Include(a => a.WorkJob).Where(a => jobIds.Contains(a.WorkJobId)).OrderBy(a => a.At).ToListAsync();
        r.Requests = await _db.MaterialRequests.AsNoTracking().Include(m => m.Lines).ThenInclude(l => l.Item).Where(m => m.ProductionOrderId == orderId).OrderBy(m => m.RequestedAt).ToListAsync();
        // thời gian dừng máy trên các chuyền của lệnh trong thời gian chạy lệnh
        var wcIds = r.Operations.Where(o => o.WorkCenterId != null).Select(o => o.WorkCenterId!.Value).Concat(r.Jobs.Where(j => j.WorkCenterId != null).Select(j => j.WorkCenterId!.Value)).Distinct().ToList();
        var start = new[] { r.Outputs.Select(o => (DateTime?)o.Date).Min(), r.Jobs.Select(j => j.StartedAt).Min(), po.StartDate }.Where(d => d != null).Min()!.Value.Date;
        var end = (po.CompletedDate ?? r.Outputs.Select(o => (DateTime?)o.Date).Max() ?? DateTime.Today).Date.AddDays(1);
        r.Downtime = await _db.ResourceStatusLogs.AsNoTracking().Include(l => l.WorkCenter).Include(l => l.DowntimeReason).Where(l => wcIds.Contains(l.WorkCenterId) && l.StartedAt < end && (l.EndedAt == null || l.EndedAt >= start) && l.State != ResourceState.Waiting).OrderBy(l => l.StartedAt).ToListAsync();
        // vật tư đã dùng: liên kết theo mẻ và phiếu xuất kho cho lệnh
        var links = await _db.LotLinks.AsNoTracking().Where(l => l.ProductionOrderId == orderId).ToListAsync();
        var issues = await _db.StockLotMoves.AsNoTracking().Where(m => m.Quantity < 0 && m.OriginRef == po.Number).ToListAsync();
        var rows = new List<(int ItemId, string Lot, decimal Qty, string Source, string? Doc)>();
        foreach (var l in links) rows.Add((l.ItemId, l.RmLotNo, l.Qty, l.FgLotNo != null ? "Theo mẻ " + l.FgLotNo + " (" + l.Source + ")" : "Theo lệnh (" + l.Source + ")", null));
        var covered = links.Select(l => (l.ItemId, l.RmLotNo)).ToHashSet();
        foreach (var m in issues.Where(m => m.ItemId != po.ItemId && !covered.Contains((m.ItemId, m.LotNo)))) rows.Add((m.ItemId, m.LotNo, -m.Quantity, "Phiếu xuất kho", m.DocNumber));
        var itemIds = rows.Select(x => x.ItemId).Distinct().ToList(); var lotNos = rows.Select(x => x.Lot).Distinct().ToList();
        var items = await _db.Items.AsNoTracking().Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id);
        var stock = await _db.StockLots.AsNoTracking().Where(s => itemIds.Contains(s.ItemId) && lotNos.Contains(s.LotNo)).ToListAsync();
        var pids = stock.Where(s => s.PartnerId != null).Select(s => s.PartnerId!.Value).Distinct().ToList();
        var partners = await _db.Partners.AsNoTracking().Where(p => pids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name);
        r.Materials = rows.Select(x => { var sl = stock.FirstOrDefault(s => s.ItemId == x.ItemId && s.LotNo == x.Lot); return new EbrMaterial(items[x.ItemId].Code, items[x.ItemId].Name, x.Lot, x.Qty, x.Source, sl?.PartnerId != null ? partners.GetValueOrDefault(sl.PartnerId.Value) : null, x.Doc); }).OrderBy(x => x.ItemCode).ThenBy(x => x.Lot).ToList();
        // điều kiện ký duyệt
        void C(bool ok, string text, bool blocking = true) => r.Checks.Add(new EbrCheck(ok, blocking, text));
        C(po.Status is ProductionStatus.Completed or ProductionStatus.Closed, "Lệnh sản xuất đã hoàn thành");
        var openJobs = r.Jobs.Count(j => j.IsOpen); C(openJobs == 0, openJobs == 0 ? "Mọi lệnh việc đã hoàn thành" : $"Còn {openJobs} lệnh việc chưa hoàn thành");
        var draftQc = r.Inspections.Count(i => i.Status == QcStatus.Draft); C(draftQc == 0, draftQc == 0 ? "Mọi phiếu kiểm tra chất lượng đã kết luận" : $"Còn {draftQc} phiếu kiểm tra chưa kết luận");
        var openCcp = r.Deviations.Count(d => d.Open); C(openCcp == 0, openCcp == 0 ? "Không còn sai lệch CCP chưa xử lý" : $"Còn {openCcp} sai lệch CCP chưa xử lý");
        var heldLots = r.Holds.Count(h => h.Active); C(heldLots == 0, heldLots == 0 ? "Không có lô nào đang bị giữ" : $"Còn {heldLots} lô đang bị giữ");
        var openNcr = r.Ncrs.Count(n => n.ClosedAt == null && n.Status != NcrStatus.Closed); C(openNcr == 0, openNcr == 0 ? "Không còn báo cáo không phù hợp (NCR) đang mở" : $"Còn {openNcr} NCR chưa đóng", blocking: false);
        var oos = r.Readings.Count(x => x.OutOfSpec); C(oos == 0, oos == 0 ? "Mọi thông số quy trình trong giới hạn" : $"{oos} lần đo thông số ngoài giới hạn (đã kiểm tra, nhận xét khi ký)", blocking: false);
        r.Hash = HashOf(r);
        r.Approval = await _db.EbrApprovals.AsNoTracking().Where(a => a.ProductionOrderId == orderId).OrderByDescending(a => a.ApprovedAt).FirstOrDefaultAsync();
        r.ChangedAfterSign = r.Approval != null && r.Approval.DataHash != r.Hash;
        return r;
    }

    private static string HashOf(EbrRecord r)
    {
        var sb = new StringBuilder();
        sb.Append(r.Order.Number).Append('|').Append(r.Order.Status).Append('|').Append(r.Order.CompletedQty).Append('|').Append(r.Order.TotalCost).Append('|').Append(r.BomCode).Append(r.BomVersion).Append('\n');
        foreach (var x in r.Lines) sb.Append("L").Append(x.ItemId).Append(':').Append(x.RequiredQty).Append(':').Append(x.IssuedQty).Append('\n');
        foreach (var x in r.Jobs) sb.Append("J").Append(x.Id).Append(':').Append(x.LotNo).Append(':').Append(x.GoodQty).Append(':').Append(x.ScrapQty).Append(':').Append(x.Status).Append('\n');
        foreach (var x in r.Outputs) sb.Append("O").Append(x.Id).Append(':').Append(x.GoodQty).Append(':').Append(x.ScrapQty).Append(':').Append(x.Minutes).Append('\n');
        foreach (var x in r.Readings) sb.Append("P").Append(x.Id).Append(':').Append(x.Value).Append(':').Append(x.OutOfSpec).Append('\n');
        foreach (var x in r.Inspections) sb.Append("Q").Append(x.Id).Append(':').Append(x.Result).Append(':').Append(x.Status).Append(':').Append(x.RejectedQty).Append('\n');
        foreach (var x in r.Deviations) sb.Append("D").Append(x.Id).Append(':').Append(x.Open).Append(':').Append(x.Decision).Append('\n');
        foreach (var x in r.Materials) sb.Append("M").Append(x.ItemCode).Append(':').Append(x.Lot).Append(':').Append(x.Qty).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    public async Task<EbrApproval> SignAsync(int orderId, string? remarks)
    {
        var r = await CompileAsync(orderId);
        var bad = r.Checks.Where(c => !c.Ok && c.Blocking).Select(c => c.Text).ToList();
        if (bad.Count > 0) throw new BusinessException("Chưa đủ điều kiện ký duyệt hồ sơ lô: " + string.Join("; ", bad) + ".");
        if (r.Approval != null && !r.ChangedAfterSign) throw new BusinessException("Hồ sơ lô đã được ký duyệt và dữ liệu không thay đổi.");
        if (r.Readings.Any(x => x.OutOfSpec) && string.IsNullOrWhiteSpace(remarks)) throw new BusinessException("Có thông số ngoài giới hạn: nhập nhận xét khi ký duyệt.");
        var a = new EbrApproval { ProductionOrderId = orderId, ApprovedById = _user.Id, ApprovedByName = _user.Name, Remarks = remarks, DataHash = r.Hash };
        _db.EbrApprovals.Add(a);
        await _db.SaveChangesAsync();
        return a;
    }
}
