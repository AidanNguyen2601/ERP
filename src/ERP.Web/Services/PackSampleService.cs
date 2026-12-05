using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

public record SampleStats(int Total, int Open, int Approved, int Rejected, decimal FirstTimeApprovalPct, decimal AvgLeadDays, int Converted, decimal Cost, decimal Fee);

/// <summary>Quy trình mẫu / chạy thử: yêu cầu → làm xong → gửi khách → khách duyệt hoặc không duyệt (làm lại thành lần mẫu mới). Mẫu đã duyệt là căn cứ chuyển báo giá thành đơn.</summary>
public class PackSampleService
{
    private readonly ErpDbContext _db; private readonly CurrentUser _user;
    public PackSampleService(ErpDbContext db, CurrentUser user) { _db = db; _user = user; }

    public async Task<string> NextNumberAsync(DateTime date) => await DocNumbers.NextAsync(_db.PackSamples.Select(x => x.Number), "MAU", date);

    public async Task<PackSample> CreateAsync(PackSample m)
    {
        if (m.CustomerId == null || !await _db.Partners.AnyAsync(p => p.Id == m.CustomerId && p.IsCustomer)) throw new BusinessException("Chọn khách hàng.");
        if (m.QuoteId != null)
        {
            var q = await _db.PackQuotes.FindAsync(m.QuoteId) ?? throw new BusinessException("Không tìm thấy báo giá bao bì.");
            if (q.CustomerId != m.CustomerId) throw new BusinessException("Báo giá thuộc khách hàng khác.");
            if (string.IsNullOrWhiteSpace(m.ProductName)) m.ProductName = q.ProductName;
        }
        if (m.DueDate.Date < m.Date.Date) throw new BusinessException("Hạn gửi mẫu không được trước ngày yêu cầu.");
        m.Number = await NextNumberAsync(m.Date); m.Status = SampleStatus.Requested; m.Revision = 1; m.CreatedById = _user.Id;
        _db.PackSamples.Add(m); await _db.SaveChangesAsync(); return m;
    }

    private async Task<PackSample> GetAsync(int id) => await _db.PackSamples.FindAsync(id) ?? throw new BusinessException("Không tìm thấy phiếu mẫu.");

    public async Task<PackSample> MadeAsync(int id, DateTime date, decimal cost)
    {
        var s = await GetAsync(id); if (s.Status != SampleStatus.Requested) throw new BusinessException("Chỉ ghi làm xong cho phiếu đang chờ làm mẫu.");
        if (cost < 0) throw new BusinessException("Chi phí không âm.");
        s.Status = SampleStatus.Made; s.MadeDate = date.Date; s.Cost = Math.Round(cost, 0); await _db.SaveChangesAsync(); return s;
    }

    public async Task<PackSample> SendAsync(int id, DateTime date)
    {
        var s = await GetAsync(id); if (s.Status != SampleStatus.Made) throw new BusinessException("Mẫu phải làm xong mới gửi khách.");
        if (date.Date < (s.MadeDate ?? s.Date).Date) throw new BusinessException("Ngày gửi không được trước ngày làm xong.");
        s.Status = SampleStatus.Sent; s.SentDate = date.Date; await _db.SaveChangesAsync(); return s;
    }

    public async Task<PackSample> ApproveAsync(int id, DateTime date, string? approvedBy, string? specNote)
    {
        var s = await GetAsync(id); if (s.Status != SampleStatus.Sent) throw new BusinessException("Chỉ ghi khách duyệt cho mẫu đã gửi.");
        if (string.IsNullOrWhiteSpace(specNote)) throw new BusinessException("Ghi thông số chuẩn khách đã duyệt (kích thước, màu, vật liệu...) để sản xuất đối chiếu.");
        s.Status = SampleStatus.Approved; s.DecisionDate = date.Date; s.ApprovedBy = approvedBy?.Trim(); s.SpecNote = specNote.Trim(); await _db.SaveChangesAsync(); return s;
    }

    /// <summary>Khách không duyệt: ghi lý do; tùy chọn lập luôn lần làm mẫu kế tiếp</summary>
    public async Task<PackSample?> RejectAsync(int id, DateTime date, string reason, bool remake)
    {
        var s = await GetAsync(id); if (s.Status != SampleStatus.Sent) throw new BusinessException("Chỉ ghi không duyệt cho mẫu đã gửi.");
        if (string.IsNullOrWhiteSpace(reason)) throw new BusinessException("Nhập lý do khách không duyệt.");
        s.Status = SampleStatus.Rejected; s.DecisionDate = date.Date; s.Feedback = reason.Trim();
        PackSample? next = null;
        if (remake)
        {
            next = new PackSample { Date = date.Date, DueDate = date.Date.AddDays(5), CustomerId = s.CustomerId, QuoteId = s.QuoteId, ProductName = s.ProductName, Qty = s.Qty, Revision = s.Revision + 1, ParentId = s.Id, Note = $"Làm lại theo góp ý: {s.Feedback}", CreatedById = _user.Id };
            next.Number = await NextNumberAsync(date); _db.PackSamples.Add(next);
        }
        await _db.SaveChangesAsync(); return next;
    }

    public async Task<PackSample> CancelAsync(int id)
    {
        var s = await GetAsync(id); if (!s.Open) throw new BusinessException("Phiếu mẫu đã kết thúc.");
        s.Status = SampleStatus.Cancelled; await _db.SaveChangesAsync(); return s;
    }

    public Task<bool> HasApprovedAsync(int quoteId) => _db.PackSamples.AnyAsync(s => s.QuoteId == quoteId && s.Status == SampleStatus.Approved);

    public async Task<SampleStats> StatsAsync(DateTime from, DateTime to)
    {
        var rows = await _db.PackSamples.AsNoTracking().Include(s => s.Quote).Where(s => s.Date >= from.Date && s.Date <= to.Date && s.Status != SampleStatus.Cancelled).ToListAsync();
        var decided = rows.Where(s => s.Status is SampleStatus.Approved or SampleStatus.Rejected).ToList();
        var first = decided.Where(s => s.Revision == 1).ToList();
        var appr = rows.Where(s => s.Status == SampleStatus.Approved && s.DecisionDate != null).ToList();
        return new SampleStats(rows.Count, rows.Count(s => s.Open), rows.Count(s => s.Status == SampleStatus.Approved), rows.Count(s => s.Status == SampleStatus.Rejected),
            first.Count == 0 ? 0 : Math.Round(first.Count(s => s.Status == SampleStatus.Approved) * 100m / first.Count, 1),
            appr.Count == 0 ? 0 : Math.Round((decimal)appr.Average(s => (s.DecisionDate!.Value.Date - s.Date.Date).TotalDays), 1),
            rows.Count(s => s.Status == SampleStatus.Approved && s.Quote?.Status == PackQuoteStatus.Converted), rows.Sum(s => s.Cost), rows.Sum(s => s.Fee));
    }
}
