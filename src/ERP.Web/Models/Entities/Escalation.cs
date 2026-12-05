using System.ComponentModel.DataAnnotations;

namespace ERP.Web.Models.Entities;

public partial class ContractLine
{
    /// <summary>Báo giá bao bì làm căn cứ giá: khi giá giấy đổi, giá khung được đề xuất điều chỉnh theo chênh lệch giá chào tính lại</summary>
    [Display(Name = "Báo giá bao bì làm căn cứ")] public int? PackQuoteId { get; set; }
    public PackQuote? PackQuote { get; set; }
    /// <summary>Giá chào của báo giá tại lần điều chỉnh gần nhất (mốc để tính chênh lệch lần sau)</summary>
    public decimal BasisPrice { get; set; }
}

/// <summary>Lịch sử điều chỉnh giá khung theo giá giấy</summary>
public class ContractPriceChange
{
    public int Id { get; set; }
    public int ContractLineId { get; set; }
    public ContractLine? ContractLine { get; set; }
    [DataType(DataType.Date)] public DateTime Date { get; set; } = DateTime.Today;
    public decimal OldPrice { get; set; }
    public decimal NewPrice { get; set; }
    public decimal OldBasis { get; set; }
    public decimal NewBasis { get; set; }
    [StringLength(300)] public string? Reason { get; set; }
    [StringLength(100)] public string? ChangedBy { get; set; }
}
