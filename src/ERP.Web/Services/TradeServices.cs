using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

// =====================================================================
//  HÓA ĐƠN
// =====================================================================
public class InvoiceService
{
    private readonly ErpDbContext _db;
    private readonly AccountingService _acc;
    private readonly ErpSettings _cfg;
    private readonly CurrentUser _user;
    private readonly EInvoiceService _einv;
    private readonly WorkflowService _wf;
    public InvoiceService(ErpDbContext db, AccountingService acc, IOptions<ErpSettings> cfg, CurrentUser user, EInvoiceService einv, WorkflowService wf) { _db = db; _acc = acc; _cfg = cfg.Value; _user = user; _einv = einv; _wf = wf; }

    public static void Recalc(Invoice inv)
    {
        var fx = inv.IsForeign;
        foreach (var l in inv.Lines)
        {
            if (fx)
            {
                // Hóa đơn ngoại tệ: đơn giá nhập theo nguyên tệ, quy đổi VND theo tỷ giá hóa đơn
                l.FcAmount = Math.Round(l.Quantity * l.FcUnitPrice, 2);
                l.UnitPrice = Math.Round(l.FcUnitPrice * inv.ExchangeRate, 2);
                l.Amount = Math.Round(l.FcAmount * inv.ExchangeRate, 0);
            }
            else { l.Amount = Math.Round(l.Quantity * l.UnitPrice, 0); l.FcUnitPrice = 0; l.FcAmount = 0; }
            l.VatAmount = Math.Round(l.Amount * l.VatRate / 100m, 0);
        }
        inv.Subtotal = inv.Lines.Sum(l => l.Amount);
        inv.VatAmount = inv.Lines.Sum(l => l.VatAmount);
        inv.Total = inv.Subtotal + inv.VatAmount;
        if (fx)
        {
            inv.FcSubtotal = inv.Lines.Sum(l => l.FcAmount);
            inv.FcVatAmount = inv.Lines.Sum(l => Math.Round(l.FcAmount * l.VatRate / 100m, 2));
            inv.FcTotal = inv.FcSubtotal + inv.FcVatAmount;
        }
        else { inv.FcSubtotal = inv.FcVatAmount = inv.FcTotal = 0; inv.CurrencyCode = "VND"; inv.ExchangeRate = 1; }
    }

    public Task<string> NextNumberAsync(InvoiceDirection d, DateTime date) =>
        DocNumbers.NextAsync(_db.Invoices.Select(i => i.Number), d == InvoiceDirection.Sales ? "HDB" : "HDM", date);

    /// <summary>Phát hành hóa đơn bán / ghi sổ hóa đơn mua</summary>
    public async Task IssueAsync(Invoice inv)
    {
        using var _ctx = _acc.Context(inv.BranchId, null, inv.PartnerId);
        if (inv.Status != InvoiceStatus.Draft) throw new BusinessException("Chỉ phát hành hóa đơn đang ở trạng thái Nháp.");
        if (!inv.Lines.Any()) throw new BusinessException("Hóa đơn chưa có dòng hàng hóa / dịch vụ.");
        if (inv.Lines.Any(l => l.Quantity <= 0 || l.UnitPrice < 0)) throw new BusinessException("Số lượng phải > 0 và đơn giá không âm.");
        Recalc(inv);
        if (inv.Total <= 0) throw new BusinessException("Tổng tiền hóa đơn phải lớn hơn 0.");
        Invoice? replaced = null;
        if (inv.ReplacesInvoiceId != null)
        {
            // Hóa đơn thay thế: hủy hóa đơn gốc (đảo bút toán, trả lại số lượng đơn hàng) trong cùng giao dịch, rồi phát hành hóa đơn mới tham chiếu hóa đơn gốc
            replaced = await _db.Invoices.Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == inv.ReplacesInvoiceId) ?? throw new BusinessException("Không tìm thấy hóa đơn bị thay thế.");
            ValidateReplaceable(replaced);
            if (await _db.SalesCreditNotes.AnyAsync(n => n.InvoiceId == replaced.Id && n.Status == DocStatus.Posted)) throw new BusinessException("Hóa đơn gốc đã có hóa đơn điều chỉnh – không thay thế được.");
            await _acc.ReverseAsync(replaced.JournalEntryId, inv.Date, $"Bị thay thế bởi hóa đơn {inv.Number}");
            await ReleaseOrderQtyAsync(replaced);
            replaced.Status = InvoiceStatus.Cancelled;
            replaced.Note = $"{replaced.Note} [Bị thay thế bởi {inv.Number}]".Trim();
            await _db.SaveChangesAsync();
            inv.ReplacesInvoice = replaced;
        }
        var partner = await _db.Partners.FindAsync(inv.PartnerId) ?? throw new BusinessException("Không tìm thấy đối tượng.");
        var itemIds = inv.Lines.Where(l => l.ItemId != null).Select(l => l.ItemId!.Value).ToList();
        var items = (await _db.Items.Where(i => itemIds.Contains(i.Id)).ToListAsync()).ToDictionary(i => i.Id);
        var lines = new List<JLine>();

