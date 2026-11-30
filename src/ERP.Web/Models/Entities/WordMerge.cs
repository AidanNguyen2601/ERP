using System.ComponentModel.DataAnnotations;

namespace ERP.Web.Models.Entities;

/// <summary>A customer supplied DOCX layout used to produce ERP documents.</summary>
public class WordDocumentTemplate
{
    public int Id { get; set; }
    [Required, StringLength(160)] public string Name { get; set; } = string.Empty;
    [Required, StringLength(40)] public string SourceType { get; set; } = string.Empty;
    [Required, StringLength(255)] public string OriginalFileName { get; set; } = string.Empty;
    [Required] public byte[] Content { get; set; } = Array.Empty<byte>();
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public int? CreatedById { get; set; }
    public AppUser? CreatedBy { get; set; }
}
