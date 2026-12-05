namespace ERP.Web.Models.Entities;

public partial class Warehouse
{
    /// <summary>Kho ký gửi: hàng của mình đang nằm ở khách hàng / đại lý này. Giá trị vẫn nằm trong tồn kho đến khi khách báo bán.</summary>
    public int? ConsignmentPartnerId { get; set; }
}
