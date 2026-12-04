using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Controllers;

/// <summary>Danh mục bao bì: giấy (định lượng, giá theo kg) và kiểu sóng carton</summary>
[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Sales + "," + AppRoles.Production + "," + AppRoles.Purchasing)]
public class PackSetupController : CrudControllerBase
{
    public PackSetupController(ErpDbContext db) : base(db) { }
    protected override bool CanWriteCrud => User.InAny(AppRoles.Admin + "," + AppRoles.Production + "," + AppRoles.Purchasing + "," + AppRoles.Accountant);
    protected override string NavPartial => "_NoNav";
    protected override Dictionary<string, CrudDef> DefsMap => Defs;

    public static readonly Dictionary<string, CrudDef> Defs = new()
    {
        ["papers"] = new() { Key = "papers", Title = "Giấy làm thùng carton", Intro = "Khai báo từng loại giấy mặt và giấy sóng: định lượng, đơn giá mua theo kg. Cập nhật giá khi giá giấy đổi: báo giá mới sẽ dùng giá này, báo giá cũ giữ nguyên. Gắn mặt hàng kho để định mức sản xuất tự có giấy.", Entity = typeof(PackPaper),
            Fields = new CrudField[] { new("Code", "Mã giấy", "text", true), new("Name", "Tên giấy", "text", true), new("Role", "Vai trò", "enum:PaperRole"), new("Gsm", "Định lượng (g/m²)", "number", true), new("PricePerKg", "Đơn giá mua (đ/kg)", "number", true), new("ItemId", "Mặt hàng kho", "select:item"), new("PriceDate", "Cập nhật giá ngày", "date"), new("IsActive", "Đang dùng", "bool") },
            ListCols = new[] { "Code", "Name", "Role", "Gsm", "PricePerKg", "PriceDate", "IsActive" } },
        ["flutes"] = new() { Key = "flutes", Title = "Kiểu sóng carton", Intro = "Kiểu sóng quyết định số lớp (1 lớp sóng = 3 lớp giấy, 2 lớp sóng = 5 lớp) và hệ số cuốn sóng: giấy sóng dài hơn tấm thùng theo hệ số này.", Entity = typeof(PackFlute),
            Fields = new CrudField[] { new("Code", "Mã sóng", "text", true), new("Name", "Tên", "text", true), new("MediumLayers", "Số lớp giấy sóng", "number", true), new("TakeUp", "Hệ số cuốn sóng", "number", true), new("IsActive", "Đang dùng", "bool") },
            ListCols = new[] { "Code", "Name", "MediumLayers", "TakeUp", "IsActive" } },
    };

    protected override async Task<List<(string Value, string Text)>> LookupAsync(string kind) => kind switch
    {
        "item" => (await Db.Items.Where(i => i.IsActive && i.Type == ItemType.Material).OrderBy(i => i.Code).Select(i => new { i.Id, i.Code, i.Name }).ToListAsync()).Select(i => (i.Id.ToString(), i.Code + " – " + i.Name)).ToList(),
        _ => new()
    };

    protected override async Task<string?> ValidateAsync(string key, CrudDef def, object entity, int id)
    {
        if (entity is PackPaper p)
        {
            if (p.Gsm < 40 || p.Gsm > 600) return "Định lượng 40–600 g/m².";
            if (await Db.PackPapers.AnyAsync(x => x.Code == p.Code && x.Id != id)) return "Mã giấy đã tồn tại.";
            if (id > 0 && await Db.PackPapers.AsNoTracking().Where(x => x.Id == id).Select(x => (decimal?)x.PricePerKg).FirstOrDefaultAsync() is { } oldPrice && oldPrice != p.PricePerKg)
            {
                Db.PackPaperPrices.Add(new PackPaperPrice { PaperId = id, Date = DateTime.Today, OldPrice = oldPrice, NewPrice = p.PricePerKg, ChangedBy = User.GetFullName() });
                p.PriceDate = DateTime.Today;
            }
        }
        if (entity is PackFlute f)
        {
            if (f.MediumLayers is < 1 or > 3) return "Số lớp giấy sóng 1–3.";
            if (f.TakeUp is < 1 or > 2.5m) return "Hệ số cuốn sóng 1–2,5.";
            if (await Db.PackFlutes.AnyAsync(x => x.Code == f.Code && x.Id != id)) return "Mã sóng đã tồn tại.";
        }
        return null;
    }

