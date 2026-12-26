using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Data;

/// <summary>
/// Dữ liệu mẫu cho các bảng nghiệp vụ chưa có seeder riêng (lấp chỗ trống để mọi màn hình đều có số liệu minh họa).
/// Mỗi phần chạy độc lập: bảng đã có dữ liệu thì bỏ qua; phần nào lỗi thì hoàn tác phần đó và ghi log, không chặn khởi động.
/// </summary>
public static class GapDemoSeeder
{
    public static async Task SeedAsync(IServiceProvider sp, ErpDbContext db, ILogger log)
    {
        if (!sp.GetRequiredService<IConfiguration>().GetValue("Database:SeedGapDemo", true)) return;   // tắt bằng Database:SeedGapDemo = false
        async Task Run(string name, Func<Task<bool>> skip, Func<Task> body)
        {
            if (await skip()) return;
            await using var tx = await db.Database.BeginTransactionAsync();
            try { await body(); await tx.CommitAsync(); log.LogInformation("Đã nạp dữ liệu mẫu: {Part}", name); }
            catch (Exception ex) { await tx.RollbackAsync(); db.ChangeTracker.Clear(); log.LogWarning(ex, "Không nạp được dữ liệu mẫu {Part} (đã hoàn tác)", name); }
        }

        // ------------------------------------------------------------ Bán hàng & mua hàng
        await Run("tổ chức bán hàng", () => db.SalesOrgs.AnyAsync(), () => SalesOrgAsync(db));
        await Run("chính sách giá", () => db.PricePolicies.AnyAsync(), () => PricePolicyAsync(db));
        await Run("lịch sử giá bán", () => db.PriceChangeLogs.AnyAsync(), () => PriceLogAsync(db));
        await Run("bảng giá mua", () => db.PurchasePriceLists.AnyAsync(), () => PurchasePriceAsync(db));
        await Run("chiến dịch marketing", () => db.Campaigns.AnyAsync(), () => CampaignAsync(db));
        await Run("phiếu hỗ trợ khách hàng", () => db.ServiceTickets.AnyAsync(), () => TicketAsync(db));
        await Run("hợp đồng tín dụng", () => db.CreditContracts.AnyAsync(), () => CreditAsync(db));

        // ------------------------------------------------------------ Nhân sự
        await Run("tuyển dụng", () => db.JobOpenings.AnyAsync(), () => RecruitAsync(db));
        await Run("đào tạo", () => db.TrainingCourses.AnyAsync(), () => TrainingAsync(db));
        await Run("đánh giá nhân sự", () => db.AppraisalCycles.AnyAsync(), () => AppraisalAsync(db));
        await Run("tạm ứng lương", () => db.SalaryAdvances.AnyAsync(), () => AdvanceAsync(db));
        await Run("cấp phát tài sản cho nhân viên", () => db.EmployeeAssetIssues.AnyAsync(), () => AssetIssueAsync(db));
        await Run("tổ đội sản xuất", () => db.WorkCrews.AnyAsync(), () => CrewAsync(db));

        // ------------------------------------------------------------ Sản xuất
        await Run("danh mục sản xuất", () => db.WorkCenterTypes.AnyAsync(), () => MfgSetupAsync(db));
        await Run("quy trình mẫu", () => db.RoutingTemplates.AnyAsync(), () => RoutingAsync(db));
        await Run("thông số hoạch định", () => db.PlanningParams.AnyAsync(), () => PlanningAsync(db));
        await Run("quy cách sản phẩm", () => db.ProductSpecs.AnyAsync(), () => SpecAsync(db));
        await Run("yêu cầu sản xuất", () => db.ProductionRequests.AnyAsync(), () => ProdRequestAsync(db));
        await Run("yêu cầu vật tư", () => db.MaterialRequests.AnyAsync(), () => MaterialRequestAsync(db));
        await Run("gọi hỗ trợ (andon)", () => db.AndonCalls.AnyAsync(), () => AndonAsync(db));
        await Run("bàn giao ca kho", () => db.ShiftHandovers.AnyAsync(), () => HandoverAsync(db));

        // ------------------------------------------------------------ Kho, chất lượng, tài sản
        await Run("yêu cầu kho", () => db.WarehouseRequests.AnyAsync(), () => WhRequestAsync(sp, db));
        await Run("khiếu nại chất lượng", () => db.QualityComplaints.AnyAsync(), () => ComplaintAsync(sp, db));
        await Run("kiểm kê tài sản", () => db.AssetCounts.AnyAsync(), () => AssetCountAsync(db));

        // ------------------------------------------------------------ Bao bì
        await Run("báo giá bao bì", () => db.PackQuotes.AnyAsync(), () => PackQuoteAsync(sp, db));
        await Run("mẫu bao bì", () => db.PackSamples.AnyAsync(), () => PackSampleAsync(db));
        await Run("khuôn bế, bản in", () => db.PackTools.AnyAsync(), () => PackToolAsync(db));
        await Run("biến động giá giấy", () => db.PackPaperPrices.AnyAsync(), () => PaperPriceAsync(db));

        // ------------------------------------------------------------ Logistics (lập qua nghiệp vụ để chứng từ kế toán đồng bộ)
        await Run("phí lưu kho", () => db.StorageBills.AnyAsync(), () => StorageBillAsync(sp, db));
        await Run("bảng kê cước nhà xe", () => db.CarrierBills.AnyAsync(), () => CarrierBillAsync(sp, db));
        await Run("đối soát COD", () => db.CodSettlements.AnyAsync(), () => CodAsync(sp, db));

        // ------------------------------------------------------------ Tài chính & công nợ
        await Run("quy tắc khớp sao kê", () => db.BankMatchRules.AnyAsync(), () => BankRuleAsync(db));
        await Run("dự báo dòng tiền", () => db.CashForecastItems.AnyAsync(), () => ForecastAsync(db));
        await Run("nhắc nợ khách hàng", () => db.DebtFollowUps.AnyAsync(), () => FollowUpAsync(db));
        await Run("điều chỉnh công nợ phải thu", () => db.ReceivableAdjustments.AnyAsync(), () => ReceivableAdjAsync(sp, db));
        // Chiết khấu thương mại: không nạp bút toán trích trước mẫu (ghi Nợ 521 không kèm hóa đơn điều chỉnh làm đối chiếu D6 báo lệch)
        await Run("hoàn trả tiền giữ lại bảo hành", () => db.RetentionReleases.AnyAsync(), () => RetentionAsync(sp, db));
        await Run("giá khung hợp đồng", () => db.ContractLines.AnyAsync(), () => ContractLineAsync(sp, db));
        // Thông báo phát hành hóa đơn (ký hiệu, dải số) là cấu hình theo hồ sơ thuế của doanh nghiệp: không nạp mẫu (series mẫu sẽ được gán cho mọi hóa đơn phát hành sau đó)

        // ------------------------------------------------------------ Báo cáo & quản trị
        await Run("báo cáo đã lưu", () => db.SavedReports.AnyAsync(), () => SavedReportAsync(db));
        await Run("ủy quyền duyệt", () => db.ApprovalDelegations.AnyAsync(), () => DelegationAsync(db));
    }

    private static async Task<int?> AccountAsync(ErpDbContext db, params string[] codes)
    {
        foreach (var c in codes)
        {
            var id = await db.Accounts.Where(a => a.Code == c && a.IsActive && a.IsPostable).Select(a => (int?)a.Id).FirstOrDefaultAsync();
            if (id != null) return id;
        }
        return null;
    }

    private static async Task BankRuleAsync(ErpDbContext db)
    {
        var fee = await AccountAsync(db, "6427", "6428", "642");
        var interest = await AccountAsync(db, "515");
        db.BankMatchRules.AddRange(
            new BankMatchRule { Name = "Phí dịch vụ ngân hàng", Keyword = "PHI DICH VU", Direction = BankRuleDirection.Out, Purpose = CashPurpose.Other, CounterAccountId = fee, Priority = 10 },
            new BankMatchRule { Name = "Lãi tiền gửi không kỳ hạn", Keyword = "TRA LAI", Direction = BankRuleDirection.In, Purpose = CashPurpose.Other, CounterAccountId = interest, Priority = 20 },
            new BankMatchRule { Name = "Khách hàng chuyển khoản thanh toán", Keyword = "THANH TOAN HD", Direction = BankRuleDirection.In, Purpose = CashPurpose.CustomerReceipt, Priority = 50 },
            new BankMatchRule { Name = "Chuyển tiền nội bộ giữa tài khoản", Keyword = "CHUYEN NOI BO", Direction = BankRuleDirection.Both, Purpose = CashPurpose.Internal, Priority = 30 });
        await db.SaveChangesAsync();
    }

    private static async Task ForecastAsync(ErpDbContext db)
    {
        var m = new DateTime(Today.Year, Today.Month, 1);
        db.CashForecastItems.AddRange(
            new CashForecastItem { Direction = ForecastDirection.Out, Category = "Chi phí cố định", Description = "Tiền thuê nhà xưởng", Date = m.AddMonths(1).AddDays(4), Amount = 85_000_000, RepeatMonths = 1 },
            new CashForecastItem { Direction = ForecastDirection.Out, Category = "Lương & bảo hiểm", Description = "Lương và bảo hiểm tháng tới", Date = m.AddMonths(1).AddDays(9), Amount = 420_000_000, RepeatMonths = 1 },
            new CashForecastItem { Direction = ForecastDirection.Out, Category = "Trả nợ vay", Description = "Trả gốc và lãi khoản vay vốn lưu động", Date = m.AddMonths(1).AddDays(24), Amount = 260_000_000, RepeatMonths = 3 },
            new CashForecastItem { Direction = ForecastDirection.In, Category = "Thu khác", Description = "Hoàn thuế GTGT dự kiến", Date = m.AddMonths(2).AddDays(14), Amount = 150_000_000 },
            new CashForecastItem { Direction = ForecastDirection.Out, Category = "Đầu tư", Description = "Đặt cọc máy CNC mới", Date = m.AddMonths(2).AddDays(1), Amount = 300_000_000 });
        await db.SaveChangesAsync();
    }

