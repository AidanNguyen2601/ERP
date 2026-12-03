using System.Net;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class CompanyNameTests
{
    private readonly ErpFixture _f;
    public CompanyNameTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task RenamingCompany_UpdatesHeaderAndPrintouts_WithoutRestart()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var co = await _f.WithDbAsync(db => db.Companies.AsNoTracking().OrderByDescending(c => c.IsParent).ThenBy(c => c.Id).FirstAsync());
        var tag = "Ten moi " + Guid.NewGuid().ToString("N")[..6];
        async Task Save(string name, string tax, string addr) => await _f.PostAsync(admin, "/Org", "/Org/SaveCompany", ("Id", co.Id.ToString()), ("Code", co.Code), ("Name", name), ("TaxCode", tax), ("Address", addr),
            ("OwnershipPct", co.OwnershipPct.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("IsParent", co.IsParent ? "true" : "false"), ("IsActive", "true"), ("RetainedAtAcquisition", co.RetainedAtAcquisition.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        try
        {
            await Save(tag, "0999888777", "99 Duong Moi, Quan 1");
            Assert.Contains(tag, WebUtility.HtmlDecode(await admin.GetStringAsync("/")));                       // thanh tiêu đề mọi trang
            // chứng từ in / báo cáo lấy tên công ty từ cùng nguồn
            var voucher = await _f.WithDbAsync(db => db.CashVouchers.Select(v => v.Id).FirstOrDefaultAsync());
            if (voucher != 0) { var p = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Cash/Details/{voucher}")); Assert.Contains(tag, p); Assert.Contains("99 Duong Moi", p); }
            var inv = await _f.WithDbAsync(db => db.Invoices.Select(i => i.Id).FirstOrDefaultAsync());
            if (inv != 0) Assert.Contains("0999888777", WebUtility.HtmlDecode(await admin.GetStringAsync($"/Invoices/Details/{inv}")));
        }
        finally { await Save(co.Name, co.TaxCode ?? "", co.Address ?? ""); }
        Assert.Contains(co.Name, WebUtility.HtmlDecode(await admin.GetStringAsync("/")));
    }
}
