using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class ImportExtrasTests
{
    private readonly ErpFixture _f;
    public ImportExtrasTests(ErpFixture f) => _f = f;

    /// <summary>Tải file CSV lên bước xem trước; trả về nội dung trang xem trước và mã phiên (null nếu bị từ chối)</summary>
    private async Task<(string Html, string? Token)> PreviewAsync(HttpClient c, string kind, string csv)
    {
        var tok = ErpFixture.Token(await c.GetStringAsync("/Import"));
        var form = new MultipartFormDataContent
        {
            { new StringContent(kind), "kind" }, { new StringContent(tok), "__RequestVerificationToken" },
        };
        var file = new ByteArrayContent(new UTF8Encoding(true).GetBytes(csv)); file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", "du-lieu.csv");
        var r = await c.PostAsync("/Import/Preview", form);
        var html = WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync());
        var m = Regex.Match(html, "name=\"token\" value=\"([0-9a-f]+)\"");
        return (html, m.Success ? m.Groups[1].Value : null);
    }

    private async Task<HttpResponseMessage> CommitAsync(HttpClient c, string kind, string token) =>
        await _f.PostAsync(c, "/Import", "/Import/Commit", ("kind", kind), ("token", token));

    [Fact]
    public async Task Import_FireEquipment_AndLicenses_CreateThenUpdate()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var t = Guid.NewGuid().ToString("N")[..5].ToUpper();
        var csv = $"Mã thiết bị,Loại,Vị trí,Kiểm tra mỗi (ngày),Ngày lắp đặt,Hạn nạp / thay thế,Ghi chú\nIF{t}-1,Bình chữa cháy,Cổng {t},30,01/02/2025,31/12/2027,Mới\nIF{t}-2,Báo cháy,Văn phòng {t},90,,,\n";
        var (html, token) = await PreviewAsync(admin, "fire", csv);
        Assert.NotNull(token);
        var cr = await CommitAsync(admin, "fire", token!); var body = await cr.Content.ReadAsStringAsync();
        Assert.True((int)cr.StatusCode < 400, (int)cr.StatusCode + " " + body[..Math.Min(500, body.Length)]);
        var e = await _f.WithDbAsync(db => db.FireEquipments.AsNoTracking().FirstAsync(x => x.Code == $"IF{t}-1"));
        Assert.Equal(FireEquipmentKind.Extinguisher, e.Kind); Assert.Equal(30, e.InspectEveryDays); Assert.Equal(new DateTime(2027, 12, 31), e.ExpiryDate);
        Assert.Equal(FireEquipmentKind.Alarm, (await _f.WithDbAsync(db => db.FireEquipments.AsNoTracking().FirstAsync(x => x.Code == $"IF{t}-2"))).Kind);

        // Nhập lại cùng mã → cập nhật, không tạo trùng
        (_, token) = await PreviewAsync(admin, "fire", $"Mã thiết bị,Loại,Vị trí,Kiểm tra mỗi (ngày)\nIF{t}-1,Bình chữa cháy,Kho {t},45\n");
        await CommitAsync(admin, "fire", token!);
        Assert.Equal(1, await _f.WithDbAsync(db => db.FireEquipments.CountAsync(x => x.Code == $"IF{t}-1")));
        Assert.Equal(45, (await _f.WithDbAsync(db => db.FireEquipments.AsNoTracking().FirstAsync(x => x.Code == $"IF{t}-1"))).InspectEveryDays);

        var lic = $"Tên giấy phép,Loại,Số,Cơ quan cấp,Ngày cấp,Ngày hết hạn,Cảnh báo trước (ngày)\nGP {t} ISO,ISO,Q-{t},Tổ chức X,01/01/2025,31/12/2026,90\nGP {t} Môi trường,môi trường,M-1,Sở TNMT,,,\n";
        (html, token) = await PreviewAsync(admin, "license", lic); Assert.NotNull(token);
        await CommitAsync(admin, "license", token!);
        var l = await _f.WithDbAsync(db => db.CompanyLicenses.AsNoTracking().FirstAsync(x => x.Name == $"GP {t} ISO"));
        Assert.Equal(LicenseKind.Iso, l.Kind); Assert.Equal(90, l.AlertDays); Assert.Equal(new DateTime(2026, 12, 31), l.ExpiryDate);
        Assert.Equal(LicenseKind.Environment, (await _f.WithDbAsync(db => db.CompanyLicenses.AsNoTracking().FirstAsync(x => x.Name == $"GP {t} Môi trường"))).Kind);
    }

    [Fact]
    public async Task Import_PriceList_AndBom_GroupRowsAndValidate()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var t = Guid.NewGuid().ToString("N")[..5].ToUpper();
        await _f.WithDbAsync(async db =>
        {
            db.Partners.Add(new Partner { Code = "V" + t, Name = "NCC " + t, IsVendor = true, IsActive = true });
            db.Items.AddRange(new Item { Code = "TP" + t, Name = "Thùng " + t, Type = ItemType.FinishedGood, Unit = "Cái" },
                              new Item { Code = "GI" + t, Name = "Giấy " + t, Type = ItemType.Material, Unit = "Kg" },
                              new Item { Code = "KE" + t, Name = "Keo " + t, Type = ItemType.Material, Unit = "Kg" });
            await db.SaveChangesAsync(); return 0;
        });

        // Bảng giá: 2 mức giá cùng một bảng
        var pl = $"Mã bảng giá,Tên bảng giá,Mã nhà cung cấp,Mã hàng,Từ số lượng,Đơn giá,Từ ngày,Đến ngày,Loại tiền\nBG{t},Giá giấy {t},V{t},GI{t},0,15500,01/01/2026,,VND\nBG{t},,V{t},GI{t},1000,14800,,,\n";
        var (html, token) = await PreviewAsync(admin, "pricelist", pl); Assert.NotNull(token);
        await CommitAsync(admin, "pricelist", token!);
        var list = await _f.WithDbAsync(db => db.PurchasePriceLists.Include(x => x.Lines).AsNoTracking().FirstAsync(x => x.Code == $"BG{t}"));
        Assert.Equal(2, list.Lines.Count); Assert.NotNull(list.VendorId);
        Assert.Contains(list.Lines, x => x.MinQty == 1000 && x.Price == 14_800m);

        // Mã hàng sai → bị chặn ở bước xem trước, không ghi gì
        (html, token) = await PreviewAsync(admin, "pricelist", $"Mã bảng giá,Tên bảng giá,Mã nhà cung cấp,Mã hàng,Từ số lượng,Đơn giá\nBG{t}X,Tên,V{t},KHONGCO,0,100\n");
        var bad = await CommitAsync(admin, "pricelist", token!);
        Assert.False(await _f.WithDbAsync(db => db.PurchasePriceLists.AnyAsync(x => x.Code == $"BG{t}X")));

        // Định mức: 2 nguyên liệu; nhập lại thêm 1 dòng và sửa 1 dòng, không mất dòng cũ
        var bom = $"Mã định mức,Mã thành phẩm,Sản lượng định mức,Mã nguyên vật liệu,Số lượng,Hao hụt (%),Nhân công / đơn vị,SXC / đơn vị\nDM{t},TP{t},1,GI{t},0.8,3,2000,500\nDM{t},TP{t},1,KE{t},0.05,0,,\n";
        (html, token) = await PreviewAsync(admin, "bom", bom); Assert.NotNull(token);
        await CommitAsync(admin, "bom", token!);
        var b = await _f.WithDbAsync(db => db.Boms.Include(x => x.Lines).AsNoTracking().FirstAsync(x => x.Code == $"DM{t}"));
        Assert.Equal(2, b.Lines.Count); Assert.Equal(2000m, b.LaborCostPerUnit); Assert.Contains(b.Lines, x => x.ScrapPct == 3m && x.Quantity == 0.8m);
        (_, token) = await PreviewAsync(admin, "bom", $"Mã định mức,Mã thành phẩm,Mã nguyên vật liệu,Số lượng\nDM{t},TP{t},KE{t},0.07\n");
        await CommitAsync(admin, "bom", token!);
        b = await _f.WithDbAsync(db => db.Boms.Include(x => x.Lines).AsNoTracking().FirstAsync(x => x.Code == $"DM{t}"));
        Assert.Equal(2, b.Lines.Count); Assert.Contains(b.Lines, x => x.Quantity == 0.07m);
    }

    [Fact]
    public async Task Import_Templates_Download_ForNewKinds()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        foreach (var k in new[] { "fire", "license", "pricelist", "bom" })
        {
            var r = await admin.GetAsync($"/Import/Template?kind={k}");
            Assert.True(r.IsSuccessStatusCode, k + " → " + (int)r.StatusCode);
            Assert.Contains("spreadsheetml", r.Content.Headers.ContentType!.MediaType);
        }
    }
}