    private static async Task FollowUpAsync(ErpDbContext db)
    {
        var debtors = await db.Invoices.Where(i => i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.PaidAmount < i.Total && i.PartnerId != null)
            .Select(i => i.PartnerId!.Value).Distinct().Take(3).ToListAsync();
        if (debtors.Count == 0) debtors = await db.Partners.Where(p => p.IsCustomer).OrderBy(p => p.Id).Select(p => p.Id).Take(2).ToListAsync();
        var by = await db.Users.Where(u => u.Role == AppRoles.Accountant).FirstOrDefaultAsync();
        var n = 0;
        foreach (var pid in debtors)
        {
            db.DebtFollowUps.Add(new DebtFollowUp { PartnerId = pid, Date = Today.AddDays(-14 + n), Channel = FollowUpChannel.Phone, Result = FollowUpResult.NoAnswer, Note = "Gọi kế toán khách hàng không nghe máy", CreatedById = by?.Id, CreatedByName = by?.FullName });
            db.DebtFollowUps.Add(new DebtFollowUp
            {
                PartnerId = pid, Date = Today.AddDays(-7 + n), Channel = n == 1 ? FollowUpChannel.Visit : FollowUpChannel.Email, Result = FollowUpResult.Promised,
                Note = "Khách hẹn thanh toán sau khi nhận tiền từ chủ đầu tư", PromiseDate = Today.AddDays(n == 0 ? -1 : 5), PromiseAmount = 50_000_000 + 25_000_000 * n,
                PromiseStatus = n == 0 ? PromiseStatus.Broken : PromiseStatus.Open, JudgedAt = n == 0 ? Today : null, CreatedById = by?.Id, CreatedByName = by?.FullName,
            });
            n++;
        }
        await db.SaveChangesAsync();
    }

    private static async Task ReceivableAdjAsync(IServiceProvider sp, ErpDbContext db)
    {
        var svc = sp.GetRequiredService<ReceivableService>();
        var inv = await db.Invoices.Where(i => i.Direction == InvoiceDirection.Sales && i.Status == InvoiceStatus.Issued && i.PaidAmount < i.Total && i.PartnerId != null).OrderBy(i => i.Date).FirstOrDefaultAsync();
        var counter = await AccountAsync(db, "811", "635");
        if (inv == null || counter == null) return;
        await svc.AdjustAsync(new AdjustmentForm { PartnerId = inv.PartnerId, Kind = AdjustmentKind.Decrease, Date = Today, Amount = Math.Min(500_000, inv.Total - inv.PaidAmount), CounterAccountId = counter, InvoiceId = inv.Id, Reason = "Khách hàng chuyển thiếu do làm tròn và phí chuyển khoản, công ty chấp nhận xóa nợ lẻ" });
    }


    private static async Task RetentionAsync(IServiceProvider sp, ErpDbContext db)
    {
        var svc = sp.GetRequiredService<ConstructionService>();
        foreach (var id in await db.ServiceProjects.OrderBy(p => p.Id).Select(p => p.Id).ToListAsync())
        {
            var held = await svc.RetentionHeldAsync(id);
            if (held <= 0) continue;
            await svc.ReleaseRetentionAsync(id, Today, Math.Round(held / 2 / 1000) * 1000, "Hoàn trả 50% tiền giữ lại sau khi hết 6 tháng bảo hành phần thô");
            return;
        }
    }

    private static async Task ContractLineAsync(IServiceProvider sp, ErpDbContext db)
    {
        // Bỏ qua hợp đồng bán đầu tiên (hợp đồng mặc định dùng cho điều khoản giá khung khi lập đơn)
        var contracts = await db.Contracts.Where(c => c.Status == ContractStatus.Active && c.Type == ContractType.Sale).OrderBy(c => c.Id).Skip(1).Take(2).ToListAsync();
        var fg = await GoodsAsync(db, ItemType.FinishedGood, 3);
        if (contracts.Count == 0 || fg.Count == 0) return;
        var quote = await db.PackQuotes.Where(q => q.UnitPrice > 0).OrderBy(q => q.Id).FirstOrDefaultAsync();
        var lines = new List<ContractLine>();
        foreach (var c in contracts)
            foreach (var it in fg.Take(2))
                lines.Add(new ContractLine { ContractId = c.Id, ItemId = it.Id, UnitPrice = it.SalePrice > 0 ? Math.Round(it.SalePrice * 0.95m / 1000) * 1000 : 1_000_000, MaxQty = 500, Note = "Giá khung theo hợp đồng nguyên tắc" });
        if (quote?.ItemId != null)
            lines.Add(new ContractLine { ContractId = contracts[0].Id, ItemId = quote.ItemId.Value, UnitPrice = quote.UnitPrice, MaxQty = 20_000, PackQuoteId = quote.Id, BasisPrice = quote.UnitPrice, Note = "Giá trượt theo giá giấy" });
        db.ContractLines.AddRange(lines); await db.SaveChangesAsync();
        // Lịch sử điều chỉnh giá: dùng nghiệp vụ trượt giá nếu giá giấy đã đổi, nếu không thì ghi một lần điều chỉnh đã thỏa thuận
        var esc = lines.FirstOrDefault(l => l.PackQuoteId != null);
        if (esc != null)
        {
            try { await sp.GetRequiredService<ContractEscalationService>().ApplyAsync(esc.Id); return; }
            catch (BusinessException) { db.ChangeTracker.Clear(); }
        }
        var l0 = lines[0];
        db.ContractPriceChanges.Add(new ContractPriceChange { ContractLineId = l0.Id, Date = Today.AddDays(-15), OldPrice = Math.Round(l0.UnitPrice / 1.03m / 1000) * 1000, NewPrice = l0.UnitPrice, Reason = "Điều chỉnh giá theo phụ lục hợp đồng (nguyên vật liệu tăng 3%)", ChangedBy = "Ban Giám đốc" });
        await db.SaveChangesAsync();
    }

    private static async Task SavedReportAsync(ErpDbContext db)
    {
        var owner = await db.Users.Where(u => u.Role == AppRoles.Admin).Select(u => (int?)u.Id).FirstOrDefaultAsync();
        if (owner == null) return;
        var picks = ERP.Web.Services.Reporting.ReportTemplates.All.GroupBy(t => t.Group).Select(g => g.First()).Take(6).ToList();
        var saved = new List<SavedReport>();
        foreach (var t in picks)
            saved.Add(new SavedReport { Name = t.Title, Description = t.Description, DatasetKey = t.Def.Dataset, DefinitionJson = t.Def.ToJson(), OwnerId = owner.Value, IsShared = true });
        db.SavedReports.AddRange(saved); await db.SaveChangesAsync();
        var email = await db.Users.Where(u => u.Role == AppRoles.Director).Select(u => u.Email).FirstOrDefaultAsync() ?? "giamdoc@noithatdemo.vn";
        var s1 = new ReportSchedule { SavedReportId = saved[0].Id, Frequency = ScheduleFrequency.Weekly, Hour = 7, Recipients = email, Format = "xlsx", OwnerId = owner.Value };
        var s2 = new ReportSchedule { SavedReportId = saved[^1].Id, Frequency = ScheduleFrequency.Monthly, Hour = 8, Recipients = email, Format = "pdf", OwnerId = owner.Value, IsActive = false };
        s1.NextRunAt = s1.NextAfter(DateTime.Now); s2.NextRunAt = s2.NextAfter(DateTime.Now);
        db.ReportSchedules.AddRange(s1, s2); await db.SaveChangesAsync();
    }

    private static async Task DelegationAsync(ErpDbContext db)
    {
        var from = await db.Users.Where(u => u.Role == AppRoles.Director).Select(u => (int?)u.Id).FirstOrDefaultAsync();
        var to = await db.Users.Where(u => u.Role == AppRoles.Accountant).Select(u => (int?)u.Id).FirstOrDefaultAsync();
        if (from == null || to == null) return;
        db.ApprovalDelegations.AddRange(
            new ApprovalDelegation { FromUserId = from.Value, ToUserId = to.Value, FromDate = Today.AddDays(-40), ToDate = Today.AddDays(-35), Note = "Giám đốc đi công tác nước ngoài", IsActive = false },
            new ApprovalDelegation { FromUserId = from.Value, ToUserId = to.Value, FromDate = Today.AddDays(10), ToDate = Today.AddDays(17), Note = "Ủy quyền duyệt chứng từ trong thời gian nghỉ phép" });
        await db.SaveChangesAsync();
    }