        if (inv.Direction == InvoiceDirection.Sales)
        {
            if (!partner.IsCustomer) throw new BusinessException("Đối tượng không phải khách hàng.");
            if (inv.SalesOrderId == null && inv.Lines.Any(l => l.ItemId.HasValue && items[l.ItemId.Value].IsStocked))
                throw new BusinessException("Hàng có quản lý tồn kho phải bán qua Đơn bán hàng (giao hàng → lập hóa đơn) để ghi nhận giá vốn. Hóa đơn bán trực tiếp chỉ dùng cho dịch vụ.");
            if (string.IsNullOrWhiteSpace(inv.Series)) inv.Series = (await _db.InvoiceSeriesDecls.Where(s => s.Status == SeriesStatus.Active && s.ValidFrom <= DateTime.Today).OrderByDescending(s => s.IsDefault).ThenByDescending(s => s.ValidFrom).Select(s => s.Series).FirstOrDefaultAsync()) ?? _cfg.InvoiceSeries;
            if (string.IsNullOrWhiteSpace(inv.InvoiceNo))
            {
                inv.InvoiceNo = await InvoiceCenterService.NextInvoiceNoAsync(_db, inv.Series!);
            }
            lines.Add(new JLine(await _acc.RuleAsync(PostingCatalog.SiReceivable), inv.Total, 0, partner.Id, $"Phải thu HĐ {inv.InvoiceNo}"));
            foreach (var l in inv.Lines)
            {
                var acc = l.AccountId ?? await _acc.RevenueRuleAsync(l.ItemId.HasValue ? items[l.ItemId.Value].Type : null);
                lines.Add(new JLine(acc, 0, l.Amount));
            }
            if (inv.VatAmount > 0) lines.Add(new JLine(await _acc.RuleAsync(PostingCatalog.SiVatOut), 0, inv.VatAmount));
        }
        else
        {
            if (!partner.IsVendor) throw new BusinessException("Đối tượng không phải nhà cung cấp.");
            if (string.IsNullOrWhiteSpace(inv.InvoiceNo)) throw new BusinessException("Nhập số hóa đơn của nhà cung cấp.");
            if (inv.PurchaseOrderId.HasValue)
            {
                var variance = await ValidatePurchaseMatchAsync(inv);
                var approval = await _wf.LatestAsync(ApprovalDocType.PurchaseInvoiceVariance, inv.Id);
                if (variance > 0.5m && approval?.Status != ApprovalStatus.Approved)
                {
                    if (approval?.Status == ApprovalStatus.Pending) throw new BusinessException("Hóa đơn đang chờ duyệt ngoại lệ giá; chưa thể ghi sổ.");
                    var request = await _wf.StartAsync(ApprovalDocType.PurchaseInvoiceVariance, inv.Id, inv.Number, variance,
                        $"Hóa đơn mua {inv.InvoiceNo} lệch đơn giá PO", inv.BranchId);
                    if (request == null) throw new BusinessException("Đơn giá hóa đơn lệch quá dung sai 0,5; cần cấu hình quy tắc duyệt ngoại lệ giá hóa đơn mua.");
                    throw new BusinessException("Đã gửi hóa đơn mua xin duyệt ngoại lệ giá; hóa đơn vẫn ở trạng thái nháp cho tới khi được duyệt.");
                }
            }
            var dup = await _db.Invoices.AnyAsync(i => i.Id != inv.Id && i.Direction == InvoiceDirection.Purchase && i.PartnerId == inv.PartnerId
                && i.InvoiceNo == inv.InvoiceNo && i.Series == inv.Series && i.Status != InvoiceStatus.Cancelled);
            if (dup) throw new BusinessException($"Hóa đơn {inv.Series} {inv.InvoiceNo} của nhà cung cấp này đã được ghi nhận.");
            decimal credit = 0;
            foreach (var l in inv.Lines.Where(x => !x.GoodsPosted))
            {
                if (l.AccountId == null && l.ItemId.HasValue && items[l.ItemId.Value].IsStocked)
                    throw new BusinessException($"Hàng {items[l.ItemId.Value].Code} cần nhập kho qua đơn mua hàng; hóa đơn mua trực tiếp chỉ dùng cho dịch vụ / chi phí (chọn TK chi phí).");
                var acc = l.AccountId ?? await _acc.RuleAsync(PostingCatalog.PiExpense);
                lines.Add(new JLine(acc, l.Amount, 0, null, l.Description));
                credit += l.Amount;
            }
            if (inv.VatAmount > 0) { lines.Add(new JLine(await _acc.RuleAsync(PostingCatalog.PiVatIn), inv.VatAmount, 0)); credit += inv.VatAmount; }
            if (credit > 0) lines.Add(new JLine(await _acc.RuleAsync(PostingCatalog.PiPayable), 0, credit, partner.Id, $"Phải trả HĐ {inv.InvoiceNo}"));
        }

