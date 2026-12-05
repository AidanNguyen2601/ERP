using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;

namespace ERP.Web.Services;

/// <summary>Đơn giá gia công và quy ước tính cho thùng carton (đọc từ cài đặt Pack.*)</summary>
public record PackRates(decimal GlueFlapMm, decimal TrimMm, decimal InkPerM2PerColor, decimal ConvPerM2, decimal DieCutPerUnit, decimal GluePerUnit,
    decimal CorrugateWastePct = 2, decimal PrintWastePct = 1.5m, decimal DieCutWastePct = 1, decimal GlueWastePct = 0.5m, decimal SetupSheetsPerStage = 30)
{
    public static readonly PackRates Default = new(35, 10, 1500, 2500, 150, 200);
}

/// <summary>Kết quả tính một quy cách thùng</summary>
public record PackCost(decimal SheetLengthMm, decimal SheetWidthMm, decimal AreaM2, decimal LinerKg, decimal MediumKg, decimal MaterialCost, decimal InkCost, decimal ConversionCost, decimal ToolingPerUnit, decimal UnitCost, decimal UnitPrice, decimal WastePctUsed = 0)
{
    public decimal WeightKg => LinerKg + MediumKg;
}

/// <summary>Báo giá và giá thành thùng carton theo quy cách; chuyển báo giá đã chốt thành sản phẩm, định mức và đơn bán</summary>
public class PackagingService
{
    public const string FlapKey = "Pack.GlueFlapMm", TrimKey = "Pack.TrimMm", InkKey = "Pack.InkPerM2PerColor", ConvKey = "Pack.ConvPerM2", DieKey = "Pack.DieCutPerUnit", GlueKey = "Pack.GluePerUnit", WasteKey = "Pack.DefaultWastePct", MarginKey = "Pack.DefaultMarginPct",
        CorrugateWasteKey = "Pack.CorrugateWastePct", PrintWasteKey = "Pack.PrintWastePct", DieWasteKey = "Pack.DieCutWastePct", GlueWasteKey = "Pack.GlueWastePct", SetupKey = "Pack.SetupSheetsPerStage";

    private readonly ErpDbContext _db; private readonly SettingsService _set; private readonly CodeService _codes; private readonly CurrentUser _user;
    public PackagingService(ErpDbContext db, SettingsService set, CodeService codes, CurrentUser user) { _db = db; _set = set; _codes = codes; _user = user; }

    public async Task<PackRates> RatesAsync() => new(
        await _set.DecAsync(FlapKey, PackRates.Default.GlueFlapMm), await _set.DecAsync(TrimKey, PackRates.Default.TrimMm), await _set.DecAsync(InkKey, PackRates.Default.InkPerM2PerColor),
        await _set.DecAsync(ConvKey, PackRates.Default.ConvPerM2), await _set.DecAsync(DieKey, PackRates.Default.DieCutPerUnit), await _set.DecAsync(GlueKey, PackRates.Default.GluePerUnit),
        await _set.DecAsync(CorrugateWasteKey, PackRates.Default.CorrugateWastePct), await _set.DecAsync(PrintWasteKey, PackRates.Default.PrintWastePct), await _set.DecAsync(DieWasteKey, PackRates.Default.DieCutWastePct),
        await _set.DecAsync(GlueWasteKey, PackRates.Default.GlueWastePct), await _set.DecAsync(SetupKey, PackRates.Default.SetupSheetsPerStage));