    private static async Task WhRequestAsync(IServiceProvider sp, ErpDbContext db)
    {
        var svc = sp.GetRequiredService<StockCenterService>();
        var whs = await db.Warehouses.OrderBy(w => w.Id).Take(2).ToListAsync();
        var items = await db.Items.Where(i => i.IsActive && i.Type != ItemType.Service).OrderBy(i => i.Id).Take(4).ToListAsync();
        if (whs.Count == 0 || items.Count == 0) return;
        var by = await db.Users.Where(u => u.Role == AppRoles.Warehouse).Select(u => u.FullName).FirstOrDefaultAsync() ?? "Thủ kho";
        var lines = items.Take(2).Select(i => new StockCenterService.RequestLineInput(i.Id, 10, null, null)).ToList();
        await svc.CreateRequestAsync(new WarehouseRequest { Type = WhRequestType.Receipt, Date = Today.AddDays(-1), RequiredDate = Today.AddDays(1), WarehouseId = whs[0].Id, Reason = "Nhận hàng nhà cung cấp giao bổ sung", RequestedBy = by }, lines);
        await svc.CreateRequestAsync(new WarehouseRequest { Type = WhRequestType.Issue, Date = Today, RequiredDate = Today.AddDays(2), WarehouseId = whs[0].Id, Reason = "Xuất hàng mẫu cho showroom", RequestedBy = by }, items.Skip(2).Select(i => new StockCenterService.RequestLineInput(i.Id, 2, null, "Hàng trưng bày")).ToList());
        if (whs.Count > 1)
            await svc.CreateRequestAsync(new WarehouseRequest { Type = WhRequestType.Transfer, Date = Today, RequiredDate = Today.AddDays(3), WarehouseId = whs[0].Id, ToWarehouseId = whs[1].Id, Reason = "Cân đối tồn giữa hai kho", RequestedBy = by }, lines);
        await svc.CreateRequestAsync(new WarehouseRequest { Type = WhRequestType.Stocktake, Date = Today, RequiredDate = Today.AddDays(5), WarehouseId = whs[^1].Id, Reason = "Kiểm kê định kỳ cuối tháng", RequestedBy = by }, Array.Empty<StockCenterService.RequestLineInput>());
    }

    private static async Task ComplaintAsync(IServiceProvider sp, ErpDbContext db)
    {
        var svc = sp.GetRequiredService<ComplaintService>();
        var customers = await db.Partners.Where(p => p.IsCustomer && p.IsActive).OrderBy(p => p.Id).Take(3).ToListAsync();
        var fg = await GoodsAsync(db, ItemType.FinishedGood, 2);
        if (customers.Count == 0 || fg.Count == 0) return;
        var po = await db.ProductionOrders.Where(o => o.ItemId == fg[0].Id).OrderByDescending(o => o.Id).Select(o => (int?)o.Id).FirstOrDefaultAsync();
        var rows = new (int C, int I, decimal Del, decimal Def, DefectType T, ComplaintStatus S, ComplaintCause Cause, ComplaintResolution R, string Desc, string? Root, string? Fix)[]
        {
            (0, 0, 50, 4, DefectType.Surface, ComplaintStatus.Resolved, ComplaintCause.Process, ComplaintResolution.Replace, "Mặt bàn có vết sần sau khi lắp", "Nhiệt độ buồng sơn thấp hơn chuẩn", "Bổ sung kiểm tra nhiệt độ đầu ca"),
            (1, 1, 20, 2, DefectType.Dimension, ComplaintStatus.Investigating, ComplaintCause.Unknown, ComplaintResolution.Pending, "Chân ghế lệch, ghế bị cập kênh", null, null),
            (2, 0, 30, 1, DefectType.Shortage, ComplaintStatus.New, ComplaintCause.Unknown, ComplaintResolution.Pending, "Thiếu túi phụ kiện ốc vít trong thùng", null, null),
        };
        foreach (var r in rows)
        {
            var d = Today.AddDays(-10 + 4 * Array.IndexOf(rows, r));
            var c = new QualityComplaint
            {
                Number = await svc.NextNumberAsync(d), Date = d, CustomerId = customers[r.C % customers.Count].Id, ItemId = fg[r.I % fg.Count].Id, LotNo = $"LO{d:yyMMdd}",
                DeliveredQty = r.Del, DefectQty = r.Def, DefectType = r.T, Description = r.Desc, Status = r.S, Cause = r.Cause, Resolution = r.R, RootCause = r.Root, CorrectiveAction = r.Fix,
                ProductionOrderId = r.I == 0 ? po : null, TracedAt = r.S == ComplaintStatus.New ? null : d.AddHours(10), ResolvedAt = r.S == ComplaintStatus.Resolved ? d.AddDays(3) : null,
            };
            db.QualityComplaints.Add(c); await db.SaveChangesAsync();
            if (r.S != ComplaintStatus.New)
                db.QualityComplaintLots.Add(new QualityComplaintLot { ComplaintId = c.Id, ItemCode = fg[r.I % fg.Count].Code, ItemName = fg[r.I % fg.Count].Name, LotNo = c.LotNo!, Supplier = r.I == 0 ? null : "Nhà cung cấp linh kiện" });
            await db.SaveChangesAsync();
        }
    }

    private static async Task AssetCountAsync(ErpDbContext db)
    {
        var assets = await db.FixedAssets.OrderBy(a => a.Id).ToListAsync();
        if (assets.Count == 0) return;
        var by = await db.Users.Where(u => u.Role == AppRoles.Accountant).Select(u => u.FullName).FirstOrDefaultAsync() ?? "Phòng Kế toán";
        var done = new AssetCount { Number = $"KKTS{Today.AddMonths(-1):yyMM}-01", Date = new DateTime(Today.Year, Today.Month, 1).AddDays(-1), Title = "Kiểm kê tài sản cuối tháng trước", Status = AssetCountStatus.Completed, CreatedBy = by };
        var open = new AssetCount { Number = $"KKTS{Today:yyMM}-01", Date = Today, Title = "Kiểm kê tài sản khối văn phòng", Department = "Văn phòng", CreatedBy = by };
        db.AssetCounts.AddRange(done, open); await db.SaveChangesAsync();
        var i = 0;
        foreach (var a in assets)
        {
            var dept = a.Department;
            db.AssetCountLines.Add(new AssetCountLine { AssetCountId = done.Id, FixedAssetId = a.Id, BookDepartment = dept, BookCost = a.OriginalCost, BookNetValue = a.OriginalCost, Result = i == 1 ? AssetCountResult.Damaged : AssetCountResult.Found, Note = i == 1 ? "Trầy vỏ, vẫn hoạt động" : null });
            db.AssetCountLines.Add(new AssetCountLine { AssetCountId = open.Id, FixedAssetId = a.Id, BookDepartment = dept, BookCost = a.OriginalCost, BookNetValue = a.OriginalCost, Result = i == 2 ? AssetCountResult.Relocated : AssetCountResult.Found, ActualDepartment = i == 2 ? "Xưởng sản xuất" : null });
            i++;
        }
        await db.SaveChangesAsync();
    }

    private static async Task PackQuoteAsync(IServiceProvider sp, ErpDbContext db)
    {
        var svc = sp.GetRequiredService<PackagingService>();
        var flute = await db.PackFlutes.OrderBy(f => f.Id).FirstOrDefaultAsync();
        var papers = await db.PackPapers.OrderBy(p => p.Id).ToListAsync();
        var customers = await db.Partners.Where(p => p.IsCustomer && p.IsActive).OrderBy(p => p.Id).Take(3).ToListAsync();
        var liner = papers.FirstOrDefault(p => p.Role == PaperRole.Liner); var medium = papers.FirstOrDefault(p => p.Role == PaperRole.Medium);
        if (flute == null || liner == null || medium == null || customers.Count == 0) return;
        var rows = new (string Name, decimal L, decimal W, decimal H, int Colors, bool Die, decimal Qty, PackQuoteStatus St)[]
        {
            ("Thùng carton đựng ghế văn phòng", 650, 600, 450, 1, false, 2000, PackQuoteStatus.Won),
            ("Hộp in 4 màu phụ kiện", 220, 160, 80, 4, true, 5000, PackQuoteStatus.Sent),
            ("Thùng 5 lớp xuất khẩu", 800, 600, 500, 2, false, 1200, PackQuoteStatus.Draft),
            ("Hộp bế cài khóa đáy", 300, 200, 120, 2, true, 3000, PackQuoteStatus.Lost),
        };
        var n = 1;
        foreach (var r in rows)
        {
            var d = Today.AddDays(-48 + 3 * n);   // trước 30 ngày: thống kê 30 ngày gần nhất chỉ tính phát sinh mới
            var q = new PackQuote
            {
                Number = $"BGBB{d:yyMM}-{n:000}", Date = d, ValidUntil = d.AddDays(15), CustomerId = customers[(n - 1) % customers.Count].Id, ProductName = r.Name,
                LengthMm = r.L, WidthMm = r.W, HeightMm = r.H, FluteId = flute.Id, LinerPaperId = liner.Id, MediumPaperId = medium.Id,
                Colors = r.Colors, DieCut = r.Die, Quantity = r.Qty, ToolingCost = r.Die ? 3_500_000 : r.Colors > 0 ? 1_200_000 : 0, Status = r.St,
                Note = r.St == PackQuoteStatus.Lost ? "Khách chọn nhà cung cấp khác giá thấp hơn" : null,
            };
            await svc.ComputeAsync(q);
            db.PackQuotes.Add(q); await db.SaveChangesAsync();
            n++;
        }
    }