        if (inv.Id == 0) { _db.Invoices.Add(inv); await _db.SaveChangesAsync(); }
        if (lines.Count >= 2)
        {
            var je = await _acc.PostAsync(inv.Date, $"{inv.Direction.GetDisplayName()} {inv.Series} {inv.InvoiceNo} – {partner.Name}",
                inv.Direction == InvoiceDirection.Sales ? JournalSource.SalesInvoice : JournalSource.PurchaseInvoice, inv.Number, inv.Id, lines);
            inv.JournalEntryId = je.Id;
        }
        await _einv.IssueAsync(inv);   // hóa đơn điện tử: lỗi thì hủy toàn bộ việc phát hành
        if (replaced != null) _einv.MarkReplaced(replaced, inv);
        inv.Status = InvoiceStatus.Issued;
        await _db.SaveChangesAsync();
        await RefreshOrderStatusAsync(inv);
        if (replaced != null) await RefreshOrderStatusAsync(replaced);
    }

    private async Task<decimal> ValidatePurchaseMatchAsync(Invoice invoice)
    {
        decimal variance = 0;
        var sourceIds = invoice.Lines.Where(l => l.GoodsPosted && l.SourceLineId.HasValue).Select(l => l.SourceLineId!.Value).Distinct().ToList();
        if (invoice.Lines.Any(l => l.GoodsPosted && !l.SourceLineId.HasValue))
            throw new BusinessException("Hóa đơn hàng tồn kho phải liên kết dòng đơn mua để đối chiếu 3 bên.");
        var sources = await _db.PurchaseOrderLines.Include(l => l.PurchaseOrder).Include(l => l.Item).Where(l => sourceIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id);
        foreach (var line in invoice.Lines.Where(l => l.GoodsPosted))
        {
            if (!sources.TryGetValue(line.SourceLineId!.Value, out var poLine) || poLine.PurchaseOrderId != invoice.PurchaseOrderId || poLine.ItemId != line.ItemId)
                throw new BusinessException("Dòng hóa đơn không thuộc đơn mua đang chọn; kiểm tra lại liên kết chứng từ.");
            var quantityAlreadyInOtherInvoices = poLine.InvoicedQty - line.Quantity;
            var remainingReceivable = poLine.ReceivedQty - poLine.ReturnedQty - quantityAlreadyInOtherInvoices;
            if (line.Quantity > remainingReceivable)
                throw new BusinessException($"Đối chiếu 3 bên: hóa đơn vượt lượng nhận ròng của {poLine.Item?.Code ?? "mặt hàng"}. Còn được lập tối đa {Math.Max(0, remainingReceivable):N3}; kiểm tra phiếu nhận/trả hàng hoặc hóa đơn khác.");
            variance += Math.Abs(line.UnitPrice - poLine.UnitPrice) * line.Quantity;
        }
        return variance;
    }

    /// <summary>Điều kiện lập hóa đơn thay thế: hóa đơn bán đã phát hành, chưa thu tiền</summary>
    public static void ValidateReplaceable(Invoice original)
    {
        if (original.Direction != InvoiceDirection.Sales) throw new BusinessException("Chỉ lập hóa đơn thay thế cho hóa đơn bán ra.");
        if (original.Status != InvoiceStatus.Issued) throw new BusinessException("Chỉ thay thế hóa đơn đã phát hành.");
        if (original.PaidAmount > 0) throw new BusinessException("Hóa đơn đã thu tiền một phần – hãy hủy phiếu thu trước hoặc dùng hóa đơn điều chỉnh.");
    }

    /// <summary>Hủy hóa đơn: đảo bút toán, trả lại số lượng chưa xuất hóa đơn cho đơn hàng</summary>
    public async Task CancelAsync(Invoice inv, string reason)
    {
        if (inv.Status == InvoiceStatus.Cancelled) throw new BusinessException("Hóa đơn đã hủy.");
        if (await _db.SalesCreditNotes.AnyAsync(n => n.InvoiceId == inv.Id && n.Status == DocStatus.Posted)) throw new BusinessException("Hóa đơn đã có hóa đơn điều chỉnh giảm (hàng trả lại / giảm giá): hủy các chứng từ điều chỉnh trước.");
        if (inv.Series == AssetService.AssetInvoiceSeries) throw new BusinessException("Công nợ này phát sinh từ ghi tăng TSCĐ: điều chỉnh hoặc thanh lý tài sản thay vì hủy chứng từ.");
        if (inv.PaidAmount > 0) throw new BusinessException("Hóa đơn đã thanh toán một phần, hãy hủy phiếu thu / chi trước.");
        if (inv.Status == InvoiceStatus.Issued) await _acc.ReverseAsync(inv.JournalEntryId, DateTime.Today, reason);
        await ReleaseOrderQtyAsync(inv);
        await ProjectService.ReleaseInvoiceAsync(_db, inv.Id);
        await LogisticsService.ReleaseInvoiceAsync(_db, inv.Id);
        await ConstructionService.ReleaseInvoiceAsync(_db, inv.Id);
        await _einv.CancelAsync(inv, reason);
        inv.Status = InvoiceStatus.Cancelled;
        inv.Note = string.IsNullOrWhiteSpace(reason) ? inv.Note : $"{inv.Note} [Hủy: {reason}]".Trim();
        await _db.SaveChangesAsync();
        await RefreshOrderStatusAsync(inv);
    }

    private async Task ReleaseOrderQtyAsync(Invoice inv)
    {
        var ids = inv.Lines.Where(l => l.SourceLineId != null).Select(l => l.SourceLineId!.Value).ToList();
        if (inv.SalesOrderId != null)
            foreach (var sl in await _db.SalesOrderLines.Where(x => ids.Contains(x.Id)).ToListAsync())
                sl.InvoicedQty -= inv.Lines.Where(l => l.SourceLineId == sl.Id).Sum(l => l.Quantity);
        if (inv.PurchaseOrderId != null)
            foreach (var pl in await _db.PurchaseOrderLines.Where(x => ids.Contains(x.Id)).ToListAsync())
                pl.InvoicedQty -= inv.Lines.Where(l => l.SourceLineId == pl.Id).Sum(l => l.Quantity);
    }

    private async Task RefreshOrderStatusAsync(Invoice inv)
    {
        if (inv.SalesOrderId != null)
        {
            var so = await _db.SalesOrders.Include(s => s.Lines).FirstAsync(s => s.Id == inv.SalesOrderId);
            SalesService.RefreshStatus(so);
        }
        if (inv.PurchaseOrderId != null)
        {
            var po = await _db.PurchaseOrders.Include(s => s.Lines).FirstAsync(s => s.Id == inv.PurchaseOrderId);
            PurchaseService.RefreshStatus(po);
        }
        await _db.SaveChangesAsync();
    }

    /// <summary>Xóa hóa đơn nháp</summary>
    public async Task DeleteDraftAsync(Invoice inv)
    {
        if (inv.Status != InvoiceStatus.Draft) throw new BusinessException("Chỉ xóa được hóa đơn nháp.");
        await ReleaseOrderQtyAsync(inv);
        await ProjectService.ReleaseInvoiceAsync(_db, inv.Id);
        await LogisticsService.ReleaseInvoiceAsync(_db, inv.Id);
        await ConstructionService.ReleaseInvoiceAsync(_db, inv.Id);
        var so = inv.SalesOrderId; var po = inv.PurchaseOrderId;
        _db.InvoiceLines.RemoveRange(inv.Lines.ToList());
        _db.Invoices.Remove(inv);
        await _db.SaveChangesAsync();
        if (so != null) { var s = await _db.SalesOrders.Include(x => x.Lines).FirstAsync(x => x.Id == so); SalesService.RefreshStatus(s); }
        if (po != null) { var p = await _db.PurchaseOrders.Include(x => x.Lines).FirstAsync(x => x.Id == po); PurchaseService.RefreshStatus(p); }
        await _db.SaveChangesAsync();
    }
}