    /// <summary>
    /// Hao hụt theo công đoạn (%): các công đoạn của quy cách (chạy sóng luôn có; in nếu có màu; bế; dán) nối tiếp nhau nên sản lượng đạt = tích (1 − hao hụt từng công đoạn);
    /// cộng thêm số tấm hao khi lên máy mỗi công đoạn chia cho số lượng đơn. Đơn nhỏ vì thế có tỷ lệ hao hụt cao hơn đơn lớn.
    /// </summary>
    public static decimal StageWaste(PackQuote q, PackRates r)
    {
        var stages = new List<decimal> { r.CorrugateWastePct };
        if (q.Colors > 0) stages.Add(r.PrintWastePct);
        if (q.DieCut) stages.Add(r.DieCutWastePct);
        if (q.Glued) stages.Add(r.GlueWastePct);
        var yield = stages.Aggregate(1m, (a, w) => a * (1 - w / 100m));
        if (yield <= 0.01m) yield = 0.01m;
        var pct = (1 / yield - 1) * 100m;
        if (q.Quantity > 0) pct += stages.Count * r.SetupSheetsPerStage / q.Quantity * 100m;
        return Math.Round(pct, 2);
    }

    /// <summary>Nhu cầu vật tư cho cả đơn (đã gồm hao hụt): số tấm cần chạy, kg và mét dài giấy cuộn của từng loại, khổ cuộn
    /// (giấy cuộn có khổ bằng khổ rộng của tấm; giấy sóng dài hơn theo hệ số cuốn sóng)</summary>
    public record PackRequirement(decimal Sheets, decimal LinerKg, decimal MediumKg, decimal LinerMeters, decimal MediumMeters, decimal RollWidthMm);
    public static PackRequirement Requirement(PackQuote q, PackCost c, PackFlute flute)
    {
        var f = 1 + c.WastePctUsed / 100m; var sheets = Math.Ceiling(q.Quantity * f);
        return new PackRequirement(sheets, Math.Round(c.LinerKg * q.Quantity * f, 1), Math.Round(c.MediumKg * q.Quantity * f, 1),
            Math.Round(c.SheetLengthMm / 1000m * sheets * (flute.MediumLayers + 1), 0), Math.Round(c.SheetLengthMm / 1000m * flute.TakeUp * sheets * flute.MediumLayers, 0), c.SheetWidthMm);
    }

    /// <summary>
    /// Tính thuần (không truy cập dữ liệu). Khổ tấm thùng rời (RSC): dài = 2×(D+R) + mép dán, rộng = R + C + biên xén.
    /// Trọng lượng = diện tích × (số lớp mặt × định lượng mặt + số lớp sóng × định lượng sóng × hệ số cuốn sóng) / 1000.
    /// </summary>
    public static PackCost Calc(PackQuote q, PackPaper liner, PackPaper medium, PackFlute flute, PackRates r)
    {
        var sheetL = 2 * (q.LengthMm + q.WidthMm) + r.GlueFlapMm;
        var sheetW = q.WidthMm + q.HeightMm + r.TrimMm;
        var area = Math.Round(sheetL * sheetW / 1_000_000m, 4);
        var linerKg = area * (flute.MediumLayers + 1) * liner.Gsm / 1000m;
        var mediumKg = area * flute.MediumLayers * medium.Gsm * flute.TakeUp / 1000m;
        var waste = q.UseStageWaste ? StageWaste(q, r) : q.WastePct;
        var material = (linerKg * liner.PricePerKg + mediumKg * medium.PricePerKg) * (1 + waste / 100m);
        var ink = q.Colors * area * r.InkPerM2PerColor;
        var conv = area * r.ConvPerM2 + (q.DieCut ? r.DieCutPerUnit : 0) + (q.Glued ? r.GluePerUnit : 0);
        var tooling = q.Quantity > 0 && q.ToolId == null ? q.ToolingCost / q.Quantity : 0;   // dùng lại khuôn đã có thì không tính khuôn mới
        var cost = material + ink + conv + tooling;
        return new PackCost(sheetL, sheetW, area, Math.Round(linerKg, 4), Math.Round(mediumKg, 4), Math.Round(material, 0), Math.Round(ink, 0), Math.Round(conv, 0), Math.Round(tooling, 0), Math.Round(cost, 0), Math.Round(cost * (1 + q.MarginPct / 100m), 0), waste);
    }

