using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Lịch sử sao lưu cơ sở dữ liệu (tệp .bak nằm trên máy chủ SQL Server)</summary>
public class BackupRecord
{
    public int Id { get; set; }
    [System.ComponentModel.DataAnnotations.StringLength(260)] public string FilePath { get; set; } = string.Empty;
    public bool Success { get; set; }
    public bool Verified { get; set; }
    public bool Automatic { get; set; }
    [System.ComponentModel.DataAnnotations.StringLength(500)] public string? Error { get; set; }
    [System.ComponentModel.DataAnnotations.StringLength(150)] public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public int DurationMs { get; set; }
    /// <summary>Thời điểm tệp đã được xóa khỏi máy chủ SQL theo chính sách giữ tệp</summary>
    public DateTime? DeletedAt { get; set; }
}

/// <summary>
/// Sao lưu cơ sở dữ liệu bằng lệnh BACKUP DATABASE (tệp ghi trên máy chủ SQL Server, thư mục lấy từ cài đặt Backup.Path),
/// kiểm tra lại bằng RESTORE VERIFYONLY và lưu lịch sử. Tài khoản kết nối cần quyền sao lưu (db_owner / db_backupoperator).
/// </summary>

/// <summary>Lần diễn tập phục hồi: khôi phục tệp sao lưu vào cơ sở dữ liệu tạm, kiểm tra toàn vẹn rồi xóa</summary>
public class BackupDrill
{
    public int Id { get; set; }
    public int BackupRecordId { get; set; }
    public bool Success { get; set; }
    [System.ComponentModel.DataAnnotations.StringLength(1000)] public string? Detail { get; set; }
    [System.ComponentModel.DataAnnotations.StringLength(150)] public string? RunBy { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
    public int DurationMs { get; set; }
}
public class BackupService
{
    private readonly ErpDbContext _db;
    private readonly SettingsService _set;
    public BackupService(ErpDbContext db, SettingsService set) { _db = db; _set = set; }

    public async Task<string> FolderAsync() => (await _set.GetAsync("Backup.Path", "/var/opt/mssql/data")).Trim();

    public async Task<BackupRecord> RunAsync(string? by, bool automatic)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var dbName = _db.Database.GetDbConnection().Database;
        var folder = (await FolderAsync()).TrimEnd('/', '\\');
        var sep = folder.Contains('\\') ? "\\" : "/";
        var file = $"{folder}{sep}{dbName}_{DateTime.Now:yyyyMMdd_HHmmss}.bak";
        var rec = new BackupRecord { FilePath = file, CreatedBy = by, Automatic = automatic };
        try
        {
            await _db.Database.ExecuteSqlAsync($"BACKUP DATABASE {dbName} TO DISK = {file} WITH INIT, CHECKSUM");
            rec.Success = true;
            try { await _db.Database.ExecuteSqlAsync($"RESTORE VERIFYONLY FROM DISK = {file} WITH CHECKSUM"); rec.Verified = true; }
            catch (Exception vx) { rec.Error = "Đã sao lưu nhưng kiểm tra tệp thất bại: " + Trim(vx.Message); }
        }
        catch (Exception ex) { rec.Success = false; rec.Error = Trim(ex.Message); }
        rec.DurationMs = (int)sw.ElapsedMilliseconds;
        _db.BackupRecords.Add(rec);
        await _db.SaveChangesAsync();
        if (rec.Success) await PruneAsync();
        return rec;
    }

    public async Task<int> KeepDaysAsync() => (int)await _set.DecAsync("Backup.KeepDays", 0);

    /// <summary>Các tệp sao lưu quá hạn giữ (chưa xóa). Luôn giữ lại ít nhất bản sao lưu thành công mới nhất.</summary>
    public async Task<List<BackupRecord>> ExpiredAsync()
    {
        var days = await KeepDaysAsync();
        if (days <= 0) return new();
        var cut = DateTime.Now.AddDays(-days);
        var latest = await _db.BackupRecords.Where(b => b.Success).OrderByDescending(b => b.CreatedAt).Select(b => (int?)b.Id).FirstOrDefaultAsync();
        return await _db.BackupRecords.Where(b => b.Success && b.DeletedAt == null && b.CreatedAt < cut && b.Id != latest).OrderBy(b => b.CreatedAt).ToListAsync();
    }