// =====================================================================
//  MUA HÀNG
// =====================================================================
public class PurchaseService
{
    private readonly ErpDbContext _db;
    private readonly InventoryService _inv;
    private readonly InvoiceService _invoices;
    private readonly ErpSettings _cfg;
    private readonly CurrentUser _user;
    private readonly WorkflowService _wf;
    private readonly SettingsService _set;
    public PurchaseService(ErpDbContext db, InventoryService inv, InvoiceService invoices, IOptions<ErpSettings> cfg, CurrentUser user, WorkflowService wf, SettingsService set)
    { _db = db; _inv = inv; _invoices = invoices; _cfg = cfg.Value; _user = user; _wf = wf; _set = set; }

    public decimal ApprovalThreshold => _cfg.PoApprovalThreshold;

    /// <summary>Kiểm soát đơn giá của đơn mua so với đề nghị mua (PR) và bảng giá mua theo cấu hình: "approve" = phải Ban Giám đốc duyệt, "block" = không cho gửi duyệt. Trả về true nếu cần duyệt thêm.</summary>
    private async Task<bool> CheckPricesAsync(PurchaseOrder po)
    {
        var prAction = (await _set.GetAsync("Purchase.PriceVarianceAction", "off")).ToLowerInvariant(); var prTol = await _set.DecAsync("Purchase.PriceVarianceTolerancePct", 10);
        var plAction = (await _set.GetAsync("Purchase.PriceListAction", "off")).ToLowerInvariant(); var plTol = await _set.DecAsync("Purchase.PriceListTolerancePct", 5);
        if (prAction == "off" && plAction == "off") return false;
        var blocked = new List<string>(); var force = false;
        var items = await _db.Items.Where(i => po.Lines.Select(l => l.ItemId).Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.Code);
        foreach (var l in po.Lines)
        {
            var code = items.GetValueOrDefault(l.ItemId) ?? l.ItemId.ToString();
            if (prAction != "off" && l.EstimatedPrice > 0 && l.UnitPrice > l.EstimatedPrice * (1 + prTol / 100m))
            { if (prAction == "block") blocked.Add($"{code}: đơn giá {l.UnitPrice.ToMoney()} vượt giá dự kiến trên đề nghị mua {l.EstimatedPrice.ToMoney()} quá {prTol:0.##}%"); else force = true; }
            if (plAction != "off")
            {
                var best = await PurchasePricing.BestAsync(_db, po.VendorId, l.ItemId, l.Quantity, po.Date);
                if (best != null && l.UnitPrice > best * (1 + plTol / 100m))
                { if (plAction == "block") blocked.Add($"{code}: đơn giá {l.UnitPrice.ToMoney()} vượt giá trong bảng giá mua {best.Value.ToMoney()} quá {plTol:0.##}%"); else force = true; }
            }
        }
        if (blocked.Any()) throw new BusinessException("Không gửi duyệt được – " + string.Join("; ", blocked) + ".");
        return force;
    }