    /// <summary>Tính lại và lưu kết quả vào báo giá theo giá giấy và đơn giá hiện hành</summary>
    public async Task<PackCost> ComputeAsync(PackQuote q)
    {
        var liner = await _db.PackPapers.FindAsync(q.LinerPaperId) ?? throw new BusinessException("Chọn giấy mặt.");
        var medium = await _db.PackPapers.FindAsync(q.MediumPaperId) ?? throw new BusinessException("Chọn giấy sóng.");
        var flute = await _db.PackFlutes.FindAsync(q.FluteId) ?? throw new BusinessException("Chọn kiểu sóng.");
        if (liner.Role != PaperRole.Liner) throw new BusinessException("Giấy mặt phải là loại giấy mặt / đáy.");
        if (medium.Role != PaperRole.Medium) throw new BusinessException("Giấy sóng phải là loại giấy sóng.");
        if (q.LengthMm <= 0 || q.WidthMm <= 0 || q.Quantity <= 0) throw new BusinessException("Kích thước và số lượng phải lớn hơn 0.");
        var c = Calc(q, liner, medium, flute, await RatesAsync());
        q.SheetLengthMm = c.SheetLengthMm; q.SheetWidthMm = c.SheetWidthMm; q.AreaM2 = c.AreaM2; q.WeightKg = c.WeightKg;
        q.MaterialCost = c.MaterialCost; q.InkCost = c.InkCost; q.ConversionCost = c.ConversionCost; q.ToolingPerUnit = c.ToolingPerUnit; q.UnitCost = c.UnitCost; q.UnitPrice = c.UnitPrice; q.EffectiveWastePct = c.WastePctUsed;
        return c;
    }

    public async Task<string> NextNumberAsync(DateTime d) => await DocNumbers.NextAsync(_db.PackQuotes.Select(x => x.Number), "BGB", d);

