using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using ERP.Web.ViewModels;

namespace ERP.Web.Services;

/// <summary>Giá khung và hạn mức theo hợp đồng: điền đơn giá, chặn đặt vượt hạn mức hoặc sai giá khung</summary>
public class ContractTermsService
{
    private readonly ErpDbContext _db;
    public ContractTermsService(ErpDbContext db) => _db = db;

    /// <summary>Số lượng đã đặt theo hợp đồng của từng mặt hàng (không tính đơn đã hủy; bỏ qua đơn đang sửa)</summary>
    public async Task<Dictionary<int, decimal>> UsedAsync(int contractId, bool purchase, int exceptOrderId = 0)
    {
        if (purchase)
            return (await _db.PurchaseOrderLines.Where(l => l.PurchaseOrder!.ContractId == contractId && l.PurchaseOrder.Status != PoStatus.Cancelled && l.PurchaseOrderId != exceptOrderId)
                .GroupBy(l => l.ItemId).Select(g => new { g.Key, Q = g.Sum(x => x.Quantity) }).ToListAsync()).ToDictionary(x => x.Key, x => x.Q);
        return (await _db.SalesOrderLines.Where(l => l.SalesOrder!.ContractId == contractId && l.SalesOrder.Status != SoStatus.Cancelled && l.SalesOrderId != exceptOrderId)
            .GroupBy(l => l.ItemId).Select(g => new { g.Key, Q = g.Sum(x => x.Quantity) }).ToListAsync()).ToDictionary(x => x.Key, x => x.Q);
    }

    /// <summary>Áp giá khung cho các dòng chưa nhập giá và kiểm tra: đúng giá khung, không vượt hạn mức. Trả về lỗi hoặc null</summary>
    public async Task<string?> ApplyAsync(int? contractId, bool purchase, int orderId, List<LineInput> lines)
    {
        if (contractId == null) return null;
        var terms = await _db.ContractLines.Include(t => t.Item).Where(t => t.ContractId == contractId).ToListAsync();
        if (terms.Count == 0) return null;
        var used = await UsedAsync(contractId.Value, purchase, orderId);
        foreach (var l in lines.Where(x => x.ItemId != null))
        {
            var t = terms.FirstOrDefault(x => x.ItemId == l.ItemId); if (t == null) continue;
            if (l.UnitPrice == 0) l.UnitPrice = t.UnitPrice;
            else if (Math.Abs(l.UnitPrice - t.UnitPrice) > 0.5m) return $"{t.Item?.Code}: đơn giá {l.UnitPrice:N0} khác giá khung {t.UnitPrice:N0} của hợp đồng.";
            if (t.MaxQty > 0 && used.GetValueOrDefault(t.ItemId) + l.Quantity > t.MaxQty + 0.0005m)
                return $"{t.Item?.Code}: vượt hạn mức hợp đồng — đã đặt {used.GetValueOrDefault(t.ItemId):0.###}, thêm {l.Quantity:0.###}, hạn mức {t.MaxQty:0.###}.";
        }
        return null;
    }
}
