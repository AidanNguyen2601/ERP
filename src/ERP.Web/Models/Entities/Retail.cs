using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

/// <summary>Cửa hàng bán lẻ: gắn với một kho; quy tắc tích điểm và quy đổi điểm</summary>
public class RetailStore
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập mã cửa hàng"), StringLength(20)][Display(Name = "Mã cửa hàng")] public string Code { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập tên cửa hàng"), StringLength(150)][Display(Name = "Tên cửa hàng")] public string Name { get; set; } = string.Empty;
    [Display(Name = "Kho cửa hàng")] public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    [Display(Name = "Quỹ tiền mặt của quầy")] public int? CashAccountId { get; set; }
    public CashAccount? CashAccount { get; set; }
    [Display(Name = "Tài khoản nhận thẻ / chuyển khoản")] public int? BankAccountId { get; set; }
    public CashAccount? BankAccount { get; set; }
    [Range(1000, 100_000_000)][Display(Name = "Chi tiêu để được 1 điểm (đ)")] public decimal SpendPerPoint { get; set; } = 10_000;
    [Range(0, 1_000_000)][Display(Name = "Giá trị 1 điểm khi dùng (đ)")] public decimal PointValue { get; set; } = 1_000;
    /// <summary>Giá niêm yết tại quầy đã gồm thuế GTGT (kiểu siêu thị); không chọn thì giá chưa thuế, thuế cộng ở tổng</summary>
    [Display(Name = "Giá tại quầy đã gồm thuế GTGT")] public bool PricesIncludeVat { get; set; }
    [StringLength(200)][Display(Name = "Dòng chân hóa đơn")] public string? ReceiptFooter { get; set; }
    [Display(Name = "Đang dùng")] public bool IsActive { get; set; } = true;
}

public enum ShiftStatus
{
    [Display(Name = "Đang bán")] Open = 1,
    [Display(Name = "Đã kết ca")] Closed = 2
}

/// <summary>Ca bán hàng của thu ngân: tiền đầu ca, tiền kiểm đếm cuối ca và chênh lệch</summary>
public class PosShift
{
    public int Id { get; set; }
    [Required, StringLength(30)] public string Number { get; set; } = string.Empty;
    public int StoreId { get; set; }
    public RetailStore? Store { get; set; }
    public int? CashierId { get; set; }
    public AppUser? Cashier { get; set; }
    public DateTime OpenedAt { get; set; } = DateTime.Now;
    public DateTime? ClosedAt { get; set; }
    public decimal OpeningCash { get; set; }
    public decimal ExpectedCash { get; set; }
    public decimal? CountedCash { get; set; }
    public ShiftStatus Status { get; set; } = ShiftStatus.Open;
    public int? InvoiceId { get; set; }
    /// <summary>Phiếu thu / chi ghi nhận tiền thừa / thiếu khi kết ca (TK 3381 / 1381)</summary>
    public int? DifferenceVoucherId { get; set; }
    /// <summary>Kế toán xử lý tiền thừa / thiếu: bút toán kết chuyển khỏi TK chờ xử lý</summary>
    public DateTime? DiffSettledAt { get; set; }
    public int? DiffSettleJournalId { get; set; }
    [StringLength(300)] public string? DiffSettleNote { get; set; }
    [StringLength(300)] public string? Note { get; set; }
    [NotMapped] public decimal? Difference => CountedCash == null ? null : CountedCash - ExpectedCash;
}

public enum PosSaleStatus
{
    [Display(Name = "Đã bán")] Completed = 1,
    [Display(Name = "Đã trả hết")] Refunded = 2,
    [Display(Name = "Trả một phần")] PartlyRefunded = 3
}

public enum PosPayMethod
{
    [Display(Name = "Tiền mặt")] Cash = 1,
    [Display(Name = "Thẻ")] Card = 2,
    [Display(Name = "Chuyển khoản / ví")] Transfer = 3
}