    /// <summary>Cấu hình luồng nhập kho tự động (GR): khi đơn mua được duyệt, tự lập phiếu nhập kho cho phần hàng tồn kho còn lại (và hóa đơn mua nháp nếu bật)</summary>
    private async Task<string> AutoReceiveAsync(PurchaseOrder po)
    {
        if (!await _set.BoolAsync("Purchase.AutoReceiveOnApprove")) return "";
        try
        {
            var full = await _db.PurchaseOrders.Include(p => p.Lines).ThenInclude(l => l.Item).FirstAsync(p => p.Id == po.Id);
            var qty = full.Lines.Where(l => l.Item?.IsStocked == true && l.Quantity - l.ReceivedQty > 0).ToDictionary(l => l.Id, l => l.Quantity - l.ReceivedQty);
            if (qty.Count == 0) return "";
            var doc = await ReceiveAsync(full, DateTime.Today, qty);
            var msg = $" Đã tự động nhập kho theo phiếu {doc.Number}.";
            if (await _set.BoolAsync("Purchase.AutoInvoiceDraft")) { var inv = await CreateInvoiceAsync(full, DateTime.Today, null, null); msg += $" Đã lập hóa đơn mua nháp {inv.Number}."; }
            return msg;
        }
        catch (BusinessException ex) { return $" (Tự động nhập kho chưa thực hiện được: {ex.Message})"; }
    }

    public static void Recalc(PurchaseOrder po)
    {
        po.Subtotal = po.Lines.Sum(l => l.Amount);
        po.VatAmount = po.Lines.Sum(l => Math.Round(l.Amount * l.VatRate / 100m, 0));
        po.Total = po.Subtotal + po.VatAmount;
    }

    public static void RefreshStatus(PurchaseOrder po)
    {
        if (po.Status is PoStatus.Draft or PoStatus.PendingApproval or PoStatus.Cancelled) return;
        var received = po.Lines.All(l => l.ReceivedQty >= l.Quantity);
        var any = po.Lines.Any(l => l.ReceivedQty > 0);
        var invoiced = po.Lines.All(l => l.InvoicedQty + l.ReturnedQty >= l.Quantity);
        po.Status = received && invoiced ? PoStatus.Completed : received ? PoStatus.Received : any ? PoStatus.PartiallyReceived : PoStatus.Approved;
    }

    /// <summary>Gửi duyệt theo quy tắc phê duyệt (nhiều cấp, theo giá trị / chi nhánh); không có quy tắc nào áp dụng thì tự duyệt.
    /// Chưa khai báo quy tắc cho đơn mua thì dùng ngưỡng cấu hình cũ (từ ngưỡng → Ban Giám đốc duyệt).</summary>
    public async Task<string> SubmitAsync(PurchaseOrder po)
    {
        if (po.Status != PoStatus.Draft) throw new BusinessException("Chỉ gửi duyệt đơn nháp.");
        if (!po.Lines.Any()) throw new BusinessException("Đơn mua chưa có dòng hàng.");
        Recalc(po);
        if (await _db.Partners.AnyAsync(v => v.Id == po.VendorId && v.IsBlocked)) throw new BusinessException("Nhà cung cấp đang tạm ngừng giao dịch – không gửi duyệt đơn mua.");
        var forceApproval = await CheckPricesAsync(po) || await _set.BoolAsync("Purchase.ApproveAllOrders");
        if (forceApproval)
        {
            var vendorF = await _db.Partners.FindAsync(po.VendorId);
            var reqF = await _wf.HasRulesAsync(ApprovalDocType.PurchaseOrder) ? await _wf.StartAsync(ApprovalDocType.PurchaseOrder, po.Id, po.Number, po.Total, $"Đơn mua {po.Number} – {vendorF?.Name}", po.BranchId) : null;
            po.Status = PoStatus.PendingApproval; await _db.SaveChangesAsync();
            return reqF != null ? $"Đơn {po.Number} đã gửi duyệt – {WorkflowService.Describe(reqF)}." : $"Đơn {po.Number} cần Ban Giám đốc duyệt (đơn giá vượt dung sai so với đề nghị mua / bảng giá hoặc cấu hình bắt buộc duyệt mọi đơn).";
        }
        if (await _wf.HasRulesAsync(ApprovalDocType.PurchaseOrder))
        {
            var vendor = await _db.Partners.FindAsync(po.VendorId);
            var req = await _wf.StartAsync(ApprovalDocType.PurchaseOrder, po.Id, po.Number, po.Total, $"Đơn mua {po.Number} – {vendor?.Name}", po.BranchId);
            if (req != null) { po.Status = PoStatus.PendingApproval; await _db.SaveChangesAsync(); return $"Đơn {po.Number} ({po.Total.ToMoney()}) đã gửi duyệt – {WorkflowService.Describe(req)}."; }
        }
        else if (po.Total >= _cfg.PoApprovalThreshold) { po.Status = PoStatus.PendingApproval; await _db.SaveChangesAsync(); return $"Đơn {po.Number} ({po.Total.ToMoney()}) vượt ngưỡng {_cfg.PoApprovalThreshold.ToMoney()}, đã chuyển Ban Giám đốc duyệt."; }
        po.Status = PoStatus.Approved; po.ApprovedById = _user.Id; po.ApprovedAt = DateTime.Now;
        await _db.SaveChangesAsync();
        return $"Đơn {po.Number} không cần duyệt theo quy tắc, đã được duyệt tự động." + await AutoReceiveAsync(po);
    }

