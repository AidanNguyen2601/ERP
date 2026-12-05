using System.Net;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using Xunit;

namespace ERP.Tests;

/// <summary>Kiểm tra qua HTTP thật (đăng nhập, antiforgery, model binding mảng / checkbox) cho các màn mới.</summary>
[Collection("erp")]
public class NewFeaturesHttpTests
{
    private readonly ErpFixture _f;
    public NewFeaturesHttpTests(ErpFixture f) => _f = f;

    private static async Task<HttpResponseMessage> Form(HttpClient c, string page, string url, params (string, string)[] data)
    {
        var list = data.Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2)).ToList();
        list.Add(new("__RequestVerificationToken", ErpFixture.Token(await c.GetStringAsync(page))));
        return await c.PostAsync(url, new FormUrlEncodedContent(list));
    }

    private static bool Ok(HttpResponseMessage r) => (int)r.StatusCode is >= 200 and < 400;

    [Fact]
    public async Task Expenses_Form_Save_Submit_Approve_Pay_ThroughHttp()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
        var empId = await _f.WithDbAsync(async db =>
        {
            var e = new Employee { Code = "HT" + tag, FullName = "NV http " + tag, Department = "KD " + tag };
            db.Employees.Add(e); await db.SaveChangesAsync(); return e.Id;
        });
        var caId = await _f.WithDbAsync(db => db.CashAccounts.Where(c => c.CurrencyCode == "VND").Select(c => c.Id).FirstAsync());
        var today = DateTime.Today.ToString("yyyy-MM-dd");

        var save = await Form(admin, "/Expenses/Edit", "/Expenses/Save",
            ("EmployeeId", empId.ToString()), ("Title", "Công tác " + tag), ("Date", today),
            ("desc", "Vé xe"), ("desc", "Ăn trưa"),
            ("account", "6428"), ("account", "6428"),
            ("dept", ""), ("dept", ""),
            ("receipt", "HD1"), ("receipt", ""),
            ("amount", "300000"), ("amount", "200000"));
        Assert.True(Ok(save), "Save → " + (int)save.StatusCode);

        var claim = await _f.WithDbAsync(db => db.ExpenseClaims.Include(c => c.Lines).FirstAsync(c => c.EmployeeId == empId));
        Assert.Equal(2, claim.Lines.Count); Assert.Equal(500_000m, claim.Total); Assert.Equal(ClaimStatus.Draft, claim.Status);

        Assert.True(Ok(await _f.PostAsync(admin, $"/Expenses/Details/{claim.Id}", $"/Expenses/Submit/{claim.Id}")));
        Assert.True(Ok(await _f.PostAsync(admin, $"/Expenses/Details/{claim.Id}", $"/Expenses/Approve/{claim.Id}")));
        var pay = await _f.PostAsync(admin, $"/Expenses/Details/{claim.Id}", $"/Expenses/Pay/{claim.Id}", ("cashAccountId", caId.ToString()), ("date", today));
        Assert.True(Ok(pay), "Pay → " + (int)pay.StatusCode);
        var after = await _f.WithDbAsync(db => db.ExpenseClaims.AsNoTracking().FirstAsync(c => c.Id == claim.Id));
        Assert.Equal(ClaimStatus.Paid, after.Status); Assert.NotNull(after.JournalEntryId);
    }

    [Fact]
    public async Task Rebates_SaveProgram_BindsTiersAndCheckbox()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
        var r = await Form(admin, "/Rebates/Program", "/Rebates/SaveProgram",
            ("Name", "CT " + tag), ("Period", ((int)RebatePeriod.Quarter).ToString()),
            ("ValidFrom", new DateTime(DateTime.Today.Year, 1, 1).ToString("yyyy-MM-dd")),
            ("IsActive", "true"), ("IsActive", "false"),   // checkbox + hidden như Razor sinh ra
            ("from", "100000000"), ("from", "500000000"), ("rate", "1"), ("rate", "2"));
        Assert.True(Ok(r), "SaveProgram → " + (int)r.StatusCode);
        var p = await _f.WithDbAsync(db => db.RebatePrograms.Include(x => x.Tiers).FirstAsync(x => x.Name == "CT " + tag));
        Assert.True(p.IsActive); Assert.Equal(2, p.Tiers.Count);
        Assert.Contains(p.Tiers, t => t.FromAmount == 500_000_000m && t.RatePct == 2m);
    }

    [Fact]
    public async Task Licenses_Save_And_Suppliers_AutoAll_ThroughHttp()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpper();
        var r = await _f.PostAsync(admin, "/Licenses/Edit", "/Licenses/Save",
            ("Name", "GP " + tag), ("Kind", ((int)LicenseKind.Business).ToString()), ("AlertDays", "30"),
            ("ExpiryDate", DateTime.Today.AddDays(10).ToString("yyyy-MM-dd")), ("Status", ((int)LicenseStatus.Active).ToString()));
        Assert.True(Ok(r), "Licenses/Save → " + (int)r.StatusCode);
        Assert.True(await _f.WithDbAsync(db => db.CompanyLicenses.AnyAsync(x => x.Name == "GP " + tag)));

        var auto = await _f.PostAsync(admin, "/Suppliers", "/Suppliers/AutoAll", ("months", "12"));
        Assert.True(Ok(auto), "AutoAll → " + (int)auto.StatusCode);
    }

    [Fact]
    public async Task PublicConfirm_PostWithoutAntiforgery_IsRejected()
    {
        if (!_f.Enabled) return;
        var anon = _f.Factory!.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var r = await anon.PostAsync("/DebtConfirmPublic/Respond/khong-co", new FormUrlEncodedContent(new Dictionary<string, string> { ["agree"] = "true" }));
        Assert.NotEqual(HttpStatusCode.OK, r.StatusCode);
        Assert.NotEqual(HttpStatusCode.InternalServerError, r.StatusCode);
    }
}