    private static async Task PackSampleAsync(ErpDbContext db)
    {
        var quotes = await db.PackQuotes.OrderBy(q => q.Id).Take(3).ToListAsync();
        if (quotes.Count == 0) return;
        var rows = new (SampleStatus St, int Rev, decimal Cost, string? Feedback)[]
        {
            (SampleStatus.Approved, 2, 450_000, "Đạt yêu cầu sau khi tăng định lượng giấy mặt"),
            (SampleStatus.Sent, 1, 380_000, null),
            (SampleStatus.Requested, 1, 0, null),
        };
        var n = 1;
        foreach (var (q, r) in quotes.Zip(rows))
        {
            var d = q.Date.AddDays(1);
            db.PackSamples.Add(new PackSample
            {
                Number = $"MBB{d:yyMM}-{n++:000}", Date = d, DueDate = d.AddDays(5), CustomerId = q.CustomerId, QuoteId = q.Id, ProductName = q.ProductName, Qty = 5, Revision = r.Rev,
                Status = r.St, Cost = r.Cost, MadeDate = r.St >= SampleStatus.Made ? d.AddDays(2) : null, SentDate = r.St >= SampleStatus.Sent ? d.AddDays(3) : null,
                DecisionDate = r.St == SampleStatus.Approved ? d.AddDays(5) : null, ApprovedBy = r.St == SampleStatus.Approved ? "Khách hàng" : null, Feedback = r.Feedback,
                SpecNote = $"{q.LengthMm:0}×{q.WidthMm:0}×{q.HeightMm:0} mm, {q.Colors} màu",
            });
        }
        await db.SaveChangesAsync();
    }

    private static async Task PackToolAsync(ErpDbContext db)
    {
        var quotes = await db.PackQuotes.Where(q => q.DieCut || q.Colors > 0).OrderBy(q => q.Id).Take(3).ToListAsync();
        var po = await db.ProductionOrders.OrderByDescending(o => o.Id).FirstOrDefaultAsync();
        var by = await db.Users.Where(u => u.Role == AppRoles.Production).Select(u => u.FullName).FirstOrDefaultAsync() ?? "Xưởng";
        var tools = new List<PackTool>();
        var n = 1;
        foreach (var q in quotes)
        {
            tools.Add(new PackTool { Code = $"KB-{n:000}", Name = $"Khuôn bế {q.ProductName}", Kind = q.DieCut ? PackToolKind.DieCut : PackToolKind.Plate, CustomerId = q.CustomerId, QuoteId = q.Id, Cost = q.ToolingCost, ChargedToCustomer = q.DieCut ? q.ToolingCost : 0, LifeQty = q.DieCut ? 100_000 : 50_000, Location = $"Kệ khuôn A{n}", MadeDate = q.Date.AddDays(3) });
            n++;
        }
        tools.Add(new PackTool { Code = $"KB-{n:000}", Name = "Bản in logo cũ (ngưng dùng)", Kind = PackToolKind.Plate, Cost = 900_000, LifeQty = 30_000, UsedQty = 30_000, Status = PackToolStatus.Retired, Location = "Kho lưu trữ" });
        db.PackTools.AddRange(tools); await db.SaveChangesAsync();
        foreach (var t in tools.Where(t => t.Status == PackToolStatus.Active).Take(2))
        {
            foreach (var (days, qty) in new[] { (-9, 4_000m), (-2, 2_500m) })
                db.PackToolUses.Add(new PackToolUse { ToolId = t.Id, Date = Today.AddDays(days), Qty = qty, ProductionOrderId = po?.Id, OrderNumber = po?.Number, CreatedBy = by });
            t.UsedQty = 6_500; t.LastUsedAt = Today.AddDays(-2);
        }
        await db.SaveChangesAsync();
    }

    private static async Task PaperPriceAsync(ErpDbContext db)
    {
        var papers = await db.PackPapers.OrderBy(p => p.Id).ToListAsync();
        var by = await db.Users.Where(u => u.Role == AppRoles.Purchasing).Select(u => u.FullName).FirstOrDefaultAsync() ?? "Phòng Mua hàng";
        var k = 0;
        foreach (var p in papers)
        {
            var price = p.PricePerKg > 0 ? p.PricePerKg : 12_000m;
            var p1 = Math.Round(price * 0.94m / 10) * 10; var p2 = Math.Round(price * 0.97m / 10) * 10;
            db.PackPaperPrices.Add(new PackPaperPrice { PaperId = p.Id, Date = Today.AddDays(-90 + k), OldPrice = p1, NewPrice = p2, ChangedBy = by });
            db.PackPaperPrices.Add(new PackPaperPrice { PaperId = p.Id, Date = Today.AddDays(-30 + k), OldPrice = p2, NewPrice = price, ChangedBy = by });
            k += 3;
        }
        await db.SaveChangesAsync();
    }

    private static async Task StorageBillAsync(IServiceProvider sp, ErpDbContext db)
    {
        var svc = sp.GetRequiredService<LogisticsService>();
        var contract = await db.StorageContracts.OrderBy(c => c.Id).FirstOrDefaultAsync();
        if (contract == null) return;
        await svc.InvoiceStorageAsync(contract.Id, Today.AddDays(-1));
    }

    private static async Task CarrierBillAsync(IServiceProvider sp, ErpDbContext db)
    {
        var svc = sp.GetRequiredService<LogisticsPlusService>();
        var due = await svc.CarrierDueAsync(Today);
        if (due.Count == 0)
        {
            // Chưa có đơn giao qua nhà xe thuê ngoài: giao 2 đơn đã giao xong cho nhà xe có bảng cước
            var carrierId = await db.CarrierRates.Where(r => r.IsActive).Select(r => (int?)r.CarrierId).FirstOrDefaultAsync();
            var done = await db.TransportOrders.Where(o => o.Status == TransportStatus.Delivered && o.CarrierBillId == null).OrderBy(o => o.Id).Take(2).ToListAsync();
            if (carrierId == null || done.Count == 0) return;
            foreach (var o in done)
            {
                o.CarrierId = carrierId; o.PodAt ??= Today.AddDays(-1).AddHours(15);
                if (o.BuyCost <= 0) o.BuyCost = o.Freight > 0 ? Math.Round(o.Freight * 0.75m / 1000) * 1000 : 1_200_000;
            }
            await db.SaveChangesAsync();
            due = await svc.CarrierDueAsync(Today);
            if (due.Count == 0) return;
        }
        await svc.BillCarrierAsync(due[0].Carrier.Id, Today);
    }

    private static async Task CodAsync(IServiceProvider sp, ErpDbContext db)
    {
        var svc = sp.GetRequiredService<CodService>();
        // Chỉ đối soát vận đơn đã thu COD qua luồng giao hàng thật; không tự ghi nhận tiền thu hộ (sẽ lệch sổ tiền gửi – sổ cái)
        var ships = await svc.Pending().Where(s => s.CarrierPartnerId != null).OrderBy(s => s.Id).ToListAsync();
        if (ships.Count == 0) return;
        var first = ships.GroupBy(s => s.CarrierPartnerId).OrderByDescending(g => g.Count()).FirstOrDefault();
        var cash = await db.CashAccounts.OrderBy(c => c.Id).Select(c => (int?)c.Id).FirstOrDefaultAsync();
        if (first == null || cash == null) return;
        var picked = first.Take(Math.Max(1, first.Count() - 1)).ToList();   // để lại một vận đơn chưa đối soát cho màn hình chờ
        var p = CodService.Compute(picked);
        await svc.SettleAsync(first.Key!.Value, cash.Value, Today, picked.Select(s => s.Id).ToList(), p.ExpectedNet, $"BK-COD-{Today:yyMMdd}", "Đối soát theo bảng kê của đơn vị vận chuyển");
    }

    // ================================================================ Sản xuất
    private static Task<List<Item>> GoodsAsync(ErpDbContext db, ItemType type, int take) =>
        db.Items.Where(i => i.IsActive && i.Type == type).OrderBy(i => i.Id).Take(take).ToListAsync();

    private static async Task MfgSetupAsync(ErpDbContext db)
    {
        var tLine = new WorkCenterType { Code = "LOAI-CHUYEN", Name = "Chuyền lắp ráp", Kind = ResourceKind.Line };
        var tCnc = new WorkCenterType { Code = "LOAI-CNC", Name = "Máy gia công CNC", Kind = ResourceKind.Machine };
        var tPaint = new WorkCenterType { Code = "LOAI-SON", Name = "Buồng sơn", Kind = ResourceKind.Machine };
        db.WorkCenterTypes.AddRange(tLine, tCnc, tPaint); await db.SaveChangesAsync();
        db.OperationMasters.AddRange(
            new OperationMaster { Code = "CD-CAT", Name = "Cắt phôi gỗ", WorkCenterTypeId = tCnc.Id, SetupMinutes = 20, RunMinutesPerUnit = 4, Workers = 1 },
            new OperationMaster { Code = "CD-KHOAN", Name = "Khoan, phay rãnh", WorkCenterTypeId = tCnc.Id, SetupMinutes = 15, RunMinutesPerUnit = 3, Workers = 1 },
            new OperationMaster { Code = "CD-SON", Name = "Sơn phủ bề mặt", WorkCenterTypeId = tPaint.Id, SetupMinutes = 30, RunMinutesPerUnit = 6, Workers = 2 },
            new OperationMaster { Code = "CD-LAP", Name = "Lắp ráp hoàn thiện", WorkCenterTypeId = tLine.Id, SetupMinutes = 10, RunMinutesPerUnit = 8, Workers = 3 },
            new OperationMaster { Code = "CD-DONG", Name = "Kiểm tra và đóng gói", WorkCenterTypeId = tLine.Id, SetupMinutes = 5, RunMinutesPerUnit = 2, Workers = 2 });
        db.MfgOrderTypes.AddRange(
            new MfgOrderType { Code = "LSX-KHO", Name = "Sản xuất nhập kho", BaseType = ProductionType.MakeToStock },
            new MfgOrderType { Code = "LSX-DH", Name = "Sản xuất theo đơn hàng", BaseType = ProductionType.MakeToOrder, DefaultPriority = OrderPriority.High },
            new MfgOrderType { Code = "LSX-MAU", Name = "Sản xuất mẫu / thử nghiệm", BaseType = ProductionType.MakeToOrder, DefaultPriority = OrderPriority.Low, Description = "Không tự động trừ nguyên vật liệu" },
            new MfgOrderType { Code = "LSX-NHANH", Name = "Lắp ráp nhanh (tự trừ NVL)", BaseType = ProductionType.MakeToStock, AutoBackflush = true });
        await db.SaveChangesAsync();
    }

