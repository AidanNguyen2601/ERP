using System.IO.Compression;
using System.Xml.Linq;

namespace ERP.Web.Services;

/// <summary>Sinh tệp Word khởi tạo chứa sẵn các merge field của một loại chứng từ để người dùng tải về, chỉnh bố cục rồi tải lên lại.</summary>
public static class WordStarter
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public sealed record Column(string Token, string Header);
    public sealed record Block(string Collection, IReadOnlyList<Column> Columns);

    public static byte[] Build(string title, string subtitle, IReadOnlyList<(string Token, string Label)> headerFields, IReadOnlyList<Block> blocks, IReadOnlyList<(string Token, string Label)> reference)
    {
        var body = new List<XElement>
        {
            Para(title.ToUpperInvariant(), bold: true, size: 32, center: true),
            Para(subtitle, size: 20, center: true),
            Para("")
        };
        body.Add(Table(new[] { 3200, 6200 }, headerFields.Select(f => new[] { f.Label, f.Token }).ToList(), null, boldFirst: true));
        foreach (var b in blocks)
        {
            body.Add(Para(""));
            body.Add(Para("Chi tiết: " + b.Collection, bold: true));
            var cols = b.Columns;
            var header = cols.Select(c => c.Header).ToArray();
            var data = cols.Select((c, i) => (i == 0 ? "{{#" + b.Collection + "}}" : "") + c.Token + (i == cols.Count - 1 ? "{{/" + b.Collection + "}}" : "")).ToArray();
            body.Add(Table(Enumerable.Repeat(9400 / Math.Max(1, cols.Count), cols.Count).ToArray(), new List<string[]> { data }, header, boldFirst: false));
        }
        body.Add(Para(""));
        body.Add(Para("Ghi chú: dòng bảng chứa {{#Tên}} … {{/Tên}} sẽ lặp theo từng dòng chi tiết. Bạn có thể đổi bố cục, thêm logo, chữ ký… tự do trong Word; chỉ cần giữ nguyên các mã {{…}}. Chèn ảnh: {{Image:TenAnh}} (Thư viện ảnh), mã QR: {{QR:TenTruong}}.", size: 18, italic: true));
        if (reference.Count > 0)
        {
            body.Add(new XElement(W + "p", new XElement(W + "r", new XElement(W + "br", new XAttribute(W + "type", "page")))));
            body.Add(Para("PHỤ LỤC – TẤT CẢ MÃ TRƯỜNG CÓ THỂ DÙNG (xóa phần này trước khi sử dụng)", bold: true));
            body.Add(Table(new[] { 4200, 5200 }, reference.Select(r => new[] { r.Token, r.Label }).ToList(), new[] { "Mã trường", "Ý nghĩa" }, boldFirst: false));
        }
        body.Add(new XElement(W + "sectPr", new XElement(W + "pgSz", new XAttribute(W + "w", 11906), new XAttribute(W + "h", 16838)),
            new XElement(W + "pgMar", new XAttribute(W + "top", 1134), new XAttribute(W + "right", 1134), new XAttribute(W + "bottom", 1134), new XAttribute(W + "left", 1134))));
        var doc = new XElement(W + "document", new XAttribute(XNamespace.Xmlns + "w", W), new XElement(W + "body", body));

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "[Content_Types].xml", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>""");
            Add(zip, "_rels/.rels", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>""");
            Add(zip, "word/document.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" + doc.ToString(SaveOptions.DisableFormatting));
        }
        return ms.ToArray();
    }

    private static void Add(ZipArchive zip, string name, string content)
    {
        var e = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var w = new StreamWriter(e.Open(), new System.Text.UTF8Encoding(false));
        w.Write(content);
    }

    private static XElement Run(string text, bool bold = false, bool italic = false, int size = 22)
    {
        var props = new XElement(W + "rPr", new XElement(W + "rFonts", new XAttribute(W + "ascii", "Times New Roman"), new XAttribute(W + "hAnsi", "Times New Roman"), new XAttribute(W + "cs", "Times New Roman")));
        if (bold) props.Add(new XElement(W + "b"));
        if (italic) props.Add(new XElement(W + "i"));
        props.Add(new XElement(W + "sz", new XAttribute(W + "val", size)));
        return new XElement(W + "r", props, new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text));
    }

    private static XElement Para(string text, bool bold = false, bool italic = false, int size = 22, bool center = false)
    {
        var p = new XElement(W + "p");
        if (center) p.Add(new XElement(W + "pPr", new XElement(W + "jc", new XAttribute(W + "val", "center"))));
        if (text.Length > 0) p.Add(Run(text, bold, italic, size));
        return p;
    }

    private static XElement Table(int[] widths, IReadOnlyList<string[]> rows, string[]? header, bool boldFirst)
    {
        XElement Cell(string text, int w, bool bold) => new(W + "tc", new XElement(W + "tcPr", new XElement(W + "tcW", new XAttribute(W + "w", w), new XAttribute(W + "type", "dxa"))), new XElement(W + "p", Run(text, bold, size: 20)));
        XElement Row(string[] cells, bool bold) => new(W + "tr", cells.Select((c, i) => Cell(c, widths[Math.Min(i, widths.Length - 1)], bold || (boldFirst && i == 0))));
        var borders = new XElement(W + "tblBorders", new[] { "top", "left", "bottom", "right", "insideH", "insideV" }.Select(n => new XElement(W + n, new XAttribute(W + "val", "single"), new XAttribute(W + "sz", 4), new XAttribute(W + "space", 0), new XAttribute(W + "color", "808080"))));
        var t = new XElement(W + "tbl", new XElement(W + "tblPr", new XElement(W + "tblW", new XAttribute(W + "w", widths.Sum()), new XAttribute(W + "type", "dxa")), borders),
            new XElement(W + "tblGrid", widths.Select(w => new XElement(W + "gridCol", new XAttribute(W + "w", w)))));
        if (header != null) t.Add(Row(header, true));
        foreach (var r in rows) t.Add(Row(r, false));
        return t;
    }
}
