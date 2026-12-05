using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Một dòng giá khung cần điều chỉnh vì giá giấy đã đổi</summary>
public record EscalationProposal(ContractLine Line, decimal Basis, decimal NewBasis, decimal Delta, decimal ChangePct, decimal NewPrice, int OpenOrders);

/// <summary>
/// Trượt giá hợp đồng theo giá giấy: dòng giá khung gắn với một báo giá bao bì. Tính lại báo giá đó theo giá giấy hiện hành,
/// chênh lệch giá chào so với mốc gần nhất được cộng vào giá khung (giữ nguyên tỷ lệ lợi nhuận của báo giá). Chỉ đề xuất khi vượt ngưỡng; người có thẩm quyền áp dụng.
/// Đơn đã đặt giữ giá cũ, chỉ đơn mới theo giá khung mới.
/// </summary>
public class ContractEscalationService
{
    private readonly ErpDbContext _db; private readonly PackagingService _pack; private readonly SettingsService _set; private readonly CurrentUser _user;
    public ContractEscalationService(ErpDbContext db, PackagingService pack, SettingsService set, CurrentUser user) { _db = db; _pack = pack; _set = set; _user = user; }

    public async Task<decimal> ThresholdAsync() => await _set.DecAsync("Pack.EscalationThresholdPct", 3);

    private static PackQuote Copy(PackQuote q) => new()
    {
        LengthMm = q.LengthMm, WidthMm = q.WidthMm, HeightMm = q.HeightMm, FluteId = q.FluteId, LinerPaperId = q.LinerPaperId, MediumPaperId = q.MediumPaperId, Colors = q.Colors, DieCut = q.DieCut, Glued = q.Glued,
        Quantity = q.Quantity, UseStageWaste = q.UseStageWaste, WastePct = q.WastePct, MarginPct = q.MarginPct, ToolingCost = q.ToolingCost, ToolId = q.ToolId
    };

    public async Task<List<EscalationProposal>> ProposalsAsync(bool all = false)
    {
        var th = await ThresholdAsync();
        var lines = await _db.ContractLines.Include(l => l.Contract).ThenInclude(c => c!.Partner).Include(l => l.Item).Include(l => l.PackQuote).AsNoTracking()
            .Where(l => l.PackQuoteId != null && l.Contract!.Status == ContractStatus.Active && l.Contract.Type == ContractType.Sale).OrderBy(l => l.Contract!.Number).ToListAsync();
        var res = new List<EscalationProposal>();
        foreach (var l in lines)
        {
            var basis = l.BasisPrice > 0 ? l.BasisPrice : l.PackQuote!.UnitPrice;
            if (basis <= 0) continue;
            PackCost c;
            try { c = await _pack.ComputeAsync(Copy(l.PackQuote!)); } catch (BusinessException) { continue; }
            var delta = Math.Round(c.UnitPrice - basis, 0); var pct = Math.Round(delta / basis * 100m, 2);
            if (!all && Math.Abs(pct) < th) continue;
            var open = await _db.SalesOrderLines.CountAsync(x => x.ItemId == l.ItemId && x.SalesOrder!.ContractId == l.ContractId && (x.SalesOrder.Status == SoStatus.Confirmed || x.SalesOrder.Status == SoStatus.PartiallyDelivered));
            res.Add(new EscalationProposal(l, basis, c.UnitPrice, delta, pct, Math.Max(0, l.UnitPrice + delta), open));
        }
        return res;
    }

    public async Task<ContractLine> LinkQuoteAsync(int lineId, int? quoteId)
    {
        var l = await _db.ContractLines.Include(x => x.Contract).FirstOrDefaultAsync(x => x.Id == lineId) ?? throw new BusinessException("Không tìm thấy dòng giá khung.");
        if (quoteId == null) { l.PackQuoteId = null; l.BasisPrice = 0; await _db.SaveChangesAsync(); return l; }
        var q = await _db.PackQuotes.FindAsync(quoteId) ?? throw new BusinessException("Không tìm thấy báo giá bao bì.");
        if (l.Contract!.Type != ContractType.Sale) throw new BusinessException("Chỉ hợp đồng bán gắn báo giá bao bì.");
        if (q.CustomerId != l.Contract.PartnerId) throw new BusinessException("Báo giá thuộc khách hàng khác với hợp đồng.");
        if (q.ItemId != l.ItemId) throw new BusinessException("Báo giá không cùng mặt hàng với dòng giá khung (chuyển báo giá thành đơn bán để có mặt hàng).");
        l.PackQuoteId = q.Id; l.BasisPrice = q.UnitPrice;
        await _db.SaveChangesAsync(); return l;
    }

    public async Task<ContractPriceChange> ApplyAsync(int lineId)
    {
        var l = await _db.ContractLines.Include(x => x.Item).FirstOrDefaultAsync(x => x.Id == lineId) ?? throw new BusinessException("Không tìm thấy dòng giá khung.");
        var p = (await ProposalsAsync(all: true)).FirstOrDefault(x => x.Line.Id == lineId) ?? throw new BusinessException("Dòng giá khung chưa gắn báo giá căn cứ hoặc hợp đồng không còn hiệu lực.");
        if (p.Delta == 0) throw new BusinessException("Giá giấy không làm đổi giá chào, không cần điều chỉnh.");
        var ch = new ContractPriceChange { ContractLineId = l.Id, OldPrice = l.UnitPrice, NewPrice = p.NewPrice, OldBasis = p.Basis, NewBasis = p.NewBasis, ChangedBy = _user.Name,
            Reason = $"Giá giấy đổi: giá chào căn cứ {p.Basis:N0} → {p.NewBasis:N0} ({p.ChangePct:+0.##;-0.##}%)" };
        l.UnitPrice = p.NewPrice; l.BasisPrice = p.NewBasis;
        _db.ContractPriceChanges.Add(ch); await _db.SaveChangesAsync();
        return ch;
    }
}