    private static async Task RoutingAsync(ErpDbContext db)
    {
        var ops = await db.OperationMasters.OrderBy(o => o.Id).ToListAsync();
        if (ops.Count == 0) return;
        var fg = await GoodsAsync(db, ItemType.FinishedGood, 2);
        var t1 = new RoutingTemplate { Code = "QT-BAN", Name = "Quy trình bàn gỗ công nghiệp", ItemId = fg.FirstOrDefault()?.Id, Description = "Cắt → khoan → sơn → lắp ráp → đóng gói" };
        var t2 = new RoutingTemplate { Code = "QT-LAP", Name = "Quy trình lắp ráp nhanh", Description = "Dùng cho sản phẩm mua linh kiện về lắp" };
        db.RoutingTemplates.AddRange(t1, t2); await db.SaveChangesAsync();
        var seq = 10;
        foreach (var o in ops) { db.RoutingTemplateLines.Add(new RoutingTemplateLine { RoutingTemplateId = t1.Id, Seq = seq, OperationMasterId = o.Id }); seq += 10; }
        foreach (var o in ops.TakeLast(2)) db.RoutingTemplateLines.Add(new RoutingTemplateLine { RoutingTemplateId = t2.Id, Seq = o == ops[^1] ? 20 : 10, OperationMasterId = o.Id, RunMinutesPerUnit = o.RunMinutesPerUnit * 0.8m });
        await db.SaveChangesAsync();
    }

    private static async Task PlanningAsync(ErpDbContext db)
    {
        var items = await db.Items.Where(i => i.IsActive && (i.Type == ItemType.FinishedGood || i.Type == ItemType.Material)).OrderBy(i => i.Id).Take(8).ToListAsync();
        var n = 0;
        foreach (var it in items)
        {
            db.PlanningParams.Add(new PlanningParam
            {
                ItemId = it.Id, LeadDays = it.Type == ItemType.Material ? 7 : 3, SafetyStock = it.Type == ItemType.Material ? 50 : 10,
                LotRule = (n % 3) switch { 0 => LotRule.LotForLot, 1 => LotRule.Fixed, _ => LotRule.MinLot },
                LotSize = n % 3 == 0 ? 0 : 100, Multiple = it.Type == ItemType.Material ? 10 : 1, ScrapPct = it.Type == ItemType.Material ? 2 : 0,
            });
            n++;
        }
        await db.SaveChangesAsync();
        // Lệnh dự kiến (kết quả hoạch định) để màn hình hoạch định có số liệu
        var fg = items.FirstOrDefault(i => i.Type == ItemType.FinishedGood);
        var mat = items.FirstOrDefault(i => i.Type == ItemType.Material);
        var k = 1;
        if (fg != null) db.PlannedOrders.Add(new PlannedOrder { Number = $"KH{Today:yyMM}-{k++:000}", Kind = PlannedOrderKind.Make, ItemId = fg.Id, Quantity = 40, StartDate = Today.AddDays(2), DueDate = Today.AddDays(5), Source = "Hoạch định nhu cầu (MRP)", CreatedBy = "Hệ thống" });
        if (mat != null)
        {
            db.PlannedOrders.Add(new PlannedOrder { Number = $"KH{Today:yyMM}-{k++:000}", Kind = PlannedOrderKind.Buy, ItemId = mat.Id, Quantity = 300, StartDate = Today, DueDate = Today.AddDays(7), Source = "Hoạch định nhu cầu (MRP)", CreatedBy = "Hệ thống" });
            db.PlannedOrders.Add(new PlannedOrder { Number = $"KH{Today:yyMM}-{k++:000}", Kind = PlannedOrderKind.Buy, ItemId = mat.Id, Quantity = 150, StartDate = Today.AddDays(-3), DueDate = Today.AddDays(4), Status = PlannedOrderStatus.Firmed, Source = "Tồn dưới mức an toàn", CreatedBy = "Hệ thống" });
        }
        await db.SaveChangesAsync();
    }

    private static async Task SpecAsync(ErpDbContext db)
    {
        foreach (var it in await GoodsAsync(db, ItemType.FinishedGood, 3))
        {
            var s = new ProductSpec { ItemId = it.Id, Version = "1.0", Description = $"Quy cách kỹ thuật {it.Name}" };
            db.ProductSpecs.Add(s); await db.SaveChangesAsync();
            db.ProductSpecLines.AddRange(
                new ProductSpecLine { ProductSpecId = s.Id, Name = "Chiều dài", Value = "1.200", Unit = "mm", Min = 1195, Max = 1205 },
                new ProductSpecLine { ProductSpecId = s.Id, Name = "Chiều rộng", Value = "600", Unit = "mm", Min = 597, Max = 603 },
                new ProductSpecLine { ProductSpecId = s.Id, Name = "Độ ẩm gỗ", Value = "8 – 12", Unit = "%", Min = 8, Max = 12 },
                new ProductSpecLine { ProductSpecId = s.Id, Name = "Màu sơn", Value = "Vân gỗ sồi tự nhiên" });
        }
        await db.SaveChangesAsync();
    }

    private static async Task ProdRequestAsync(ErpDbContext db)
    {
        var fg = await GoodsAsync(db, ItemType.FinishedGood, 3);
        if (fg.Count == 0) return;
        var so = await db.SalesOrders.OrderByDescending(s => s.Id).Select(s => (int?)s.Id).FirstOrDefaultAsync();
        var type = await db.MfgOrderTypes.Where(t => t.BaseType == ProductionType.MakeToOrder).Select(t => (int?)t.Id).FirstOrDefaultAsync();
        var by = await db.Users.Where(u => u.Role == AppRoles.Sales).Select(u => u.FullName).FirstOrDefaultAsync() ?? "Phòng Kinh doanh";
        var boss = await db.Users.Where(u => u.Role == AppRoles.Production).Select(u => u.FullName).FirstOrDefaultAsync() ?? "Quản đốc xưởng";
        var rows = new (int Item, decimal Qty, int Days, ProdRequestStatus St, OrderPriority Pri, string Reason)[]
        {
            (0, 30, 12, ProdRequestStatus.Pending, OrderPriority.High, "Đơn dự án văn phòng cần giao gấp"),
            (1, 50, 20, ProdRequestStatus.Approved, OrderPriority.Normal, "Bổ sung tồn kho trước mùa cao điểm"),
            (2, 15, 8, ProdRequestStatus.Rejected, OrderPriority.Low, "Đặt mẫu trưng bày showroom"),
        };
        var n = 1;
        foreach (var r in rows)
        {
            var it = fg[r.Item % fg.Count];
            db.ProductionRequests.Add(new ProductionRequest
            {
                Number = $"YCSX{Today:yyMM}-{n++:000}", Date = Today.AddDays(-n), ItemId = it.Id, Quantity = r.Qty, RequiredDate = Today.AddDays(r.Days),
                SalesOrderId = r.Pri == OrderPriority.High ? so : null, MfgOrderTypeId = type, Priority = r.Pri, Reason = r.Reason, Status = r.St, RequestedBy = by,
                DecidedBy = r.St == ProdRequestStatus.Pending ? null : boss, DecidedAt = r.St == ProdRequestStatus.Pending ? null : Today.AddDays(-1).AddHours(10),
                DecisionNote = r.St == ProdRequestStatus.Rejected ? "Dùng hàng mẫu sẵn có trong kho" : r.St == ProdRequestStatus.Approved ? "Xếp lịch sản xuất tuần tới" : null,
            });
        }
        await db.SaveChangesAsync();
    }

    private static async Task MaterialRequestAsync(ErpDbContext db)
    {
        var orders = await db.ProductionOrders.OrderByDescending(o => o.Id).Take(2).ToListAsync();
        var mats = await GoodsAsync(db, ItemType.Material, 3);
        if (orders.Count == 0 || mats.Count == 0) return;
        var by = await db.Users.Where(u => u.Role == AppRoles.Production).FirstOrDefaultAsync();
        var wh = await db.Users.Where(u => u.Role == AppRoles.Warehouse).FirstOrDefaultAsync();
        var n = 1;
        foreach (var (o, st) in orders.Zip(new[] { MaterialRequestStatus.Pending, MaterialRequestStatus.Issued }))
        {
            var r = new MaterialRequest
            {
                Number = $"YCVT{Today:yyMM}-{n++:000}", Kind = MaterialRequestKind.Issue, ProductionOrderId = o.Id, Status = st, Priority = st == MaterialRequestStatus.Pending ? OrderPriority.High : OrderPriority.Normal,
                NeededBy = Today.AddDays(1), RequestedAt = DateTime.Now.AddHours(-26 * n), RequestedById = by?.Id, RequestedByName = by?.FullName,
                ApprovedById = st == MaterialRequestStatus.Issued ? wh?.Id : null, ApprovedByName = st == MaterialRequestStatus.Issued ? wh?.FullName : null,
                ApprovedAt = st == MaterialRequestStatus.Issued ? DateTime.Now.AddHours(-24) : null, IssuedAt = st == MaterialRequestStatus.Issued ? DateTime.Now.AddHours(-23) : null,
            };
            db.MaterialRequests.Add(r); await db.SaveChangesAsync();
            foreach (var m in mats.Take(2))
                db.MaterialRequestLines.Add(new MaterialRequestLine { MaterialRequestId = r.Id, ItemId = m.Id, Qty = 20, IssuedQty = st == MaterialRequestStatus.Issued ? 20 : 0 });
            await db.SaveChangesAsync();
        }
    }

