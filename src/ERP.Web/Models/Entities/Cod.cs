using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ERP.Web.Models.Entities;

public partial class Shipment
{
    [Range(0, 100_000_000_000)][Display(Name = "Tiền thu hộ (COD) phải thu của khách")] public decimal CodAmount { get; set; }
    [Range(0, 100_000_000_000)][Display(Name = "Tiền COD đã thu thực tế")] public decimal CodCollected { get; set; }
    [Range(0, 100_000_000_000)][Display(Name = "Phí đơn vị vận chuyển trừ vào tiền COD")] public decimal CodFee { get; set; }
    [Display(Name = "Đơn vị vận chuyển (đối tác)")] public int? CarrierPartnerId { get; set; }
    public Partner? CarrierPartner { get; set; }
    public int? CodSettlementId { get; set; }
    public CodSettlement? CodSettlement { get; set; }
}

/// <summary>Đợt đối soát tiền thu hộ với một đơn vị vận chuyển: tiền khách trả, phí, tiền thực nhận, chênh lệch</summary>
public class CodSettlement
{
    public int Id { get; set; }
    [StringLength(30)] public string Number { get; set; } = string.Empty;
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    public int CarrierId { get; set; }
    public Partner? Carrier { get; set; }
    public int CashAccountId { get; set; }
    public CashAccount? CashAccount { get; set; }
    [StringLength(60)][Display(Name = "Số bảng kê của đơn vị vận chuyển")] public string? StatementRef { get; set; }
    public decimal CollectedTotal { get; set; }
    public decimal FeeTotal { get; set; }
    public decimal ExpectedNet { get; set; }
    public decimal ReceivedAmount { get; set; }
    /// <summary>Đơn vị vận chuyển còn thiếu so với dự kiến (đang theo dõi ở TK 1388)</summary>
    public decimal Shortage { get; set; }
    public decimal ShortageRecovered { get; set; }
    [StringLength(500)] public string? Note { get; set; }
    [StringLength(300)] public string? VoucherNumbers { get; set; }
    public int? CreatedById { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public ICollection<Shipment> Shipments { get; set; } = new List<Shipment>();
    [NotMapped] public decimal ShortageOpen => Shortage - ShortageRecovered;
}