    /// <summary>Duyệt / từ chối: theo luồng duyệt nếu đơn có yêu cầu duyệt, ngược lại duyệt một bước (đơn gửi duyệt trước khi có luồng)</summary>
    public async Task<string> ApproveAsync(PurchaseOrder po, bool approve, string? comment = null)
    {
        if (po.Status != PoStatus.PendingApproval) throw new BusinessException("Đơn không ở trạng thái chờ duyệt.");
        var req = await _wf.LatestAsync(ApprovalDocType.PurchaseOrder, po.Id);
        if (req is { Status: ApprovalStatus.Pending })
        {
            var st = await _wf.ActAsync(req, approve, comment);
            if (st == ApprovalStatus.Pending) return $"Đã duyệt cấp của bạn – {WorkflowService.Describe(req)}.";
            approve = st == ApprovalStatus.Approved;
        }
        else
        {
            var u = _user.Principal;
            if (u != null && !u.InAny(AppRoles.Approvers)) throw new BusinessException("Chỉ Ban Giám đốc duyệt đơn này.");
        }
        po.Status = approve ? PoStatus.Approved : PoStatus.Draft;
        if (approve) { po.ApprovedById = _user.Id; po.ApprovedAt = DateTime.Now; }
        await _db.SaveChangesAsync();
        return approve ? $"Đơn mua {po.Number} đã được duyệt hoàn tất." + await AutoReceiveAsync(po) : $"Đã từ chối, đơn {po.Number} trở về nháp.";
    }

    /// <summary>Nhận hàng: lập phiếu nhập kho (Nợ 15x / Có 331)</summary>
    public async Task<InventoryDoc> ReceiveAsync(PurchaseOrder po, DateTime date, IDictionary<int, decimal> qtyByLine, IDictionary<int, (string? Lot, DateTime? Expiry)>? lotInfo = null)
    {
        if (po.Status is not (PoStatus.Approved or PoStatus.PartiallyReceived)) throw new BusinessException("Đơn mua chưa được duyệt hoặc đã nhận đủ.");
        var take = new List<(int, decimal, decimal)>();
        foreach (var l in po.Lines)
        {
            var q = qtyByLine.TryGetValue(l.Id, out var v) ? v : 0;
            if (q < 0 || q > l.Quantity - l.ReceivedQty) throw new BusinessException($"Số lượng nhận của dòng {l.Item?.Code} vượt số còn lại ({(l.Quantity - l.ReceivedQty).ToQty()}).");
            if (q > 0) take.Add((l.ItemId, q, l.UnitPrice));
        }
        if (!take.Any()) throw new BusinessException("Nhập số lượng thực nhận.");
        var doc = await _inv.CreateAndPostAsync(InvDocType.Receipt, date, po.WarehouseId!.Value, DocOrigin.Purchase, po.Number, po.Id, po.VendorId,
            $"Nhận hàng theo đơn mua {po.Number}", take, _user.Id, lotInfo);
        foreach (var l in po.Lines) if (qtyByLine.TryGetValue(l.Id, out var q)) l.ReceivedQty += q;
        RefreshStatus(po);
        await _db.SaveChangesAsync();
        return doc;
    }

    /// <summary>Lập hóa đơn mua (nháp) cho phần đã nhận chưa có hóa đơn</summary>
    public async Task<Invoice> CreateInvoiceAsync(PurchaseOrder po, DateTime date, string? series, string? invoiceNo)
    {
        var lines = po.Lines.Where(l => l.BillableQty > 0).ToList();
        if (!lines.Any()) throw new BusinessException("Không còn hàng đã nhận chưa có hóa đơn.");
        var vendor = await _db.Partners.FindAsync(po.VendorId);
        var inv = new Invoice
        {
            Direction = InvoiceDirection.Purchase, Number = await _invoices.NextNumberAsync(InvoiceDirection.Purchase, date), Date = date,
            DueDate = date.AddDays(vendor?.PaymentTermDays ?? 30), PartnerId = po.VendorId, PurchaseOrderId = po.Id, ContractId = po.ContractId, BranchId = po.BranchId, Series = series, InvoiceNo = invoiceNo,
            CreatedById = _user.Id, Note = $"Theo đơn mua {po.Number}"
        };
        foreach (var l in lines)
        {
            var q = l.BillableQty;
            inv.Lines.Add(new InvoiceLine
            {
                ItemId = l.ItemId, Description = l.Item?.Name ?? "", Unit = l.Item?.Unit, Quantity = q, UnitPrice = l.UnitPrice,
                VatRate = l.VatRate, SourceLineId = l.Id, GoodsPosted = true
            });
            l.InvoicedQty += q;
        }
        InvoiceService.Recalc(inv);
        _db.Invoices.Add(inv);
        await _db.SaveChangesAsync();
        return inv;
    }
}

// =====================================================================
//  BÁN HÀNG
// =====================================================================
public class SalesService
{
    private readonly ErpDbContext _db;
    private readonly InventoryService _inv;
    private readonly InvoiceService _invoices;
    private readonly AccountingService _acc;
    private readonly ErpSettings _cfg;
    private readonly CurrentUser _user;
    private readonly WorkflowService _wf;
    public SalesService(ErpDbContext db, InventoryService inv, InvoiceService invoices, AccountingService acc, IOptions<ErpSettings> cfg, CurrentUser user, WorkflowService wf)
    { _db = db; _inv = inv; _invoices = invoices; _acc = acc; _cfg = cfg.Value; _user = user; _wf = wf; }

    public static void Recalc(SalesOrder so)
    {
        so.Subtotal = so.Lines.Sum(l => l.Amount);
        so.VatAmount = so.Lines.Sum(l => Math.Round(l.Amount * l.VatRate / 100m, 0));
        so.Total = so.Subtotal + so.VatAmount;
    }