    private static async Task AndonAsync(ErpDbContext db)
    {
        var centers = await db.WorkCenters.Where(w => w.IsActive && (w.Kind == ResourceKind.Line || w.Kind == ResourceKind.Machine)).OrderBy(w => w.Id).Take(3).ToListAsync();
        if (centers.Count == 0) return;
        var now = DateTime.Now;
        db.AndonCalls.AddRange(
            new AndonCall { WorkCenterId = centers[0].Id, Kind = AndonKind.Maintenance, Message = "Máy kêu bất thường ở trục chính", RaisedAt = now.AddHours(-30), RaisedByName = "Tổ trưởng ca 1", AckedAt = now.AddHours(-29.8), AckedByName = "Bảo trì", ResolvedAt = now.AddHours(-28), ResolvedByName = "Bảo trì" },
            new AndonCall { WorkCenterId = centers[^1].Id, Kind = AndonKind.Material, Message = "Thiếu ốc vít lắp ráp", RaisedAt = now.AddHours(-5), RaisedByName = "Công nhân chuyền", AckedAt = now.AddHours(-4.9), AckedByName = "Thủ kho", ResolvedAt = now.AddHours(-4.5), ResolvedByName = "Thủ kho" },
            new AndonCall { WorkCenterId = centers[0].Id, Kind = AndonKind.Quality, Message = "Bề mặt sơn bị chảy, cần QC xác nhận", RaisedAt = now.AddMinutes(-25), RaisedByName = "Tổ trưởng ca 2", AckedAt = now.AddMinutes(-20), AckedByName = "QC" },
            new AndonCall { WorkCenterId = centers[Math.Min(1, centers.Count - 1)].Id, Kind = AndonKind.Supervisor, Message = "Cần quản đốc duyệt đổi thứ tự lệnh", RaisedAt = now.AddMinutes(-8), RaisedByName = "Điều độ" });
        await db.SaveChangesAsync();
    }

    private static async Task HandoverAsync(ErpDbContext db)
    {
        var wh = await db.Warehouses.OrderBy(w => w.Id).FirstOrDefaultAsync();
        if (wh == null) return;
        var items = await db.Items.Where(i => i.IsActive && i.Type != ItemType.Service).OrderBy(i => i.Id).Take(3).ToListAsync();
        var keeper = await db.Users.Where(u => u.Role == AppRoles.Warehouse).Select(u => u.FullName).FirstOrDefaultAsync() ?? "Thủ kho ca sáng";
        // Giờ bàn giao luôn ở quá khứ (tính từ lúc nạp dữ liệu), để lần bàn giao kế tiếp đếm đúng chứng từ phát sinh sau đó
        var t2 = DateTime.Now.AddHours(-3); var t1 = t2.AddHours(-8);
        var h1 = new ShiftHandover { Number = $"BGC{t1:yyMMdd}-1", WarehouseId = wh.Id, Date = t1.Date, Shift = "Ca chiều", FromUser = keeper, ToUser = "Thủ kho ca tối", PeriodStart = t1.AddHours(-8), HandedAt = t1, DocsPosted = 6, TasksDone = 9, TasksOpen = 1, RequestsOpen = 2, Note = "Còn 1 phiếu lấy hàng chờ xe", Status = HandoverStatus.Received, ReceivedAt = t1.AddMinutes(12), ReceiveNote = "Đã kiểm đếm đủ" };
        var h2 = new ShiftHandover { Number = $"BGC{t2:yyMMdd}-2", WarehouseId = wh.Id, Date = t2.Date, Shift = "Ca tối", FromUser = "Thủ kho ca tối", ToUser = keeper, PeriodStart = t1, HandedAt = t2, DocsPosted = 2, TasksDone = 3, TasksOpen = 2, RequestsOpen = 1 };
        db.ShiftHandovers.AddRange(h1, h2); await db.SaveChangesAsync();
        foreach (var h in new[] { h1, h2 })
            foreach (var it in items)
                db.ShiftHandoverLines.Add(new ShiftHandoverLine { ShiftHandoverId = h.Id, ItemId = it.Id, Quantity = 12, ReceivedQty = h.Status == HandoverStatus.Received ? 12 : null });
        await db.SaveChangesAsync();
    }

    // ================================================================ Nhân sự
    private static Task<List<Employee>> StaffAsync(ErpDbContext db, int take = 12) =>
        db.Employees.Where(e => e.IsActive).OrderBy(e => e.Id).Take(take).ToListAsync();

    private static async Task RecruitAsync(ErpDbContext db)
    {
        var j1 = new JobOpening { Code = "TD-01", Title = "Nhân viên kinh doanh dự án", Department = "Phòng Kinh doanh", Quantity = 2, SalaryFrom = 12_000_000, SalaryTo = 18_000_000, Deadline = Today.AddDays(20), Description = "Tư vấn giải pháp nội thất văn phòng cho doanh nghiệp; ưu tiên có kinh nghiệm B2B." };
        var j2 = new JobOpening { Code = "TD-02", Title = "Thợ vận hành máy CNC", Department = "Xưởng sản xuất", Quantity = 3, SalaryFrom = 10_000_000, SalaryTo = 14_000_000, Deadline = Today.AddDays(10) };
        var j3 = new JobOpening { Code = "TD-03", Title = "Kế toán kho", Department = "Phòng Kế toán", Quantity = 1, SalaryFrom = 11_000_000, SalaryTo = 13_000_000, Deadline = Today.AddDays(-5), Status = JobStatus.OnHold };
        db.JobOpenings.AddRange(j1, j2, j3); await db.SaveChangesAsync();
        db.Candidates.AddRange(
            new Candidate { JobOpeningId = j1.Id, FullName = "Phạm Quốc Huy", Phone = "0903 111 222", Email = "huy.pham@example.vn", Source = "Website tuyển dụng", Stage = CandidateStage.Interview, Score = 78, ExpectedSalary = 16_000_000 },
            new Candidate { JobOpeningId = j1.Id, FullName = "Trần Thị Bích", Phone = "0912 333 444", Source = "Giới thiệu nội bộ", Stage = CandidateStage.Offer, Score = 85, ExpectedSalary = 17_000_000, Note = "Đã gửi thư mời nhận việc" },
            new Candidate { JobOpeningId = j1.Id, FullName = "Lê Văn Đức", Source = "Mạng xã hội", Stage = CandidateStage.Rejected, Score = 52, ExpectedSalary = 20_000_000, Note = "Kỳ vọng lương vượt khung" },
            new Candidate { JobOpeningId = j2.Id, FullName = "Nguyễn Văn Sang", Phone = "0987 555 666", Source = "Trung tâm giới thiệu việc làm", Stage = CandidateStage.Screening, ExpectedSalary = 12_000_000 },
            new Candidate { JobOpeningId = j2.Id, FullName = "Võ Minh Trí", Source = "Website tuyển dụng", Stage = CandidateStage.Applied, ExpectedSalary = 11_500_000 });
        await db.SaveChangesAsync();
    }

    private static async Task TrainingAsync(ErpDbContext db)
    {
        var staff = await StaffAsync(db, 8);
        if (staff.Count == 0) return;
        var c1 = new TrainingCourse { Code = "DT-ATLD", Title = "An toàn lao động định kỳ", Provider = "Trung tâm huấn luyện ATVSLĐ", FromDate = Today.AddDays(-60), ToDate = Today.AddDays(-59), Hours = 16, Cost = 12_000_000, Mandatory = true, ValidMonths = 12 };
        var c2 = new TrainingCourse { Code = "DT-PCCC", Title = "Phòng cháy chữa cháy cơ sở", Provider = "Cảnh sát PCCC quận", FromDate = Today.AddDays(-30), ToDate = Today.AddDays(-30), Hours = 8, Cost = 5_000_000, Mandatory = true, ValidMonths = 24 };
        var c3 = new TrainingCourse { Code = "DT-KN", Title = "Kỹ năng bán hàng tư vấn", Provider = "Nội bộ – Phòng Kinh doanh", FromDate = Today.AddDays(14), ToDate = Today.AddDays(15), Hours = 12, Cost = 0 };
        db.TrainingCourses.AddRange(c1, c2, c3); await db.SaveChangesAsync();
        var i = 0;
        foreach (var e in staff)
        {
            db.TrainingAttendees.Add(new TrainingAttendee { TrainingCourseId = c1.Id, EmployeeId = e.Id, Status = i == 5 ? TrainingStatus.Failed : TrainingStatus.Completed, Score = i == 5 ? 45 : 70 + i * 3, CertificateNo = i == 5 ? null : $"ATLD-{Today.Year}-{i + 1:000}" });
            if (i % 2 == 0) db.TrainingAttendees.Add(new TrainingAttendee { TrainingCourseId = c2.Id, EmployeeId = e.Id, Status = TrainingStatus.Completed, Score = 80 });
            if (i < 3) db.TrainingAttendees.Add(new TrainingAttendee { TrainingCourseId = c3.Id, EmployeeId = e.Id });
            i++;
        }
        await db.SaveChangesAsync();
    }

