using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class UserDataTests
{
    private readonly ErpFixture _f;
    public UserDataTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task UserDataSeeder_CreatesAccountsAndBusinessData_Once()
    {
        if (!_f.Enabled) return;
        var cap = new CaptureLogger(); async Task Run() { using var scope = _f.Factory!.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>(); await UserDataSeeder.SeedAsync(scope.ServiceProvider, db, cap, force: true); }
        await Run();
        var (users, emps, att, customers, vendors, leads, po, so, delivered, byUser) = await _f.WithDbAsync(async db => (
            await db.Users.CountAsync(u => u.Username.StartsWith("nv.")), await db.Employees.CountAsync(e => e.Email != null && e.Email.StartsWith("nv.")),
            await db.Attendances.CountAsync(a => a.Source == "Mẫu"), await db.Partners.CountAsync(p => p.Code.StartsWith("KH-U")), await db.Partners.CountAsync(p => p.Code.StartsWith("NCC-U")),
            await db.Leads.CountAsync(l => l.Code.StartsWith("LD-U")), await db.PurchaseOrders.CountAsync(p => p.CreatedBy != null && p.CreatedBy.Username.StartsWith("nv.")),
            await db.SalesOrders.CountAsync(s => s.CreatedBy != null && s.CreatedBy.Username.StartsWith("nv.")),
            await db.SalesOrders.CountAsync(s => s.CreatedBy != null && s.CreatedBy.Username.StartsWith("nv.") && s.Status != SoStatus.Draft && s.Status != SoStatus.Confirmed),
            await db.Users.Where(u => u.Username.StartsWith("nv.")).Select(u => u.Role).Distinct().CountAsync()));
        Assert.True(users == 30, string.Join(" | ", cap.Lines)); Assert.True(emps == 30, string.Join(" | ", cap.Lines)); Assert.Equal(60, att); Assert.True(customers >= 15 && vendors >= 10 && leads >= 12, $"{customers}/{vendors}/{leads}");
        Assert.True(po >= 20, "đơn mua " + po + " " + string.Join(" | ", cap.Lines)); Assert.True(so >= 30, "đơn bán " + so); Assert.Equal(8, byUser);
        await Run();   // chạy lại không nhân đôi
        Assert.Equal(30, await _f.WithDbAsync(db => db.Users.CountAsync(u => u.Username.StartsWith("nv."))));
        // đăng nhập bằng tài khoản mẫu và thấy đúng phạm vi vai trò
        var c = await _f.LoginAsync("nv.sale01");
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/SalesOrders")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await c.GetAsync("/Journals")).StatusCode);
    }
}

public sealed class CaptureLogger : Microsoft.Extensions.Logging.ILogger
{
    public readonly List<string> Lines = new();
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel l) => true;
    public void Log<TState>(Microsoft.Extensions.Logging.LogLevel l, Microsoft.Extensions.Logging.EventId e, TState s, Exception? ex, Func<TState, Exception?, string> f) => Lines.Add(f(s, ex) + " " + ex?.GetBaseException().Message);
}
