using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Data;

/// <summary>
/// Dữ liệu mẫu theo người dùng: khoảng 30 tài khoản đủ vai trò (mật khẩu mẫu Abc@123), hồ sơ nhân viên và chấm công tương ứng,
/// khách hàng / nhà cung cấp, khách tiềm năng CRM, đơn mua và đơn bán do các tài khoản đó lập (có đơn đã nhận hàng, giao hàng, xuất hóa đơn).
/// Chạy nhiều lần không trùng; tắt bằng Database:SeedUserData = false.
/// </summary>
public static class UserDataSeeder
{
    private const string Pass = "Abc@123";

    private static readonly string[] Last = { "Nguyễn", "Trần", "Lê", "Phạm", "Hoàng", "Huỳnh", "Phan", "Vũ", "Võ", "Đặng", "Bùi", "Đỗ", "Hồ", "Ngô", "Dương" };
    private static readonly string[] Mid = { "Văn", "Thị", "Minh", "Quốc", "Thanh", "Ngọc", "Hữu", "Anh", "Gia", "Thu" };
    private static readonly string[] First = { "An", "Bình", "Châu", "Dũng", "Giang", "Hạnh", "Hùng", "Khoa", "Lan", "Linh", "Long", "Mai", "Nam", "Nhung", "Phát", "Quang", "Sơn", "Thảo", "Trang", "Tuấn", "Vy", "Yến", "Đạt", "Hiếu", "Khánh", "Loan", "Nghĩa", "Oanh", "Phúc", "Tâm" };

    public static async Task SeedAsync(IServiceProvider sp, ErpDbContext db, ILogger log, bool force = false)
    {
        var cfg = sp.GetRequiredService<IConfiguration>();
        if (!force && !cfg.GetValue("Database:SeedUserData", true)) return;
        if (await db.Users.AnyAsync(u => u.Username == "nv.sale01")) return;
        async Task Step(string name, Func<Task> f)
        {
            try { await f(); }
            catch (Exception ex) { log.LogWarning(ex, "Dữ liệu người dùng mẫu: bước {Step} lỗi", name); db.ChangeTracker.Clear(); }
        }
        List<AppUser> users = new();
        await Step("Users", async () => users = await Users(sp, db));
        if (users.Count == 0) return;
        await Step("Employees", () => Employees(db, users));
        await Step("Partners", () => Partners(db));
        await Step("Leads", () => Leads(db, users));
        await Step("Purchase", () => Purchases(sp, db, users));
        await Step("Sales", () => SalesOrders(sp, db, users));
        await Step("WorkshopAccess", () => Workshops(db, users));
    }

    private static DateTime Clamp(DateTime d, DateTime from) => d < from ? from.AddDays((d - DateTime.Today).Days % 5 * -1 + 1) : d;

    private static string Name(Random r) => $"{Last[r.Next(Last.Length)]} {Mid[r.Next(Mid.Length)]} {First[r.Next(First.Length)]}";