    public static void RefreshStatus(SalesOrder so)
    {
        if (so.Status is SoStatus.Draft or SoStatus.Cancelled) return;
        var delivered = so.Lines.All(l => l.DeliveredQty >= l.Quantity);
        var any = so.Lines.Any(l => l.DeliveredQty > 0);
        var invoiced = so.Lines.All(l => l.InvoicedQty >= l.Quantity);
        so.Status = delivered && invoiced ? SoStatus.Completed : delivered ? SoStatus.Delivered : any ? SoStatus.PartiallyDelivered : SoStatus.Confirmed;
    }

    /// <summary>Công nợ hiện tại + đơn đã xác nhận chưa xuất hóa đơn của khách</summary>
    public async Task<(decimal Balance, decimal OpenOrders)> ExposureAsync(int customerId, int excludeOrderId)
    {
        var balance = await _acc.BalanceAsync(AccountingService.Receivable, null, customerId);
        var open = await _db.SalesOrders.Include(s => s.Lines)
            .Where(s => s.CustomerId == customerId && s.Id != excludeOrderId && s.Status != SoStatus.Draft && s.Status != SoStatus.Cancelled && s.Status != SoStatus.Completed)
            .ToListAsync();
        var notInvoiced = open.Sum(s => s.Lines.Sum(l => Math.Round((l.Quantity - l.InvoicedQty) * l.NetPrice * (100 + l.VatRate) / 100, 0)));
        return (balance, notInvoiced);
    }

    /// <summary>Xác nhận đơn: kiểm tra hạn mức công nợ (Ban Giám đốc / Admin được duyệt vượt)</summary>
    public record LowMarginLine(string ItemCode, string ItemName, decimal NetPrice, decimal Cost, decimal MarginPct);

    /// <summary>Dòng có lãi gộp thấp hơn ngưỡng: lãi gộp % = (giá bán sau chiết khấu − giá vốn bình quân) / giá bán. Hàng chưa có giá vốn bị bỏ qua.</summary>
    public static List<LowMarginLine> LowMargin(IEnumerable<SalesOrderLine> lines, IReadOnlyDictionary<int, Item> items, decimal minPct)
    {
        var res = new List<LowMarginLine>();
        foreach (var l in lines)
        {
            if (!items.TryGetValue(l.ItemId, out var it) || it.AvgCost <= 0) continue;
            var net = l.NetPrice; var pct = net <= 0 ? -100m : Math.Round((net - it.AvgCost) * 100m / net, 1);
            if (pct < minPct) res.Add(new LowMarginLine(it.Code, it.Name, net, it.AvgCost, pct));
        }
        return res;
    }

