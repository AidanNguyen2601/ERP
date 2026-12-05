using Microsoft.EntityFrameworkCore;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Controllers;

/// <summary>Các loại nhập Excel bổ sung: thiết bị PCCC, giấy phép, bảng giá mua, định mức nguyên vật liệu</summary>
public partial class ImportController
{
    private static readonly HashSet<string> ExtraKinds = new() { "fire", "license", "pricelist", "bom", "asset", "warehouse", "bin", "pallet", "salesprice", "contract" };
    private static readonly HashSet<string> MasterKinds = new() { "asset", "warehouse", "bin", "pallet", "salesprice", "contract" };

    /// <summary>Nhận tên theo đúng enum, theo tên hiển thị hoặc một phần tên hiển thị (VD "ISO", "môi trường")</summary>
    private static T? ParseEnum<T>(string? s) where T : struct, Enum
    {
        var k = TabularReader.Key(s ?? ""); if (k.Length == 0) return null;
        var all = Enum.GetValues<T>();
        foreach (var v in all) if (TabularReader.Key(v.ToString()) == k || TabularReader.Key(v.GetDisplayName()) == k) return v;
        if (k.Length >= 3) foreach (var v in all) if (TabularReader.Key(v.GetDisplayName()).Contains(k)) return v;
        return null;
    }

    private static bool BadDate(string? s) => !string.IsNullOrWhiteSpace(s) && TabularReader.Date(s) == null;