    // ------------------------------------------------------------------ Tài khoản
    private static async Task<List<AppUser>> Users(IServiceProvider sp, ErpDbContext db)
    {
        var hasher = sp.GetRequiredService<IPasswordHasher<AppUser>>(); var r = new Random(1912);
        var plan = new (string Prefix, string Role, string Dept, int Count)[]
        {
            ("sale", AppRoles.Sales, "Phòng Kinh doanh", 6), ("buy", AppRoles.Purchasing, "Phòng Mua hàng", 3), ("kho", AppRoles.Warehouse, "Kho vận", 4),
            ("sx", AppRoles.Production, "Xưởng sản xuất", 6), ("qc", AppRoles.Quality, "Phòng Quản lý chất lượng", 3), ("kt", AppRoles.Accountant, "Phòng Kế toán", 3),
            ("bt", AppRoles.Maintenance, "Bộ phận Bảo trì", 3), ("gd", AppRoles.Director, "Ban Giám đốc", 2)
        };
        var existing = (await db.Users.Select(u => u.Username).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var list = new List<AppUser>();
        foreach (var (prefix, role, dept, count) in plan)
            for (var i = 1; i <= count; i++)
            {
                var username = $"nv.{prefix}{i:00}"; if (existing.Contains(username)) continue;
                var u = new AppUser { Username = username, FullName = Name(r), Role = role, Department = dept, Email = $"{username}@noithatdemo.vn", IsActive = true, CreatedAt = DateTime.Today.AddDays(-r.Next(30, 400)) };
                u.PasswordHash = hasher.HashPassword(u, Pass);
                list.Add(u);
            }
        db.Users.AddRange(list); await db.SaveChangesAsync();
        return list;
    }

    // ------------------------------------------------------------------ Nhân viên và chấm công
    private static async Task Employees(ErpDbContext db, List<AppUser> users)
    {
        var r = new Random(77); var max = await db.Employees.CountAsync() + 1000;
        var pos = new Dictionary<string, (string Title, decimal Salary)>
        {
            [AppRoles.Sales] = ("Nhân viên kinh doanh", 12_000_000), [AppRoles.Purchasing] = ("Nhân viên mua hàng", 11_000_000), [AppRoles.Warehouse] = ("Thủ kho", 9_500_000),
            [AppRoles.Production] = ("Công nhân / tổ trưởng sản xuất", 9_000_000), [AppRoles.Quality] = ("Nhân viên QC", 11_000_000), [AppRoles.Accountant] = ("Kế toán viên", 13_000_000),
            [AppRoles.Maintenance] = ("Kỹ thuật viên bảo trì", 11_500_000), [AppRoles.Director] = ("Phó giám đốc", 35_000_000)
        };
        var emps = new List<Employee>();
        foreach (var u in users)
        {
            var (title, salary) = pos.GetValueOrDefault(u.Role, ("Nhân viên", 9_000_000)); salary = Math.Round(salary * (decimal)(0.9 + r.NextDouble() * 0.4) / 100_000m) * 100_000m;
            emps.Add(new Employee
            {
                Code = $"NV{++max}", FullName = u.FullName, Department = u.Department, Position = title, StartDate = DateTime.Today.AddDays(-r.Next(60, 1500)),
                BaseSalary = salary, InsuranceSalary = salary, Allowance = 500_000, NonTaxAllowance = 730_000, Dependents = r.Next(0, 3), Email = u.Email, Phone = $"09{r.Next(10000000, 99999999)}",
                Gender = r.Next(2) == 0 ? Gender.Male : Gender.Female, DateOfBirth = DateTime.Today.AddYears(-r.Next(22, 50)).AddDays(-r.Next(300)), IdNumber = $"079{r.Next(100000000, 999999999)}",
                BankName = "Vietcombank", BankAccountNo = $"00{r.Next(10000000, 99999999)}{r.Next(10, 99)}", IsActive = true
            });
        }
        db.Employees.AddRange(emps); await db.SaveChangesAsync();
        // chấm công tháng này và tháng trước
        var today = DateTime.Today; var prev = today.AddMonths(-1);
        foreach (var e in emps)
        {
            db.Attendances.Add(new Attendance { EmployeeId = e.Id, Year = prev.Year, Month = prev.Month, WorkDays = 24 - r.Next(0, 3), OvertimeHours = r.Next(0, 20), LeaveDays = r.Next(0, 2), Source = "Mẫu" });
            db.Attendances.Add(new Attendance { EmployeeId = e.Id, Year = today.Year, Month = today.Month, WorkDays = Math.Max(1, Math.Min(22, today.Day * 22 / 30 - r.Next(0, 2))), OvertimeHours = r.Next(0, 10), LeaveDays = 0, Source = "Mẫu" });
        }
        await db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ Khách hàng / nhà cung cấp
    private static async Task Partners(ErpDbContext db)
    {
        var customers = new[] { "Công ty TNHH Nội thất Hòa Phát Sài Gòn", "Công ty CP Xây dựng Kiến An", "Khách sạn Hoàng Gia", "Công ty TNHH Văn phòng Phẩm Đại Nam", "Trường Mầm non Hoa Sen", "Công ty CP Địa ốc Phú Mỹ", "Nhà hàng Hương Việt", "Công ty TNHH Thiết kế Kiến trúc Nhà Xinh", "Ngân hàng TMCP Đông Á – CN Quận 3", "Công ty CP Bất động sản Thịnh Vượng", "Bệnh viện Đa khoa Tâm Đức", "Công ty TNHH Giáo dục Tương Lai", "Cửa hàng Nội thất Bảo Anh", "Công ty CP Du lịch Biển Xanh", "Công ty TNHH Điện máy Gia Huy" };
        var vendors = new[] { "Công ty TNHH Gỗ Công nghiệp Tân Phát", "Công ty CP Ván MDF Bình Dương", "Công ty TNHH Phụ kiện Nội thất Việt Hàn", "Công ty TNHH Sơn Hải Âu", "Công ty CP Bao bì Nam Việt", "Công ty TNHH Vận tải Hòa Bình", "Công ty TNHH Vít và Ốc Đồng Nai", "Công ty CP Mút xốp An Phú", "Công ty TNHH Kính Cường lực Đại Dương", "Công ty TNHH Inox Sài Gòn" };
        var r = new Random(321); var streets = new[] { "Nguyễn Văn Linh", "Lê Văn Việt", "Quang Trung", "Cộng Hòa", "Hoàng Văn Thụ", "Phạm Văn Đồng", "Điện Biên Phủ", "Trường Chinh" };
        string Tax() => $"0{r.Next(300000000, 399999999)}";
        string Phone() => $"028{r.Next(30000000, 39999999)}";
        for (var i = 0; i < customers.Length; i++)
            db.Partners.Add(new Partner { Code = $"KH-U{i + 1:00}", Name = customers[i], TaxCode = Tax(), Address = $"{r.Next(10, 500)} {streets[r.Next(streets.Length)]}, TP. Hồ Chí Minh", Phone = Phone(), Email = $"lienhe{i + 1}@khach.vn", ContactPerson = Name(r), IsCustomer = true, CreditLimit = r.Next(2, 20) * 50_000_000m, PaymentTermDays = new[] { 15, 30, 45 }[r.Next(3)] });
        for (var i = 0; i < vendors.Length; i++)
            db.Partners.Add(new Partner { Code = $"NCC-U{i + 1:00}", Name = vendors[i], TaxCode = Tax(), Address = $"{r.Next(10, 500)} {streets[r.Next(streets.Length)]}, Bình Dương", Phone = Phone(), Email = $"kinhdoanh{i + 1}@ncc.vn", ContactPerson = Name(r), IsVendor = true, PaymentTermDays = new[] { 15, 30, 45 }[r.Next(3)] });
        await db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ CRM
    private static async Task Leads(ErpDbContext db, List<AppUser> users)
    {
        var sales = users.Where(u => u.Role == AppRoles.Sales).ToList(); if (sales.Count == 0) return;
        var r = new Random(555); var n = await db.Leads.CountAsync();
        var firms = new[] { "Công ty CP Nhà Việt", "Khu căn hộ Sunrise", "Công ty TNHH Dịch vụ Hưng Thịnh", "Trường THPT Lê Quý Đôn", "Quán cà phê The Corner", "Văn phòng Luật Minh Khang", "Công ty CP Phần mềm Sao Mai", "Spa & Clinic Lavender", "Showroom Ô tô Á Châu", "Công ty TNHH Logistics Bắc Nam", "Khách sạn Sao Biển", "Công ty CP Thực phẩm Hương Quê" };
        var sources = Enum.GetValues<LeadSource>(); var stages = new[] { LeadStage.New, LeadStage.Contacted, LeadStage.Qualified, LeadStage.Contacted, LeadStage.Lost, LeadStage.New };
        for (var i = 0; i < firms.Length; i++)
        {
            var o = sales[i % sales.Count];
            db.Leads.Add(new Lead { Code = $"LD-U{++n:000}", Name = firms[i], ContactName = Name(r), ContactTitle = new[] { "Giám đốc", "Trưởng phòng hành chính", "Kế toán trưởng", "Chủ đầu tư" }[r.Next(4)], Phone = $"09{r.Next(10000000, 99999999)}", Email = $"lead{i + 1}@example.vn", Source = sources[r.Next(sources.Length)], Stage = stages[i % stages.Length], OwnerId = o.Id, EstimatedValue = r.Next(2, 40) * 10_000_000m, Note = "Cần báo giá bộ nội thất văn phòng, giao trong quý." });
        }
        await db.SaveChangesAsync();
    }

    /// <summary>Ngày đầu tiên còn mở sổ (sau kỳ đã khóa gần nhất) – chứng từ mẫu chỉ lập từ ngày này để ghi sổ được</summary>
    private static async Task<DateTime> OpenFromAsync(ErpDbContext db)
    {
        var closed = await db.FiscalPeriods.Where(p => p.IsClosed).Select(p => new { p.Year, p.Month }).ToListAsync();
        if (closed.Count == 0) return DateTime.Today.AddDays(-90);
        var last = closed.OrderByDescending(p => p.Year * 12 + p.Month).First();
        return new DateTime(last.Year, last.Month, 1).AddMonths(1);
    }

    // ------------------------------------------------------------------ Đơn mua
    private static async Task Purchases(IServiceProvider sp, ErpDbContext db, List<AppUser> users)
    {
        var buyers = users.Where(u => u.Role == AppRoles.Purchasing).ToList(); var director = users.FirstOrDefault(u => u.Role == AppRoles.Director);
        if (buyers.Count == 0) return;
        var purchase = sp.GetRequiredService<PurchaseService>(); var invoices = sp.GetRequiredService<InvoiceService>(); var r = new Random(808);
        var from = await OpenFromAsync(db);
        var vendors = await db.Partners.Where(p => p.IsVendor && p.IsActive && !p.IsBlocked).ToListAsync();
        var items = await db.Items.Where(i => i.IsActive && (i.Type == ItemType.Material || i.Type == ItemType.Merchandise) && i.AvgCost > 0).Take(30).ToListAsync();
        var wh = await db.Warehouses.Where(w => w.IsActive).OrderBy(w => w.Id).ToListAsync(); if (vendors.Count == 0 || items.Count == 0 || wh.Count == 0) return;
        for (var k = 0; k < 24; k++)
        {
            var date = Clamp(DateTime.Today.AddDays(-r.Next(2, 75)), from); var buyer = buyers[k % buyers.Count]; var w = wh.FirstOrDefault(x => x.Code.StartsWith("KNVL")) ?? wh[0];
            var po = new PurchaseOrder { Date = date, VendorId = vendors[r.Next(vendors.Count)].Id, WarehouseId = w.Id, ExpectedDate = date.AddDays(5), CreatedById = buyer.Id, Number = await DocNumbers.NextAsync(db.PurchaseOrders.Select(x => x.Number), "DMH", date) };
            foreach (var it in items.OrderBy(_ => r.Next()).Take(r.Next(1, 4))) po.Lines.Add(new PurchaseOrderLine { ItemId = it.Id, Quantity = r.Next(5, 60), UnitPrice = Math.Round(it.AvgCost * (decimal)(0.95 + r.NextDouble() * 0.12) / 100m) * 100m, VatRate = it.VatRate });
            PurchaseService.Recalc(po); db.PurchaseOrders.Add(po); await db.SaveChangesAsync();
            if (k % 6 == 5) continue;                                   // giữ lại vài đơn nháp
            await purchase.SubmitAsync(po);
            if (po.Status == PoStatus.PendingApproval)
            {
                if (k % 4 == 3) continue;                               // vài đơn chờ duyệt
                po.ApprovedById = director?.Id; await purchase.ApproveAsync(po, true);
            }
            if (po.Status is PoStatus.Approved && k % 3 != 2)
            {
                var full = k % 5 != 4;
                await purchase.ReceiveAsync(po, date.AddDays(3), po.Lines.ToDictionary(l => l.Id, l => full ? l.Quantity : Math.Round(l.Quantity / 2, 0)));
                if (full && k % 2 == 0) { var inv = await purchase.CreateInvoiceAsync(po, date.AddDays(4), "1C26TMU", (900000 + k).ToString()); await invoices.IssueAsync(inv); }
            }
        }
    }

    // ------------------------------------------------------------------ Đơn bán
    private static async Task SalesOrders(IServiceProvider sp, ErpDbContext db, List<AppUser> users)
    {
        var sellers = users.Where(u => u.Role == AppRoles.Sales).ToList(); if (sellers.Count == 0) return;
        var sales = sp.GetRequiredService<SalesService>(); var invoices = sp.GetRequiredService<InvoiceService>(); var r = new Random(909);
        var from = await OpenFromAsync(db);
        var customers = await db.Partners.Where(p => p.IsCustomer && p.IsActive).ToListAsync();
        var items = await db.Items.Where(i => i.IsActive && (i.Type == ItemType.FinishedGood || i.Type == ItemType.Merchandise) && i.SalePrice > 0).Take(30).ToListAsync();
        var wh = await db.Warehouses.Where(w => w.IsActive).OrderBy(w => w.Id).ToListAsync(); if (customers.Count == 0 || items.Count == 0 || wh.Count == 0) return;
        var wTp = wh.FirstOrDefault(x => x.Code.StartsWith("KTP")) ?? wh[0];
        for (var k = 0; k < 36; k++)
        {
            var date = Clamp(DateTime.Today.AddDays(-r.Next(1, 60)), from); var seller = sellers[k % sellers.Count];
            var so = new SalesOrder { Date = date, CustomerId = customers[r.Next(customers.Count)].Id, WarehouseId = wTp.Id, DeliveryDate = date.AddDays(3), CreatedById = seller.Id, Number = await DocNumbers.NextAsync(db.SalesOrders.Select(x => x.Number), "DBH", date) };
            foreach (var it in items.OrderBy(_ => r.Next()).Take(r.Next(1, 4))) so.Lines.Add(new SalesOrderLine { ItemId = it.Id, Quantity = r.Next(1, 8), UnitPrice = it.SalePrice, DiscountPct = new[] { 0, 0, 5, 10 }[r.Next(4)], VatRate = it.VatRate });
            SalesService.Recalc(so); db.SalesOrders.Add(so); await db.SaveChangesAsync();
            if (k % 4 == 3) continue;                                   // đơn nháp
            try { await sales.ConfirmAsync(so, true); } catch { continue; }
            if (so.Status != SoStatus.Confirmed || k % 3 == 2) continue;   // một số đơn mới xác nhận, chưa giao
            // chỉ giao khi đủ tồn
            var stock = await db.StockLevels.Where(s => s.WarehouseId == wTp.Id).ToDictionaryAsync(s => s.ItemId, s => s.Quantity);
            if (so.Lines.Any(l => stock.GetValueOrDefault(l.ItemId) < l.Quantity)) continue;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                await sales.DeliverAsync(so, date.AddDays(2), so.Lines.ToDictionary(l => l.Id, l => l.Quantity));
                if (k % 2 == 0) { var inv = await sales.CreateInvoiceAsync(so, date.AddDays(2)); await invoices.IssueAsync(inv); }
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); db.ChangeTracker.Clear(); }
        }
    }

    // ------------------------------------------------------------------ Phân quyền theo xưởng
    private static async Task Workshops(ErpDbContext db, List<AppUser> users)
    {
        var shops = await db.WorkCenters.Where(w => w.Kind == ResourceKind.Workshop && w.IsActive).OrderBy(w => w.Code).ToListAsync(); if (shops.Count == 0) return;
        var prod = users.Where(u => u.Role == AppRoles.Production).ToList();
        for (var i = 0; i < prod.Count; i++) db.WorkshopAccesses.Add(new WorkshopAccess { UserId = prod[i].Id, WorkCenterId = shops[i % shops.Count].Id });
        await db.SaveChangesAsync();
    }
}
