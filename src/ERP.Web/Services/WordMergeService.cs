using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ERP.Web.Services;

/// <summary>Validates DOCX packages and merges ERP fields without changing the customer's Word layout.</summary>
public sealed class WordMergeService
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly Regex Token = new(@"\{\{\s*([A-Za-z0-9_.]+)\s*\}\}", RegexOptions.Compiled);
    private static readonly Regex CollectionMarker = new(@"\{\{#([A-Za-z_][A-Za-z0-9_]*)\}\}", RegexOptions.Compiled);
    private static readonly Regex FieldCode = new("""MERGEFIELD\s+"?([A-Za-z0-9_.]+)"?""", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public const int MaxUploadBytes = 10 * 1024 * 1024;
    private const int MaxExpandedBytes = 30 * 1024 * 1024;

    public static bool IsDocx(string fileName) => string.Equals(Path.GetExtension(fileName), ".docx", StringComparison.OrdinalIgnoreCase);

    public static void Validate(byte[] content)
    {
        if (content.Length == 0 || content.Length > MaxUploadBytes) throw new InvalidDataException("Tệp mẫu phải có dung lượng từ 1 byte đến 10 MB.");
        try
        {
            using var input = new MemoryStream(content, writable: false);
            using var zip = new ZipArchive(input, ZipArchiveMode.Read);
            if (zip.Entries.Count > 500 || zip.Entries.Sum(x => x.Length) > MaxExpandedBytes) throw new InvalidDataException("Gói Word vượt giới hạn xử lý 30 MB hoặc có quá nhiều thành phần.");
            var document = zip.GetEntry("word/document.xml") ?? throw new InvalidDataException("Tệp không có nội dung Word hợp lệ (word/document.xml).");
            using var stream = document.Open();
            using var reader = XmlReader.Create(stream, SafeXmlSettings());
            _ = XDocument.Load(reader);
        }
        catch (InvalidDataException) { throw; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or XmlException or ArgumentException)
        { throw new InvalidDataException("Không đọc được mẫu DOCX. Hãy mở và lưu lại bằng Microsoft Word hoặc LibreOffice rồi tải lên.", ex); }
    }

    /// <summary>Liệt kê mọi mã trường (kể cả MERGEFIELD của Word) có trong mẫu, trừ cặp đánh dấu dòng lặp.</summary>
    public static IReadOnlyList<string> ExtractTokens(byte[] content)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var input = new MemoryStream(content, writable: false);
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("word/", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
        {
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, SafeXmlSettings());
            var xml = XDocument.Load(reader);
            foreach (var paragraph in xml.Descendants(W + "p"))
            {
                foreach (Match m in Token.Matches(string.Concat(paragraph.Descendants(W + "t").Select(t => t.Value)))) found.Add(m.Groups[1].Value);
                foreach (var i in paragraph.Descendants(W + "instrText")) { var m = FieldCode.Match(i.Value); if (m.Success) found.Add(m.Groups[1].Value); }
            }
        }
        return found.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Các mã ảnh {{Image:...}} / {{QR:...}} có trong mẫu.</summary>
    public static IReadOnlyList<WordImageToken.Ref> ExtractImageTokens(byte[] content)
    {
        var found = new Dictionary<string, WordImageToken.Ref>(StringComparer.OrdinalIgnoreCase);
        using var input = new MemoryStream(content, writable: false);
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        var entry = zip.GetEntry("word/document.xml");
        if (entry == null) return Array.Empty<WordImageToken.Ref>();
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, SafeXmlSettings());
        foreach (var paragraph in XDocument.Load(reader).Descendants(W + "p"))
            foreach (Match m in WordImageToken.Pattern.Matches(string.Concat(paragraph.Descendants(W + "t").Select(t => t.Value)))) { var r = WordImageToken.FromMatch(m); found.TryAdd(r.Key, r); }
        return found.Values.ToList();
    }

    public byte[] Merge(byte[] source, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>> collections,
        IReadOnlyDictionary<string, WordImage>? images = null)
    {
        Validate(source);
        using var input = new MemoryStream(source, writable: false);
        using var sourceZip = new ZipArchive(input, ZipArchiveMode.Read);
        var parts = new List<(string Name, DateTimeOffset Time, byte[] Data)>();
        var context = images is { Count: > 0 } ? new ImageContext(images) : null;
        foreach (var entry in sourceZip.Entries)
        {
            using var from = entry.Open(); using var buffer = new MemoryStream(); from.CopyTo(buffer);
            var data = buffer.ToArray();
            if (entry.FullName.StartsWith("word/", StringComparison.OrdinalIgnoreCase) && entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            {
                using var reader = XmlReader.Create(new MemoryStream(data), SafeXmlSettings());
                var xml = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
                MergeXml(xml, values, collections, string.Equals(entry.FullName, "word/document.xml", StringComparison.OrdinalIgnoreCase) ? context : null);
                using var o = new MemoryStream(); xml.Save(o, SaveOptions.DisableFormatting); data = o.ToArray();
            }
            parts.Add((entry.FullName, entry.LastWriteTime, data));
        }
        if (context is { Added.Count: > 0 }) AttachImages(parts, context);
        using var output = new MemoryStream();
        using (var outputZip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, time, data) in parts)
            {
                var target = outputZip.CreateEntry(name, CompressionLevel.Optimal); target.LastWriteTime = time;
                using var to = target.Open(); to.Write(data);
            }
        return output.ToArray();
    }

    // ---- ảnh (logo, chữ ký, mã QR) chèn bằng {{Image:Tên}} / {{QR:Trường}}
    private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    private sealed class ImageContext
    {
        public readonly IReadOnlyDictionary<string, WordImage> Images;
        public readonly List<(string RelId, string Target, WordImage Image)> Added = new();
        private readonly Dictionary<string, string> _rel = new(StringComparer.OrdinalIgnoreCase);
        private int _id = 1;
        public ImageContext(IReadOnlyDictionary<string, WordImage> images) { Images = new Dictionary<string, WordImage>(images, StringComparer.OrdinalIgnoreCase); }
        public int NextId() => _id++;
        public string RelFor(string key, WordImage image)
        {
            if (_rel.TryGetValue(key, out var existing)) return existing;
            var rid = "rIdErp" + (Added.Count + 1);
            Added.Add((rid, $"media/erp{Added.Count + 1}.{image.Extension}", image)); _rel[key] = rid; return rid;
        }
    }

    private static void AttachImages(List<(string Name, DateTimeOffset Time, byte[] Data)> parts, ImageContext ctx)
    {
        foreach (var (rid, target, image) in ctx.Added) parts.Add(("word/" + target, DateTimeOffset.Now, image.Bytes));
        var relsIndex = parts.FindIndex(p => p.Name.Equals("word/_rels/document.xml.rels", StringComparison.OrdinalIgnoreCase));
        XNamespace pr = "http://schemas.openxmlformats.org/package/2006/relationships";
        var rels = relsIndex >= 0 ? XDocument.Parse(Encoding.UTF8.GetString(parts[relsIndex].Data)) : new XDocument(new XElement(pr + "Relationships"));
        foreach (var (rid, target, _) in ctx.Added)
            rels.Root!.Add(new XElement(pr + "Relationship", new XAttribute("Id", rid), new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image"), new XAttribute("Target", target)));
        var relsBytes = Encoding.UTF8.GetBytes(rels.ToString(SaveOptions.DisableFormatting));
        if (relsIndex >= 0) parts[relsIndex] = (parts[relsIndex].Name, parts[relsIndex].Time, relsBytes); else parts.Add(("word/_rels/document.xml.rels", DateTimeOffset.Now, relsBytes));

        var ctIndex = parts.FindIndex(p => p.Name.Equals("[Content_Types].xml", StringComparison.OrdinalIgnoreCase));
        if (ctIndex < 0) return;
        var ct = XDocument.Parse(Encoding.UTF8.GetString(parts[ctIndex].Data)); XNamespace cn = ct.Root!.Name.Namespace;
        foreach (var ext in ctx.Added.Select(a => a.Image).GroupBy(i => i.Extension).Select(g => g.First()))
            if (!ct.Root.Elements(cn + "Default").Any(d => string.Equals((string?)d.Attribute("Extension"), ext.Extension, StringComparison.OrdinalIgnoreCase)))
                ct.Root.AddFirst(new XElement(cn + "Default", new XAttribute("Extension", ext.Extension), new XAttribute("ContentType", ext.ContentType)));
        parts[ctIndex] = (parts[ctIndex].Name, parts[ctIndex].Time, Encoding.UTF8.GetBytes(ct.ToString(SaveOptions.DisableFormatting)));
    }

    private static XElement DrawingRun(ImageContext ctx, string key, WordImageToken.Ref token, WordImage image)
    {
        var width = Math.Clamp(token.Width ?? (token.Kind == "QR" ? 100 : Math.Min(image.WidthPx, 180)), 16, 600);
        var height = Math.Max(1, (int)Math.Round(width * (double)image.HeightPx / Math.Max(1, image.WidthPx)));
        long cx = width * 9525L, cy = height * 9525L; var id = ctx.NextId(); var rid = ctx.RelFor(key, image);
        var drawing = new XElement(W + "drawing", new XElement(Wp + "inline", new XAttribute("distT", 0), new XAttribute("distB", 0), new XAttribute("distL", 0), new XAttribute("distR", 0),
            new XElement(Wp + "extent", new XAttribute("cx", cx), new XAttribute("cy", cy)),
            new XElement(Wp + "docPr", new XAttribute("id", 9000 + id), new XAttribute("name", "ErpImage" + id)),
            new XElement(A + "graphic", new XAttribute(XNamespace.Xmlns + "a", A.NamespaceName),
                new XElement(A + "graphicData", new XAttribute("uri", Pic.NamespaceName),
                    new XElement(Pic + "pic", new XAttribute(XNamespace.Xmlns + "pic", Pic.NamespaceName),
                        new XElement(Pic + "nvPicPr", new XElement(Pic + "cNvPr", new XAttribute("id", 9000 + id), new XAttribute("name", "ErpImage" + id)), new XElement(Pic + "cNvPicPr")),
                        new XElement(Pic + "blipFill", new XElement(A + "blip", new XAttribute(R + "embed", rid)), new XElement(A + "stretch", new XElement(A + "fillRect"))),
                        new XElement(Pic + "spPr", new XElement(A + "xfrm", new XElement(A + "off", new XAttribute("x", 0), new XAttribute("y", 0)), new XElement(A + "ext", new XAttribute("cx", cx), new XAttribute("cy", cy))),
                            new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst"))))))));
        return new XElement(W + "r", drawing);
    }

    /// <summary>Thay các mã ảnh trong đoạn văn bằng ảnh nội tuyến; mã không có ảnh tương ứng được giữ nguyên.</summary>
    private static void PlaceImages(XElement paragraph, ImageContext ctx)
    {
        var nodes = paragraph.Descendants(W + "t").ToList();
        if (nodes.Count == 0) return;
        var flat = string.Concat(nodes.Select(n => n.Value));
        foreach (var m in WordImageToken.Pattern.Matches(flat).Cast<Match>().Reverse())
        {
            var token = WordImageToken.FromMatch(m);
            if (!ctx.Images.TryGetValue(token.Key, out var image)) continue;
            InsertRun(nodes, m.Index, m.Length, DrawingRun(ctx, token.Key, token, image));
        }
    }

    private static void InsertRun(IReadOnlyList<XElement> nodes, int start, int length, XElement run)
    {
        var offset = 0; var first = -1; var last = -1; var firstOffset = 0; var lastOffset = 0;
        for (var i = 0; i < nodes.Count; i++)
        {
            var end = offset + nodes[i].Value.Length;
            if (first < 0 && start < end) { first = i; firstOffset = start - offset; }
            if (start + length <= end) { last = i; lastOffset = start + length - offset; break; }
            offset = end;
        }
        if (first < 0 || last < 0) return;
        var firstRun = nodes[first].Ancestors(W + "r").First();
        if (first == last)
        {
            var text = nodes[first].Value; var after = text[lastOffset..];
            nodes[first].Value = text[..firstOffset];
            firstRun.AddAfterSelf(run);
            if (after.Length > 0)
            {
                var afterRun = new XElement(W + "r", firstRun.Element(W + "rPr") is { } rp ? new XElement(rp) : null, new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), after));
                run.AddAfterSelf(afterRun);
            }
        }
        else
        {
            nodes[first].Value = nodes[first].Value[..firstOffset];
            for (var i = first + 1; i < last; i++) nodes[i].Value = "";
            nodes[last].Value = nodes[last].Value[lastOffset..];
            firstRun.AddAfterSelf(run);
        }
    }

    private static XmlReaderSettings SafeXmlSettings() => new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxExpandedBytes };

    private static void MergeXml(XDocument xml, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>> collections, ImageContext? images = null)
    {
        if (xml.Root == null) return;
        // A template row marked with {{#Lines}}/{{/Lines}}, {{#Steps}}/{{/Steps}}, etc. repeats per detail row.
        foreach (var row in xml.Descendants(W + "tr").ToList())
        {
            var text = string.Concat(row.Descendants(W + "t").Select(t => t.Value));
            var marker = CollectionMarker.Match(text);
            if (!marker.Success) continue;
            var collectionName = marker.Groups[1].Value;
            if (!collections.TryGetValue(collectionName, out var records) || !text.Contains("{{/" + collectionName + "}}", StringComparison.Ordinal)) continue;
            var outputRows = new List<XElement>();
            foreach (var line in records)
            {
                var clone = new XElement(row);
                ReplaceParagraphTokens(clone, values, line, collectionName);
                outputRows.Add(clone);
            }
            row.ReplaceWith(outputRows);
        }
        foreach (var paragraph in xml.Descendants(W + "p"))
        {
            if (images != null) PlaceImages(paragraph, images);
            MergeFieldCodes(paragraph, values);
            ReplaceParagraphTokens(paragraph, values, null, null);
        }
    }

    private static void MergeFieldCodes(XElement paragraph, IReadOnlyDictionary<string, string> values)
    {
        var elements = paragraph.Descendants().ToList();
        foreach (var instruction in elements.Where(x => x.Name == W + "instrText"))
        {
            var match = FieldCode.Match(instruction.Value);
            if (!match.Success || !values.TryGetValue(match.Groups[1].Value, out var replacement)) continue;
            var after = elements.SkipWhile(x => !ReferenceEquals(x, instruction)).Skip(1).FirstOrDefault(x => x.Name == W + "t");
            if (after != null) after.Value = replacement;
        }
    }

    private static void ReplaceParagraphTokens(XElement root, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string>? line, string? collectionName)
    {
        var textNodes = root.Descendants(W + "t").ToList();
        if (textNodes.Count == 0) return;
        var flat = string.Concat(textNodes.Select(n => n.Value));
        var matches = Token.Matches(flat).Cast<Match>().ToList();
        foreach (var m in matches.AsEnumerable().Reverse())
        {
            var key = m.Groups[1].Value;
            string? replacement = null;
            if (line != null && line.TryGetValue(key, out var lineValue)) replacement = lineValue;
            else if (values.TryGetValue(key, out var value)) replacement = value;
            if (replacement == null) continue;
            ReplaceRange(textNodes, m.Index, m.Length, replacement);
        }
        if (collectionName != null)
        {
            flat = string.Concat(textNodes.Select(n => n.Value));
            var markers = new[] { "{{#" + collectionName + "}}", "{{/" + collectionName + "}}" };
            var ranges = markers.SelectMany(marker => Regex.Matches(flat, Regex.Escape(marker)).Cast<Match>()).OrderByDescending(m => m.Index);
            foreach (var marker in ranges) ReplaceRange(textNodes, marker.Index, marker.Length, "");
        }
    }

    private static void ReplaceRange(IReadOnlyList<XElement> nodes, int start, int length, string value)
    {
        var offset = 0; var first = -1; var last = -1; var firstOffset = 0; var lastOffset = 0;
        for (var i = 0; i < nodes.Count; i++)
        {
            var end = offset + nodes[i].Value.Length;
            if (first < 0 && start < end) { first = i; firstOffset = start - offset; }
            if (start + length <= end) { last = i; lastOffset = start + length - offset; break; }
            offset = end;
        }
        if (first < 0 || last < 0) return;
        if (first == last) { nodes[first].Value = nodes[first].Value[..firstOffset] + value + nodes[first].Value[lastOffset..]; return; }
        nodes[first].Value = nodes[first].Value[..firstOffset] + value;
        for (var i = first + 1; i < last; i++) nodes[i].Value = "";
        nodes[last].Value = nodes[last].Value[lastOffset..];
    }
}