    private static async Task AppraisalAsync(ErpDbContext db)
    {
        var staff = await StaffAsync(db, 6);
        if (staff.Count == 0) return;
        var reviewer = await db.Users.Where(u => u.Role == AppRoles.Hr).Select(u => u.FullName).FirstOrDefaultAsync() ?? "Phòng Nhân sự";
        var prev = new AppraisalCycle { Name = $"Đánh giá năm {Today.Year - 1}", FromDate = new DateTime(Today.Year - 1, 1, 1), ToDate = new DateTime(Today.Year - 1, 12, 31), IsClosed = true };
        var cur = new AppraisalCycle { Name = $"Đánh giá 6 tháng cuối năm {Today.Year}", FromDate = new DateTime(Today.Year, 7, 1), ToDate = new DateTime(Today.Year, 12, 31) };
        db.AppraisalCycles.AddRange(prev, cur); await db.SaveChangesAsync();
        foreach (var cycle in new[] { prev, cur })
        {
            var crit = new[]
            {
                new AppraisalCriterion { AppraisalCycleId = cycle.Id, Name = "Hoàn thành chỉ tiêu công việc", Target = "≥ 100% kế hoạch", Weight = 40 },
                new AppraisalCriterion { AppraisalCycleId = cycle.Id, Name = "Chất lượng công việc", Target = "Không lỗi nghiêm trọng", Weight = 30 },
                new AppraisalCriterion { AppraisalCycleId = cycle.Id, Name = "Tinh thần hợp tác", Weight = 15 },
                new AppraisalCriterion { AppraisalCycleId = cycle.Id, Name = "Chấp hành nội quy", Weight = 15 },
            };
            db.AppraisalCriteria.AddRange(crit); await db.SaveChangesAsync();
            var n = 0;
            foreach (var e in staff)
            {
                var a = new Appraisal
                {
                    AppraisalCycleId = cycle.Id, EmployeeId = e.Id, Reviewer = reviewer,
                    Status = cycle.IsClosed ? AppraisalStatus.Approved : n < 2 ? AppraisalStatus.Submitted : AppraisalStatus.Draft,
                    SelfReview = "Hoàn thành các nhiệm vụ được giao, chủ động phối hợp với các bộ phận.",
                    ManagerComment = cycle.IsClosed || n < 2 ? "Đạt yêu cầu, cần cải thiện thêm về báo cáo tiến độ." : null,
                };
                var k = 0;
                foreach (var c in crit) a.Scores.Add(new AppraisalScore { AppraisalCriterionId = c.Id, Score = Math.Clamp(65 + (n * 7 + k++ * 5) % 35, 0, 100) });
                TalentService.Recalc(a, crit);
                db.Appraisals.Add(a);
                n++;
            }
            await db.SaveChangesAsync();
        }
    }

    private static async Task AdvanceAsync(ErpDbContext db)
    {
        var staff = await StaffAsync(db, 4);
        var n = 1;
        foreach (var e in staff)
        {
            var d = Today.AddDays(-3 * n);
            db.SalaryAdvances.Add(new SalaryAdvance { Number = $"TU{d:yyMM}-{n:000}", EmployeeId = e.Id, Date = d, Amount = 2_000_000 + 1_000_000 * (n % 3), Year = Today.Year, Month = Today.Month, Note = n == 1 ? "Tạm ứng chi phí gia đình" : "Tạm ứng lương giữa tháng" });
            n++;
        }
        await db.SaveChangesAsync();
    }

    private static async Task AssetIssueAsync(ErpDbContext db)
    {
        var staff = await StaffAsync(db, 6);
        if (staff.Count == 0) return;
        var tool = await db.ToolItems.OrderBy(t => t.Id).FirstOrDefaultAsync();
        var asset = await db.FixedAssets.OrderBy(a => a.Id).FirstOrDefaultAsync();
        var i = 0;
        foreach (var e in staff)
        {
            db.EmployeeAssetIssues.Add(i switch
            {
                0 => new EmployeeAssetIssue { EmployeeId = e.Id, FixedAssetId = asset?.Id, Description = "Máy tính xách tay làm việc", SerialNo = "LT-5CD2041", IssuedDate = Today.AddMonths(-6) },
                1 => new EmployeeAssetIssue { EmployeeId = e.Id, ToolItemId = tool?.Id, Description = "Bộ dụng cụ cầm tay", Quantity = 1, IssuedDate = Today.AddMonths(-3) },
                2 => new EmployeeAssetIssue { EmployeeId = e.Id, Description = "Đồng phục và giày bảo hộ", Quantity = 2, IssuedDate = Today.AddMonths(-2), ReturnedDate = Today.AddDays(-10), ReturnCondition = "Còn sử dụng được" },
                _ => new EmployeeAssetIssue { EmployeeId = e.Id, Description = "Thẻ ra vào và điện thoại công vụ", SerialNo = $"SIM-09{i}8", IssuedDate = Today.AddMonths(-1) },
            });
            i++;
        }
        await db.SaveChangesAsync();
    }

    private static async Task CrewAsync(ErpDbContext db)
    {
        var centers = await db.WorkCenters.Where(w => w.IsActive).OrderBy(w => w.Id).Take(2).ToListAsync();
        var workers = await db.Users.Where(u => u.Role == AppRoles.Production && u.IsActive).OrderBy(u => u.Id).ToListAsync();
        var leader = workers.FirstOrDefault()?.Id;
        var c1 = new WorkCrew { Code = "TO-CA1", Name = "Tổ sản xuất ca 1", WorkCenterId = centers.FirstOrDefault()?.Id, LeaderUserId = leader, MaxMembers = 8 };
        var c2 = new WorkCrew { Code = "TO-CA2", Name = "Tổ sản xuất ca 2", WorkCenterId = centers.Skip(1).FirstOrDefault()?.Id ?? centers.FirstOrDefault()?.Id, MaxMembers = 8 };
        db.WorkCrews.AddRange(c1, c2); await db.SaveChangesAsync();
        if (workers.Count == 0) workers = await db.Users.Where(u => u.IsActive && u.Role != AppRoles.Admin).OrderBy(u => u.Id).Take(2).ToListAsync();
        for (var i = 0; i < workers.Count; i++) db.WorkCrewMembers.Add(new WorkCrewMember { WorkCrewId = (i % 2 == 0 ? c1 : c2).Id, UserId = workers[i].Id });
        await db.SaveChangesAsync();
    }

    // ================================================================ Bán hàng & mua hàng
    private static DateTime Today => DateTime.Today;

    private static async Task SalesOrgAsync(ErpDbContext db)
    {
        var director = await db.Users.Where(u => u.Role == AppRoles.Director).Select(u => (int?)u.Id).FirstOrDefaultAsync();
        var sales = await db.Users.Where(u => u.Role == AppRoles.Sales || u.Role == AppRoles.Distribution || u.Role == AppRoles.Retail).OrderBy(u => u.Id).ToListAsync();
        var company = new SalesOrg { Code = "CTY", Name = "Toàn công ty", Level = SalesOrgLevel.Company, ManagerUserId = director };
        db.SalesOrgs.Add(company); await db.SaveChangesAsync();
        var north = new SalesOrg { Code = "MB", Name = "Khu vực miền Bắc", Level = SalesOrgLevel.Region, ParentId = company.Id };
        var south = new SalesOrg { Code = "MN", Name = "Khu vực miền Nam", Level = SalesOrgLevel.Region, ParentId = company.Id };
        db.SalesOrgs.AddRange(north, south); await db.SaveChangesAsync();
        var hcm = new SalesOrg { Code = "MN-HCM", Name = "Chi nhánh TP. Hồ Chí Minh", Level = SalesOrgLevel.Branch, ParentId = south.Id, ManagerUserId = sales.FirstOrDefault()?.Id };
        var hn = new SalesOrg { Code = "MB-HN", Name = "Chi nhánh Hà Nội", Level = SalesOrgLevel.Branch, ParentId = north.Id };
        var online = new SalesOrg { Code = "ONLINE", Name = "Kênh bán hàng trực tuyến", Level = SalesOrgLevel.Channel, ParentId = company.Id };
        db.SalesOrgs.AddRange(hcm, hn, online); await db.SaveChangesAsync();

        var g1 = new SalesGroup { Code = "NB-DA", Name = "Nhóm dự án văn phòng", SalesOrgId = hcm.Id, LeaderUserId = sales.FirstOrDefault()?.Id };
        var g2 = new SalesGroup { Code = "NB-DL", Name = "Nhóm đại lý & phân phối", SalesOrgId = hn.Id, LeaderUserId = sales.Skip(1).FirstOrDefault()?.Id };
        var g3 = new SalesGroup { Code = "NB-TMDT", Name = "Nhóm thương mại điện tử", SalesOrgId = online.Id };
        db.SalesGroups.AddRange(g1, g2, g3); await db.SaveChangesAsync();
        var groups = new[] { g1, g2, g3 };
        for (var i = 0; i < sales.Count; i++) db.SalesGroupMembers.Add(new SalesGroupMember { SalesGroupId = groups[i % groups.Length].Id, UserId = sales[i].Id });
        await db.SaveChangesAsync();
    }