/// <summary>Hóa đơn bán lẻ tại quầy. Subtotal là tiền hàng chưa thuế sau giảm bằng điểm; Total là số khách phải trả</summary>
public class PosSale
{
    public int Id { get; set; }
    [Required, StringLength(30)] public string Number { get; set; } = string.Empty;
    public int StoreId { get; set; }
    public RetailStore? Store { get; set; }
    public int ShiftId { get; set; }
    public PosShift? Shift { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
    public int? MemberId { get; set; }
    public LoyaltyMember? Member { get; set; }
    public bool PricesIncludeVat { get; set; }
    public decimal Subtotal { get; set; }
    public decimal VatAmount { get; set; }
    public decimal PointsDiscount { get; set; }
    public decimal Total { get; set; }
    public int PointsUsed { get; set; }
    public int PointsEarned { get; set; }
    /// <summary>Điểm đã hoàn lại / đã thu hồi do trả hàng</summary>
    public int PointsRestored { get; set; }
    public int PointsReversed { get; set; }
    public PosSaleStatus Status { get; set; } = PosSaleStatus.Completed;
    public int? IssueDocId { get; set; }
    /// <summary>Mã do máy bán hàng sinh ra, chống ghi trùng khi gửi lại (mất mạng, bán ngoại tuyến)</summary>
    [StringLength(40)] public string? ClientRef { get; set; }
    /// <summary>Bán khi mất mạng, đồng bộ sau: giá lấy theo bảng giá máy đã tải về</summary>
    public bool Offline { get; set; }
    public DateTime? SyncedAt { get; set; }
    public ICollection<PosSaleLine> Lines { get; set; } = new List<PosSaleLine>();
    public ICollection<PosPayment> Payments { get; set; } = new List<PosPayment>();
    [NotMapped] public decimal RefundedTotal => Lines.Sum(l => l.RefundedNet + l.RefundedVat);
}

public class PosSaleLine
{
    public int Id { get; set; }
    public int SaleId { get; set; }
    public PosSale? Sale { get; set; }
    public int ItemId { get; set; }
    public Item? Item { get; set; }
    public decimal Quantity { get; set; }
    /// <summary>Đơn giá tại quầy (đã gồm thuế nếu cửa hàng niêm yết giá gồm thuế)</summary>
    public decimal UnitPrice { get; set; }
    public int VatRate { get; set; }
    public decimal UnitCost { get; set; }
    /// <summary>Tiền hàng chưa thuế sau khi chia phần giảm bằng điểm</summary>
    public decimal NetAmount { get; set; }
    public decimal RefundedQty { get; set; }
    public decimal RefundedNet { get; set; }
    public decimal RefundedVat { get; set; }
    [NotMapped] public decimal Amount => Math.Round(Quantity * UnitPrice, 0);
    [NotMapped] public decimal Cost => Math.Round(Quantity * UnitCost, 0);
    [NotMapped] public decimal RemainingQty => Quantity - RefundedQty;
}

public class PosPayment
{
    public int Id { get; set; }
    public int SaleId { get; set; }
    public PosSale? Sale { get; set; }
    public PosPayMethod Method { get; set; } = PosPayMethod.Cash;
    public decimal Amount { get; set; }
}

/// <summary>Phiếu trả hàng bán lẻ: trong ca (sửa phiếu xuất) hoặc sau khi kết ca (hóa đơn điều chỉnh giảm + phiếu chi)</summary>
public class PosRefund
{
    public int Id { get; set; }
    [Required, StringLength(30)] public string Number { get; set; } = string.Empty;
    public int SaleId { get; set; }
    public PosSale? Sale { get; set; }
    /// <summary>Ca đang mở lúc trả tiền (tiền mặt trả từ két của ca này)</summary>
    public int? ShiftId { get; set; }
    public PosShift? Shift { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
    public PosPayMethod Method { get; set; } = PosPayMethod.Cash;
    public decimal Subtotal { get; set; }
    public decimal VatAmount { get; set; }
    public decimal Total { get; set; }
    public bool AfterClose { get; set; }
    public int? CreditNoteId { get; set; }
    public int? ReturnDocId { get; set; }
    public int? PaymentVoucherId { get; set; }
    /// <summary>Điểm hoàn lại / thu hồi của thành viên do phiếu này</summary>
    public int PointsRestored { get; set; }
    public int PointsReversed { get; set; }
    public bool Cancelled { get; set; }
    public DateTime? CancelledAt { get; set; }
    [StringLength(300)] public string? CancelReason { get; set; }
    [StringLength(300)] public string Reason { get; set; } = string.Empty;
    [StringLength(150)] public string? CreatedBy { get; set; }
    public ICollection<PosRefundLine> Lines { get; set; } = new List<PosRefundLine>();
}

public class PosRefundLine
{
    public int Id { get; set; }
    public int RefundId { get; set; }
    public PosRefund? Refund { get; set; }
    public int SaleLineId { get; set; }
    public PosSaleLine? SaleLine { get; set; }
    public decimal Quantity { get; set; }
    public decimal NetAmount { get; set; }
    public decimal VatAmount { get; set; }
}

public enum MemberTier
{
    [Display(Name = "Thành viên")] Member = 1,
    [Display(Name = "Bạc")] Silver = 2,
    [Display(Name = "Vàng")] Gold = 3
}

/// <summary>Thành viên tích điểm, nhận diện bằng số điện thoại</summary>
public class LoyaltyMember
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Nhập số điện thoại"), StringLength(20)][Display(Name = "Số điện thoại")] public string Phone { get; set; } = string.Empty;
    [Required(ErrorMessage = "Nhập họ tên"), StringLength(150)][Display(Name = "Họ tên")] public string Name { get; set; } = string.Empty;
    public int Points { get; set; }
    public decimal LifetimeSpend { get; set; }
    public DateTime JoinedAt { get; set; } = DateTime.Now;
    public bool IsActive { get; set; } = true;
    [NotMapped] public MemberTier Tier => LifetimeSpend >= 20_000_000 ? MemberTier.Gold : LifetimeSpend >= 5_000_000 ? MemberTier.Silver : MemberTier.Member;
}

public class LoyaltyTxn
{
    public int Id { get; set; }
    public int MemberId { get; set; }
    public LoyaltyMember? Member { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
    public int Points { get; set; }
    public int? SaleId { get; set; }
    [StringLength(200)] public string Note { get; set; } = string.Empty;
}
