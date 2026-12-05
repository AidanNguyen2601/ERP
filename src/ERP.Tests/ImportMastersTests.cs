using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class ImportMastersTests
{
    private readonly ErpFixture _f;
    public ImportMastersTests(ErpFixture f) => _f = f;

    private async Task<(string Html, string? Token)> PreviewAsync(HttpClient c, string kind, string csv)
    {
        var tok = ErpFixture.Token(await c.GetStringAsync("/Import"));
        var form = new MultipartFormDataContent { { new StringContent(kind), "kind" }, { new StringContent(tok), "__RequestVerificationToken" } };
        var file = new ByteArrayContent(new UTF8Encoding(true).GetBytes(csv)); file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", "du-lieu.csv");
        var r = await c.PostAsync("/Import/Preview", form);
        var html = WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync());
        var m = Regex.Match(html, "name=\"token\" value=\"([0-9a-f]+)\"");
        return (html, m.Success ? m.Groups[1].Value : null);
    }

    private async Task<bool> ImportAsync(HttpClient c, string kind, string csv)
    {
        var (_, token) = await PreviewAsync(c, kind, csv);
        if (token == null) return false;
        var r = await _f.PostAsync(c, "/Import", "/Import/Commit", ("kind", kind), ("token", token));
        return (int)r.StatusCode < 400;
    }

    [Fact]
    public async Task Import_WarehouseBinPallet_AssetsContracts_SalesPrices()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var t = Guid.NewGuid().ToString("N")[..5].ToUpper();
        var catCode = await _f.WithDbAsync(db => db.AssetCategories.Select(c => c.Code).FirstAsync());
        await _f.WithDbAsync(async db =>
        {
            db.Partners.Add(new Partner { Code = "KH" + t, Name = "Khách " + t, IsCustomer = true, IsActive = true });
            db.Partners.Add(new Partner { Code = "NC" + t, Name = "NCC " + t, IsVendor = true, IsActive = true });
            db.Items.Add(new Item { Code = "SP" + t, Name = "Sản phẩm " + t, Type = ItemType.FinishedGood, Unit = "Cái" });
            await db.SaveChangesAsync(); return 0;
        });

        // Kho → vị trí → pallet (phụ thuộc nhau theo thứ tự nhập)
        Assert.True(await ImportAsync(admin, "warehouse", $"Mã kho,Tên kho,Địa chỉ,Đang sử dụng\nK{t},Kho nhập {t},Bình Dương,Có\n"));
        var wh = await _f.WithDbAsync(db => db.Warehouses.AsNoTracking().FirstAsync(w => w.Code == $"K{t}"));
        Assert.True(wh.IsActive);
        Assert.True(await ImportAsync(admin, "bin", $"Mã kho,Mã vị trí,Mô tả,Loại,Đang sử dụng\nK{t},A-01,Kệ A tầng 1,Kệ,Có\nK{t},A-02,,,\n"));
        Assert.Equal(2, await _f.WithDbAsync(db => db.BinLocations.CountAsync(b => b.WarehouseId == wh.Id)));
        Assert.True(await ImportAsync(admin, "pallet", $"Mã pallet,Mã kho,Mã vị trí,Ghi chú\nPL{t}01,K{t},A-01,Pallet giấy\n"));
        var pl = await _f.WithDbAsync(db => db.Pallets.AsNoTracking().FirstAsync(p => p.Code == $"PL{t}01"));
        Assert.Equal(wh.Id, pl.WarehouseId); Assert.NotNull(pl.BinId);
        // Vị trí không thuộc kho → chặn
        Assert.False(await ImportAsync(admin, "pallet", $"Mã pallet,Mã kho,Mã vị trí\nPL{t}02,K{t},KHONGCO\n"));
        Assert.False(await _f.WithDbAsync(db => db.Pallets.AnyAsync(p => p.Code == $"PL{t}02")));

        // Tài sản cố định: không tạo bút toán; nhập lại chỉ đổi thông tin mô tả
        var before = await _f.WithDbAsync(db => db.JournalEntries.CountAsync());
        Assert.True(await ImportAsync(admin, "asset", $"Mã tài sản,Tên tài sản,Mã nhóm tài sản,Bộ phận sử dụng,Ngày mua,Nguyên giá,Thời gian khấu hao (tháng),Hao mòn lũy kế\nTS{t},Máy cắt {t},{catCode},Sản xuất,15/03/2024,120000000,60,30000000\n"));
        var a = await _f.WithDbAsync(db => db.FixedAssets.AsNoTracking().FirstAsync(x => x.Code == $"TS{t}"));
        Assert.Equal(120_000_000m, a.OriginalCost); Assert.Equal(30_000_000m, a.AccumulatedDepreciation); Assert.Equal(AssetStatus.InUse, a.Status);
        Assert.Equal(new DateTime(2024, 3, 15), a.DepreciationStartDate);
        Assert.Equal(before, await _f.WithDbAsync(db => db.JournalEntries.CountAsync()));
        Assert.True(await ImportAsync(admin, "asset", $"Mã tài sản,Tên tài sản,Bộ phận sử dụng,Nguyên giá\nTS{t},Máy cắt đổi tên,Kho,1\n"));
        a = await _f.WithDbAsync(db => db.FixedAssets.AsNoTracking().FirstAsync(x => x.Code == $"TS{t}"));
        Assert.Equal("Máy cắt đổi tên", a.Name); Assert.Equal(120_000_000m, a.OriginalCost);   // nguyên giá không bị ghi đè
        // Tài sản nhập từ Excel không có bút toán (số dư nằm ở số dư đầu kỳ): dọn lại để không làm lệch đối chiếu phân hệ – sổ cái của các test khác
        await _f.WithDbAsync(async db => { await db.FixedAssets.Where(x => x.Code == $"TS{t}").ExecuteDeleteAsync(); return 0; });

        // Bảng giá bán 2 bậc cho một khách
        Assert.True(await ImportAsync(admin, "salesprice", $"Mã bảng giá,Tên bảng giá,Mã khách hàng,Mã hàng,Từ số lượng,Đơn giá,Chiết khấu (%),Từ ngày,Ưu tiên\nBGB{t},Giá khách {t},KH{t},SP{t},0,100000,0,01/01/2026,5\nBGB{t},,KH{t},SP{t},500,92000,2,,\n"));
        var price = await _f.WithDbAsync(db => db.PriceLists.Include(x => x.Lines).AsNoTracking().FirstAsync(x => x.Code == $"BGB{t}"));
        Assert.Equal(2, price.Lines.Count); Assert.NotNull(price.PartnerId); Assert.Equal(5, price.Priority);
        Assert.Contains(price.Lines, l => l.MinQty == 500 && l.Price == 92000m && l.DiscountPct == 2m);

        // Hợp đồng bán cho khách, hợp đồng mua với khách (sai đối tượng) bị chặn
        Assert.True(await ImportAsync(admin, "contract", $"Số hợp đồng,Loại,Mã đối tác,Nội dung hợp đồng,Ngày ký,Ngày hết hạn,Giá trị,Hạn thanh toán (ngày)\nHD{t}-B,Bán,KH{t},Cung cấp thùng carton {t},01/02/2026,31/01/2027,550000000,45\n"));
        var c = await _f.WithDbAsync(db => db.Contracts.AsNoTracking().FirstAsync(x => x.Number == $"HD{t}-B"));
        Assert.Equal(ContractType.Sale, c.Type); Assert.Equal(550_000_000m, c.Value); Assert.Equal(45, c.PaymentTermDays); Assert.Equal(ContractStatus.Active, c.Status);
        Assert.False(await ImportAsync(admin, "contract", $"Số hợp đồng,Loại,Mã đối tác,Nội dung hợp đồng,Ngày ký\nHD{t}-X,Mua,KH{t},Sai đối tượng,01/02/2026\n"));
        Assert.False(await _f.WithDbAsync(db => db.Contracts.AnyAsync(x => x.Number == $"HD{t}-X")));
        Assert.True(await ImportAsync(admin, "contract", $"Số hợp đồng,Loại,Mã đối tác,Nội dung hợp đồng,Ngày ký,Trạng thái\nHD{t}-B,Bán,KH{t},Cung cấp thùng carton {t},01/02/2026,Đã thanh lý\n"));
        Assert.Equal(ContractStatus.Completed, (await _f.WithDbAsync(db => db.Contracts.AsNoTracking().FirstAsync(x => x.Number == $"HD{t}-B"))).Status);
        Assert.Equal(1, await _f.WithDbAsync(db => db.Contracts.CountAsync(x => x.Number == $"HD{t}-B")));
    }

    [Fact]
    public async Task Import_Templates_Download_ForMasterKinds()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        foreach (var k in new[] { "asset", "warehouse", "bin", "pallet", "salesprice", "contract" })
            Assert.True((await admin.GetAsync($"/Import/Template?kind={k}")).IsSuccessStatusCode, k);
    }
}