    /// <summary>
    /// Chuyển báo giá thành: mặt hàng thành phẩm (nếu chưa có), định mức theo giấy (kg trên một thùng, kèm hao hụt) và đơn bán nháp.
    /// Giấy chưa gắn mặt hàng kho thì không đưa vào định mức (báo trong cảnh báo trả về).
    /// </summary>
    public async Task<(SalesOrder Order, List<string> Warnings)> ConvertAsync(PackQuote q)
    {
        if (q.Status is PackQuoteStatus.Converted or PackQuoteStatus.Lost) throw new BusinessException("Báo giá đã chuyển đơn hoặc không thành.");
        var approved = await _db.PackSamples.AsNoTracking().Where(s => s.QuoteId == q.Id && s.Status == SampleStatus.Approved).OrderByDescending(s => s.DecisionDate).FirstOrDefaultAsync();
        if (approved == null && await _set.BoolAsync("Pack.RequireApprovedSample", false)) throw new BusinessException("Báo giá chưa có mẫu được khách duyệt (Sản xuất → Mẫu và chạy thử). Làm mẫu và ghi khách duyệt trước khi chuyển đơn, hoặc tắt Pack.RequireApprovedSample ở Cài đặt.");
        await ComputeAsync(q);
        var warnings = new List<string>();
        var wh = (int)await _set.DecAsync("Mfg.FinishedWarehouseId", 0);
        if (wh == 0) wh = await _db.Warehouses.Where(w => w.IsActive).OrderBy(w => w.Id).Select(w => w.Id).FirstOrDefaultAsync();
        if (wh == 0) throw new BusinessException("Chưa có kho để lập đơn bán.");

        var item = q.ItemId == null ? null : await _db.Items.FindAsync(q.ItemId);
        if (item == null)
        {
            var code = await _codes.NextAsync(CodeService.Target(ItemType.FinishedGood)) ?? "TC" + q.Number.Replace("-", "").Replace("BGB", "");
            if (await _db.Items.AnyAsync(i => i.Code == code)) code += "-" + q.Id;
            item = new Item { Code = code, Name = $"{q.ProductName} ({q.LengthMm:0}×{q.WidthMm:0}×{q.HeightMm:0})", Unit = "Thùng", Type = ItemType.FinishedGood, SalePrice = q.UnitPrice };
            _db.Items.Add(item); await _db.SaveChangesAsync(); q.ItemId = item.Id;
            var liner = await _db.PackPapers.FindAsync(q.LinerPaperId); var medium = await _db.PackPapers.FindAsync(q.MediumPaperId); var flute = await _db.PackFlutes.FindAsync(q.FluteId);
            var c = Calc(q, liner!, medium!, flute!, await RatesAsync());
            var bom = new Bom { Code = "BOM-" + item.Code, FinishedItemId = item.Id, OutputQuantity = 1, Note = $"Sinh từ báo giá {q.Number}" };
            void Add(PackPaper p, decimal kg)
            {
                if (p.ItemId == null) { warnings.Add($"Giấy {p.Code} chưa gắn mặt hàng kho nên chưa có trong định mức."); return; }
                var existing = bom.Lines.FirstOrDefault(l => l.ItemId == p.ItemId);
                if (existing != null) existing.Quantity += Math.Round(kg, 4); else bom.Lines.Add(new BomLine { ItemId = p.ItemId.Value, Quantity = Math.Round(kg, 4), ScrapPct = q.EffectiveWastePct });
            }
            Add(liner!, c.LinerKg); Add(medium!, c.MediumKg);
            if (bom.Lines.Any()) _db.Boms.Add(bom);
        }
        if (q.ToolId != null) { var tl = await _db.PackTools.FindAsync(q.ToolId); if (tl != null && tl.ItemId == null) tl.ItemId = item.Id; }
        else await new PackToolService(_db, _user).CreateFromQuoteAsync(q);
        var so = new SalesOrder
        {
            Date = DateTime.Today, CustomerId = q.CustomerId, WarehouseId = wh, DeliveryDate = DateTime.Today.AddDays(7), Status = SoStatus.Draft, CreatedById = _user.Id,
            Note = $"Từ báo giá {q.Number}: {q.ProductName}" + (approved == null ? "" : $" · mẫu khách đã duyệt {approved.Number}"), Number = await DocNumbers.NextAsync(_db.SalesOrders.Select(x => x.Number), "DBH", DateTime.Today)
        };
        so.Lines.Add(new SalesOrderLine { ItemId = item.Id, Quantity = q.Quantity, UnitPrice = q.UnitPrice, VatRate = item.VatRate });
        SalesService.Recalc(so);
        _db.SalesOrders.Add(so); await _db.SaveChangesAsync();
        q.SalesOrderId = so.Id; q.Status = PackQuoteStatus.Converted;
        await _db.SaveChangesAsync();
        return (so, warnings);
    }

    /// <summary>Dữ liệu mẫu kiểu sóng thông dụng (chỉ thêm khi chưa có)</summary>
    public static async Task SeedAsync(ErpDbContext db)
    {
        if (await db.PackFlutes.AnyAsync()) return;
        db.PackFlutes.AddRange(
            new PackFlute { Code = "B", Name = "Sóng B – 3 lớp", MediumLayers = 1, TakeUp = 1.32m }, new PackFlute { Code = "C", Name = "Sóng C – 3 lớp", MediumLayers = 1, TakeUp = 1.42m },
            new PackFlute { Code = "E", Name = "Sóng E – 3 lớp", MediumLayers = 1, TakeUp = 1.25m }, new PackFlute { Code = "BC", Name = "Sóng BC – 5 lớp", MediumLayers = 2, TakeUp = 1.37m });
        if (!await db.PackPapers.AnyAsync())
            db.PackPapers.AddRange(
                new PackPaper { Code = "KR150", Name = "Giấy Kraft mặt 150 g/m²", Role = PaperRole.Liner, Gsm = 150, PricePerKg = 14_000 },
                new PackPaper { Code = "KR125", Name = "Giấy Kraft mặt 125 g/m²", Role = PaperRole.Liner, Gsm = 125, PricePerKg = 13_500 },
                new PackPaper { Code = "SG100", Name = "Giấy sóng 100 g/m²", Role = PaperRole.Medium, Gsm = 100, PricePerKg = 9_500 },
                new PackPaper { Code = "SG125", Name = "Giấy sóng 125 g/m²", Role = PaperRole.Medium, Gsm = 125, PricePerKg = 9_800 });
        await db.SaveChangesAsync();
    }
}

