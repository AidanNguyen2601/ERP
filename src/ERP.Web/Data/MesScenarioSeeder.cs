using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using ERP.Web.Services;

namespace ERP.Web.Data;

/// <summary>
/// Dữ liệu mẫu cho toàn bộ các tính năng MES, dựng bằng chính các dịch vụ của hệ thống để số liệu nhất quán:
/// lệnh A đã sản xuất xong (backflush, lô thành phẩm, nhân sự, thông số, kiểm tra, hồ sơ lô đã ký) và lệnh B đang chạy
/// (đang trễ, CCP vượt giới hạn, dừng máy, Andon, yêu cầu NVL…). Mỗi khối tự bỏ qua nếu đã có dữ liệu.
/// </summary>
public static class MesScenarioSeeder
{
    private const string Mark = "[MES] ";

    public static async Task SeedAsync(IServiceProvider sp, ErpDbContext db, ILogger log, bool force = false)
    {
        if (!force && (!sp.GetRequiredService<IConfiguration>().GetValue("Database:SeedProcessDemo", true) || !sp.GetRequiredService<IConfiguration>().GetValue("Database:SeedMesScenario", true))) return;   // kiểm thử tự động tắt để dữ liệu sạch
        if (!await db.Boms.AnyAsync(b => b.Code == "BOM-BLV120") || !await db.WorkCenters.AnyAsync(w => w.Code == "CAT")) return;
        async Task Step(string name, Func<Task> f)
        {
            try { await f(); }
            catch (Exception ex) { log.LogWarning(ex, "MES scenario: bước {Step} lỗi", name); foreach (var e in db.ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified).ToList()) e.State = EntityState.Detached; }
        }
        await Step("A", () => OrderA(sp, db));
        await Step("B", () => OrderB(sp, db));
        await Step("Devices", () => Devices(sp, db));
        await Step("Downtime", () => DowntimeHistory(db));
        await Step("Docs", () => Docs(sp, db));
        await Step("Roster", () => Roster(sp, db));
        await Step("Maintenance", () => MaintenanceHours(sp, db));
        await Step("Piece", () => Piece(sp));
    }

    private static Task<ProductionOrder> Load(ErpDbContext db, int id) => db.ProductionOrders.Include(p => p.Item).Include(p => p.Bom).ThenInclude(b => b!.Lines).Include(p => p.Lines).ThenInclude(l => l.Item)
        .Include(p => p.Operations).Include(p => p.Outputs).AsSplitQuery().FirstAsync(p => p.Id == id);

    private static async Task<(int Nvl, int Tp)> WarehousesAsync(ErpDbContext db) => ((await db.Warehouses.FirstAsync(w => w.Code == "KNVL")).Id, (await db.Warehouses.FirstAsync(w => w.Code == "KTP")).Id);

    // ------------------------------------------------------------------ Lệnh A: đã sản xuất xong
    private static async Task OrderA(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.ProductionOrders.AnyAsync(p => p.Note != null && p.Note.StartsWith(Mark + "Lệnh A"))) return;
        var prod = sp.GetRequiredService<ProductionService>(); var mfg = sp.GetRequiredService<ManufacturingService>(); var disp = sp.GetRequiredService<DispatchService>();
        var shifts = await disp.ShiftsAsync(); var s1 = shifts[0].Name; var s2 = shifts[Math.Min(1, shifts.Count - 1)].Name;
        var (nvl, tp) = await WarehousesAsync(db); var today = DateTime.Today;
        var fg = await db.Items.FirstAsync(i => i.Code == "TP-BLV120");
        if (fg.TrackMode != TrackMode.Lot) { fg.TrackMode = TrackMode.Lot; await db.SaveChangesAsync(); }   // thành phẩm theo dõi theo lô để truy xuất
        var bom = await db.Boms.FirstAsync(b => b.Code == "BOM-BLV120");
        var created = await prod.CreateAsync(new ProductionOrder { BomId = bom.Id, Quantity = 20, MaterialWarehouseId = nvl, FinishedWarehouseId = tp, StartDate = today.AddDays(-5), DueDate = today.AddDays(-1), Note = Mark + "Lệnh A – bàn làm việc, đã sản xuất xong (tự trừ NVL theo sản lượng)", AutoBackflush = true, Priority = OrderPriority.High });
        var po = await Load(db, created.Id);
        await prod.ReleaseAsync(po);
        await disp.DispatchAsync(po, new DispatchOptions(10, false, today.AddDays(-4).AddHours(8)));
        var jobs = await db.WorkJobs.Include(j => j.Operation).Where(j => j.ProductionOrderId == po.Id).OrderBy(j => j.BatchNo).ThenBy(j => j.Operation!.Seq).ToListAsync();
        var reasons = await db.ScrapReasons.ToDictionaryAsync(r => r.Code, r => r.Id);
        var emps = await db.Employees.Where(e => e.IsActive).OrderBy(e => e.Code).Take(6).ToListAsync();
        po = await Load(db, po.Id);
        foreach (var j in jobs)
        {
            var op = po.Operations.First(o => o.Id == j.ProductionOperationId);
            var day = today.AddDays(-4 + j.BatchNo - 1); var start = day.AddHours(8 + (op.Seq / 10 - 1) * 1.5); var end = start.AddHours(1.4); var shift = j.BatchNo == 1 ? s1 : s2;
            decimal scrap = (j.BatchNo, op.Seq) switch { (1, 10) => 1, (2, 30) => 1, (2, 40) => 1, _ => 0 }; var good = j.PlannedQty - scrap;
            int? rid = (j.BatchNo, op.Seq) switch { (1, 10) => reasons.GetValueOrDefault("NVL-LOI"), (2, 30) => reasons.GetValueOrDefault("MAY-LOI"), (2, 40) => reasons.GetValueOrDefault("TT-SAI"), _ => null };
            var minutes = (decimal)(op.Seq == 10 ? 70 : op.Seq == 20 ? 120 : op.Seq == 30 ? 95 : 60) + j.BatchNo * 5;
            await mfg.AddOutputAsync(po, op.Id, day, shift, j.WorkCenterId, good, scrap, minutes, 2, "Màn hình xưởng", null, j.Number, j, rid);
            j.Status = WorkJobStatus.Done; j.StartedAt = start; j.FinishedAt = end; j.GoodQty = good; j.ScrapQty = scrap; j.Minutes = minutes;
            // nhân sự làm việc: hai người mỗi lệnh việc, sản lượng chia đều
            foreach (var e in emps.Skip((op.Seq / 10 - 1) % 3 * 2).Take(2))
                db.WorkTimeEntries.Add(new WorkTimeEntry { EmployeeId = e.Id, WorkJobId = j.Id, ProductionOrderId = po.Id, WorkCenterId = j.WorkCenterId, OperationName = op.Name, ShiftName = shift, StartAt = start, EndAt = start.AddMinutes((double)minutes), Minutes = minutes, GoodQty = good / 2, ScrapQty = scrap / 2 });
            await db.SaveChangesAsync();
            // thông số sơn: đo mỗi 30 phút, một lần độ ẩm ngoài giới hạn
            if (op.Seq == 30)
                for (var k = 0; k < 3; k++)
                {
                    await db.ProcessReadings.AddRangeAsync(new ProcessReading { At = start.AddMinutes(20 + k * 30), ProductionOrderId = po.Id, WorkJobId = j.Id, WorkCenterId = j.WorkCenterId, Parameter = "Nhiệt độ", Value = 23.5m + k, Unit = "°C", Source = "Thiết bị", LotNo = j.LotNo },
                        new ProcessReading { At = start.AddMinutes(20 + k * 30), ProductionOrderId = po.Id, WorkJobId = j.Id, WorkCenterId = j.WorkCenterId, Parameter = "Độ ẩm", Value = j.BatchNo == 2 && k == 1 ? 78m : 52m + k * 3, Unit = "%", OutOfSpec = j.BatchNo == 2 && k == 1, Source = "Thiết bị", LotNo = j.LotNo });
                }
        }
        await db.SaveChangesAsync();
        // kiểm tra chất lượng trong quá trình theo kế hoạch IPQC
        var plan = await EnsureIpqcPlanAsync(db, fg.Id);
        var qc = sp.GetRequiredService<QualityService>();
        foreach (var j in jobs.Where(j => j.Operation!.Seq == 30))
        {
            var insp = new QcInspection { Number = await qc.NextInspectionNumberAsync(j.FinishedAt ?? today), Date = (j.FinishedAt ?? today).Date, Stage = QcStage.InProcess, ItemId = fg.Id, LotQty = j.GoodQty, SampleQty = 3, AcceptedQty = j.GoodQty, RejectedQty = 0, Result = QcResult.Pass, Status = QcStatus.Completed, Origin = DocOrigin.Production, OriginRef = po.Number, OriginId = po.Id, QcPlanId = plan.Id, LotNo = j.LotNo, ProductionOperationId = j.ProductionOperationId, OperationName = "Sơn PU", CompletedAt = j.FinishedAt, Note = "Mẫu đạt yêu cầu" };
            insp.Lines.Add(new QcInspectionLine { Seq = 1, Name = "Độ phủ sơn", Type = QcCriterionType.PassFail, IsCritical = true, Passed = true });
            insp.Lines.Add(new QcInspectionLine { Seq = 2, Name = "Độ bóng", Type = QcCriterionType.Measure, MinValue = 85, MaxValue = 95, Unit = "GU", MeasuredValue = 88 + j.BatchNo * 1.5m, Passed = true });
            db.QcInspections.Add(insp); await db.SaveChangesAsync();
        }
        // hoàn thành lệnh: nhập kho thành phẩm riêng từng lô, chi phí thực tế từ MES
        po = await Load(db, po.Id);
        if (po.Status == ProductionStatus.Released) { po.Status = ProductionStatus.InProgress; await db.SaveChangesAsync(); }
        var cost = await sp.GetRequiredService<ActualCostService>().ComputeAsync(po);
        await prod.CompleteAsync(po, today.AddDays(-2), 19, cost.HasMesData ? cost.Labor : po.Bom!.LaborCostPerUnit * 19, cost.HasMesData ? cost.Overhead : po.Bom!.OverheadPerUnit * 19);
        await sp.GetRequiredService<EbrService>().SignAsync(po.Id, "Đã rà soát hồ sơ lô; một giá trị độ ẩm ngoài giới hạn ở mẻ 2 đã kiểm tra lại, lô đạt");
    }

    private static async Task<QcPlan> EnsureIpqcPlanAsync(ErpDbContext db, int itemId)
    {
        var plan = await db.QcPlans.FirstOrDefaultAsync(p => p.Code == "IPQC-SON");
        if (plan != null) return plan;
        plan = new QcPlan { Code = "IPQC-SON", Name = "Kiểm tra trong quá trình – sơn PU", Stage = QcStage.InProcess, ItemId = null, ItemType = ItemType.FinishedGood, OperationName = "Sơn PU", FrequencyMinutes = 60, HoldLot = true, SamplePct = 10, Note = "Kiểm mỗi 60 phút khi đang sơn; lô bị giữ cho tới khi đạt" };
        plan.Lines.Add(new QcPlanLine { Seq = 1, Name = "Độ phủ sơn", Type = QcCriterionType.PassFail, IsCritical = true, Standard = "Phủ kín, không chảy" });
        plan.Lines.Add(new QcPlanLine { Seq = 2, Name = "Độ bóng", Type = QcCriterionType.Measure, MinValue = 85, MaxValue = 95, Unit = "GU", Standard = "85–95 GU" });
        db.QcPlans.Add(plan); await db.SaveChangesAsync();
        return plan;
    }

    // ------------------------------------------------------------------ Lệnh B: đang chạy
    private static async Task OrderB(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.ProductionOrders.AnyAsync(p => p.Note != null && p.Note.StartsWith(Mark + "Lệnh B"))) return;
        var prod = sp.GetRequiredService<ProductionService>(); var disp = sp.GetRequiredService<DispatchService>(); var shop = sp.GetRequiredService<ShopFloorService>();
        var (nvl, tp) = await WarehousesAsync(db); var now = DateTime.Now; var today = DateTime.Today;
        var bom = await db.Boms.FirstAsync(b => b.Code == "BOM-THS3");
        var created = await prod.CreateAsync(new ProductionOrder { BomId = bom.Id, Quantity = 10, MaterialWarehouseId = nvl, FinishedWarehouseId = tp, StartDate = today, DueDate = today.AddDays(2), Note = Mark + "Lệnh B – tủ hồ sơ, đang sản xuất tại xưởng", Priority = OrderPriority.Urgent });
        var po = await Load(db, created.Id);
        await prod.ReleaseAsync(po);
        await disp.DispatchAsync(po, new DispatchOptions(5, false, now.AddHours(-4)));
        var jobs = await db.WorkJobs.Include(j => j.Operation).Where(j => j.ProductionOrderId == po.Id).OrderBy(j => j.BatchNo).ThenBy(j => j.Operation!.Seq).ToListAsync();
        WorkJob J(int batch, int seq) => jobs.First(j => j.BatchNo == batch && j.Operation!.Seq == seq);
        // mẻ 2 – cắt đang chạy thật (bắt đầu qua quy trình chuẩn)
        var cat2 = J(2, 10); await disp.StartAsync(cat2.Id);
        await shop.ReportAsync(cat2.Id, 2, 0, 20, 2, false, "Đang cắt mẻ 2", "seed-cat2");
        // mẻ 1 – cắt và lắp ráp đã xong, sơn đang chạy
        foreach (var (seq, good, minutes) in new[] { (10, 5m, 65m), (20, 5m, 110m) })
        {
            var j = J(1, seq); var jj = await db.WorkJobs.FindAsync(j.Id); jj!.Status = WorkJobStatus.InProgress; jj.StartedAt = now.AddHours(-3.5 + seq / 10 * 0.4); await db.SaveChangesAsync();
            await disp.ReportAsync(j.Id, good, 0, minutes, 2, true, null, "seed-b1-" + seq, "Màn hình xưởng", null);
        }
        var son = await db.WorkJobs.FindAsync(J(1, 30).Id); son!.Status = WorkJobStatus.InProgress; son.StartedAt = now.AddMinutes(-100); await db.SaveChangesAsync();
        await disp.ReportAsync(son.Id, 3, 0, 90, 2, false, "Sơn lớp phủ", "seed-son1", "Màn hình xưởng", null);
        // thông số sơn + CCP: nhiệt độ lò sấy vượt giới hạn → sai lệch, giữ lô
        var sonWc = await db.WorkCenters.FirstAsync(w => w.Code == "SON");
        if (!await db.ProcessSpecs.AnyAsync(s => s.IsCcp))
        {
            db.ProcessSpecs.Add(new ProcessSpec { WorkCenterId = sonWc.Id, Parameter = "Nhiệt độ lò sấy", Unit = "°C", MinValue = 60, MaxValue = 80, Target = 70, IsCcp = true, Hazard = "Sơn không khô đủ, bong tróc và phát tán dung môi", CorrectiveAction = "Dừng sấy, hiệu chỉnh nhiệt độ, sấy lại và kiểm tra độ bám", MonitorEveryMinutes = 30 });
            await db.SaveChangesAsync();
        }
        foreach (var (name, v, ago) in new[] { ("Nhiệt độ", 24m, 80), ("Độ ẩm", 55m, 80), ("Nhiệt độ lò sấy", 72m, 70), ("Nhiệt độ", 26m, 50), ("Độ ẩm", 61m, 50), ("Nhiệt độ lò sấy", 94m, 15), ("Nhiệt độ", 35m, 10) })
            await shop.RecordParameterAsync(son.Id, sonWc.Id, name, v, now.AddMinutes(-ago), "seed-p-" + name + ago, "Màn hình xưởng");
        // kiểm tra IPQC đang chờ kết quả (giữ lô)
        var plan = await EnsureIpqcPlanAsync(db, po.ItemId);
        await sp.GetRequiredService<IpqcService>().CreateAsync(son.Id, plan.Id);
        // dừng máy: lắp ráp hỏng (đã sửa xong), đóng gói đang thiếu NVL (đang dừng)
        var rs = await db.DowntimeReasons.ToDictionaryAsync(r => r.Code, r => r.Id);
        var lr = await db.WorkCenters.FirstAsync(w => w.Code == "LR"); var dg = await db.WorkCenters.FirstAsync(w => w.Code == "DG");
        await shop.StopAsync(lr.Id, rs["HONG-CO"], now.AddMinutes(-150));
        await shop.ResumeAsync(lr.Id, now.AddMinutes(-100));
        await shop.StopAsync(dg.Id, rs["THIEU-NVL"], now.AddMinutes(-25));
        // Andon
        var andon = sp.GetRequiredService<AndonService>();
        var c1 = await andon.RaiseAsync(lr.Id, AndonKind.Maintenance, "Máy lắp ráp kêu to bất thường", "seed-andon-1"); await andon.AckAsync(c1.Id);
        await andon.RaiseAsync(dg.Id, AndonKind.Material, "Hết ốc vít liên kết, cần cấp gấp", "seed-andon-2");
        // yêu cầu và cấp phát NVL, trả NVL thừa
        var flow = sp.GetRequiredService<MaterialFlowService>();
        var ocvit = await db.Items.FirstAsync(i => i.Code == "NVL-OCVIT"); var sonpu = await db.Items.FirstAsync(i => i.Code == "NVL-SONPU");
        var lrLine = await db.WorkCenters.FirstAsync(w => w.Code == "LR");
        var r1 = await flow.CreateAsync(MaterialRequestKind.Issue, po.Id, lrLine.Id, now.AddHours(1), OrderPriority.High, "Bổ sung ốc vít cho lắp ráp", new[] { new RequestLineInput(ocvit.Id, 10, null) });
        await flow.ApproveAsync(r1.Id); await flow.IssueAsync(r1.Id); await flow.ReceiveAsync(r1.Id);
        await flow.CreateAsync(MaterialRequestKind.Issue, po.Id, sonWc.Id, now.AddHours(2), OrderPriority.Normal, "Sơn PU cho mẻ 2", new[] { new RequestLineInput(sonpu.Id, 2, null) });
        await flow.CreateAsync(MaterialRequestKind.Return, po.Id, lrLine.Id, null, OrderPriority.Normal, "Trả ốc vít thừa", new[] { new RequestLineInput(ocvit.Id, 2, null) });
        // lô NVL đang chờ kết quả kiểm tra đầu vào
        var lot = await db.StockLots.FirstOrDefaultAsync(l => l.ItemId == ocvit.Id && l.LotNo == "OV-2611-B");
        if (lot != null) await sp.GetRequiredService<LotHoldService>().HoldAsync(ocvit.Id, lot.LotNo, "Chờ kết quả kiểm tra đầu vào của nhà cung cấp", LotHoldSource.Manual);
    }

    // ------------------------------------------------------------------ Thiết bị kết nối
    private static async Task Devices(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.MesDevices.AnyAsync(d => d.LastSeenAt != null)) return;
        var ing = sp.GetRequiredService<DeviceIngestService>(); var now = DateTime.Now;
        DeviceReading R(string tag, decimal v, int ago, string? uid = null) => new(tag, v, null, now.AddMinutes(-ago), uid ?? $"seed-{tag}-{ago}", null);
        if (await db.MesDevices.AnyAsync(d => d.Code == "PLC-CAT1")) await ing.IngestAsync("PLC-CAT1", new[] { R("heartbeat", 1, 2), R("good", 2, 5), R("Nhiệt độ dầu", 46, 4) });
        if (await db.MesDevices.AnyAsync(d => d.Code == "SNS-SON1")) await ing.IngestAsync("SNS-SON1", new[] { R("Nhiệt độ", 25, 6), R("Độ ẩm", 58, 6), R("Độ ẩm", 77, 3) });
        if (await db.MesDevices.AnyAsync(d => d.Code == "CNT-LR1")) await ing.IngestAsync("CNT-LR1", new[] { R("heartbeat", 1, 1) });
        var scale = await db.MesDevices.FirstOrDefaultAsync(d => d.Code == "CAN-01");
        if (scale != null) { scale.LastSeenAt = now.AddHours(-3); scale.LastValue = "net=12.4"; await db.SaveChangesAsync(); }   // thiết bị mất kết nối
    }

    // ------------------------------------------------------------------ Lịch sử dừng máy (cho OEE, Pareto)
    private static async Task DowntimeHistory(ErpDbContext db)
    {
        if (await db.ResourceStatusLogs.CountAsync(l => l.Source == "Màn hình xưởng" && l.StartedAt < DateTime.Today) > 0) return;
        var rs = await db.DowntimeReasons.ToDictionaryAsync(r => r.Code, r => r);
        var wcs = await db.WorkCenters.Where(w => w.Kind == ResourceKind.Line).ToDictionaryAsync(w => w.Code, w => w.Id);
        var d = DateTime.Today;
        var plan = new (int Day, string Wc, string Reason, double Start, double Hours)[]
        {
            (-1, "CAT", "BT-KH", 7, 0.5), (-1, "SON", "VE-SINH", 15, 0.75), (-2, "LR", "HONG-CO", 9, 1.5), (-2, "CAT", "DOI-MA", 13, 0.4), (-3, "SON", "THIEU-NVL", 8, 1.2), (-3, "LR", "HONG-DIEN", 14, 0.6),
            (-4, "CAT", "HONG-CO", 10, 2.0), (-5, "DG", "THIEU-NHAN-LUC", 8, 1.0), (-5, "LR", "DOI-MA", 11, 0.5), (-6, "SON", "HONG-CO", 9, 0.8), (-7, "CAT", "THIEU-NVL", 14, 0.7), (-8, "LR", "HONG-CO", 8, 1.0),
            (-9, "SON", "CHO-QC", 13, 0.5), (-10, "CAT", "BT-KH", 7, 0.5), (-12, "LR", "MAT-DIEN", 10, 1.1)
        };
        foreach (var (day, wc, code, start, hours) in plan.Where(p => wcs.ContainsKey(p.Wc)))
            db.ResourceStatusLogs.Add(new ResourceStatusLog { WorkCenterId = wcs[wc], State = rs[code].Category == DowntimeCategory.Planned ? ResourceState.Maintenance : ResourceState.Down, DowntimeReasonId = rs[code].Id, Reason = rs[code].Name, StartedAt = d.AddDays(day).AddHours(start), EndedAt = d.AddDays(day).AddHours(start + hours), Source = "Màn hình xưởng", UserName = "Công nhân vận hành" });
        await db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ Tài liệu kiểm soát
    private static async Task Docs(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.ControlledDocs.AnyAsync()) return;
        var svc = sp.GetRequiredService<DocControlService>();
        var item = await db.Items.FirstAsync(i => i.Code == "TP-BLV120"); var sop = await db.Sops.FirstOrDefaultAsync(s => s.Code == "SOP-SON-01");
        var bv = await svc.SaveAsync(null, new ControlledDoc { Code = "BV-BLV120-KHUNG", Title = "Bản vẽ khung bàn làm việc 1m2", Kind = ControlledDocKind.Drawing, Version = 1, ItemId = item.Id, Link = "\\\\fileserver\\banve\\BLV120\\khung-v1.pdf", Note = "Bản vẽ gốc" });
        await svc.SubmitAsync(bv.Id); await svc.ApproveAsync(bv.Id, DateTime.Today.AddMonths(-2));
        var bv2 = await svc.NewVersionAsync(bv.Id);
        await svc.SaveAsync(bv2.Id, new ControlledDoc { Code = bv.Code, Title = bv.Title, Kind = bv.Kind, Version = 2, ItemId = item.Id, Link = "\\\\fileserver\\banve\\BLV120\\khung-v2.pdf", Note = "Tăng độ dày thanh giằng từ 18 lên 20 mm" });
        await svc.SubmitAsync(bv2.Id);
        if (sop != null)
        {
            var d = await svc.SaveAsync(null, new ControlledDoc { Code = "QT-SON-PU", Title = "Quy trình sơn PU bề mặt gỗ", Kind = ControlledDocKind.Sop, Version = 1, SopId = sop.Id, Link = "\\\\fileserver\\sop\\son-pu-v1.pdf", Note = "Ban hành lần đầu" });
            await svc.SubmitAsync(d.Id); await svc.ApproveAsync(d.Id, DateTime.Today.AddMonths(-1));
        }
        var tc = await svc.SaveAsync(null, new ControlledDoc { Code = "TC-DO-BONG-SON", Title = "Tiêu chuẩn độ bóng sơn", Kind = ControlledDocKind.Spec, Version = 1, Note = "Độ bóng 85–95 GU" });
        await svc.SubmitAsync(tc.Id); await svc.RejectAsync(tc.Id, "Thiếu phương pháp đo và thiết bị đo");
        var rc = await db.Boms.FirstAsync(b => b.Code == "BOM-THS3");
        var r = await svc.SaveAsync(null, new ControlledDoc { Code = "CT-THS3", Title = "Công thức / định mức tủ hồ sơ 3 cánh", Kind = ControlledDocKind.Recipe, Version = 1, BomId = rc.Id, Link = "BOM-THS3", Note = "Định mức theo BOM hiện hành" });
        await svc.SubmitAsync(r.Id); await svc.ApproveAsync(r.Id, DateTime.Today.AddMonths(-3));
    }

    // ------------------------------------------------------------------ Phân công nhân sự
    private static async Task Roster(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.ShiftAssignments.AnyAsync()) return;
        var roster = sp.GetRequiredService<RosterService>(); var disp = sp.GetRequiredService<DispatchService>();
        var shifts = (await disp.ShiftsAsync()).Select(s => s.Name).Take(2).ToList();
        var wcs = await db.WorkCenters.Where(w => w.Kind == ResourceKind.Line && w.IsActive).OrderBy(w => w.Code).ToListAsync();
        var emps = await db.Employees.Where(e => e.IsActive).OrderBy(e => e.Code).ToListAsync();
        for (var d = 0; d < 7; d++)
        {
            var i = d;
            foreach (var (wc, k) in wcs.Select((w, k) => (w, k)))
                foreach (var (sh, m) in shifts.Select((s, m) => (s, m)))
                    for (var n = 0; n < 2; n++)
                    {
                        var e = emps[(i + k * 2 + m * 5 + n * 3) % emps.Count];
                        try { await roster.AssignAsync(e.Id, wc.Id, DateTime.Today.AddDays(d), sh, null, null, true); }
                        catch (BusinessException) { foreach (var x in db.ChangeTracker.Entries<ShiftAssignment>().Where(x => x.State == EntityState.Added).ToList()) x.State = EntityState.Detached; }
                    }
        }
    }

    // ------------------------------------------------------------------ Bảo dưỡng theo giờ chạy
    private static async Task MaintenanceHours(IServiceProvider sp, ErpDbContext db)
    {
        if (await db.MaintenancePlans.AnyAsync(p => p.IntervalHours > 0)) return;
        var maint = sp.GetRequiredService<MaintenanceService>();
        foreach (var (code, hours, interval, title, check) in new[] { ("TB-CN01", 80m, 100m, "Bôi trơn và kiểm tra xích tải dây chuyền lắp ráp", "Bôi trơn xích\nKiểm tra độ căng\nVệ sinh cảm biến"), ("TB-SON01", 5m, 40m, "Thay lọc và vệ sinh súng phun sơn", "Thay lọc khí\nVệ sinh đầu phun\nKiểm tra áp suất") })
        {
            var eq = await db.Equipments.FirstOrDefaultAsync(e => e.Code == code); if (eq == null) continue;
            eq.InitialRunHours = hours;
            db.MaintenancePlans.Add(new MaintenancePlan { Code = await maint.NextPlanCodeAsync(DateTime.Today), EquipmentId = eq.Id, Title = title, Kind = MaintenanceKind.Preventive, IntervalDays = 180, NextDueDate = DateTime.Today.AddDays(120), IntervalHours = interval, Status = MaintenancePlanStatus.Active, Checklist = check, EstimatedHours = 2, EstimatedCost = 600_000, LeadDays = 3, Responsible = "Tổ bảo trì" });
            await db.SaveChangesAsync();
        }
    }

    // ------------------------------------------------------------------ Lương sản phẩm sinh từ sản lượng
    private static async Task Piece(IServiceProvider sp)
    {
        var labor = sp.GetRequiredService<LaborService>();
        var d = DateTime.Today;
        await labor.GeneratePieceEntriesAsync(d.Year, d.Month);
        var prev = d.AddMonths(-1);
        await labor.GeneratePieceEntriesAsync(prev.Year, prev.Month);
    }
}