    private static async Task PricePolicyAsync(ErpDbContext db)
    {
        var discount = await db.PriceConditionTypes.Where(c => c.Kind == ConditionKind.Discount).OrderBy(c => c.Sequence).FirstOrDefaultAsync()
                       ?? await db.PriceConditionTypes.OrderBy(c => c.Sequence).FirstAsync();
        var price = await db.PriceConditionTypes.Where(c => c.Kind == ConditionKind.Price).OrderBy(c => c.Sequence).FirstOrDefaultAsync() ?? discount;
        var salesType = await db.SalesTypes.OrderBy(s => s.Id).Select(s => (int?)s.Id).FirstOrDefaultAsync();
        var qStart = new DateTime(Today.Year, (Today.Month - 1) / 3 * 3 + 1, 1);
        db.PricePolicies.AddRange(
            new PricePolicy { Code = "CK-SL50", Name = "Chiết khấu 5% đơn từ 50 sản phẩm", ConditionTypeId = discount.Id, Value = 5, MinQty = 50, ValidFrom = Today.AddMonths(-2), Priority = 20 },
            new PricePolicy { Code = "CK-DL", Name = "Chiết khấu đại lý 8%", ConditionTypeId = discount.Id, Value = 8, SalesTypeId = salesType, ValidFrom = Today.AddMonths(-3), Priority = 30 },
            new PricePolicy { Code = "CK-TP", Name = "Chiết khấu 3% thành phẩm quý này", ConditionTypeId = discount.Id, Value = 3, ItemType = ItemType.FinishedGood, ValidFrom = qStart, ValidTo = qStart.AddMonths(3).AddDays(-1), Priority = 10 },
            new PricePolicy { Code = "GIA-CU", Name = "Giá khuyến mại năm cũ (hết hiệu lực)", ConditionTypeId = price.Id, Value = 2, ValidFrom = Today.AddYears(-1), ValidTo = Today.AddMonths(-6), Priority = 5, IsActive = false });
        await db.SaveChangesAsync();
    }

    private static async Task PriceLogAsync(ErpDbContext db)
    {
        var items = await db.Items.Where(i => i.IsActive && i.SalePrice > 0).OrderBy(i => i.Id).Take(5).ToListAsync();
        var by = await db.Users.Where(u => u.Role == AppRoles.Director).Select(u => u.FullName).FirstOrDefaultAsync() ?? "Ban Giám đốc";
        var n = 0;
        foreach (var it in items)
        {
            var old = Math.Round(it.SalePrice / 1.05m / 1000) * 1000;
            db.PriceChangeLogs.Add(new PriceChangeLog { ItemId = it.Id, OldPrice = old, NewPrice = it.SalePrice, Reason = n % 2 == 0 ? "Điều chỉnh theo giá nguyên vật liệu" : "Cập nhật bảng giá quý", ChangedBy = by, ChangedAt = Today.AddDays(-20 - 7 * n).AddHours(9) });
            n++;
        }
        await db.SaveChangesAsync();
    }

    private static async Task PurchasePriceAsync(ErpDbContext db)
    {
        var vendors = await db.Partners.Where(p => p.IsVendor && p.IsActive).OrderBy(p => p.Id).Take(2).ToListAsync();
        var mats = await db.Items.Where(i => i.IsActive && i.Type != ItemType.Service && i.Type != ItemType.FinishedGood && i.AvgCost > 0).OrderBy(i => i.Id).Take(6).ToListAsync();
        if (vendors.Count == 0 || mats.Count == 0) return;
        var k = 0;
        foreach (var v in vendors)
        {
            var pl = new PurchasePriceList { Code = $"BGM-{v.Code}", Name = $"Bảng giá mua {v.Name}", VendorId = v.Id, ValidFrom = Today.AddMonths(-3), ValidTo = Today.AddMonths(9), Note = "Giá đã gồm vận chuyển đến kho" };
            foreach (var m in mats.Skip(k % 2).Take(4))
            {
                var p = Math.Round(m.AvgCost * (k == 0 ? 0.98m : 1.01m));
                pl.Lines.Add(new PurchasePriceLine { ItemId = m.Id, MinQty = 0, Price = p });
                pl.Lines.Add(new PurchasePriceLine { ItemId = m.Id, MinQty = 100, Price = Math.Round(p * 0.96m), Note = "Giá bậc từ 100 đơn vị" });
            }
            db.PurchasePriceLists.Add(pl);
            k++;
        }
        await db.SaveChangesAsync();
    }

    private static async Task CampaignAsync(ErpDbContext db)
    {
        db.Campaigns.AddRange(
            new Campaign { Code = "CD-01", Name = "Hội chợ nội thất văn phòng", Channel = CampaignChannel.Event, FromDate = Today.AddDays(-45), ToDate = Today.AddDays(-40), Budget = 120_000_000, ActualCost = 112_500_000, TargetLeads = 60, Note = "Gian hàng 36 m², trưng bày bộ bàn họp và ghế công thái học" },
            new Campaign { Code = "CD-02", Name = "Quảng cáo mạng xã hội quý này", Channel = CampaignChannel.Social, FromDate = Today.AddDays(-20), ToDate = Today.AddDays(40), Budget = 45_000_000, ActualCost = 18_300_000, TargetLeads = 150 },
            new Campaign { Code = "CD-03", Name = "Email giới thiệu dòng ghế mới", Channel = CampaignChannel.Email, FromDate = Today.AddDays(-10), ToDate = Today.AddDays(5), Budget = 5_000_000, ActualCost = 2_100_000, TargetLeads = 40 },
            new Campaign { Code = "CD-04", Name = "Khuyến mại cuối năm cho đại lý", Channel = CampaignChannel.Promotion, FromDate = Today.AddDays(7), ToDate = Today.AddDays(37), Budget = 80_000_000, TargetLeads = 25 });
        await db.SaveChangesAsync();
    }

    private static async Task TicketAsync(ErpDbContext db)
    {
        var customers = await db.Partners.Where(p => p.IsCustomer && p.IsActive).OrderBy(p => p.Id).Take(4).ToListAsync();
        if (customers.Count == 0) return;
        var goods = await db.Items.Where(i => i.IsActive && i.Type == ItemType.FinishedGood).OrderBy(i => i.Id).Select(i => (int?)i.Id).FirstOrDefaultAsync();
        var agent = await db.Users.Where(u => u.Role == AppRoles.Services).Select(u => (int?)u.Id).FirstOrDefaultAsync()
                    ?? await db.Users.Where(u => u.Role == AppRoles.Sales).Select(u => (int?)u.Id).FirstOrDefaultAsync();
        var rows = new (string Subject, TicketCategory Cat, TicketPriority Pri, TicketStatus St, int AgeHours, string? Resolution)[]
        {
            ("Hỏi thời gian giao hàng đơn bàn họp", TicketCategory.Question, TicketPriority.Normal, TicketStatus.Closed, 240, "Đã báo lịch giao ngày thứ Năm, khách xác nhận."),
            ("Ghế xoay bị kêu khi ngả lưng", TicketCategory.Warranty, TicketPriority.High, TicketStatus.Resolved, 96, "Thay piston ghế trong thời hạn bảo hành."),
            ("Cần lắp đặt tủ hồ sơ tầng 5", TicketCategory.Installation, TicketPriority.Normal, TicketStatus.InProgress, 30, null),
            ("Mặt bàn trầy xước khi nhận hàng", TicketCategory.Complaint, TicketPriority.Urgent, TicketStatus.New, 3, null),
            ("Xin bảng hướng dẫn bảo quản gỗ", TicketCategory.Question, TicketPriority.Low, TicketStatus.Waiting, 50, null),
        };
        var i = 0;
        foreach (var r in rows)
        {
            var created = DateTime.Now.AddHours(-r.AgeHours);
            var t = new ServiceTicket
            {
                PartnerId = customers[i % customers.Count].Id, Subject = r.Subject, Category = r.Cat, Priority = r.Pri, Status = r.St,
                AssigneeId = r.St == TicketStatus.New ? null : agent, ItemId = r.Cat is TicketCategory.Warranty or TicketCategory.Complaint ? goods : null,
                CreatedAt = created, DueAt = created.AddHours(ServiceTicket.SlaHours(r.Pri)),
                FirstResponseAt = r.St == TicketStatus.New ? null : created.AddHours(2),
                ResolvedAt = r.St is TicketStatus.Resolved or TicketStatus.Closed ? created.AddHours(Math.Min(r.AgeHours - 1, 20)) : null,
                Resolution = r.Resolution,
            };
            t.Number = await DocNumbers.NextAsync(db.ServiceTickets.Select(x => x.Number), "HT", created.Date);
            db.ServiceTickets.Add(t);
            await db.SaveChangesAsync();
            i++;
        }
    }

    private static async Task CreditAsync(ErpDbContext db)
    {
        db.CreditContracts.AddRange(
            new CreditContract { Number = "HDTD-2026/VCB-01", BankName = "Ngân hàng TMCP Ngoại thương Việt Nam", SignDate = Today.AddMonths(-8), ExpiryDate = Today.AddMonths(4), LimitAmount = 5_000_000_000, InterestRate = 7.2m, Purpose = "Bổ sung vốn lưu động mua nguyên vật liệu", Collateral = "Nhà xưởng Khu công nghiệp Tân Bình" },
            new CreditContract { Number = "HDTD-2026/BIDV-02", BankName = "Ngân hàng TMCP Đầu tư và Phát triển Việt Nam", SignDate = Today.AddMonths(-3), ExpiryDate = Today.AddMonths(21), LimitAmount = 2_000_000_000, InterestRate = 8.1m, Purpose = "Đầu tư máy CNC", Collateral = "Chính máy móc hình thành từ vốn vay" },
            new CreditContract { Number = "HDTD-2025/ACB-01", BankName = "Ngân hàng TMCP Á Châu", SignDate = Today.AddMonths(-20), ExpiryDate = Today.AddMonths(-2), LimitAmount = 1_000_000_000, InterestRate = 9.0m, Purpose = "Vốn lưu động mùa cao điểm", Status = CreditContractStatus.Closed, Note = "Đã tất toán đúng hạn" });
        await db.SaveChangesAsync();
    }
}