/// <summary>Một báo giá còn mở bị lệch giá thành so với giá giấy hiện hành</summary>
public record PackDrift(PackQuote Quote, decimal NewCost, decimal CostChangePct, decimal MarginNowPct);

public class PackagingPriceWatch
{
    private readonly ErpDbContext _db; private readonly PackagingService _svc;
    public PackagingPriceWatch(ErpDbContext db, PackagingService svc) { _db = db; _svc = svc; }

    /// <summary>Các báo giá chưa chuyển đơn (nháp, đã gửi, đã chấp nhận), tính lại giá thành theo giá giấy hiện hành và so với giá thành đã lưu</summary>
    public async Task<List<PackDrift>> DriftAsync()
    {
        var open = await _db.PackQuotes.Include(q => q.Customer).AsNoTracking().Where(q => q.Status != PackQuoteStatus.Converted && q.Status != PackQuoteStatus.Lost).OrderBy(q => q.Date).ToListAsync();
        var res = new List<PackDrift>();
        foreach (var q in open)
        {
            var copy = new PackQuote
            {
                LengthMm = q.LengthMm, WidthMm = q.WidthMm, HeightMm = q.HeightMm, FluteId = q.FluteId, LinerPaperId = q.LinerPaperId, MediumPaperId = q.MediumPaperId, Colors = q.Colors, DieCut = q.DieCut, Glued = q.Glued,
                Quantity = q.Quantity, UseStageWaste = q.UseStageWaste, WastePct = q.WastePct, MarginPct = q.MarginPct, ToolingCost = q.ToolingCost
            };
            try
            {
                var c = await _svc.ComputeAsync(copy);
                var chg = q.UnitCost == 0 ? 0 : Math.Round((c.UnitCost - q.UnitCost) / q.UnitCost * 100m, 2);
                var margin = c.UnitCost == 0 ? 0 : Math.Round((q.UnitPrice - c.UnitCost) / c.UnitCost * 100m, 2);
                res.Add(new PackDrift(q, c.UnitCost, chg, margin));
            }
            catch (BusinessException) { }
        }
        return res;
    }

    /// <summary>Tính lại báo giá theo giá giấy hiện hành, giữ nguyên tỷ lệ lợi nhuận → giá chào mới. Không áp dụng cho báo giá đã chuyển đơn.</summary>
    public async Task<PackQuote> RepriceAsync(int id)
    {
        var q = await _db.PackQuotes.FindAsync(id) ?? throw new BusinessException("Không tìm thấy báo giá.");
        if (q.Status == PackQuoteStatus.Converted) throw new BusinessException("Báo giá đã chuyển đơn bán, không tính lại.");
        await _svc.ComputeAsync(q);
        await _db.SaveChangesAsync();
        return q;
    }

    public async Task<List<PackPaperPrice>> RecentChangesAsync(int days = 120)
    {
        var from = DateTime.Today.AddDays(-days);
        return await _db.PackPaperPrices.Include(p => p.Paper).AsNoTracking().Where(p => p.Date >= from).OrderByDescending(p => p.Date).ThenByDescending(p => p.Id).ToListAsync();
    }
}