    /// <summary>
    /// Xóa tệp quá hạn bằng master.dbo.xp_delete_file (cần quyền sysadmin trên SQL Server). Không đủ quyền thì giữ nguyên, trả về thông báo;
    /// màn hình Sao lưu hiển thị kịch bản để quản trị SQL chạy thủ công.
    /// </summary>
    public async Task<(int Deleted, string? Error)> PruneAsync()
    {
        var list = await ExpiredAsync();
        var n = 0;
        foreach (var b in list)
        {
            try { await _db.Database.ExecuteSqlAsync($"EXEC master.dbo.xp_delete_file 0, {b.FilePath}"); b.DeletedAt = DateTime.Now; n++; }
            catch (Exception ex) { await _db.SaveChangesAsync(); await _set.SetAsync("Backup.PruneError", Trim(ex.Message)); return (n, ex.Message); }
        }
        await _db.SaveChangesAsync();
        await _set.SetAsync("Backup.PruneError", "");
        return (n, null);
    }

    /// <summary>Kịch bản xóa thủ công cho quản trị SQL (khi tài khoản ứng dụng không đủ quyền)</summary>
    public static string ManualScript(IEnumerable<BackupRecord> files) =>
        string.Join("\n", files.Select(f => $"EXEC master.dbo.xp_delete_file 0, N'{f.FilePath}';"));

    /// <summary>Đánh dấu đã xóa (sau khi quản trị SQL xóa thủ công)</summary>
    public async Task<int> MarkDeletedAsync()
    {
        var list = await ExpiredAsync();
        foreach (var b in list) b.DeletedAt = DateTime.Now;
        await _db.SaveChangesAsync();
        return list.Count;
    }

    private static string Trim(string s) => s.Length > 480 ? s[..480] : s;

    /// <summary>Bao tên đối tượng SQL trong [] như QUOTENAME (cho tên 3 phần, nơi không truyền tham số được)</summary>
    private static string Q(string name) => "[" + name.Replace("]", "]]") + "]";

    // ------------------------------------------------------------------ Diễn tập phục hồi
    private static readonly string[] DrillTables = { "Users", "Items", "JournalEntries", "InventoryDocs", "Invoices" };

