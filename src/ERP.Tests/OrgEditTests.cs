using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class OrgEditTests
{
    private readonly ErpFixture _f;
    public OrgEditTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task CompanyAndBranch_CanBeEdited_FromPrefilledForms()
    {
        if (!_f.Enabled) return;
        var tag = "OE" + Guid.NewGuid().ToString("N")[..5].ToUpper();
        var admin = await _f.LoginAsync("admin");
        try
        {
            var html = WebUtility.HtmlDecode(await admin.GetStringAsync("/Org"));
            Assert.Contains("data-edit-company", html); Assert.Contains("data-edit-branch", html); Assert.Contains("id=\"frmCompany\"", html);

            // thêm mới
            await _f.PostAsync(admin, "/Org", "/Org/SaveCompany", ("Id", "0"), ("Code", tag), ("Name", "Cong ty thu " + tag), ("TaxCode", "0312345678"), ("Address", "1 Nguyen Hue"), ("OwnershipPct", "60"), ("IsActive", "true"));
            var co = await _f.WithDbAsync(db => db.Companies.FirstAsync(c => c.Code == tag));
            Assert.Equal(60, co.OwnershipPct);
            await _f.PostAsync(admin, "/Org", "/Org/SaveBranch", ("Id", "0"), ("CompanyId", co.Id.ToString()), ("Code", "B" + tag), ("Name", "Chi nhanh " + tag), ("Address", "2 Le Loi"), ("IsActive", "true"));
            var br = await _f.WithDbAsync(db => db.Branches.FirstAsync(b => b.Code == "B" + tag));

            // nút Sửa mang đủ dữ liệu hiện có để nạp vào biểu mẫu
            html = WebUtility.HtmlDecode(await admin.GetStringAsync("/Org"));
            Assert.Contains($"data-id=\"{co.Id}\" data-code=\"{tag}\" data-name=\"Cong ty thu {tag}\" data-tax=\"0312345678\"", html);
            Assert.Contains($"data-edit-branch data-id=\"{br.Id}\" data-company=\"{co.Id}\" data-code=\"B{tag}\"", html);

            // sửa: đổi tên, địa chỉ, tỷ lệ; ngưng hoạt động chi nhánh (bỏ tick)
            await _f.PostAsync(admin, "/Org", "/Org/SaveCompany", ("Id", co.Id.ToString()), ("Code", tag), ("Name", "Cong ty moi " + tag), ("TaxCode", "0312345678"), ("Address", "9 Hai Ba Trung"), ("OwnershipPct", "75"), ("IsActive", "true"));
            await _f.PostAsync(admin, "/Org", "/Org/SaveBranch", ("Id", br.Id.ToString()), ("CompanyId", co.Id.ToString()), ("Code", "B" + tag), ("Name", "Chi nhanh moi " + tag), ("Address", "3 Pasteur"), ("IsActive", "false"));
            var co2 = await _f.WithDbAsync(db => db.Companies.FirstAsync(c => c.Id == co.Id)); var br2 = await _f.WithDbAsync(db => db.Branches.FirstAsync(b => b.Id == br.Id));
            Assert.Equal("Cong ty moi " + tag, co2.Name); Assert.Equal("9 Hai Ba Trung", co2.Address); Assert.Equal(75, co2.OwnershipPct); Assert.True(co2.IsActive);
            Assert.Equal("Chi nhanh moi " + tag, br2.Name); Assert.False(br2.IsActive);

            // thiếu tên: bị từ chối, không lỗi 500 và không đổi dữ liệu
            var bad = await _f.PostAsync(admin, "/Org", "/Org/SaveCompany", ("Id", co.Id.ToString()), ("Code", tag), ("Name", ""));
            Assert.Equal(HttpStatusCode.Redirect, bad.StatusCode);
            Assert.Equal("Cong ty moi " + tag, (await _f.WithDbAsync(db => db.Companies.FirstAsync(c => c.Id == co.Id))).Name);

            // người không phải Admin chỉ xem, không có nút sửa
            var dir = WebUtility.HtmlDecode(await (await _f.LoginAsync("director")).GetStringAsync("/Org"));
            Assert.DoesNotContain("data-edit-company", dir); Assert.Contains("chế độ chỉ đọc", dir);
        }
        finally
        {
            await _f.WithDbAsync(async db => { await db.Branches.Where(b => b.Code == "B" + tag).ExecuteDeleteAsync(); await db.Companies.Where(c => c.Code == tag).ExecuteDeleteAsync(); return 0; });
        }
    }
}
