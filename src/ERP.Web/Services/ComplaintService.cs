using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Khiếu nại chất lượng: truy vết lô, kiểm tra điều kiện xử lý, tổng hợp lô giấy bị khiếu nại nhiều lần</summary>
public class ComplaintService
{
    private readonly ErpDbContext _db; private readonly TraceService _trace;
    public ComplaintService(ErpDbContext db, TraceService trace) { _db = db; _trace = trace; }

    public async Task<string> NextNumberAsync(DateTime date) =>
        await DocNumbers.NextAsync(_db.QualityComplaints.Select(x => x.Number), "KN", date);

    /// <summary>Truy vết lô thành phẩm: gắn lệnh sản xuất và ghi lại các lô giấy đã dùng. Trả về false khi không tìm thấy lô.</summary>
    public async Task<bool> TraceAsync(QualityComplaint c)
    {
        var lot = (c.LotNo ?? "").Trim();
        foreach (var old in await _db.QualityComplaintLots.Where(l => l.ComplaintId == c.Id).ToListAsync()) _db.QualityComplaintLots.Remove(old);
        c.ProductionOrderId = null;
        if (lot.Length == 0) return false;
        var r = await _trace.TraceAsync(lot);
        var code = c.ItemId == null ? null : await _db.Items.Where(i => i.Id == c.ItemId).Select(i => i.Code).FirstOrDefaultAsync();
        var fg = r.Batches.FirstOrDefault(b => code == null || b.ItemCode == code) ?? r.Batches.FirstOrDefault();
        if (fg == null) return false;
        c.ProductionOrderId = fg.OrderId; c.TracedAt = DateTime.Now;
        if (c.ItemId == null) c.ItemId = await _db.Items.Where(i => i.Code == fg.ItemCode).Select(i => (int?)i.Id).FirstOrDefaultAsync();
        foreach (var m in r.Materials.GroupBy(m => (m.ItemCode, m.LotNo)).Select(g => g.First()))
            _db.QualityComplaintLots.Add(new QualityComplaintLot { Complaint = c, ItemCode = m.ItemCode, ItemName = m.ItemName, LotNo = m.LotNo, Supplier = m.Supplier });
        return true;
    }

    /// <summary>Kiểm tra trước khi chuyển sang Đã xử lý / Đã đóng</summary>
    public async Task ValidateResolvedAsync(QualityComplaint c)
    {
        if (c.DefectQty > 0 && c.DeliveredQty > 0 && c.DefectQty > c.DeliveredQty) throw new BusinessException("Số lượng lỗi lớn hơn số lượng đã giao.");
        if (string.IsNullOrWhiteSpace(c.RootCause) || c.Cause == ComplaintCause.Unknown) throw new BusinessException("Ghi nhóm nguyên nhân và nguyên nhân gốc trước khi kết thúc xử lý.");
        if (string.IsNullOrWhiteSpace(c.CorrectiveAction)) throw new BusinessException("Ghi hành động khắc phục, phòng ngừa.");
        if (c.Resolution == ComplaintResolution.Pending) throw new BusinessException("Chọn cách xử lý với khách hàng.");
        if (c.Resolution is ComplaintResolution.Credit or ComplaintResolution.Discount)
        {
            if (c.CreditNoteId == null) throw new BusinessException("Cách xử lý này cần gắn chứng từ điều chỉnh giảm (hàng bán bị trả lại hoặc giảm giá).");
            var n = await _db.SalesCreditNotes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == c.CreditNoteId) ?? throw new BusinessException("Không tìm thấy chứng từ điều chỉnh giảm.");
            if (n.CustomerId != c.CustomerId) throw new BusinessException("Chứng từ điều chỉnh giảm không thuộc khách hàng này.");
            if (n.Status != DocStatus.Posted) throw new BusinessException("Chứng từ điều chỉnh giảm đã bị hủy.");
        }
    }

    public record LotHit(string ItemCode, string ItemName, string LotNo, string? Supplier, int Complaints, decimal DefectQty, decimal LossAmount);

    /// <summary>Lô NVL gắn với từ hai khiếu nại trở lên (hoặc mọi lô khi minCount = 1): căn cứ đòi nhà cung cấp</summary>
    public async Task<List<LotHit>> LotHitsAsync(DateTime from, DateTime to, int minCount = 1)
    {
        var rows = await _db.QualityComplaintLots.AsNoTracking().Where(l => l.Complaint!.Date >= from && l.Complaint.Date <= to && l.Complaint.Status != ComplaintStatus.Rejected)
            .Select(l => new { l.ItemCode, l.ItemName, l.LotNo, l.Supplier, l.ComplaintId, l.Complaint!.DefectQty, l.Complaint.LossAmount }).ToListAsync();
        return rows.GroupBy(r => (r.ItemCode, r.LotNo)).Select(g => new LotHit(g.Key.ItemCode, g.First().ItemName, g.Key.LotNo, g.Select(x => x.Supplier).FirstOrDefault(s => s != null), g.Select(x => x.ComplaintId).Distinct().Count(), g.GroupBy(x => x.ComplaintId).Sum(x => x.First().DefectQty), g.GroupBy(x => x.ComplaintId).Sum(x => x.First().LossAmount)))
            .Where(h => h.Complaints >= minCount).OrderByDescending(h => h.Complaints).ThenByDescending(h => h.DefectQty).ToList();
    }
}