    protected override async Task<string?> UsedAsync(string key, int id) => key switch
    {
        "papers" when await Db.PackQuotes.AnyAsync(q => q.LinerPaperId == id || q.MediumPaperId == id) => "Giấy đã dùng trong báo giá, hãy ngừng sử dụng thay vì xóa.",
        "flutes" when await Db.PackQuotes.AnyAsync(q => q.FluteId == id) => "Kiểu sóng đã dùng trong báo giá, hãy ngừng sử dụng thay vì xóa.",
        _ => null
    };
}

/// <summary>Báo giá bao bì theo quy cách (kích thước, giấy, sóng, in, gia công) và chuyển thành sản phẩm, định mức, đơn bán</summary>
[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Sales + "," + AppRoles.Production)]
public class PackQuotesController : ErpControllerBase
{
    private readonly PackagingService _svc; private readonly SettingsService _set; private readonly PackagingPriceWatch _watch;
    public PackQuotesController(ErpDbContext db, PackagingService svc, SettingsService set, PackagingPriceWatch watch) : base(db) { _svc = svc; _set = set; _watch = watch; }
    private bool CanEdit => User.InAny(AppRoles.SalesTeam + "," + AppRoles.Accountant);

    public async Task<IActionResult> Index(PackQuoteStatus? status, string? q)
    {
        var query = Db.PackQuotes.Include(x => x.Customer).AsQueryable();
        if (status != null) query = query.Where(x => x.Status == status);
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.Number.Contains(q) || x.ProductName.Contains(q) || x.Customer!.Name.Contains(q));
        ViewBag.Status = status; ViewBag.Q = q; ViewBag.CanEdit = CanEdit;
        return View(await query.OrderByDescending(x => x.Date).ThenByDescending(x => x.Id).Take(300).ToListAsync());
    }

    private async Task FillLookupsAsync()
    {
        ViewBag.Customers = await Db.Partners.Where(p => p.IsCustomer).OrderBy(p => p.Name).Select(p => new { p.Id, p.Code, p.Name }).ToListAsync();
        ViewBag.Flutes = await Db.PackFlutes.Where(f => f.IsActive).OrderBy(f => f.Code).ToListAsync();
        ViewBag.Papers = await Db.PackPapers.Where(p => p.IsActive).OrderBy(p => p.Code).ToListAsync();
        ViewBag.Tools = await Db.PackTools.Where(t => t.Status != PackToolStatus.Retired).OrderBy(t => t.Code).ToListAsync();
        ViewBag.CanEdit = CanEdit;
    }

    public async Task<IActionResult> Edit(int id = 0, int? copyFrom = null)
    {
        PackQuote? q;
        if (id > 0) q = await Db.PackQuotes.Include(x => x.Customer).FirstOrDefaultAsync(x => x.Id == id); else q = null;
        if (id > 0 && q == null) return NotFound();
        if (q == null)
        {
            if (!CanEdit) return Denied();
            q = new PackQuote { Date = DateTime.Today, UseStageWaste = true, WastePct = await _set.DecAsync(PackagingService.WasteKey, 5), MarginPct = await _set.DecAsync(PackagingService.MarginKey, 15) };
            if (copyFrom != null && await Db.PackQuotes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == copyFrom) is { } src)
            { src.Id = 0; src.Number = ""; src.Date = DateTime.Today; src.ValidUntil = DateTime.Today.AddDays(15); src.Status = PackQuoteStatus.Draft; src.ItemId = null; src.SalesOrderId = null; q = src; }
        }
        await FillLookupsAsync();
        ViewBag.Rates = await _svc.RatesAsync();
        if (q.Id > 0 && q.FluteId != null)
        {
            var tmp = (PackQuote)Db.Entry(q).CurrentValues.ToObject(); var fl = await Db.PackFlutes.FindAsync(q.FluteId);
            try { var c = await _svc.ComputeAsync(tmp); ViewBag.Req = PackagingService.Requirement(tmp, c, fl!); } catch (BusinessException) { }
        }
        return View(q);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(PackQuote m)
    {
        if (!CanEdit) return Denied();
        try
        {
            var q = m.Id == 0 ? new PackQuote { Number = await _svc.NextNumberAsync(m.Date), CreatedById = Me } : await Db.PackQuotes.FindAsync(m.Id) ?? throw new BusinessException("Không tìm thấy báo giá.");
            if (q.Status is PackQuoteStatus.Converted) throw new BusinessException("Báo giá đã chuyển đơn bán, không sửa được. Hãy sao chép thành báo giá mới.");
            if (!ModelState.IsValid) throw new BusinessException(string.Join("; ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).Where(e => !string.IsNullOrEmpty(e))));
            q.Date = m.Date; q.ValidUntil = m.ValidUntil; q.CustomerId = m.CustomerId; q.ProductName = m.ProductName.Trim(); q.LengthMm = m.LengthMm; q.WidthMm = m.WidthMm; q.HeightMm = m.HeightMm;
            q.FluteId = m.FluteId; q.LinerPaperId = m.LinerPaperId; q.MediumPaperId = m.MediumPaperId; q.Colors = m.Colors; q.DieCut = m.DieCut; q.Glued = m.Glued;
            q.Quantity = m.Quantity; q.UseStageWaste = m.UseStageWaste; q.WastePct = m.WastePct; q.MarginPct = m.MarginPct; q.ToolingCost = m.ToolingCost; q.ToolId = m.ToolId; q.Note = m.Note;
            await _svc.ComputeAsync(q);
            if (q.Id == 0) Db.PackQuotes.Add(q);
            await Db.SaveChangesAsync();
            Success($"Đã lưu báo giá {q.Number}: giá chào {q.UnitPrice.ToMoney()} đ/thùng.");
            return RedirectToAction(nameof(Edit), new { id = q.Id });
        }
        catch (BusinessException ex) { Error(ex.Message); await FillLookupsAsync(); ViewBag.Rates = await _svc.RatesAsync(); return View(nameof(Edit), m); }
    }

    /// <summary>Tính thử (không lưu) để hiện kết quả ngay khi nhập</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Calc(PackQuote m)
    {
        try
        {
            var c = await _svc.ComputeAsync(m);
            var fl = await Db.PackFlutes.FindAsync(m.FluteId)!; var rq = PackagingService.Requirement(m, c, fl!);
            return Json(new { ok = true, waste = c.WastePctUsed, reqSheets = rq.Sheets, reqLinerKg = rq.LinerKg, reqMediumKg = rq.MediumKg, reqLinerM = rq.LinerMeters, reqMediumM = rq.MediumMeters, rollW = rq.RollWidthMm, sheetL = c.SheetLengthMm, sheetW = c.SheetWidthMm, area = c.AreaM2, kg = c.WeightKg, material = c.MaterialCost, ink = c.InkCost, conv = c.ConversionCost, tooling = c.ToolingPerUnit, cost = c.UnitCost, price = c.UnitPrice, total = Math.Round(c.UnitPrice * m.Quantity, 0) });
        }
        catch (BusinessException ex) { return Json(new { ok = false, error = ex.Message }); }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SetStatus(int id, PackQuoteStatus status)
    {
        if (!CanEdit) return Denied();
        var q = await Db.PackQuotes.FindAsync(id); if (q == null) return NotFound();
        if (q.Status == PackQuoteStatus.Converted) { Error("Báo giá đã chuyển đơn bán."); return RedirectToAction(nameof(Edit), new { id }); }
        if (status == PackQuoteStatus.Converted) { Error("Dùng nút Tạo đơn bán để chuyển."); return RedirectToAction(nameof(Edit), new { id }); }
        q.Status = status; await Db.SaveChangesAsync();
        return RedirectToAction(nameof(Edit), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken, NoTransaction]
    public async Task<IActionResult> Convert(int id)
    {
        if (!CanEdit) return Denied();
        var q = await Db.PackQuotes.FindAsync(id); if (q == null) return NotFound();
        await using var tx = await Db.Database.BeginTransactionAsync();
        try
        {
            var (so, warnings) = await _svc.ConvertAsync(q);
            await tx.CommitAsync();
            Success($"Đã tạo đơn bán nháp {so.Number}." + (warnings.Any() ? " Lưu ý: " + string.Join(" ", warnings) : ""));
            return RedirectToAction("Edit", "SalesOrders", new { id = so.Id });
        }
        catch (BusinessException ex) { await tx.RollbackAsync(); Error(ex.Message); return RedirectToAction(nameof(Edit), new { id }); }
    }

    // ------------------------------------------------------------------ Biến động giá giấy
    public async Task<IActionResult> PriceWatch(decimal threshold = 3)
    {
        ViewBag.Threshold = threshold; ViewBag.CanEdit = CanEdit;
        ViewBag.Changes = await _watch.RecentChangesAsync();
        return View(await _watch.DriftAsync());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Reprice(int id, decimal threshold = 3)
    {
        if (!CanEdit) return Denied();
        try { var q = await _watch.RepriceAsync(id); Success($"Đã tính lại {q.Number}: giá chào mới {q.UnitPrice.ToMoney()} đ/thùng."); }
        catch (BusinessException ex) { Error(ex.Message); }
        return RedirectToAction(nameof(PriceWatch), new { threshold });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RepriceAll(decimal threshold = 3)
    {
        if (!CanEdit) return Denied();
        var n = 0;
        foreach (var d in await _watch.DriftAsync()) if (Math.Abs(d.CostChangePct) >= threshold) { try { await _watch.RepriceAsync(d.Quote.Id); n++; } catch (BusinessException) { } }
        Success($"Đã tính lại {n} báo giá lệch từ {threshold:0.##}% trở lên.");
        return RedirectToAction(nameof(PriceWatch), new { threshold });
    }

    // ------------------------------------------------------------------ Cấu hình đơn giá gia công
    [Authorize(Roles = AppRoles.Admin + "," + AppRoles.Director + "," + AppRoles.Accountant + "," + AppRoles.Production)]
    public async Task<IActionResult> Config()
    {
        ViewBag.Rates = await _svc.RatesAsync(); ViewBag.Waste = await _set.DecAsync(PackagingService.WasteKey, 5); ViewBag.Margin = await _set.DecAsync(PackagingService.MarginKey, 15);
        ViewBag.CanSet = User.InAny(AppRoles.Admin + "," + AppRoles.Accountant);
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Admin + "," + AppRoles.Accountant)]
    public async Task<IActionResult> SaveConfig(decimal glueFlap, decimal trim, decimal ink, decimal conv, decimal dieCut, decimal glue, decimal waste, decimal margin, decimal wCorr, decimal wPrint, decimal wDie, decimal wGlue, decimal setup)
    {
        if (new[] { glueFlap, trim, ink, conv, dieCut, glue, waste, margin, wCorr, wPrint, wDie, wGlue, setup }.Any(v => v < 0) || new[] { waste, wCorr, wPrint, wDie, wGlue }.Any(v => v >= 100)) { Error("Giá trị không được âm; hao hụt tối đa 100%."); return RedirectToAction(nameof(Config)); }
        string S(decimal v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await _set.SetAsync(PackagingService.FlapKey, S(glueFlap)); await _set.SetAsync(PackagingService.TrimKey, S(trim)); await _set.SetAsync(PackagingService.InkKey, S(ink));
        await _set.SetAsync(PackagingService.ConvKey, S(conv)); await _set.SetAsync(PackagingService.DieKey, S(dieCut)); await _set.SetAsync(PackagingService.GlueKey, S(glue));
        await _set.SetAsync(PackagingService.CorrugateWasteKey, S(wCorr)); await _set.SetAsync(PackagingService.PrintWasteKey, S(wPrint)); await _set.SetAsync(PackagingService.DieWasteKey, S(wDie)); await _set.SetAsync(PackagingService.GlueWasteKey, S(wGlue)); await _set.SetAsync(PackagingService.SetupKey, S(setup));
        await _set.SetAsync(PackagingService.WasteKey, S(waste)); await _set.SetAsync(PackagingService.MarginKey, S(margin));
        Success("Đã lưu đơn giá gia công.");
        return RedirectToAction(nameof(Config));
    }
}
