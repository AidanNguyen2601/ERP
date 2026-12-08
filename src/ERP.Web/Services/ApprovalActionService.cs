using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Duyệt / từ chối một yêu cầu phê duyệt và thực hiện thao tác tiếp theo của chứng từ (dùng chung cho web và ứng dụng di động).</summary>
public class ApprovalActionService
{
    private readonly ErpDbContext Db;
    private readonly WorkflowService _wf;
    private readonly PurchaseService _purchase;
    private readonly SalesService _sales;
    private readonly AccountingService _acc;
    private readonly PayrollService _payroll;
    private readonly CashService _cash;
    private readonly InvoiceService _invoices;
    public ApprovalActionService(ErpDbContext db, WorkflowService wf, PurchaseService purchase, SalesService sales, AccountingService acc, PayrollService payroll, CashService cash, InvoiceService invoices)
    { Db = db; _wf = wf; _purchase = purchase; _sales = sales; _acc = acc; _payroll = payroll; _cash = cash; _invoices = invoices; }

    /// <returns>Thông báo kết quả; null nếu không tìm thấy yêu cầu</returns>
    public async Task<string?> ActAsync(int id, bool approve, string? comment, ClaimsPrincipal User)
    {
        var req = await Db.ApprovalRequests.Include(r => r.Steps).FirstOrDefaultAsync(r => r.Id == id);
        if (req == null) return null;
        var Me = User.GetUserId();
        string msg;
        switch (req.DocType)
        {
            case ApprovalDocType.PurchaseOrder:
                var po = await Db.PurchaseOrders.Include(p => p.Lines).ThenInclude(l => l.Item).FirstAsync(p => p.Id == req.DocId);
                msg = await _purchase.ApproveAsync(po, approve, comment);
                break;
            case ApprovalDocType.PurchaseRequisition:
                var pr = await Db.PurchaseRequisitions.FirstAsync(p => p.Id == req.DocId);
                var prSt = await _wf.ActAsync(req, approve, comment);
                if (prSt == ApprovalStatus.Approved) pr.Status = RequestStatus.Approved; else if (prSt == ApprovalStatus.Rejected) pr.Status = RequestStatus.Draft;
                await Db.SaveChangesAsync();
                msg = prSt == ApprovalStatus.Pending ? $"Đã duyệt cấp của bạn – {WorkflowService.Describe(req)}." : prSt == ApprovalStatus.Rejected ? $"Đã từ chối đề nghị {req.DocNumber}, trở về nháp." : $"Đề nghị {req.DocNumber} đã được duyệt hoàn tất.";
                break;
            case ApprovalDocType.CashPayment:
                var voucher = await Db.CashVouchers.Include(v => v.Allocations).FirstAsync(v => v.Id == req.DocId);
                if (approve) await _cash.ValidatePendingVendorPaymentAsync(voucher);
                var paymentStatus = await _wf.ActAsync(req, approve, comment);
                if (paymentStatus == ApprovalStatus.Approved)
                {
                    await _cash.PostApprovedVendorPaymentAsync(voucher);
                    msg = $"Thanh toán nhà cung cấp {voucher.Number} đã được duyệt và ghi sổ.";
                }
                else if (paymentStatus == ApprovalStatus.Rejected)
                {
                    await _cash.RejectPendingVendorPaymentAsync(voucher);
                    msg = $"Thanh toán nhà cung cấp {voucher.Number} bị từ chối; phiếu đã hủy, chưa ghi sổ.";
                }
                else msg = $"Đã duyệt cấp hiện tại – {WorkflowService.Describe(req)}.";
                break;
            case ApprovalDocType.ProductionOrder:
                var mo = await Db.ProductionOrders.FirstAsync(p => p.Id == req.DocId);
                var moSt = await _wf.ActAsync(req, approve, comment);
                if (moSt == ApprovalStatus.Approved) { mo.Status = ProductionStatus.Approved; mo.ApprovedById = Me; mo.ApprovedAt = DateTime.Now; }
                else if (moSt == ApprovalStatus.Rejected) mo.Status = ProductionStatus.Draft;
                await Db.SaveChangesAsync();
                msg = moSt == ApprovalStatus.Pending ? $"Đã duyệt cấp của bạn – {WorkflowService.Describe(req)}." : moSt == ApprovalStatus.Rejected ? $"Đã từ chối lệnh {req.DocNumber}, trở về nháp." : $"Lệnh {req.DocNumber} đã được duyệt hoàn tất, có thể phát lệnh.";
                break;
            case ApprovalDocType.MaintenanceOrder:
                var mt = await Db.MaintenanceOrders.FirstAsync(p => p.Id == req.DocId);
                var mtSt = await _wf.ActAsync(req, approve, comment);
                if (mtSt == ApprovalStatus.Approved) mt.Status = MaintenanceStatus.Approved; else if (mtSt == ApprovalStatus.Rejected) mt.Status = MaintenanceStatus.Draft;
                await Db.SaveChangesAsync();
                msg = mtSt == ApprovalStatus.Pending ? $"Đã duyệt cấp của bạn – {WorkflowService.Describe(req)}." : mtSt == ApprovalStatus.Rejected ? $"Đã từ chối phiếu {req.DocNumber}, trở về nháp." : $"Phiếu {req.DocNumber} đã được duyệt hoàn tất.";
                break;
            case ApprovalDocType.MaintenancePlan:
                var mp = await Db.MaintenancePlans.FirstAsync(p => p.Id == req.DocId);
                var mpSt = await _wf.ActAsync(req, approve, comment);
                if (mpSt == ApprovalStatus.Approved) { mp.Status = MaintenancePlanStatus.Active; mp.ApprovedById = Me; mp.ApprovedAt = DateTime.Now; } else if (mpSt == ApprovalStatus.Rejected) mp.Status = MaintenancePlanStatus.Draft;
                await Db.SaveChangesAsync();
                msg = mpSt == ApprovalStatus.Pending ? $"Đã duyệt cấp của bạn – {WorkflowService.Describe(req)}." : mpSt == ApprovalStatus.Rejected ? $"Đã từ chối kế hoạch {req.DocNumber}, trở về nháp." : $"Kế hoạch {req.DocNumber} đã được duyệt, bắt đầu áp dụng.";
                break;
            default:
                var st = await _wf.ActAsync(req, approve, comment);
                msg = st == ApprovalStatus.Pending ? $"Đã duyệt cấp của bạn – {WorkflowService.Describe(req)}." : st == ApprovalStatus.Rejected ? $"Đã từ chối {req.DocNumber}." : $"{req.DocNumber} đã được duyệt hoàn tất.";
                if (st == ApprovalStatus.Approved) msg += " " + await CompleteAsync(req, User);
                break;
        }
        return msg;
    }