    /// <summary>Kiểm soát lãi gộp khi xác nhận đơn: Sales.MarginGuard = off | warn (mặc định) | block (cần Ban Giám đốc xác nhận), ngưỡng Sales.MinMarginPct (mặc định 0 = không bán dưới giá vốn)</summary>
    private async Task<string?> MarginGuardAsync(SalesOrder so, bool canOverride)
    {
        var set = new SettingsService(_db);
        var mode = (await set.GetAsync("Sales.MarginGuard", "warn")).ToLowerInvariant();
        if (mode == "off") return null;
        var min = await set.DecAsync("Sales.MinMarginPct", 0);
        var ids = so.Lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await _db.Items.AsNoTracking().Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id);
        var low = LowMargin(so.Lines, items, min);
        if (low.Count == 0) return null;
        var msg = (min <= 0 ? "Bán dưới giá vốn: " : $"Lãi gộp thấp hơn {min:0.#}%: ") + string.Join("; ", low.Select(x => $"{x.ItemCode} giá bán {x.NetPrice.ToMoney()} so với giá vốn {x.Cost.ToMoney()} ({x.MarginPct:0.#}%)")) + ".";
        if (mode == "block")
        {
            if (!canOverride) throw new BusinessException(msg + " Cần Ban Giám đốc xác nhận.");
            return msg + " Đã được duyệt bán dưới mức lãi gộp tối thiểu.";
        }
        return msg;
    }

    public async Task<string?> ConfirmAsync(SalesOrder so, bool canOverride)
    {
        if (so.Status != SoStatus.Draft) throw new BusinessException("Chỉ xác nhận đơn nháp.");
        if (!so.Lines.Any()) throw new BusinessException("Đơn bán chưa có dòng hàng.");
        Recalc(so);
        var c = await _db.Partners.FindAsync(so.CustomerId) ?? throw new BusinessException("Không tìm thấy khách hàng.");
        if (c.IsBlocked) throw new BusinessException($"Khách hàng {c.Name} đang tạm ngừng giao dịch: {c.BlockReason}");
        string? warn = null;
        if (c.CreditLimit > 0)
        {
            var (bal, open) = await ExposureAsync(c.Id, so.Id);
            var exposure = bal + open + so.Total;
            if (exposure > c.CreditLimit)
            {
                var msg = $"Vượt hạn mức công nợ của {c.Name}: dư nợ {bal.ToMoney()} + đơn đang mở {open.ToMoney()} + đơn này {so.Total.ToMoney()} = {exposure.ToMoney()} > hạn mức {c.CreditLimit.ToMoney()}.";
                if (!canOverride) throw new BusinessException(msg + " Cần Ban Giám đốc xác nhận.");
                so.CreditApprovedById = _user.Id;
                warn = msg + " Đã được duyệt vượt hạn mức.";
            }
        }
        var mg = await MarginGuardAsync(so, canOverride);
        if (mg != null) warn = warn == null ? mg : warn + " " + mg;
        // Luồng duyệt đơn bán (theo giá trị): chưa được duyệt thì gửi duyệt, đơn giữ trạng thái nháp
        if (!await _wf.IsApprovedAsync(ApprovalDocType.SalesOrder, so.Id))
        {
            if (await _wf.IsPendingAsync(ApprovalDocType.SalesOrder, so.Id)) throw new BusinessException("Đơn đang chờ duyệt, chưa xác nhận được.");
            var req = await _wf.StartAsync(ApprovalDocType.SalesOrder, so.Id, so.Number, so.Total, $"Đơn bán {so.Number} – {c.Name}", so.BranchId);
            if (req != null) { await _db.SaveChangesAsync(); throw new PendingApprovalException($"Đơn {so.Number} ({so.Total.ToMoney()}) cần duyệt trước khi xác nhận – {WorkflowService.Describe(req)}."); }
        }
        so.Status = SoStatus.Confirmed;
        await _db.SaveChangesAsync();
        return warn;
    }

    /// <summary>Giao hàng: lập phiếu xuất kho (Nợ 632 / Có 15x). Dịch vụ không qua kho.</summary>
    public async Task<InventoryDoc?> DeliverAsync(SalesOrder so, DateTime date, IDictionary<int, decimal> qtyByLine, IDictionary<int, IList<string>>? serials = null)
    {
        if (so.Status is not (SoStatus.Confirmed or SoStatus.PartiallyDelivered)) throw new BusinessException("Đơn chưa xác nhận hoặc đã giao đủ.");
        var take = new List<(int, decimal, decimal)>();
        var any = false;
        foreach (var l in so.Lines)
        {
            var q = qtyByLine.TryGetValue(l.Id, out var v) ? v : 0;
            if (q < 0 || q > l.Quantity - l.DeliveredQty) throw new BusinessException($"Số lượng giao của {l.Item?.Code} vượt số còn lại ({(l.Quantity - l.DeliveredQty).ToQty()}).");
            if (q > 0) { any = true; if (l.Item!.IsStocked) take.Add((l.ItemId, q, 0)); }
        }
        if (!any) throw new BusinessException("Nhập số lượng giao.");
        InventoryDoc? doc = null;
        if (take.Any())
            doc = await _inv.CreateAndPostAsync(InvDocType.Issue, date, so.WarehouseId!.Value, DocOrigin.Sales, so.Number, so.Id, so.CustomerId,
                $"Xuất bán theo đơn {so.Number}", take, _user.Id, null, serials);
        if (doc != null)
        {
            // Tự lập vận đơn gắn với phiếu xuất kho và đơn bán (cập nhật vận chuyển tại Giao hàng & vận chuyển)
            var cust = await _db.Partners.FindAsync(so.CustomerId);
            _db.Shipments.Add(new Shipment { InventoryDocId = doc.Id, SalesOrderId = so.Id, Address = cust?.Address, Receiver = cust?.ContactPerson, Number = await DocNumbers.NextAsync(_db.Shipments.Select(x => x.Number), "VD", date) });
        }
        foreach (var l in so.Lines) if (qtyByLine.TryGetValue(l.Id, out var q)) l.DeliveredQty += q;
        RefreshStatus(so);
        await _db.SaveChangesAsync();
        return doc;
    }

    /// <summary>Lập hóa đơn bán (nháp) cho phần đã giao chưa xuất hóa đơn</summary>
    public async Task<Invoice> CreateInvoiceAsync(SalesOrder so, DateTime date)
    {
        var lines = so.Lines.Where(l => l.DeliveredQty - l.InvoicedQty > 0).ToList();
        if (!lines.Any()) throw new BusinessException("Không còn hàng đã giao chưa xuất hóa đơn.");
        var c = await _db.Partners.FindAsync(so.CustomerId);
        var inv = new Invoice
        {
            Direction = InvoiceDirection.Sales, Number = await _invoices.NextNumberAsync(InvoiceDirection.Sales, date), Date = date,
            DueDate = date.AddDays(c?.PaymentTermDays ?? 30), PartnerId = so.CustomerId, SalesOrderId = so.Id, ContractId = so.ContractId, BranchId = so.BranchId, Series = (await _db.InvoiceSeriesDecls.Where(s => s.Status == SeriesStatus.Active && s.ValidFrom <= DateTime.Today).OrderByDescending(s => s.IsDefault).ThenByDescending(s => s.ValidFrom).Select(s => s.Series).FirstOrDefaultAsync()) ?? _cfg.InvoiceSeries,
            CreatedById = _user.Id, Note = $"Theo đơn bán {so.Number}"
        };
        foreach (var l in lines)
        {
            var q = l.DeliveredQty - l.InvoicedQty;
            inv.Lines.Add(new InvoiceLine
            {
                ItemId = l.ItemId, Description = l.Item?.Name ?? "", Unit = l.Item?.Unit, Quantity = q,
                UnitPrice = Math.Round(l.NetPrice, 0), VatRate = l.VatRate, SourceLineId = l.Id
            });
            l.InvoicedQty += q;
        }
        InvoiceService.Recalc(inv);
        _db.Invoices.Add(inv);
        await _db.SaveChangesAsync();
        return inv;
    }
}