    /// <summary>Khôi phục tệp sao lưu vào cơ sở dữ liệu tạm, chạy DBCC CHECKDB, đối chiếu số dòng một số bảng chính rồi xóa cơ sở dữ liệu tạm</summary>
    public async Task<BackupDrill> DrillAsync(int recordId, string? by)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var rec = await _db.BackupRecords.FindAsync(recordId);
        var drill = new BackupDrill { BackupRecordId = recordId, RunBy = by };
        var src = _db.Database.GetDbConnection().Database; var tmp = $"{src}_drill_{DateTime.Now:HHmmss}";
        var created = false;
        try
        {
            if (rec == null || !rec.Success || rec.DeletedAt != null) throw new InvalidOperationException("Chỉ diễn tập với bản sao lưu thành công và chưa bị xóa tệp.");
            var conn = _db.Database.GetDbConnection(); if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
            string dataPath; var files = new List<(string Logical, string Type)>();
            using (var cmd = conn.CreateCommand()) { cmd.CommandText = "SELECT CONVERT(nvarchar(500), SERVERPROPERTY('InstanceDefaultDataPath'))"; dataPath = (await cmd.ExecuteScalarAsync())?.ToString() ?? ""; }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "RESTORE FILELISTONLY FROM DISK = @file"; cmd.CommandTimeout = 300;
                var pf = cmd.CreateParameter(); pf.ParameterName = "@file"; pf.Value = rec.FilePath; cmd.Parameters.Add(pf);
                using var rd = await cmd.ExecuteReaderAsync(); while (await rd.ReadAsync()) files.Add((rd.GetString(0), rd.GetString(2)));
            }
            const char Bs = (char)92;
            if (string.IsNullOrWhiteSpace(dataPath)) { var d = rec.FilePath.LastIndexOfAny(new[] { '/', Bs }); dataPath = d > 0 ? rec.FilePath[..(d + 1)] : "/var/opt/mssql/data/"; }
            if (!dataPath.EndsWith('/') && !dataPath.EndsWith(Bs)) dataPath += dataPath.Contains(Bs) ? Bs.ToString() : "/";
            // Mọi giá trị (tên CSDL tạm, đường dẫn, tên tệp logic) đi qua tham số {n}; chuỗi lệnh chỉ chứa chỉ số tham số
            var args = new List<object> { tmp, rec.FilePath };
            var moves = new List<string>();
            for (var i = 0; i < files.Count; i++)
            {
                moves.Add("MOVE {" + args.Count + "} TO {" + (args.Count + 1) + "}");
                args.Add(files[i].Logical); args.Add(dataPath + tmp + "_" + i + (files[i].Type == "L" ? ".ldf" : ".mdf"));
            }
            var restoreSql = "RESTORE DATABASE {0} FROM DISK = {1} WITH " + string.Join(", ", moves) + ", REPLACE, CHECKSUM";
            await _db.Database.ExecuteSqlRawAsync(restoreSql, args);
            created = true;
            await _db.Database.ExecuteSqlAsync($"DBCC CHECKDB ({tmp}) WITH NO_INFOMSGS");
            var parts = new List<string>();
            foreach (var t in DrillTables)
            {
                using var cmd = conn.CreateCommand(); cmd.CommandText = $"SELECT (SELECT COUNT(*) FROM {Q(tmp)}.dbo.{Q(t)}), (SELECT COUNT(*) FROM {Q(src)}.dbo.{Q(t)})";
                using var rd = await cmd.ExecuteReaderAsync(); if (await rd.ReadAsync()) parts.Add($"{t}: {rd.GetInt32(0)} (hiện tại {rd.GetInt32(1)})");
            }
            drill.Success = true; drill.Detail = "Khôi phục và kiểm tra toàn vẹn thành công. Số dòng trong bản sao lưu: " + string.Join("; ", parts);
        }
        catch (Exception ex) { drill.Success = false; drill.Detail = Trim("Diễn tập phục hồi thất bại: " + ex.Message); }
        finally
        {
            if (created)
            {
                try { await _db.Database.ExecuteSqlAsync($"DECLARE @n sysname = {tmp}; DECLARE @s nvarchar(max) = N'ALTER DATABASE ' + QUOTENAME(@n) + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE ' + QUOTENAME(@n); EXEC (@s);"); }
                catch (Exception dx) { drill.Detail = Trim((drill.Detail ?? "") + " Chưa xóa được cơ sở dữ liệu tạm " + tmp + ": " + dx.Message); }
            }
        }
        drill.DurationMs = (int)sw.ElapsedMilliseconds;
        _db.BackupDrills.Add(drill); await _db.SaveChangesAsync();
        return drill;
    }

    /// <summary>Lần diễn tập thành công gần nhất (null nếu chưa từng)</summary>
    public Task<BackupDrill?> LastGoodDrillAsync() => _db.BackupDrills.Where(d => d.Success).OrderByDescending(d => d.At).FirstOrDefaultAsync();

    /// <summary>Kịch bản phục hồi mẫu cho một bản sao lưu (hiển thị để quản trị SQL làm theo)</summary>
    public static string RestoreScript(string db, string file) =>
        $"-- 1. Ngắt người dùng và khôi phục (CHẠY TRÊN MÁY CHỦ SQL, sau khi đã dừng ứng dụng)\nALTER DATABASE [{db}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;\nRESTORE DATABASE [{db}] FROM DISK = N'{file}' WITH REPLACE, CHECKSUM;\nALTER DATABASE [{db}] SET MULTI_USER;\n-- 2. Kiểm tra\nDBCC CHECKDB ([{db}]) WITH NO_INFOMSGS;";
}