    /// <summary>Thực hiện thao tác đang chờ sau khi được duyệt hoàn tất</summary>
    private async Task<string> CompleteAsync(ApprovalRequest req, ClaimsPrincipal User)
    {
        switch (req.DocType)
        {
            case ApprovalDocType.SalesOrder:
                var so = await Db.SalesOrders.Include(s => s.Lines).ThenInclude(l => l.Item).FirstAsync(s => s.Id == req.DocId);
                if (so.Status != SoStatus.Draft) return "";
                try { var warn = await _sales.ConfirmAsync(so, User.InAny(AppRoles.Approvers)); return $"Đã xác nhận đơn {so.Number}." + (warn != null ? " " + warn : ""); }
                catch (BusinessException ex) { return "Chưa xác nhận được đơn: " + ex.Message; }
            case ApprovalDocType.JournalEntry:
                var j = await Db.JournalEntries.Include(x => x.Lines).FirstAsync(x => x.Id == req.DocId);
                if (j.Status != DocStatus.Draft) return "";
                await _acc.PostEntryAsync(j);
                return $"Đã ghi sổ chứng từ {j.Number}.";
            case ApprovalDocType.Payroll:
                var run = await Db.PayrollRuns.Include(r => r.Lines).FirstAsync(r => r.Id == req.DocId);
                if (run.Status != DocStatus.Draft) return "";
                await _payroll.PostAsync(run);
                return $"Đã hạch toán bảng lương tháng {run.Month:00}/{run.Year}.";
            case ApprovalDocType.PurchaseInvoiceVariance:
                var invoice = await Db.Invoices.Include(i => i.Lines).FirstAsync(i => i.Id == req.DocId);
                if (invoice.Status != InvoiceStatus.Draft) return "";
                await _invoices.IssueAsync(invoice);
                return $"Đã ghi sổ hóa đơn mua {invoice.InvoiceNo} sau khi duyệt ngoại lệ giá.";
        }
        return "";
    }

}
