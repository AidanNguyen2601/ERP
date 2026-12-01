using System.Diagnostics;
using ERP.Web.Infrastructure;

namespace ERP.Web.Services;

/// <summary>Chuyển tệp Word (.docx) sang PDF giữ nguyên bố cục.</summary>
public interface IDocxPdfConverter
{
    /// <summary>Máy chủ có bộ chuyển đổi hay không (để ẩn / tắt nút PDF).</summary>
    bool IsAvailable { get; }
    Task<byte[]> ConvertAsync(byte[] docx, CancellationToken ct = default);
}

/// <summary>Dùng LibreOffice chạy nền (soffice --headless --convert-to pdf). Đường dẫn lấy từ biến môi trường ERP_SOFFICE, hoặc tìm soffice / libreoffice trong PATH và các thư mục cài đặt quen thuộc.</summary>
public sealed class LibreOfficeConverter : IDocxPdfConverter
{
    // LibreOffice không chạy song song an toàn với cùng một hồ sơ người dùng: tuần tự hóa và dùng hồ sơ riêng cho mỗi lần chạy
    private static readonly SemaphoreSlim Gate = new(2, 2);
    private static readonly Lazy<string?> Exe = new(Locate);
    private readonly ILogger<LibreOfficeConverter> _log;
    public LibreOfficeConverter(ILogger<LibreOfficeConverter> log) => _log = log;

    public bool IsAvailable => Exe.Value != null;

    private static string? Locate()
    {
        var env = Environment.GetEnvironmentVariable("ERP_SOFFICE");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;
        var names = OperatingSystem.IsWindows() ? new[] { "soffice.exe" } : new[] { "soffice", "libreoffice" };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var n in names) { try { var p = Path.Combine(dir, n); if (File.Exists(p)) return p; } catch { } }
        var common = OperatingSystem.IsWindows()
            ? new[] { @"C:\Program Files\LibreOffice\program\soffice.exe", @"C:\Program Files (x86)\LibreOffice\program\soffice.exe" }
            : new[] { "/usr/bin/soffice", "/usr/lib/libreoffice/program/soffice", "/opt/libreoffice/program/soffice" };
        return common.FirstOrDefault(File.Exists);
    }

    public async Task<byte[]> ConvertAsync(byte[] docx, CancellationToken ct = default)
    {
        var exe = Exe.Value ?? throw new BusinessException("Máy chủ chưa cài LibreOffice nên chưa xuất được PDF. Quản trị viên cài LibreOffice (hoặc dùng bản image có sẵn) rồi thử lại; bạn vẫn có thể tải bản Word.");
        var work = Path.Combine(Path.GetTempPath(), "erp-pdf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        await Gate.WaitAsync(ct);
        try
        {
            var input = Path.Combine(work, "in.docx");
            await File.WriteAllBytesAsync(input, docx, ct);
            var profile = new Uri(Path.Combine(work, "profile")).AbsoluteUri;
            var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "--headless", "--norestore", "--nolockcheck", "--nodefault", "--nofirststartwizard", "-env:UserInstallation=" + profile, "--convert-to", "pdf:writer_pdf_Export", "--outdir", work, input }) psi.ArgumentList.Add(a);
            psi.Environment["HOME"] = work;
            using var proc = Process.Start(psi) ?? throw new BusinessException("Không khởi chạy được bộ chuyển đổi PDF.");
            var stdout = proc.StandardOutput.ReadToEndAsync(ct); var stderr = proc.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(90));
            try { await proc.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { try { proc.Kill(true); } catch { } throw new BusinessException("Chuyển PDF quá thời gian chờ. Hãy thử lại hoặc dùng bản Word."); }
            var output = Path.Combine(work, "in.pdf");
            if (!File.Exists(output))
            {
                _log.LogWarning("LibreOffice không tạo được PDF (mã {Code}): {Err} {Out}", proc.ExitCode, await stderr, await stdout);
                throw new BusinessException("Không chuyển được tệp sang PDF. Kiểm tra mẫu Word rồi thử lại.");
            }
            return await File.ReadAllBytesAsync(output, ct);
        }
        finally
        {
            Gate.Release();
            try { Directory.Delete(work, true); } catch { }
        }
    }
}
