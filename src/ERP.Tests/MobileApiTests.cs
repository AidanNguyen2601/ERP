using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Models.Entities;
using Xunit;

namespace ERP.Tests;

/// <summary>API cho ứng dụng di động: đăng nhập bằng token, phân quyền, nghiệp vụ trả lỗi dạng JSON.</summary>
[Collection("erp")]
public class MobileApiTests
{
    private readonly ErpFixture _f;
    public MobileApiTests(ErpFixture f) => _f = f;

    private async Task<HttpClient> ApiAsync(string user, string password = "Abc@123")
    {
        var c = _f.NewClient();
        var r = await c.PostAsJsonAsync("/api/mobile/login", new { username = user, password });
        Assert.True(r.IsSuccessStatusCode, $"Đăng nhập API {user}: {(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
        var token = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    private static async Task<JsonElement> JsonAsync(HttpClient c, string url)
    {
        var r = await c.GetAsync(url);
        Assert.True(r.IsSuccessStatusCode, $"{url}: {(int)r.StatusCode}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Token_Required_AndWrongPasswordRejected()
    {
        if (!_f.Enabled) return;
        var anon = _f.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/mobile/today")).StatusCode);
        var bad = await anon.PostAsJsonAsync("/api/mobile/login", new { username = "admin", password = "sai" });
        Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
        Assert.False(string.IsNullOrEmpty((await bad.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()));
        // Cookie đăng nhập web không dùng được cho API
        var web = await _f.LoginAsync("admin");
        Assert.NotEqual(HttpStatusCode.OK, (await web.GetAsync("/api/mobile/me")).StatusCode);
    }

    [Fact]
    public async Task ReadEndpoints_Work_AndStockHidesCost()
    {
        if (!_f.Enabled) return;
        var admin = await ApiAsync("admin");
        Assert.Equal("admin", (await JsonAsync(admin, "/api/mobile/me")).GetProperty("username").GetString());
        Assert.Equal(JsonValueKind.Array, (await JsonAsync(admin, "/api/mobile/today")).ValueKind);
        var approvals = await JsonAsync(admin, "/api/mobile/approvals");
        Assert.Equal(JsonValueKind.Array, approvals.GetProperty("documents").ValueKind);
        Assert.Equal(JsonValueKind.Array, approvals.GetProperty("expenses").ValueKind);
        var stock = await JsonAsync(admin, "/api/mobile/stock");
        Assert.True(stock.GetArrayLength() > 0);
        Assert.False(stock[0].TryGetProperty("avgCost", out _));
        await JsonAsync(admin, "/api/mobile/dock");
        await JsonAsync(admin, "/api/mobile/safety");
    }

    [Fact]
    public async Task Safety_Report_Dock_Flow_AndBusinessErrorAsJson()
    {
        if (!_f.Enabled) return;
        var admin = await ApiAsync("admin");
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();

        var r = await admin.PostAsJsonAsync("/api/mobile/safety", new { date = DateTime.Today, kind = 1, severity = 1, location = "", description = "x", lostDays = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        r = await admin.PostAsJsonAsync("/api/mobile/safety", new { date = DateTime.Today, kind = 1, severity = 1, location = "Kho " + tag, description = "Suýt trượt", lostDays = 0 });
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        Assert.True(await _f.WithDbAsync(db => db.SafetyIncidents.AnyAsync(i => i.Location == "Kho " + tag)));

        var id = await _f.WithDbAsync(async db =>
        {
            var wh = await db.Warehouses.FirstAsync();
            var door = new DockDoor { Code = "M" + tag, Name = "Cửa " + tag, WarehouseId = wh.Id };
            db.DockDoors.Add(door); await db.SaveChangesAsync();
            var a = new DockAppointment { Number = "M" + tag, DoorId = door.Id, Start = DateTime.Today.AddHours(9), End = DateTime.Today.AddHours(10), Plate = "29C-" + tag };
            db.DockAppointments.Add(a); await db.SaveChangesAsync(); return a.Id;
        });
        var early = await admin.PostAsync($"/api/mobile/dock/{id}/done", null);
        Assert.Equal(HttpStatusCode.BadRequest, early.StatusCode);
        foreach (var what in new[] { "checkin", "start", "done" })
            Assert.True((await admin.PostAsync($"/api/mobile/dock/{id}/{what}", null)).IsSuccessStatusCode, what);
        Assert.Equal(DockStatus.Completed, await _f.WithDbAsync(db => db.DockAppointments.Where(a => a.Id == id).Select(a => a.Status).FirstAsync()));
    }

    [Fact]
    public async Task Role_IsEnforced_AndPasswordChangeRevokesToken()
    {
        if (!_f.Enabled) return;
        var name = await NewUserAsync(AppRoles.Sales);
        var sales = await ApiAsync(name);
        // Kinh doanh không được xem an toàn lao động và không được duyệt bản kê chi phí
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.GetAsync("/api/mobile/safety")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync("/api/mobile/expenses/1", new { approve = true })).StatusCode);
        // Đổi mật khẩu: token cũ hết hiệu lực, đăng nhập lại thì dùng được
        using (var scope = _f.Factory!.Services.CreateScope())
        {
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<AppUser>>();
            await _f.WithDbAsync(async db =>
            {
                var u = await db.Users.FirstAsync(x => x.Username == name);
                u.PasswordHash = hasher.HashPassword(u, "Moi@12345"); await db.SaveChangesAsync(); return 0;
            });
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await sales.GetAsync("/api/mobile/me")).StatusCode);
        sales = await ApiAsync(name, "Moi@12345");
        Assert.True((await sales.GetAsync("/api/mobile/me")).IsSuccessStatusCode);

        await _f.WithDbAsync(async db =>
        {
            var u = await db.Users.FirstAsync(x => x.Username == name);
            u.IsActive = false; await db.SaveChangesAsync(); return 0;
        });
        Assert.Equal(HttpStatusCode.Unauthorized, (await sales.GetAsync("/api/mobile/me")).StatusCode);
    }

    private async Task<string> NewUserAsync(string role)
    {
        var name = "m" + Guid.NewGuid().ToString("N")[..8];
        using var scope = _f.Factory!.Services.CreateScope();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<AppUser>>();
        var u = new AppUser { Username = name, FullName = "NV di động " + name, Role = role, Department = "KD", IsActive = true };
        u.PasswordHash = hasher.HashPassword(u, "Abc@123");
        await _f.WithDbAsync(async db => { db.Users.Add(u); await db.SaveChangesAsync(); return 0; });
        return name;
    }

    /// <summary>Chứng từ kế toán nháp giữa hai tài khoản chi phí, chờ duyệt qua hai cấp.</summary>
    private Task<(int EntryId, int RequestId)> PendingEntryAsync(decimal debit, decimal credit) => _f.WithDbAsync(async db =>
    {
        var tag = Guid.NewGuid().ToString("N")[..8].ToUpper();
        var accounts = await db.Accounts.Where(a => a.IsPostable && a.IsActive && a.Code.StartsWith("642")).OrderBy(a => a.Code).Take(2).ToListAsync();
        var entry = new JournalEntry { Number = "MB" + tag, Date = DateTime.Today, Description = "Kiểm thử duyệt qua ứng dụng " + tag };
        entry.Lines.Add(new JournalLine { AccountId = accounts[0].Id, Debit = debit });
        entry.Lines.Add(new JournalLine { AccountId = accounts[1].Id, Credit = credit });
        db.JournalEntries.Add(entry); await db.SaveChangesAsync();
        var req = new ApprovalRequest { DocType = ApprovalDocType.JournalEntry, DocId = entry.Id, DocNumber = entry.Number, Amount = debit, Summary = entry.Description, CurrentLevel = 1 };
        req.Steps.Add(new ApprovalStep { Level = 1, Name = "Kế toán trưởng", ApproverRole = AppRoles.Accountant });
        req.Steps.Add(new ApprovalStep { Level = 2, Name = "Giám đốc", ApproverRole = AppRoles.Director });
        db.ApprovalRequests.Add(req); await db.SaveChangesAsync();
        return (entry.Id, req.Id);
    });

    private Task<(ApprovalStatus Request, int Level, DocStatus Entry)> StateAsync((int EntryId, int RequestId) doc) => _f.WithDbAsync(async db =>
    {
        var req = await db.ApprovalRequests.AsNoTracking().FirstAsync(r => r.Id == doc.RequestId);
        var entry = await db.JournalEntries.AsNoTracking().FirstAsync(e => e.Id == doc.EntryId);
        return (req.Status, req.CurrentLevel, entry.Status);
    });

    private static Task<HttpResponseMessage> DecideAsync(HttpClient c, string url, bool approve, string? comment = null) =>
        c.PostAsJsonAsync(url, new { approve, comment });

    [Fact]
    public async Task Approval_TwoLevels_PostsEntryOnlyAfterLastLevel()
    {
        if (!_f.Enabled) return;
        var doc = await PendingEntryAsync(150_000, 150_000);
        var url = $"/api/mobile/approvals/{doc.RequestId}";
        var accountant = await ApiAsync(await NewUserAsync(AppRoles.Accountant));
        var director = await ApiAsync(await NewUserAsync(AppRoles.Director));
        var sales = await ApiAsync(await NewUserAsync(AppRoles.Sales));
        async Task<bool> InInboxAsync(HttpClient c) =>
            (await JsonAsync(c, "/api/mobile/approvals")).GetProperty("documents").EnumerateArray().Any(d => d.GetProperty("id").GetInt32() == doc.RequestId);

        Assert.True(await InInboxAsync(accountant));
        Assert.False(await InInboxAsync(director));
        Assert.False(await InInboxAsync(sales));

        // Không phải người duyệt, hoặc chưa tới cấp của mình: bị từ chối, không đổi gì
        foreach (var c in new[] { sales, director })
            Assert.Equal(HttpStatusCode.BadRequest, (await DecideAsync(c, url, true)).StatusCode);
        Assert.Equal((ApprovalStatus.Pending, 1, DocStatus.Draft), await StateAsync(doc));

        var r = await DecideAsync(accountant, url, true);
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        Assert.Equal((ApprovalStatus.Pending, 2, DocStatus.Draft), await StateAsync(doc));

        r = await DecideAsync(director, url, true);
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        Assert.Equal((ApprovalStatus.Approved, 2, DocStatus.Posted), await StateAsync(doc));

        // Bấm lại lần nữa không ghi sổ hai lần
        Assert.Equal(HttpStatusCode.BadRequest, (await DecideAsync(director, url, true)).StatusCode);
    }

    [Fact]
    public async Task Approval_Reject_NeedsReason_AndUnknownIdIsNotFound()
    {
        if (!_f.Enabled) return;
        var doc = await PendingEntryAsync(90_000, 90_000);
        var admin = await ApiAsync("admin");
        var url = $"/api/mobile/approvals/{doc.RequestId}";

        Assert.Equal(HttpStatusCode.BadRequest, (await DecideAsync(admin, url, false, "  ")).StatusCode);
        Assert.Equal((ApprovalStatus.Pending, 1, DocStatus.Draft), await StateAsync(doc));

        var r = await DecideAsync(admin, url, false, "Sai khoản mục");
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        Assert.Equal((ApprovalStatus.Rejected, 1, DocStatus.Draft), await StateAsync(doc));
        Assert.True(await _f.WithDbAsync(db => db.ApprovalSteps.AnyAsync(s => s.ApprovalRequestId == doc.RequestId && s.Comment == "Sai khoản mục")));

        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(admin, "/api/mobile/approvals/999999999", true)).StatusCode);
    }

    [Fact]
    public async Task Approval_WhenPostingFails_NothingIsSaved()
    {
        if (!_f.Enabled) return;
        var doc = await PendingEntryAsync(100_000, 70_000);   // bút toán không cân: ghi sổ sẽ báo lỗi
        var admin = await ApiAsync("admin");
        var url = $"/api/mobile/approvals/{doc.RequestId}";
        try
        {
            Assert.True((await DecideAsync(admin, url, true)).IsSuccessStatusCode);   // cấp 1
            var r = await DecideAsync(admin, url, true);                              // cấp 2 kích hoạt ghi sổ
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            Assert.Contains("không cân", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
            // Việc duyệt cấp cuối cũng được hoàn tác, yêu cầu vẫn chờ
            Assert.Equal((ApprovalStatus.Pending, 2, DocStatus.Draft), await StateAsync(doc));
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                db.ApprovalSteps.RemoveRange(db.ApprovalSteps.Where(x => x.ApprovalRequestId == doc.RequestId));
                await db.SaveChangesAsync();
                db.ApprovalRequests.RemoveRange(db.ApprovalRequests.Where(x => x.Id == doc.RequestId));
                db.JournalLines.RemoveRange(db.JournalLines.Where(x => x.JournalEntryId == doc.EntryId));
                await db.SaveChangesAsync();
                db.JournalEntries.RemoveRange(db.JournalEntries.Where(x => x.Id == doc.EntryId));
                await db.SaveChangesAsync(); return 0;
            });
        }
    }

    [Fact]
    public async Task ExpenseClaim_ApproveAndReject()
    {
        if (!_f.Enabled) return;
        Task<int> ClaimAsync() => _f.WithDbAsync(async db =>
        {
            var tag = Guid.NewGuid().ToString("N")[..8].ToUpper();
            var claim = new ExpenseClaim
            {
                Number = "MC" + tag, Title = "Công tác " + tag, Date = DateTime.Today, Status = ClaimStatus.Submitted, Total = 200_000,
                Employee = new Employee { Code = "MC" + tag, FullName = "NV chi phí " + tag, Department = "KD" }
            };
            claim.Lines.Add(new ExpenseClaimLine { Description = "Taxi", AccountCode = "6428", Amount = 200_000 });
            db.ExpenseClaims.Add(claim); await db.SaveChangesAsync(); return claim.Id;
        });
        Task<ClaimStatus> StatusAsync(int id) => _f.WithDbAsync(db => db.ExpenseClaims.Where(c => c.Id == id).Select(c => c.Status).FirstAsync());

        var director = await ApiAsync(await NewUserAsync(AppRoles.Director));
        var first = await ClaimAsync();
        var listed = (await JsonAsync(director, "/api/mobile/approvals")).GetProperty("expenses").EnumerateArray().First(c => c.GetProperty("id").GetInt32() == first);
        Assert.Equal(200_000, listed.GetProperty("amount").GetDecimal());
        Assert.Equal(1, listed.GetProperty("lines").GetArrayLength());

        Assert.True((await DecideAsync(director, $"/api/mobile/expenses/{first}", true)).IsSuccessStatusCode);
        Assert.Equal(ClaimStatus.Approved, await StatusAsync(first));

        var second = await ClaimAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await DecideAsync(director, $"/api/mobile/expenses/{second}", false)).StatusCode);
        Assert.Equal(ClaimStatus.Submitted, await StatusAsync(second));
        Assert.True((await DecideAsync(director, $"/api/mobile/expenses/{second}", false, "Thiếu hóa đơn")).IsSuccessStatusCode);
        Assert.Equal(ClaimStatus.Rejected, await StatusAsync(second));
    }

    [Fact]
    public async Task Timesheet_LogAndApprove_ViaApi()
    {
        if (!_f.Enabled) return;
        var admin = await ApiAsync("admin");
        var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
        var (pid, eid) = await _f.WithDbAsync(async db =>
        {
            var c = new Partner { Code = "MT" + tag, Name = "Khách " + tag, IsCustomer = true };
            var e = new Employee { Code = "MT" + tag, FullName = "NV " + tag, BaseSalary = 8_800_000 };
            db.AddRange(c, e); await db.SaveChangesAsync();
            var p = new ServiceProject { Code = "MT" + tag, Name = "DA " + tag, CustomerId = c.Id, DefaultRate = 400_000 };
            p.Members.Add(new ProjectMember { EmployeeId = e.Id });
            db.ServiceProjects.Add(p); await db.SaveChangesAsync();
            return (p.Id, e.Id);
        });
        var me = await JsonAsync(admin, "/api/mobile/me");
        Assert.True(me.GetProperty("features").GetProperty("timesheet").GetBoolean());
        var list = await JsonAsync(admin, "/api/mobile/timesheet");
        Assert.Contains(list.GetProperty("projects").EnumerateArray(), p => p.GetProperty("id").GetInt32() == pid);

        var bad = await admin.PostAsJsonAsync("/api/mobile/timesheet", new { projectId = pid, employeeId = eid, date = DateTime.Today, hours = 30, description = "x", billable = true });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var ok = await admin.PostAsJsonAsync("/api/mobile/timesheet", new { projectId = pid, employeeId = eid, date = DateTime.Today, hours = 6.5, description = "Cài đặt " + tag, billable = true });
        Assert.True(ok.IsSuccessStatusCode, await ok.Content.ReadAsStringAsync());
        var id = await _f.WithDbAsync(db => db.ProjectTimes.Where(t => t.ProjectId == pid).Select(t => t.Id).SingleAsync());
        Assert.Contains((await JsonAsync(admin, "/api/mobile/timesheet")).GetProperty("pending").EnumerateArray(), t => t.GetProperty("id").GetInt32() == id);

        Assert.True((await admin.PostAsync($"/api/mobile/timesheet/{id}/approve", null)).IsSuccessStatusCode);
        Assert.Equal(TimeStatus.Approved, await _f.WithDbAsync(db => db.ProjectTimes.Where(t => t.Id == id).Select(t => t.Status).SingleAsync()));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync($"/api/mobile/timesheet/{id}/approve", null)).StatusCode);   // không duyệt hai lần

        var wh = await ApiAsync("thukho");
        Assert.Equal(HttpStatusCode.Forbidden, (await wh.GetAsync("/api/mobile/timesheet")).StatusCode);
    }

    [Fact]
    public async Task Driver_TrackAndPod_ViaApi()
    {
        if (!_f.Enabled) return;
        var admin = await ApiAsync("admin");
        var tag = Guid.NewGuid().ToString("N")[..5].ToUpper();
        var id = await _f.WithDbAsync(async db =>
        {
            var c = new Partner { Code = "DR" + tag, Name = "Khách " + tag, IsCustomer = true };
            var v = new DeliveryVehicle { Plate = "DR" + tag, CapacityKg = 2000 };
            db.AddRange(c, v); await db.SaveChangesAsync();
            var t = new DeliveryTrip { Number = "DR" + tag, Date = DateTime.Today, VehicleId = v.Id };
            db.DeliveryTrips.Add(t); await db.SaveChangesAsync();
            var o = new TransportOrder { Number = "DR" + tag, CustomerId = c.Id, Origin = "A", Destination = "B", WeightKg = 100, Status = TransportStatus.Assigned, TripId = t.Id };
            db.TransportOrders.Add(o); await db.SaveChangesAsync();
            return o.Id;
        });
        Assert.True((await JsonAsync(admin, "/api/mobile/me")).GetProperty("features").GetProperty("logistics").GetBoolean());
        Assert.Contains((await JsonAsync(admin, "/api/mobile/driver")).EnumerateArray(), o => o.GetProperty("id").GetInt32() == id && o.GetProperty("canPickUp").GetBoolean());

        var bad = await admin.PostAsJsonAsync($"/api/mobile/driver/{id}/pod", new { receiver = "An", note = "" });   // chưa lấy hàng
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.True((await admin.PostAsJsonAsync($"/api/mobile/driver/{id}/track", new { status = (int)TransportStatus.PickedUp, location = "Kho A", note = "" })).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/mobile/driver/{id}/track", new { status = (int)TransportStatus.Failed, location = "", note = "" })).StatusCode);   // thiếu lý do
        var ok = await admin.PostAsJsonAsync($"/api/mobile/driver/{id}/pod", new { receiver = "Lê Hoa", note = "Đủ hàng" });
        Assert.True(ok.IsSuccessStatusCode, await ok.Content.ReadAsStringAsync());
        Assert.Equal(TransportStatus.Delivered, await _f.WithDbAsync(db => db.TransportOrders.Where(o => o.Id == id).Select(o => o.Status).SingleAsync()));
        Assert.DoesNotContain((await JsonAsync(admin, "/api/mobile/driver")).EnumerateArray(), o => o.GetProperty("id").GetInt32() == id);

        var sales = await ApiAsync("thukho");
        Assert.True((await sales.GetAsync("/api/mobile/driver")).IsSuccessStatusCode);   // thủ kho có quyền logistics
    }
}
