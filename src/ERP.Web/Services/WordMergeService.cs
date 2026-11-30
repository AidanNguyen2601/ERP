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

    public byte[] Merge(byte[] source, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>> collections)
    {
        Validate(source);
        using var input = new MemoryStream(source, writable: false);
        using var sourceZip = new ZipArchive(input, ZipArchiveMode.Read);
        using var output = new MemoryStream();
        using (var outputZip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in sourceZip.Entries)
            {
                var target = outputZip.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                target.LastWriteTime = entry.LastWriteTime;
                using var from = entry.Open(); using var to = target.Open();
                if (entry.FullName.StartsWith("word/", StringComparison.OrdinalIgnoreCase) && entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                {
                    using var reader = XmlReader.Create(from, SafeXmlSettings());
                    var xml = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
                    MergeXml(xml, values, collections);
                    xml.Save(to, SaveOptions.DisableFormatting);
                }
                else from.CopyTo(to);
            }
        }
        return output.ToArray();
    }

    private static XmlReaderSettings SafeXmlSettings() => new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxExpandedBytes };

    private static void MergeXml(XDocument xml, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>> collections)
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
