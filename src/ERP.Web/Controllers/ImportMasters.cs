using Microsoft.EntityFrameworkCore;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Controllers;

/// <summary>Nhập Excel danh mục nền: tài sản cố định, kho, vị trí lưu kho, pallet, bảng giá bán, hợp đồng</summary>
public partial class ImportController
{
    /// <summary>Có / Không / 1 / 0 / true / false; để trống = giá trị mặc định</summary>
    private static bool? ParseBool(string? s)
    {
        var k = TabularReader.Key(s ?? ""); if (k.Length == 0) return null;
        if (k is "co" or "1" or "true" or "yes" or "x" or "dangdung" or "dangsudung") return true;
        if (k is "khong" or "0" or "false" or "no" or "ngung" or "ngungsudung") return false;
        return null;
    }
    private static bool BadBool(string? s) => !string.IsNullOrWhiteSpace(s) && ParseBool(s) == null;

    private static ContractType? ParseContractType(string? s) => TabularReader.Key(s ?? "") switch
    {
        "ban" or "hopdongban" or "sale" or "sales" => ContractType.Sale,
        "mua" or "hopdongmua" or "purchase" => ContractType.Purchase,
        _ => null
    };

    // ------------------------------------------------------------------ kiểm tra
    private async Task<List<ImportPreviewRow>> ValidateMasterAsync(Kind k, List<Dictionary<string, string>> rows)
    {
        var res = new List<ImportPreviewRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cats = k.Key == "asset" ? await Db.AssetCategories.ToListAsync() : new();
        var assetCodes = k.Key == "asset" ? (await Db.FixedAssets.Select(a => a.Code).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase) : new();
        var whs = (k.Key is "warehouse" or "bin" or "pallet") ? await Db.Warehouses.ToDictionaryAsync(w => w.Code.ToUpperInvariant(), w => w.Id) : new();
        var binKeys = k.Key == "bin" ? (await Db.BinLocations.Select(b => new { b.WarehouseId, b.Code }).ToListAsync()).Select(b => $"{b.WarehouseId}|{b.Code.ToUpperInvariant()}").ToHashSet() : new();
        var bins = k.Key == "pallet" ? (await Db.BinLocations.Select(b => new { b.WarehouseId, b.Code }).ToListAsync()).Select(b => $"{b.WarehouseId}|{b.Code.ToUpperInvariant()}").ToHashSet() : new();
        var palletCodes = k.Key == "pallet" ? (await Db.Pallets.Select(p => p.Code).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase) : new();
        var items = (k.Key == "salesprice") ? (await Db.Items.Select(i => new { i.Code, i.Id }).ToListAsync()).GroupBy(i => i.Code.ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First().Id) : new();
        var customers = (k.Key is "salesprice" or "contract") ? (await Db.Partners.Select(p => new { p.Code, p.IsCustomer, p.IsVendor }).ToListAsync()) : new();
        var lists = k.Key == "salesprice" ? await Db.PriceLists.Include(l => l.Lines).ToDictionaryAsync(l => l.Code.ToUpperInvariant()) : new();
        var currencies = k.Key == "salesprice" ? await Db.Currencies.Select(c => c.Code).ToListAsync() : new();
        var contracts = k.Key == "contract" ? (await Db.Contracts.Select(c => c.Number).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase) : new();
        var defined = new HashSet<string>();

        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i]; var err = new List<string>(); var warn = new List<string>(); var upd = false;
            string? G(params string[] n) => TabularReader.Get(r, n);
            switch (k.Key)
            {
                case "asset":
                {
                    var code = G("Mã tài sản", "Mã");
                    if (string.IsNullOrWhiteSpace(code)) err.Add("Thiếu mã tài sản"); else if (!seen.Add(code)) err.Add("Trùng mã trong file");
                    if (string.IsNullOrWhiteSpace(G("Tên tài sản", "Tên"))) err.Add("Thiếu tên tài sản");
                    var cat = G("Mã nhóm tài sản", "Nhóm tài sản", "Mã nhóm");
                    upd = code != null && assetCodes.Contains(code);
                    if (!upd)
                    {
                        if (cat == null || !cats.Any(c => string.Equals(c.Code, cat, StringComparison.OrdinalIgnoreCase) || string.Equals(c.Name, cat, StringComparison.OrdinalIgnoreCase))) err.Add("Nhóm tài sản không có trong danh mục");
                        var cost = TabularReader.Dec(G("Nguyên giá")); if (cost <= 0) err.Add("Nguyên giá phải lớn hơn 0");
                        var life = G("Thời gian khấu hao (tháng)", "Thời gian khấu hao"); var lm = life == null ? 60 : TabularReader.Dec(life);
                        if (lm < 1 || lm > 600) err.Add("Thời gian khấu hao từ 1 đến 600 tháng");
                        if (TabularReader.Dec(G("Hao mòn lũy kế")) is var acc && (acc < 0 || acc > cost)) err.Add("Hao mòn lũy kế phải từ 0 đến nguyên giá");
                        foreach (var c in new[] { "Ngày mua", "Ngày bắt đầu khấu hao" }) if (BadDate(G(c))) err.Add($"{c} không hợp lệ (dd/MM/yyyy)");
                        if (TabularReader.Date(G("Ngày mua")) == null) err.Add("Thiếu ngày mua");
                    }
                    break;
                }
                case "warehouse":
                {
                    var code = G("Mã kho", "Mã");
                    if (string.IsNullOrWhiteSpace(code)) err.Add("Thiếu mã kho"); else { if (!seen.Add(code)) err.Add("Trùng mã trong file"); if (code.Trim().Length > 20) err.Add("Mã kho tối đa 20 ký tự"); }
                    if (string.IsNullOrWhiteSpace(G("Tên kho", "Tên"))) err.Add("Thiếu tên kho");
                    if (BadBool(G("Đang sử dụng"))) err.Add("Đang sử dụng: Có / Không");
                    upd = code != null && whs.ContainsKey(code.Trim().ToUpperInvariant());
                    break;
                }
                case "bin":
                {
                    var wh = G("Mã kho")?.ToUpperInvariant(); var code = G("Mã vị trí", "Mã");
                    if (wh == null || !whs.ContainsKey(wh)) err.Add("Mã kho chưa có");
                    if (string.IsNullOrWhiteSpace(code)) err.Add("Thiếu mã vị trí"); else { if (code.Trim().Length > 30) err.Add("Mã vị trí tối đa 30 ký tự"); if (!seen.Add($"{wh}|{code}")) err.Add("Trùng (kho, mã vị trí) trong file"); }
                    if (BadBool(G("Đang sử dụng"))) err.Add("Đang sử dụng: Có / Không");
                    upd = wh != null && code != null && whs.TryGetValue(wh, out var wid) && binKeys.Contains($"{wid}|{code.Trim().ToUpperInvariant()}");
                    break;
                }
                case "pallet":
                {
                    var code = G("Mã pallet", "Mã"); var wh = G("Mã kho")?.ToUpperInvariant(); var bin = G("Mã vị trí");
                    if (string.IsNullOrWhiteSpace(code)) err.Add("Thiếu mã pallet"); else { if (code.Trim().Length > 30) err.Add("Mã pallet tối đa 30 ký tự"); if (!seen.Add(code)) err.Add("Trùng mã trong file"); }
                    if (wh == null || !whs.ContainsKey(wh)) err.Add("Mã kho chưa có");
                    else if (bin != null && !bins.Contains($"{whs[wh]}|{bin.Trim().ToUpperInvariant()}")) err.Add($"Vị trí {bin} không thuộc kho {wh}");
                    upd = code != null && palletCodes.Contains(code.Trim());
                    break;
                }
                case "salesprice":
                {
                    var code = G("Mã bảng giá")?.ToUpperInvariant(); var item = G("Mã hàng")?.ToUpperInvariant(); var cust = G("Mã khách hàng")?.ToUpperInvariant();
                    if (code == null) err.Add("Thiếu mã bảng giá");
                    if (item == null) err.Add("Thiếu mã hàng"); else if (!items.ContainsKey(item)) err.Add($"Mã hàng {item} chưa có trong danh mục");
                    var minQty = TabularReader.Dec(G("Từ số lượng")); if (minQty < 0) err.Add("Từ số lượng không được âm");
                    var price = TabularReader.Dec(G("Đơn giá")); if (price <= 0) err.Add("Đơn giá phải lớn hơn 0");
                    if (TabularReader.Dec(G("Chiết khấu (%)", "Chiết khấu")) is < 0 or > 100) err.Add("Chiết khấu từ 0 đến 100%");
                    var cur = (G("Loại tiền") ?? "VND").ToUpperInvariant(); if (!currencies.Contains(cur)) err.Add("Loại tiền không có trong danh mục");
                    foreach (var c in new[] { "Từ ngày", "Đến ngày" }) if (BadDate(G(c))) err.Add($"{c} không hợp lệ (dd/MM/yyyy)");
                    var from = TabularReader.Date(G("Từ ngày")); var to = TabularReader.Date(G("Đến ngày")); if (from != null && to != null && to < from) err.Add("Đến ngày phải sau Từ ngày");
                    if (cust != null && !customers.Any(p => p.IsCustomer && string.Equals(p.Code, cust, StringComparison.OrdinalIgnoreCase))) err.Add($"Mã khách hàng {cust} chưa có");
                    if (code != null && item != null && !seen.Add($"{code}|{item}|{minQty}")) err.Add("Trùng (bảng giá, mặt hàng, số lượng) trong file");
                    if (code != null)
                    {
                        var exists = lists.TryGetValue(code, out var pl);
                        if (!exists && defined.Add(code) && string.IsNullOrWhiteSpace(G("Tên bảng giá"))) err.Add("Bảng giá mới cần Tên bảng giá");
                        if (exists && item != null && items.TryGetValue(item, out var iid)) upd = pl!.Lines.Any(l => l.ItemId == iid && l.MinQty == minQty);
                    }
                    break;
                }
                case "contract":
                {
                    var no = G("Số hợp đồng", "Số"); var type = ParseContractType(G("Loại")); var partner = G("Mã đối tác")?.ToUpperInvariant();
                    if (string.IsNullOrWhiteSpace(no)) err.Add("Thiếu số hợp đồng"); else if (!seen.Add(no)) err.Add("Trùng số hợp đồng trong file");
                    if (type == null) err.Add("Loại: Bán hoặc Mua");
                    if (partner == null) err.Add("Thiếu mã đối tác");
                    else if (type != null)
                    {
                        var p = customers.FirstOrDefault(x => string.Equals(x.Code, partner, StringComparison.OrdinalIgnoreCase));
                        if (p == null) err.Add($"Mã đối tác {partner} chưa có");
                        else if (type == ContractType.Sale && !p.IsCustomer) err.Add($"{partner} không phải khách hàng");
                        else if (type == ContractType.Purchase && !p.IsVendor) err.Add($"{partner} không phải nhà cung cấp");
                    }
                    if (string.IsNullOrWhiteSpace(G("Nội dung hợp đồng", "Nội dung"))) err.Add("Thiếu nội dung hợp đồng");
                    foreach (var c in new[] { "Ngày ký", "Ngày hết hạn" }) if (BadDate(G(c))) err.Add($"{c} không hợp lệ (dd/MM/yyyy)");
                    var sd = TabularReader.Date(G("Ngày ký")); var ed = TabularReader.Date(G("Ngày hết hạn"));
                    if (sd == null) err.Add("Thiếu ngày ký"); else if (ed != null && ed < sd) err.Add("Ngày hết hạn phải sau ngày ký");
                    if (TabularReader.Dec(G("Giá trị")) < 0) err.Add("Giá trị không được âm");
                    if (G("Hạn thanh toán (ngày)", "Hạn thanh toán") is { } ht && TabularReader.Dec(ht) is < 0 or > 365) err.Add("Hạn thanh toán từ 0 đến 365 ngày");
                    if (G("Trạng thái") != null && ParseEnum<ContractStatus>(G("Trạng thái")) == null) err.Add("Trạng thái không nhận ra");
                    upd = no != null && contracts.Contains(no);
                    break;
                }
            }
            res.Add(new ImportPreviewRow(i + 2, r, err, warn, upd));
        }
        return res;
    }

    // ------------------------------------------------------------------ ghi
    private async Task<(int Added, int Updated)> ApplyMasterAsync(Kind k, List<Dictionary<string, string>> rows)
    {
        int add = 0, upd = 0;
        foreach (var r in rows)
        {
            string? G(params string[] n) => TabularReader.Get(r, n);
            switch (k.Key)
            {
                case "asset":
                {
                    var code = G("Mã tài sản", "Mã")!.Trim().ToUpperInvariant();
                    var a = await Db.FixedAssets.FirstOrDefaultAsync(x => x.Code == code);
                    if (a != null)
                    {
                        a.Name = G("Tên tài sản", "Tên")!.Trim();
                        if (G("Bộ phận sử dụng") != null) a.Department = G("Bộ phận sử dụng"); if (G("Số serial / biển số") != null) a.SerialNo = G("Số serial / biển số"); if (G("Ghi chú") != null) a.Note = G("Ghi chú");
                        upd++;
                    }
                    else
                    {
                        var cat = G("Mã nhóm tài sản", "Nhóm tài sản", "Mã nhóm")!;
                        var c = await Db.AssetCategories.FirstAsync(x => x.Code == cat || x.Name == cat);
                        var buy = TabularReader.Date(G("Ngày mua"))!.Value; var cost = TabularReader.Dec(G("Nguyên giá")); var acc = TabularReader.Dec(G("Hao mòn lũy kế"));
                        a = new FixedAsset
                        {
                            Code = code, Name = G("Tên tài sản", "Tên")!.Trim(), CategoryId = c.Id, Department = G("Bộ phận sử dụng"), SerialNo = G("Số serial / biển số"), AcquisitionDate = buy,
                            DepreciationStartDate = TabularReader.Date(G("Ngày bắt đầu khấu hao")) ?? buy, OriginalCost = cost,
                            UsefulLifeMonths = G("Thời gian khấu hao (tháng)", "Thời gian khấu hao") is { } lf ? (int)TabularReader.Dec(lf) : 60, AccumulatedDepreciation = acc,
                            Status = acc >= cost ? AssetStatus.FullyDepreciated : AssetStatus.InUse, Note = G("Ghi chú"),
                        };
                        Db.FixedAssets.Add(a); add++;
                    }
                    await Db.SaveChangesAsync();
                    break;
                }
                case "warehouse":
                {
                    var code = G("Mã kho", "Mã")!.Trim().ToUpperInvariant();
                    var w = await Db.Warehouses.FirstOrDefaultAsync(x => x.Code == code); var isNew = w == null;
                    w ??= new Warehouse { Code = code };
                    w.Name = G("Tên kho", "Tên")!.Trim(); if (G("Địa chỉ") != null) w.Address = G("Địa chỉ");
                    w.IsActive = ParseBool(G("Đang sử dụng")) ?? (isNew || w.IsActive);
                    if (isNew) { Db.Warehouses.Add(w); add++; } else upd++;
                    await Db.SaveChangesAsync();
                    break;
                }
                case "bin":
                {
                    var whCode = G("Mã kho")!.Trim().ToUpperInvariant(); var wid = (await Db.Warehouses.FirstAsync(x => x.Code == whCode)).Id; var code = G("Mã vị trí", "Mã")!.Trim().ToUpperInvariant();
                    var b = await Db.BinLocations.FirstOrDefaultAsync(x => x.WarehouseId == wid && x.Code == code); var isNew = b == null;
                    b ??= new BinLocation { WarehouseId = wid, Code = code };
                    if (G("Mô tả") != null) b.Name = G("Mô tả"); b.Kind = G("Loại") ?? (isNew ? "Kệ" : b.Kind);
                    b.IsActive = ParseBool(G("Đang sử dụng")) ?? (isNew || b.IsActive);
                    if (isNew) { Db.BinLocations.Add(b); add++; } else upd++;
                    await Db.SaveChangesAsync();
                    break;
                }
                case "pallet":
                {
                    var code = G("Mã pallet", "Mã")!.Trim().ToUpperInvariant(); var whCode = G("Mã kho")!.Trim().ToUpperInvariant(); var wid = (await Db.Warehouses.FirstAsync(x => x.Code == whCode)).Id;
                    var bcU = G("Mã vị trí")?.Trim().ToUpperInvariant(); int? binId = bcU != null ? (await Db.BinLocations.FirstAsync(x => x.WarehouseId == wid && x.Code == bcU)).Id : null;
                    var p = await Db.Pallets.FirstOrDefaultAsync(x => x.Code == code);
                    if (p == null) { Db.Pallets.Add(new Pallet { Code = code, WarehouseId = wid, BinId = binId, Note = G("Ghi chú") }); add++; }
                    else { if (p.WarehouseId == wid) { p.BinId = binId; } p.Note = G("Ghi chú") ?? p.Note; upd++; }
                    await Db.SaveChangesAsync();
                    break;
                }
                case "salesprice":
                {
                    var code = G("Mã bảng giá")!.Trim(); var itemCode = G("Mã hàng")!.Trim(); var iid = await Db.Items.Where(x => x.Code == itemCode).Select(x => x.Id).FirstAsync(); var minQty = TabularReader.Dec(G("Từ số lượng"));
                    var pl = await Db.PriceLists.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Code == code);
                    if (pl == null)
                    {
                        pl = new PriceList { Code = code, Name = G("Tên bảng giá")!.Trim(), PartnerGroup = G("Nhóm khách hàng"), CurrencyCode = (G("Loại tiền") ?? "VND").ToUpperInvariant(), ValidFrom = TabularReader.Date(G("Từ ngày")) ?? DateTime.Today, ValidTo = TabularReader.Date(G("Đến ngày")), Priority = (int)TabularReader.Dec(G("Ưu tiên")), IsActive = true };
                        var cc = G("Mã khách hàng")?.Trim(); if (cc != null) pl.PartnerId = (await Db.Partners.FirstAsync(p => p.IsCustomer && p.Code == cc)).Id;
                        Db.PriceLists.Add(pl);
                    }
                    var line = pl.Lines.FirstOrDefault(x => x.ItemId == iid && x.MinQty == minQty);
                    var price = TabularReader.Dec(G("Đơn giá")); var disc = TabularReader.Dec(G("Chiết khấu (%)", "Chiết khấu"));
                    if (line == null) { pl.Lines.Add(new PriceListLine { ItemId = iid, MinQty = minQty, Price = price, DiscountPct = disc }); add++; } else { line.Price = price; line.DiscountPct = disc; upd++; }
                    await Db.SaveChangesAsync();
                    break;
                }
                case "contract":
                {
                    var no = G("Số hợp đồng", "Số")!.Trim().ToUpperInvariant(); var type = ParseContractType(G("Loại"))!.Value;
                    var pCode = G("Mã đối tác")!.Trim().ToUpperInvariant(); var pid = (await Db.Partners.FirstAsync(p => p.Code == pCode)).Id;
                    var c = await Db.Contracts.FirstOrDefaultAsync(x => x.Number == no); var isNew = c == null;
                    c ??= new Contract { Number = no };
                    c.Type = type; c.PartnerId = pid; c.Title = (G("Nội dung hợp đồng", "Nội dung")!).Trim(); c.SignDate = TabularReader.Date(G("Ngày ký"))!.Value; c.EndDate = TabularReader.Date(G("Ngày hết hạn"));
                    c.Value = TabularReader.Dec(G("Giá trị")); if (G("Hạn thanh toán (ngày)", "Hạn thanh toán") is { } ht) c.PaymentTermDays = (int)TabularReader.Dec(ht);
                    if (G("Điều khoản thanh toán") != null) c.PaymentTerms = G("Điều khoản thanh toán"); if (G("Ghi chú") != null) c.Note = G("Ghi chú");
                    c.Status = ParseEnum<ContractStatus>(G("Trạng thái")) ?? (isNew ? ContractStatus.Active : c.Status);
                    if (isNew) { Db.Contracts.Add(c); add++; } else upd++;
                    await Db.SaveChangesAsync();
                    break;
                }
            }
        }
        return (add, upd);
    }
}
