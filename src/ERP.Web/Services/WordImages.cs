using System.IO.Compression;
using System.Text.RegularExpressions;

namespace ERP.Web.Services;

/// <summary>Ảnh sẵn sàng chèn vào Word.</summary>
public sealed record WordImage(byte[] Bytes, string Extension, int WidthPx, int HeightPx)
{
    public string ContentType => Extension == "jpeg" ? "image/jpeg" : "image/png";
}

/// <summary>Cú pháp chèn ảnh trong mẫu Word: {{Image:Tên}}, {{QR:Trường hoặc nội dung}}, kèm {{...|w=120}} để chỉnh chiều rộng (px).</summary>
public static class WordImageToken
{
    public static readonly Regex Pattern = new(@"\{\{\s*(Image|QR)\s*:\s*([^}|]+?)\s*(?:\|\s*w\s*=\s*(\d{1,3})\s*)?\}\}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public sealed record Ref(string Kind, string Name, int? Width)
    { public string Key => Kind.ToLowerInvariant() + ":" + Name.ToLowerInvariant(); }

    public static Ref FromMatch(Match m) => new(m.Groups[1].Value.Equals("QR", StringComparison.OrdinalIgnoreCase) ? "QR" : "Image", m.Groups[2].Value.Trim(), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : null);
}

/// <summary>Đọc kích thước và loại ảnh PNG / JPEG, và vẽ mã QR ra PNG (không phụ thuộc thư viện ngoài).</summary>
public static class WordImageTools
{
    public const int MaxImageBytes = 1024 * 1024;

    public static WordImage? Read(byte[] data)
    {
        if (data.Length > 24 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
        {
            int w = data[16] << 24 | data[17] << 16 | data[18] << 8 | data[19], h = data[20] << 24 | data[21] << 16 | data[22] << 8 | data[23];
            return w > 0 && h > 0 && w <= 10000 && h <= 10000 ? new WordImage(data, "png", w, h) : null;
        }
        if (data.Length > 4 && data[0] == 0xFF && data[1] == 0xD8)
        {
            var i = 2;
            while (i + 9 < data.Length)
            {
                if (data[i] != 0xFF) { i++; continue; }
                var marker = data[i + 1];
                if (marker is 0xD8 or 0x01 || marker is >= 0xD0 and <= 0xD7) { i += 2; continue; }
                var len = data[i + 2] << 8 | data[i + 3];
                if (marker is >= 0xC0 and <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC))
                {
                    int h = data[i + 5] << 8 | data[i + 6], w = data[i + 7] << 8 | data[i + 8];
                    return w > 0 && h > 0 && w <= 10000 && h <= 10000 ? new WordImage(data, "jpeg", w, h) : null;
                }
                i += 2 + len;
            }
        }
        return null;
    }

    /// <summary>Mã QR dạng PNG đen trắng; trả về null nếu nội dung quá dài so với giới hạn của bộ mã hóa.</summary>
    public static WordImage? QrPng(string text, int scale = 6)
    {
        var modules = QrCode.Encode(text);
        if (modules == null) return null;
        const int quiet = 2;
        var n = modules.Length; var size = (n + quiet * 2) * scale;
        var raw = new byte[(size + 1) * size];   // mỗi dòng: 1 byte bộ lọc + dữ liệu 8-bit xám
        for (var y = 0; y < size; y++)
        {
            var row = y * (size + 1); raw[row] = 0;
            var my = y / scale - quiet;
            for (var x = 0; x < size; x++)
            {
                var mx = x / scale - quiet;
                var dark = my >= 0 && my < n && mx >= 0 && mx < n && modules[my][mx];
                raw[row + 1 + x] = dark ? (byte)0 : (byte)255;
            }
        }
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        Chunk(ms, "IHDR", new byte[] { (byte)(size >> 24), (byte)(size >> 16), (byte)(size >> 8), (byte)size, (byte)(size >> 24), (byte)(size >> 16), (byte)(size >> 8), (byte)size, 8, 0, 0, 0, 0 });
        using (var z = new MemoryStream()) { using (var zs = new ZLibStream(z, CompressionLevel.Optimal, true)) zs.Write(raw); Chunk(ms, "IDAT", z.ToArray()); }
        Chunk(ms, "IEND", Array.Empty<byte>());
        return new WordImage(ms.ToArray(), "png", size, size);
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new[] { (byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length };
        s.Write(len);
        var t = System.Text.Encoding.ASCII.GetBytes(type); s.Write(t); s.Write(data);
        var crc = Crc32(t, data);
        s.Write(new[] { (byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc });
    }

    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(i => { var c = (uint)i; for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1; return c; }).ToArray();
    private static uint Crc32(byte[] a, byte[] b)
    {
        var c = 0xFFFFFFFFu;
        foreach (var x in a) c = Table[(c ^ x) & 0xFF] ^ (c >> 8);
        foreach (var x in b) c = Table[(c ^ x) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}