    // ------------------------------------------------------------------ kiểm tra
    private async Task<List<ImportPreviewRow>> ValidateExtraAsync(Kind k, List<Dictionary<string, string>> rows)
    {
        if (MasterKinds.Contains(k.Key)) return await ValidateMasterAsync(k, rows);
        var res = new List<ImportPreviewRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = (await Db.Items.Select(i => new { i.Code, i.Id }).ToListAsync()).GroupBy(i => i.Code.ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First().Id);
        var vendors = (await Db.Partners.Where(p => p.IsVendor).Select(p => p.Code).ToListAsync()).Select(c => c.ToUpperInvariant()).ToHashSet();
        var currencies = await Db.Currencies.Select(c => c.Code).ToListAsync();
        var fireCodes = k.Key == "fire" ? (await Db.FireEquipments.Select(e => e.Code).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase) : new();
        var licNames = k.Key == "license" ? (await Db.CompanyLicenses.Select(l => l.Name).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase) : new();
        var lists = k.Key == "pricelist" ? await Db.PurchasePriceLists.Include(l => l.Lines).ToDictionaryAsync(l => l.Code.ToUpperInvariant()) : new();
        var boms = k.Key == "bom" ? await Db.Boms.Include(b => b.Lines).ToDictionaryAsync(b => b.Code.ToUpperInvariant()) : new();
        var itemIdToCode = items.ToDictionary(x => x.Value, x => x.Key);
        var listsDefined = new HashSet<string>(); var bomsDefined = new HashSet<string>();

        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i]; var err = new List<string>(); var warn = new List<string>(); var upd = false;
            string? G(params string[] n) => TabularReader.Get(r, n);
            switch (k.Key)
            {
                case "fire":
                {
                    var code = G("Mã thiết bị", "Mã");
                    if (string.IsNullOrWhiteSpace(code)) err.Add("Thiếu mã thiết bị"); else if (!seen.Add(code)) err.Add("Trùng mã trong file");
                    if (ParseEnum<FireEquipmentKind>(G("Loại")) == null) err.Add("Loại thiết bị không nhận ra");
                    if (string.IsNullOrWhiteSpace(G("Vị trí"))) err.Add("Thiếu vị trí");
                    var every = G("Kiểm tra mỗi (ngày)", "Kiểm tra mỗi");
                    if (every != null && TabularReader.Dec(every) is <= 0 or > 3650) err.Add("Chu kỳ kiểm tra phải từ 1 đến 3650 ngày");
                    foreach (var c in new[] { "Ngày lắp đặt", "Hạn nạp / thay thế" }) if (BadDate(G(c))) err.Add($"{c} không hợp lệ (dd/MM/yyyy)");
                    upd = code != null && fireCodes.Contains(code);
                    break;
                }
                case "license":
                {
                    var name = G("Tên giấy phép", "Tên");
                    if (string.IsNullOrWhiteSpace(name)) err.Add("Thiếu tên giấy phép"); else if (!seen.Add(name)) err.Add("Trùng tên trong file");
                    if (ParseEnum<LicenseKind>(G("Loại")) == null) err.Add("Loại giấy phép không nhận ra");
                    foreach (var c in new[] { "Ngày cấp", "Ngày hết hạn" }) if (BadDate(G(c))) err.Add($"{c} không hợp lệ (dd/MM/yyyy)");
                    var a = TabularReader.Date(G("Ngày cấp")); var b = TabularReader.Date(G("Ngày hết hạn"));
                    if (a != null && b != null && b < a) err.Add("Ngày hết hạn phải sau ngày cấp");
                    var al = G("Cảnh báo trước (ngày)", "Cảnh báo trước");
                    if (al != null && TabularReader.Dec(al) is < 0 or > 730) err.Add("Cảnh báo trước từ 0 đến 730 ngày");
                    upd = name != null && licNames.Contains(name);
                    break;
                }
                case "pricelist":
                {
                    var code = G("Mã bảng giá")?.ToUpperInvariant(); var item = G("Mã hàng")?.ToUpperInvariant();
                    if (code == null) err.Add("Thiếu mã bảng giá");
                    if (item == null) err.Add("Thiếu mã hàng"); else if (!items.ContainsKey(item)) err.Add($"Mã hàng {item} chưa có trong danh mục");
                    var minQty = TabularReader.Dec(G("Từ số lượng")); if (minQty < 0) err.Add("Từ số lượng không được âm");
                    if (TabularReader.Dec(G("Đơn giá")) <= 0) err.Add("Đơn giá phải lớn hơn 0");
                    var cur = (G("Loại tiền") ?? "VND").ToUpperInvariant(); if (!currencies.Contains(cur)) err.Add("Loại tiền không có trong danh mục");
                    foreach (var c in new[] { "Từ ngày", "Đến ngày" }) if (BadDate(G(c))) err.Add($"{c} không hợp lệ (dd/MM/yyyy)");
                    var from = TabularReader.Date(G("Từ ngày")); var to = TabularReader.Date(G("Đến ngày"));
                    if (from != null && to != null && to < from) err.Add("Đến ngày phải sau Từ ngày");
                    if (code != null && item != null && !seen.Add($"{code}|{item}|{minQty}")) err.Add("Trùng (bảng giá, mặt hàng, số lượng) trong file");
                    if (code != null)
                    {
                        var exists = lists.TryGetValue(code, out var pl);
                        if (!exists && listsDefined.Add(code))
                        {
                            if (string.IsNullOrWhiteSpace(G("Tên bảng giá"))) err.Add("Bảng giá mới cần Tên bảng giá");
                            var v = G("Mã nhà cung cấp")?.ToUpperInvariant();
                            if (v != null && !vendors.Contains(v)) err.Add($"Mã nhà cung cấp {v} chưa có");
                            if (v == null) warn.Add("Bảng giá không gắn nhà cung cấp");
                        }
                        else if (!exists) { var v = G("Mã nhà cung cấp")?.ToUpperInvariant(); if (v != null && !vendors.Contains(v)) err.Add($"Mã nhà cung cấp {v} chưa có"); }
                        if (exists && item != null && items.TryGetValue(item, out var iid)) upd = pl!.Lines.Any(l => l.ItemId == iid && l.MinQty == minQty);
                    }
                    break;
                }
                case "bom":
                {
                    var code = G("Mã định mức")?.ToUpperInvariant(); var fin = G("Mã thành phẩm")?.ToUpperInvariant(); var mat = G("Mã nguyên vật liệu", "Mã NVL")?.ToUpperInvariant();
                    if (code == null) err.Add("Thiếu mã định mức");
                    var exists = code != null && boms.ContainsKey(code);
                    if (!exists && bomsDefined.Add(code ?? "")) { if (fin == null) err.Add("Định mức mới cần Mã thành phẩm"); }
                    if (fin != null && !items.ContainsKey(fin)) err.Add($"Mã thành phẩm {fin} chưa có trong danh mục");
                    if (exists && fin != null && items.TryGetValue(fin, out var fid) && boms[code!].FinishedItemId != fid) err.Add("Mã thành phẩm không khớp với định mức đã có");
                    if (mat == null) err.Add("Thiếu mã nguyên vật liệu"); else if (!items.ContainsKey(mat)) err.Add($"Mã nguyên vật liệu {mat} chưa có trong danh mục");
                    if (mat != null && mat == fin) err.Add("Nguyên vật liệu không được trùng thành phẩm");
                    if (TabularReader.Dec(G("Số lượng")) <= 0) err.Add("Số lượng phải lớn hơn 0");
                    if (TabularReader.Dec(G("Hao hụt (%)", "Hao hụt")) is < 0 or > 100) err.Add("Hao hụt từ 0 đến 100%");
                    if (G("Sản lượng định mức") != null && TabularReader.Dec(G("Sản lượng định mức")) <= 0) err.Add("Sản lượng định mức phải lớn hơn 0");
                    if (code != null && mat != null && !seen.Add($"{code}|{mat}")) err.Add("Trùng nguyên vật liệu trong cùng định mức");
                    if (exists && mat != null && items.TryGetValue(mat, out var mid)) upd = boms[code!].Lines.Any(l => l.ItemId == mid);
                    break;
                }
            }
            res.Add(new ImportPreviewRow(i + 2, r, err, warn, upd));
        }
        return res;
    }

    // ------------------------------------------------------------------ ghi
    private async Task<(int Added, int Updated)> ApplyExtraAsync(Kind k, List<Dictionary<string, string>> rows)
    {
        if (MasterKinds.Contains(k.Key)) return await ApplyMasterAsync(k, rows);
        int add = 0, upd = 0;
        var items = (await Db.Items.Select(i => new { i.Code, i.Id }).ToListAsync()).GroupBy(i => i.Code.ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First().Id);
        foreach (var r in rows)
        {
            string? G(params string[] n) => TabularReader.Get(r, n);
            switch (k.Key)
            {
                case "fire":
                {
                    var code = G("Mã thiết bị", "Mã")!.Trim();
                    var e = await Db.FireEquipments.FirstOrDefaultAsync(x => x.Code == code); var isNew = e == null;
                    e ??= new FireEquipment { Code = code, InstalledDate = DateTime.Today };
                    e.Kind = ParseEnum<FireEquipmentKind>(G("Loại"))!.Value; e.Location = G("Vị trí")!.Trim();
                    e.InspectEveryDays = G("Kiểm tra mỗi (ngày)", "Kiểm tra mỗi") is { } ev ? (int)TabularReader.Dec(ev) : (isNew ? 30 : e.InspectEveryDays);
                    if (TabularReader.Date(G("Ngày lắp đặt")) is { } inst) e.InstalledDate = inst;
                    if (G("Hạn nạp / thay thế") != null) e.ExpiryDate = TabularReader.Date(G("Hạn nạp / thay thế"));
                    if (G("Ghi chú") != null) e.Note = G("Ghi chú");
                    if (isNew) { Db.FireEquipments.Add(e); add++; } else upd++;
                    await Db.SaveChangesAsync();
                    break;
                }
                case "license":
                {
                    var name = G("Tên giấy phép", "Tên")!.Trim();
                    var l = await Db.CompanyLicenses.FirstOrDefaultAsync(x => x.Name == name); var isNew = l == null;
                    l ??= new CompanyLicense { Name = name };
                    l.Kind = ParseEnum<LicenseKind>(G("Loại"))!.Value;
                    if (G("Số") != null) l.Number = G("Số"); if (G("Cơ quan cấp") != null) l.Authority = G("Cơ quan cấp");
                    l.IssuedDate = TabularReader.Date(G("Ngày cấp")); l.ExpiryDate = TabularReader.Date(G("Ngày hết hạn"));
                    if (G("Cảnh báo trước (ngày)", "Cảnh báo trước") is { } al) l.AlertDays = (int)TabularReader.Dec(al); else if (isNew) l.AlertDays = 60;
                    if (G("Ghi chú") != null) l.Note = G("Ghi chú");
                    if (isNew) { Db.CompanyLicenses.Add(l); add++; } else upd++;
                    await Db.SaveChangesAsync();
                    break;
                }
                case "pricelist":
                {
                    var code = G("Mã bảng giá")!.Trim(); var iid = items[G("Mã hàng")!.ToUpperInvariant()]; var minQty = TabularReader.Dec(G("Từ số lượng"));
                    var pl = await Db.PurchasePriceLists.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Code == code);
                    if (pl == null)
                    {
                        var vc = G("Mã nhà cung cấp")?.ToUpperInvariant();
                        pl = new PurchasePriceList { Code = code, Name = G("Tên bảng giá")!.Trim(), CurrencyCode = (G("Loại tiền") ?? "VND").ToUpperInvariant(), ValidFrom = TabularReader.Date(G("Từ ngày")) ?? DateTime.Today, ValidTo = TabularReader.Date(G("Đến ngày")), IsActive = true };
                        if (vc != null) pl.VendorId = (await Db.Partners.FirstAsync(p => p.IsVendor && p.Code == vc)).Id;
                        Db.PurchasePriceLists.Add(pl);
                    }
                    var line = pl.Lines.FirstOrDefault(x => x.ItemId == iid && x.MinQty == minQty);
                    if (line == null) { pl.Lines.Add(new PurchasePriceLine { ItemId = iid, MinQty = minQty, Price = TabularReader.Dec(G("Đơn giá")) }); add++; }
                    else { line.Price = TabularReader.Dec(G("Đơn giá")); upd++; }
                    await Db.SaveChangesAsync();
                    break;
                }
                case "bom":
                {
                    var code = G("Mã định mức")!.Trim(); var mid = items[G("Mã nguyên vật liệu", "Mã NVL")!.ToUpperInvariant()];
                    var b = await Db.Boms.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Code == code);
                    if (b == null)
                    {
                        b = new Bom { Code = code, FinishedItemId = items[G("Mã thành phẩm")!.ToUpperInvariant()], OutputQuantity = G("Sản lượng định mức") != null ? TabularReader.Dec(G("Sản lượng định mức")) : 1, IsActive = true };
                        Db.Boms.Add(b);
                    }
                    if (G("Nhân công / đơn vị") != null) b.LaborCostPerUnit = TabularReader.Dec(G("Nhân công / đơn vị"));
                    if (G("SXC / đơn vị") != null) b.OverheadPerUnit = TabularReader.Dec(G("SXC / đơn vị"));
                    var line = b.Lines.FirstOrDefault(x => x.ItemId == mid);
                    var qty = TabularReader.Dec(G("Số lượng")); var scrap = TabularReader.Dec(G("Hao hụt (%)", "Hao hụt"));
                    if (line == null) { b.Lines.Add(new BomLine { ItemId = mid, Quantity = qty, ScrapPct = scrap }); add++; } else { line.Quantity = qty; line.ScrapPct = scrap; upd++; }
                    await Db.SaveChangesAsync();
                    break;
                }
            }
        }
        return (add, upd);
    }
}
