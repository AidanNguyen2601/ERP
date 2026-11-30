using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Infrastructure;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class PlantTests
{
    private readonly ErpFixture _f;
    public PlantTests(ErpFixture f) => _f = f;

    private sealed class S
    {
        public Item Fg = null!; public WorkCenter Shop = null!, Line = null!; public Equipment Eq = null!; public int WhId, BomId, OrderId, JobId; public string Tag = "", OrderNo = "", LotNo = "";
    }

    private async Task<T> With<T>(Func<IServiceProvider, ErpDbContext, Task<T>> act)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await act(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    /// <summary>Xưởng, chuyền (10 SP/giờ, 8 giờ/ngày, đơn giá nhân công 50.000, SXC 30.000), thiết bị gắn chuyền, lệnh 100 SP một công đoạn đã phát; running = bắt đầu lệnh việc</summary>
    private async Task<S> SetupAsync(string tag, bool running = true, bool withEquipment = true)
    {
        var s = new S { Tag = tag, OrderNo = "P-" + tag };
        await With(async (sp, db) =>
        {
            s.WhId = await db.Warehouses.Select(w => w.Id).FirstAsync();
            s.Fg = new Item { Code = "PF" + tag, Name = "SP nha may " + tag, Type = ItemType.FinishedGood }; db.Items.Add(s.Fg);
            s.Shop = new WorkCenter { Code = "PS" + tag, Name = "Workshop " + tag, Kind = ResourceKind.Workshop }; db.WorkCenters.Add(s.Shop); await db.SaveChangesAsync();
            s.Line = new WorkCenter { Code = "PL" + tag, Name = "Line " + tag, Kind = ResourceKind.Line, ParentId = s.Shop.Id, HoursPerDay = 8, Efficiency = 100, UnitsPerHour = 10, Workers = 2, LaborRatePerHour = 50000, OverheadRatePerHour = 30000 }; db.WorkCenters.Add(s.Line);
            if (withEquipment) { s.Eq = new Equipment { Code = "PE" + tag, Name = "May " + tag, WorkCenterId = null, Status = EquipmentStatus.Running }; db.Equipments.Add(s.Eq); }
            var b = new Bom { Code = "B-" + s.Fg.Code, FinishedItemId = s.Fg.Id }; db.Boms.Add(b); await db.SaveChangesAsync(); s.BomId = b.Id;
            if (withEquipment) { s.Eq.WorkCenterId = s.Line.Id; await db.SaveChangesAsync(); }
            var po = new ProductionOrder { Number = s.OrderNo, ItemId = s.Fg.Id, BomId = s.BomId, Quantity = 100, Status = ProductionStatus.Released, StartDate = DateTime.Today, DueDate = DateTime.Today.AddDays(5), MaterialWarehouseId = s.WhId, FinishedWarehouseId = s.WhId };
            po.Operations.Add(new ProductionOperation { Seq = 1, Name = "Gia cong " + tag, WorkCenterId = s.Line.Id, PlannedMinutes = 600 });
            db.ProductionOrders.Add(po); await db.SaveChangesAsync(); s.OrderId = po.Id;
            var disp = sp.GetRequiredService<DispatchService>();
            await disp.DispatchAsync(await db.ProductionOrders.Include(p => p.Operations).Include(p => p.Lines).Include(p => p.Outputs).FirstAsync(p => p.Id == po.Id), new DispatchOptions(0, false));
            var job = await db.WorkJobs.FirstAsync(j => j.ProductionOrderId == po.Id); s.JobId = job.Id; s.LotNo = job.LotNo!;
            if (running) await disp.StartAsync(job.Id);
            return 0;
        });
        return s;
    }

    private Task ReportAsync(S s, decimal good, decimal scrap = 0, decimal minutes = 10) => With(async (sp, _) => { await sp.GetRequiredService<DispatchService>().ReportAsync(s.JobId, good, scrap, minutes, 1, false, null); return 0; });

    // ------------------------------------------------------------------ bảo trì theo giờ chạy
    [Fact]
    public async Task HourPlans_RunHoursFromOutput_DueStates_AndCompletionResetsBaseline()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("M1");
        await _f.WithDbAsync(async db =>
        {
            var e = await db.Equipments.FindAsync(s.Eq.Id); e!.InitialRunHours = 40;
            db.MaintenancePlans.Add(new MaintenancePlan { Code = "KH-" + s.Tag, EquipmentId = s.Eq.Id, Title = "Thay dầu", Kind = MaintenanceKind.Preventive, IntervalDays = 365, NextDueDate = DateTime.Today.AddDays(300), IntervalHours = 100, Status = MaintenancePlanStatus.Active, Checklist = "Xả dầu cũ\nThay lọc\nChâm dầu mới" });
            await db.SaveChangesAsync(); return 0;
        });
        Task<HourDue> Row() => With(async (sp, _) => (await sp.GetRequiredService<MesMaintenanceService>().HourPlansAsync()).Single(h => h.Plan.EquipmentId == s.Eq.Id));
        var r0 = await Row();                                                                    // 40 giờ ban đầu, chưa có sản lượng
        Assert.Equal(40m, r0.Hours); Assert.Equal(60m, r0.Remaining); Assert.Equal("ok", r0.State);
        await ReportAsync(s, 5, 0, 3000);                                                        // 3.000 phút = 50 giờ máy
        var r1 = await Row(); Assert.Equal(90m, r1.Hours); Assert.Equal(10m, r1.Remaining); Assert.Equal("due", r1.State);
        await ReportAsync(s, 5, 0, 1200);                                                        // thêm 20 giờ → vượt chu kỳ
        var r2 = await Row(); Assert.Equal(110m, r2.Hours); Assert.Equal(-10m, r2.Remaining); Assert.Equal("overdue", r2.State); Assert.Null(r2.OpenOrderId);
        // lập phiếu: chép danh mục công việc; không lập trùng khi đã có phiếu mở
        var order = await With((sp, _) => sp.GetRequiredService<MesMaintenanceService>().CreateFromPlanAsync(r2.Plan.Id));
        Assert.Equal(MaintenanceStatus.Approved, order.Status); Assert.Equal(3, await _f.WithDbAsync(db => db.MaintenanceTasks.CountAsync(t => t.MaintenanceOrderId == order.Id))); Assert.Contains("giờ chạy", order.RequestedBy);
        await Assert.ThrowsAsync<BusinessException>(() => With((sp, _) => sp.GetRequiredService<MesMaintenanceService>().CreateFromPlanAsync(r2.Plan.Id)));
        Assert.Equal(order.Id, (await Row()).OpenOrderId);
        // hoàn thành phiếu → mốc giờ chạy mới, kế hoạch trở lại còn hạn
        await With(async (sp, db) =>
        {
            var m = sp.GetRequiredService<MaintenanceService>(); var o = await db.MaintenanceOrders.Include(x => x.Tasks).FirstAsync(x => x.Id == order.Id);
            await m.StartAsync(o); foreach (var t in o.Tasks) t.Done = true; await db.SaveChangesAsync();
            await m.CompleteAsync(o, null, "Đã thay dầu", 2, 100000, 0, null, "Thợ A"); return 0;
        });
        var plan = await _f.WithDbAsync(db => db.MaintenancePlans.FirstAsync(p => p.EquipmentId == s.Eq.Id));
        Assert.Equal(110m, plan.HoursAtLastDone);
        var r3 = await Row(); Assert.Equal(0m, r3.SinceLast); Assert.Equal(100m, r3.Remaining); Assert.Equal("ok", r3.State);
        // kế hoạch ngừng hoặc chu kỳ 0 thì không xuất hiện
        await _f.WithDbAsync(async db => { await db.MaintenancePlans.Where(p => p.Id == plan.Id).ExecuteUpdateAsync(x => x.SetProperty(p => p.IntervalHours, 0m)); return 0; });
        Assert.DoesNotContain(await With((sp, _) => sp.GetRequiredService<MesMaintenanceService>().HourPlansAsync()), h => h.Plan.Id == plan.Id);
    }

    // ------------------------------------------------------------------ sự cố dừng máy → sửa chữa đột xuất
    [Fact]
    public async Task Breakdown_StopFromShopFloor_CreatesLinkedRepairOrder_AndSyncsDowntimeOnResume()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("M2");
        var hong = (await _f.WithDbAsync(db => db.DowntimeReasons.FirstAsync(r => r.Code == "HONG-CO"))).Id; var vat = (await _f.WithDbAsync(db => db.DowntimeReasons.FirstAsync(r => r.Code == "THIEU-NVL"))).Id;
        var t0 = DateTime.Now.AddMinutes(-90);
        await With(async (sp, _) => { await sp.GetRequiredService<ShopFloorService>().StopAsync(s.Line.Id, hong, t0); return 0; });
        await With(async (sp, _) => { await sp.GetRequiredService<ShopFloorService>().StopAsync(s.Line.Id, hong, t0); return 0; });   // gửi lại: không tạo thêm
        var orders = await _f.WithDbAsync(db => db.MaintenanceOrders.Where(o => o.EquipmentId == s.Eq.Id).ToListAsync());
        var o = Assert.Single(orders); Assert.Equal(MaintenanceKind.Breakdown, o.Kind); Assert.Equal(MaintenancePriority.Urgent, o.Priority); Assert.NotNull(o.ResourceStatusLogId); Assert.Equal(t0, o.ReportedAt); Assert.Contains("PL" + s.Tag, o.Symptom);
        Assert.True(await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES" && n.Title.Contains(o.Number))) > 0);
        // máy chạy lại → thời gian dừng của phiếu theo thực tế
        await With(async (sp, _) => { await sp.GetRequiredService<ShopFloorService>().ResumeAsync(s.Line.Id, t0.AddMinutes(75)); return 0; });
        Assert.Equal(1.25m, (await _f.WithDbAsync(db => db.MaintenanceOrders.FindAsync(o.Id).AsTask()))!.DowntimeHours);
        // nguyên nhân không thuộc nhóm hỏng máy thì không lập phiếu
        await With(async (sp, _) => { await sp.GetRequiredService<ShopFloorService>().StopAsync(s.Line.Id, vat, DateTime.Now.AddMinutes(-10)); return 0; });
        Assert.Single(await _f.WithDbAsync(db => db.MaintenanceOrders.Where(x => x.EquipmentId == s.Eq.Id).ToListAsync()));
        // danh sách sự cố hiển thị phiếu; lập thủ công cho sự cố đang chạy trả lỗi
        var rows = await With((sp, _) => sp.GetRequiredService<MesMaintenanceService>().BreakdownsAsync(DateTime.Today.AddDays(-1), DateTime.Today));
        Assert.Contains(rows, r => r.Order?.Id == o.Id && r.Equipment?.Id == s.Eq.Id);
        var running = await _f.WithDbAsync(db => db.ResourceStatusLogs.FirstAsync(l => l.WorkCenterId == s.Line.Id && l.DowntimeReasonId == vat));
        var manual = await With((sp, _) => sp.GetRequiredService<MesMaintenanceService>().RepairFromDowntimeAsync(running.Id));   // lập thủ công cho một sự cố dừng máy bất kỳ
        Assert.Equal(running.Id, manual!.ResourceStatusLogId); Assert.Equal(manual.Id, (await With((sp, _) => sp.GetRequiredService<MesMaintenanceService>().RepairFromDowntimeAsync(running.Id)))!.Id);
    }

    [Fact]
    public async Task Breakdown_LineWithoutEquipment_ReturnsNull_NotError()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("M3", withEquipment: false);
        var hong = (await _f.WithDbAsync(db => db.DowntimeReasons.FirstAsync(r => r.Code == "HONG-DIEN"))).Id;
        await With(async (sp, _) => { await sp.GetRequiredService<ShopFloorService>().StopAsync(s.Line.Id, hong, DateTime.Now.AddMinutes(-5)); return 0; });
        var log = await _f.WithDbAsync(db => db.ResourceStatusLogs.FirstAsync(l => l.WorkCenterId == s.Line.Id));
        Assert.Null(await With((sp, _) => sp.GetRequiredService<MesMaintenanceService>().RepairFromDowntimeAsync(log.Id)));
        Assert.Empty(await _f.WithDbAsync(db => db.MaintenanceOrders.Where(o => o.ResourceStatusLogId == log.Id).ToListAsync()));
    }

    // ------------------------------------------------------------------ kiểm soát tài liệu
    [Fact]
    public async Task Docs_VersionsApprovalSegregation_AndSopGating()
    {
        if (!_f.Enabled) return;
        await _f.WithDbAsync(async db => { await db.Sops.ExecuteUpdateAsync(x => x.SetProperty(o => o.IsActive, false)); return 0; });   // bỏ SOP mẫu để kiểm tra riêng kịch bản
        var s = await SetupAsync("D1", running: false);
        var op = "Gia cong " + s.Tag;
        var sopId = await With(async (sp, _) => (await sp.GetRequiredService<SopService>().SaveAsync(null, new Sop { Code = "DS" + s.Tag, Title = "SOP gắn tài liệu", OperationName = op, EffectiveFrom = DateTime.Today.AddDays(-3) }, "Bước 1\nBước 2")).Id);
        Assert.NotNull(await With((sp, _) => sp.GetRequiredService<SopService>().FindAsync(s.Fg.Id, s.Line.Id, op)));        // chưa gắn tài liệu: dùng bình thường
        var qc = await _f.LoginAsync("qc"); var dir = await _f.LoginAsync("director"); var sx = await _f.LoginAsync("sanxuat");
        Task<HttpResponseMessage> Post(HttpClient c, string page, string url, params (string, string)[] d) => _f.PostAsync(c, page, url, d);
        var code = "BV-" + s.Tag;
        var r = await Post(qc, "/Docs/Edit", "/Docs/Save", ("Code", code), ("Title", "Bản vẽ khung"), ("Version", "1"), ("Kind", "1"), ("SopId", sopId.ToString()), ("Link", "\\\\fs\\bv\\khung-v1.pdf"));
        Assert.True(r.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Found);
        var d1 = await _f.WithDbAsync(db => db.ControlledDocs.FirstAsync(x => x.Code == code && x.Version == 1));
        Assert.Equal(ControlledDocStatus.Draft, d1.Status); Assert.Equal("Hồ Thị Lan", d1.AuthorName);
        // SOP gắn tài liệu chưa có phiên bản hiệu lực → không hiển thị tại xưởng
        Assert.Null(await With((sp, _) => sp.GetRequiredService<SopService>().FindAsync(s.Fg.Id, s.Line.Id, op)));
        // gửi duyệt; người soạn (không phải quản trị) không tự duyệt; người không có quyền duyệt bị chặn
        await Post(qc, $"/Docs/Details/{d1.Id}", $"/Docs/Submit/{d1.Id}");
        Assert.Equal(ControlledDocStatus.Pending, (await _f.WithDbAsync(db => db.ControlledDocs.FindAsync(d1.Id).AsTask()))!.Status);
        await Post(qc, $"/Docs/Details/{d1.Id}", $"/Docs/Approve/{d1.Id}", ("effectiveFrom", DateTime.Today.ToString("yyyy-MM-dd")));
        Assert.Equal(ControlledDocStatus.Pending, (await _f.WithDbAsync(db => db.ControlledDocs.FindAsync(d1.Id).AsTask()))!.Status);
        await Post(sx, "/Docs", $"/Docs/Approve/{d1.Id}", ("effectiveFrom", DateTime.Today.ToString("yyyy-MM-dd")));
        Assert.Equal(ControlledDocStatus.Pending, (await _f.WithDbAsync(db => db.ControlledDocs.FindAsync(d1.Id).AsTask()))!.Status);
        await Post(dir, $"/Docs/Details/{d1.Id}", $"/Docs/Approve/{d1.Id}", ("effectiveFrom", DateTime.Today.ToString("yyyy-MM-dd")));
        var ap = await _f.WithDbAsync(db => db.ControlledDocs.FindAsync(d1.Id).AsTask()); Assert.Equal(ControlledDocStatus.Approved, ap!.Status); Assert.Equal("Trần Quốc Bảo", ap.ApprovedByName); Assert.True(ap.EffectiveNow);
        Assert.NotNull(await With((sp, _) => sp.GetRequiredService<SopService>().FindAsync(s.Fg.Id, s.Line.Id, op)));        // hiệu lực → SOP hiển thị
        // phiên bản mới: chỉ một bản đang soạn; duyệt bản mới thì bản cũ hết hiệu lực từ ngày liền trước
        await Post(qc, $"/Docs/Details/{d1.Id}", $"/Docs/NewVersion/{d1.Id}");
        var d2 = await _f.WithDbAsync(db => db.ControlledDocs.FirstAsync(x => x.Code == code && x.Version == 2)); Assert.Equal(ControlledDocStatus.Draft, d2.Status);
        await Assert.ThrowsAsync<BusinessException>(() => With(async (sp, _) => { await sp.GetRequiredService<DocControlService>().NewVersionAsync(d1.Id); return 0; }));
        await _f.WithDbAsync(async db => { var d = await db.ControlledDocs.FindAsync(d2.Id); d!.Link = "\\\\fs\\bv\\khung-v2.pdf"; d.Note = "Đổi kích thước"; await db.SaveChangesAsync(); return 0; });
        await Post(qc, $"/Docs/Details/{d2.Id}", $"/Docs/Submit/{d2.Id}");
        await Post(dir, $"/Docs/Details/{d2.Id}", $"/Docs/Approve/{d2.Id}", ("effectiveFrom", DateTime.Today.AddDays(1).ToString("yyyy-MM-dd")));
        var old = await _f.WithDbAsync(db => db.ControlledDocs.FindAsync(d1.Id).AsTask()); Assert.Equal(DateTime.Today, old!.EffectiveTo);
        Assert.Equal(1, (await With((sp, _) => sp.GetRequiredService<DocControlService>().EffectiveAsync(code, DateTime.Today)))!.Version);
        Assert.Equal(2, (await With((sp, _) => sp.GetRequiredService<DocControlService>().EffectiveAsync(code, DateTime.Today.AddDays(1))))!.Version);
        // từ chối cần lý do
        await Post(qc, "/Docs", "/Docs/Save", ("Code", "TC-" + s.Tag), ("Title", "Tiêu chuẩn"), ("Version", "1"), ("Kind", "4"), ("Note", "Nội dung"));
        var d3 = await _f.WithDbAsync(db => db.ControlledDocs.FirstAsync(x => x.Code == "TC-" + s.Tag)); await Post(qc, "/Docs", $"/Docs/Submit/{d3.Id}");
        await Assert.ThrowsAsync<BusinessException>(() => With(async (sp, _) => { await sp.GetRequiredService<DocControlService>().RejectAsync(d3.Id, " "); return 0; }));
        await Post(dir, "/Docs", $"/Docs/Reject/{d3.Id}", ("reason", "Thiếu phụ lục"));
        var rj = await _f.WithDbAsync(db => db.ControlledDocs.FindAsync(d3.Id).AsTask()); Assert.Equal(ControlledDocStatus.Rejected, rj!.Status); Assert.Equal("Thiếu phụ lục", rj.RejectReason);
        // ngừng hiệu lực → SOP gắn kèm bị ẩn
        await With(async (sp, _) => { await sp.GetRequiredService<DocControlService>().ObsoleteAsync(d2.Id); return 0; });
        await _f.WithDbAsync(async db => { await db.ControlledDocs.Where(x => x.Id == d1.Id).ExecuteUpdateAsync(x => x.SetProperty(d => d.Status, ControlledDocStatus.Obsolete)); return 0; });
        Assert.Null(await With((sp, _) => sp.GetRequiredService<SopService>().FindAsync(s.Fg.Id, s.Line.Id, op)));
    }

    // ------------------------------------------------------------------ hồ sơ lô điện tử
    [Fact]
    public async Task Ebr_CompilesRecord_ChecksSigningConditions_AndDetectsChangesAfterSign()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("E1");
        await ReportAsync(s, 90, 10, 120);
        await _f.WithDbAsync(async db => { db.ProcessSpecs.Add(new ProcessSpec { WorkCenterId = s.Line.Id, Parameter = "Nhiệt độ E1", MinValue = 10, MaxValue = 20 }); await db.SaveChangesAsync(); return 0; });
        await With((sp, _) => sp.GetRequiredService<ShopFloorService>().RecordParameterAsync(s.JobId, s.Line.Id, "Nhiệt độ E1", 15, null, "e-1"));
        await With((sp, _) => sp.GetRequiredService<ShopFloorService>().RecordParameterAsync(s.JobId, s.Line.Id, "Nhiệt độ E1", 25, null, "e-2"));   // ngoài giới hạn
        var rec = await With((sp, _) => sp.GetRequiredService<EbrService>().CompileAsync(s.OrderId));
        Assert.Equal(s.OrderNo, rec.Order.Number); Assert.Equal("B-" + s.Fg.Code, rec.BomCode); Assert.Single(rec.Jobs); Assert.Equal(s.LotNo, rec.Jobs[0].LotNo); Assert.Single(rec.Outputs); Assert.Equal(2, rec.Readings.Count); Assert.Equal(1, rec.Readings.Count(x => x.OutOfSpec));
        Assert.Null(rec.Approval); Assert.Equal(64, rec.Hash.Length);
        Assert.Contains(rec.Checks, c => !c.Ok && c.Blocking && c.Text.Contains("hoàn thành"));                        // lệnh chưa hoàn thành
        Assert.Contains(rec.Checks, c => !c.Ok && c.Blocking && c.Text.Contains("lệnh việc"));
        var ex = await Assert.ThrowsAsync<BusinessException>(() => With((sp, _) => sp.GetRequiredService<EbrService>().SignAsync(s.OrderId, "ok")));
        Assert.Contains("Chưa đủ điều kiện", ex.Message);
        // hoàn thành lệnh việc và lệnh; còn sai lệch CCP mở thì chưa ký được
        await With(async (sp, _) => { await sp.GetRequiredService<DispatchService>().ReportAsync(s.JobId, 0, 0, 0, 1, true, null); return 0; });
        await _f.WithDbAsync(async db =>
        {
            var po = await db.ProductionOrders.FindAsync(s.OrderId); po!.Status = ProductionStatus.Completed; po.CompletedQty = 90; po.CompletedDate = DateTime.Today;
            db.CcpDeviations.Add(new CcpDeviation { ProductionOrderId = s.OrderId, WorkJobId = s.JobId, WorkCenterId = s.Line.Id, LotNo = s.LotNo, Parameter = "Nhiệt độ E1", Value = 25, Limit = "10 … 20", Open = true });
            await db.SaveChangesAsync(); return 0;
        });
        Assert.Contains((await With((sp, _) => sp.GetRequiredService<EbrService>().CompileAsync(s.OrderId))).Checks, c => !c.Ok && c.Blocking && c.Text.Contains("CCP"));
        await _f.WithDbAsync(async db => { await db.CcpDeviations.Where(d => d.ProductionOrderId == s.OrderId).ExecuteUpdateAsync(x => x.SetProperty(d => d.Open, false).SetProperty(d => d.Decision, CcpDecision.Release)); return 0; });
        // có thông số ngoài giới hạn: bắt buộc nhận xét
        await Assert.ThrowsAsync<BusinessException>(() => With((sp, _) => sp.GetRequiredService<EbrService>().SignAsync(s.OrderId, " ")));
        var ap = await With((sp, _) => sp.GetRequiredService<EbrService>().SignAsync(s.OrderId, "Đã xem xét thông số ngoài giới hạn"));
        var signed = await With((sp, _) => sp.GetRequiredService<EbrService>().CompileAsync(s.OrderId));
        Assert.NotNull(signed.Approval); Assert.Equal(ap.DataHash, signed.Hash); Assert.False(signed.ChangedAfterSign);
        await Assert.ThrowsAsync<BusinessException>(() => With((sp, _) => sp.GetRequiredService<EbrService>().SignAsync(s.OrderId, "lại")));       // đã ký, dữ liệu không đổi
        // dữ liệu đổi sau khi ký → phát hiện, được ký lại
        await _f.WithDbAsync(async db => { db.ProductionOutputs.Add(new ProductionOutput { ProductionOrderId = s.OrderId, WorkCenterId = s.Line.Id, GoodQty = 1, Shift = "Ca 1", Date = DateTime.Today }); await db.SaveChangesAsync(); return 0; });
        var changed = await With((sp, _) => sp.GetRequiredService<EbrService>().CompileAsync(s.OrderId));
        Assert.True(changed.ChangedAfterSign); Assert.NotEqual(ap.DataHash, changed.Hash);
        await With((sp, _) => sp.GetRequiredService<EbrService>().SignAsync(s.OrderId, "Đã xem xét lại"));
        Assert.False((await With((sp, _) => sp.GetRequiredService<EbrService>().CompileAsync(s.OrderId))).ChangedAfterSign);
        Assert.Equal(2, await _f.WithDbAsync(db => db.EbrApprovals.CountAsync(a => a.ProductionOrderId == s.OrderId)));
    }

    // ------------------------------------------------------------------ OEE và báo cáo
    [Fact]
    public async Task Oee_ComputesAvailabilityPerformanceQuality_ExcludingPlannedStops()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("O1");
        var hong = (await _f.WithDbAsync(db => db.DowntimeReasons.FirstAsync(r => r.Code == "HONG-CO"))).Id; var bt = (await _f.WithDbAsync(db => db.DowntimeReasons.FirstAsync(r => r.Code == "BT-KH"))).Id;
        var d = DateTime.Today;
        await _f.WithDbAsync(async db =>
        {
            db.ResourceStatusLogs.Add(new ResourceStatusLog { WorkCenterId = s.Line.Id, State = ResourceState.Down, DowntimeReasonId = hong, Reason = "Hỏng", StartedAt = d.AddHours(8), EndedAt = d.AddHours(9) });                    // 60 phút ngoài kế hoạch
            db.ResourceStatusLogs.Add(new ResourceStatusLog { WorkCenterId = s.Line.Id, State = ResourceState.Maintenance, DowntimeReasonId = bt, Reason = "Bảo trì", StartedAt = d.AddHours(10), EndedAt = d.AddHours(10.5) });    // 30 phút theo kế hoạch
            await db.SaveChangesAsync(); return 0;
        });
        await ReportAsync(s, 50, 10, 390);
        var row = (await With((sp, _) => sp.GetRequiredService<AnalyticsService>().OeeAsync(d, d, "active", s.Line.Id))).Single();
        Assert.Equal(480m, row.BaseMinutes); Assert.Equal(30m, row.PlannedStops); Assert.Equal(450m, row.PlannedMinutes); Assert.Equal(60m, row.UnplannedMinutes); Assert.Equal(390m, row.RunMinutes);
        Assert.Equal(360m, row.IdealMinutes);                                                                          // 60 SP ÷ 10 SP/giờ
        Assert.Equal(390m / 450m, row.Availability, 4); Assert.Equal(360m / 390m, row.Performance, 4); Assert.Equal(50m / 60m, row.Quality, 4);
        Assert.Equal(0.8m * 50m / 60m, row.Oee, 4);                                                                    // = 0,6667
        var trend = await With((sp, _) => sp.GetRequiredService<AnalyticsService>().OeeTrendAsync(s.Line.Id, d.AddDays(-2), d));
        var day = Assert.Single(trend); Assert.Equal(d, day.Day); Assert.Equal(row.Oee, day.Oee, 4);
        // chuyền không hoạt động trong kỳ thì không xuất hiện; chế độ lịch tính mọi ngày làm việc
        Assert.Empty(await With((sp, _) => sp.GetRequiredService<AnalyticsService>().OeeAsync(d.AddDays(-30), d.AddDays(-20), "active", s.Line.Id)));
        var cal = (await With((sp, _) => sp.GetRequiredService<AnalyticsService>().OeeAsync(d.AddDays(-6), d, "calendar", s.Line.Id))).Single();
        Assert.Equal(6 * 480m, cal.BaseMinutes);                                                                       // 7 ngày trừ Chủ nhật
        Assert.True(cal.Availability > row.Availability);
        // hiệu suất không vượt 100%
        var fast = await SetupAsync("O2"); await ReportAsync(fast, 100, 0, 60);
        Assert.Equal(1m, (await With((sp, _) => sp.GetRequiredService<AnalyticsService>().OeeAsync(d, d, "active", fast.Line.Id))).Single().Performance);
    }

    [Fact]
    public async Task OutputReport_ComparesPlanWithActual_ByLineShiftProduct()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("O3");
        await ReportAsync(s, 40, 5, 60);
        foreach (var dim in new[] { "line", "shift", "product" })
        {
            var rows = await With((sp, _) => sp.GetRequiredService<AnalyticsService>().OutputAsync(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1), dim));
            var key = dim == "line" ? "PLO3" : dim == "product" ? "PFO3" : null;
            var row = key != null ? rows.Single(r => r.Key.Contains(key)) : rows.First(r => r.Good >= 40);
            Assert.True(row.Planned >= 100); Assert.True(row.Good >= 40); Assert.True(row.Jobs >= 1);
            if (key != null) { Assert.Equal(100m, row.Planned); Assert.Equal(40m, row.Good); Assert.Equal(5m, row.Scrap); Assert.Equal(0.4m, row.Attainment); Assert.Equal(5m / 45m, row.ScrapRate, 4); Assert.Equal(60m, row.ActualMinutes); }
        }
    }

    [Fact]
    public async Task Pareto_SortsByDowntime_WithCumulativeShare_AndSvg()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("O4");
        var rs = await _f.WithDbAsync(db => db.DowntimeReasons.Where(r => r.Code == "HONG-CO" || r.Code == "THIEU-NVL" || r.Code == "DOI-MA").ToDictionaryAsync(r => r.Code, r => r.Id));
        var d = DateTime.Today;
        await _f.WithDbAsync(async db =>
        {
            void L(string code, double from, double to) => db.ResourceStatusLogs.Add(new ResourceStatusLog { WorkCenterId = s.Line.Id, State = ResourceState.Down, DowntimeReasonId = rs[code], Reason = code, StartedAt = d.AddHours(from), EndedAt = d.AddHours(to) });
            L("HONG-CO", 1, 3); L("THIEU-NVL", 4, 5); L("DOI-MA", 6, 6.5); L("HONG-CO", 7, 8);   // hỏng cơ 180 phút (2 lần), thiếu NVL 60, đổi mã 30
            await db.SaveChangesAsync(); return 0;
        });
        var p = (await With((sp, _) => sp.GetRequiredService<AnalyticsService>().ParetoAsync(d, d, "reason"))).Where(x => x.Name.Contains("Hỏng cơ") || x.Name.Contains("nguyên vật liệu") || x.Name.Contains("Đổi mã")).ToList();
        var top = p.OrderByDescending(x => x.Minutes).First(); Assert.Contains("Hỏng cơ", top.Name); Assert.True(top.Minutes >= 180m); Assert.True(top.Count >= 2);
        var all = await With((sp, _) => sp.GetRequiredService<AnalyticsService>().ParetoAsync(d, d, "reason"));
        Assert.Equal(1m, all.Last().Cumulative, 3); Assert.Equal(all.Select(x => x.Minutes).OrderByDescending(m => m), all.Select(x => x.Minutes)); Assert.Equal(1m, all.Sum(x => x.Share), 3);
        var eq = await With((sp, _) => sp.GetRequiredService<AnalyticsService>().ParetoAsync(d, d, "equipment"));
        Assert.Contains(eq, x => x.Name.Contains("PLO4") && x.Minutes == 270m);
        var svg = AnalyticsService.ParetoSvg(all); Assert.Contains("<rect", svg); Assert.Contains("<polyline", svg); Assert.Equal("", AnalyticsService.ParetoSvg(new List<ParetoItem>()));
        // thời gian dừng bị cắt theo khoảng đã chọn
        await _f.WithDbAsync(async db => { db.ResourceStatusLogs.Add(new ResourceStatusLog { WorkCenterId = s.Line.Id, State = ResourceState.Down, Reason = "Qua đêm", StartedAt = d.AddDays(-1).AddHours(23), EndedAt = d.AddHours(1) }); await db.SaveChangesAsync(); return 0; });
        var clipped = await With((sp, _) => sp.GetRequiredService<AnalyticsService>().ParetoAsync(d, d, "reason")); Assert.Equal(60m, clipped.First(x => x.Name == "Qua đêm").Minutes);
    }

    [Fact]
    public async Task QualityReport_ComputesFpyRtyAndInspectionPassRates()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("O5");
        await _f.WithDbAsync(async db =>
        {
            var op1 = await db.ProductionOperations.FirstAsync(o => o.ProductionOrderId == s.OrderId);
            var op2 = new ProductionOperation { ProductionOrderId = s.OrderId, Seq = 2, Name = "Lap rap O5", WorkCenterId = s.Line.Id, PlannedMinutes = 10 }; db.ProductionOperations.Add(op2); await db.SaveChangesAsync();
            db.ProductionOutputs.Add(new ProductionOutput { ProductionOrderId = s.OrderId, ProductionOperationId = op1.Id, WorkCenterId = s.Line.Id, GoodQty = 90, ScrapQty = 10, Shift = "Ca 1", Date = DateTime.Today });
            db.ProductionOutputs.Add(new ProductionOutput { ProductionOrderId = s.OrderId, ProductionOperationId = op2.Id, WorkCenterId = s.Line.Id, GoodQty = 95, ScrapQty = 5, Shift = "Ca 1", Date = DateTime.Today });
            foreach (var (res, rej) in new[] { (QcResult.Pass, 0m), (QcResult.Pass, 0m), (QcResult.Fail, 5m), (QcResult.Conditional, 2m) })
                db.QcInspections.Add(new QcInspection { Number = $"KCS-O5-{Guid.NewGuid().ToString("N")[..6]}", Stage = QcStage.Outgoing, ItemId = s.Fg.Id, LotQty = 50, RejectedQty = rej, Result = res, Status = QcStatus.Completed, Date = DateTime.Today });
            await db.SaveChangesAsync(); return 0;
        });
        var q = await With((sp, _) => sp.GetRequiredService<AnalyticsService>().QualityAsync(DateTime.Today, DateTime.Today));
        var a = q.Operations.Single(o => o.Operation == "Gia cong O5"); Assert.Equal(0.9m, a.Fpy); Assert.Equal(90m, a.Good);
        Assert.Equal(95m / 100m, q.Operations.Single(o => o.Operation == "Lap rap O5").Fpy);
        var rty = q.Orders.Single(o => o.Order.Id == s.OrderId); Assert.Equal(0.9m * 0.95m, rty.Rty, 4); Assert.Equal(2, rty.Operations);
        var og = q.Inspections.Single(i => i.Stage == QcStage.Outgoing); Assert.True(og.Total >= 4 && og.Pass >= 2 && og.Fail >= 1 && og.Conditional >= 1);
        Assert.Equal((decimal)og.Pass / og.Total, og.FirstPassRate); Assert.Equal(og.RejectedQty / og.LotQty, og.DefectRate);
        Assert.True(q.Operations.First().Fpy <= q.Operations.Last().Fpy);                                               // sắp theo FPY tăng dần
    }

    // ------------------------------------------------------------------ Andon
    [Fact]
    public async Task Andon_CallsAreDeduplicated_AckedResolved_AndShownOnBoard()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("A1");
        await ReportAsync(s, 30);
        var before = await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES" && n.Title.Contains("PLA1")));
        var c1 = await With((sp, _) => sp.GetRequiredService<AndonService>().RaiseAsync(s.Line.Id, AndonKind.Maintenance, "Máy kêu to", "an-1"));
        var c2 = await With((sp, _) => sp.GetRequiredService<AndonService>().RaiseAsync(s.Line.Id, AndonKind.Maintenance, "lại", "an-2"));
        Assert.Equal(c1.Id, c2.Id);                                                                                    // đã có cuộc gọi cùng loại đang chờ
        var c3 = await With((sp, _) => sp.GetRequiredService<AndonService>().RaiseAsync(s.Line.Id, AndonKind.Quality, null, null)); Assert.NotEqual(c1.Id, c3.Id);
        Assert.Equal(c1.Id, (await With((sp, _) => sp.GetRequiredService<AndonService>().RaiseAsync(s.Line.Id, AndonKind.Supervisor, null, "an-1"))).Id);   // cùng mã giao dịch
        Assert.True(await _f.WithDbAsync(db => db.Notifications.CountAsync(n => n.Source == "MES" && n.Title.Contains("PLA1"))) > before);
        var board = await With((sp, _) => sp.GetRequiredService<AndonService>().BoardAsync());
        var line = board.Lines.Single(l => l.Center.Id == s.Line.Id);
        Assert.Equal(ResourceState.Running, line.State); Assert.Equal(2, line.Calls.Count); Assert.Equal(30m, line.Good); Assert.Equal(100m, line.Plan); Assert.True(line.TodayTarget == 100m || line.TodayTarget == 0m);   // 0 nếu ca đêm bắt đầu từ hôm trước Assert.Equal(30m, line.TodayGood);
        Assert.True(board.OpenCalls >= 2 && board.Running >= 1);
        // lọc theo xưởng được phép
        var other = await With((sp, _) => sp.GetRequiredService<AndonService>().BoardAsync(new HashSet<int> { s.Line.Id })); Assert.Single(other.Lines);
        await With(async (sp, _) => { var a = sp.GetRequiredService<AndonService>(); await a.AckAsync(c1.Id); await a.AckAsync(c1.Id); return 0; });
        var acked = await _f.WithDbAsync(db => db.AndonCalls.FindAsync(c1.Id).AsTask()); Assert.NotNull(acked!.AckedAt);
        await With(async (sp, _) => { await sp.GetRequiredService<AndonService>().ResolveAsync(c1.Id); await sp.GetRequiredService<AndonService>().ResolveAsync(c3.Id); return 0; });
        await Assert.ThrowsAsync<BusinessException>(() => With(async (sp, _) => { await sp.GetRequiredService<AndonService>().AckAsync(c1.Id); return 0; }));
        Assert.Empty((await With((sp, _) => sp.GetRequiredService<AndonService>().BoardAsync())).Lines.Single(l => l.Center.Id == s.Line.Id).Calls);
        // gọi từ màn hình xưởng (đồng bộ offline), chống trùng
        var act = new ShopAction("an-9", "andon", null, s.Line.Id, 0, 0, 0, 1, false, null, null, 0, "3", 0, DateTime.Now, "Hết vật tư");
        var res = await With((sp, _) => sp.GetRequiredService<ShopFloorService>().SyncAsync(new[] { act, act })); Assert.All(res, r => Assert.True(r.Ok, r.Message));
        var made = await _f.WithDbAsync(db => db.AndonCalls.Where(c => c.WorkCenterId == s.Line.Id && c.ResolvedAt == null).ToListAsync());
        var m = Assert.Single(made); Assert.Equal(AndonKind.Material, m.Kind); Assert.Equal("Hết vật tư", m.Message);
    }

    // ------------------------------------------------------------------ tích hợp ERP
    [Fact]
    public async Task Integration_Reconciliation_FlagsMismatchesBetweenMesAndErp()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("I1");
        await ReportAsync(s, 60, 0, 30);
        await _f.WithDbAsync(async db =>
        {
            var po = await db.ProductionOrders.FindAsync(s.OrderId); po!.Status = ProductionStatus.Completed; po.CompletedQty = 50; po.CompletedDate = DateTime.Today;   // MES đạt 60, hoàn thành 50, chưa có phiếu nhập
            db.ProductionOrderLines.Add(new ProductionOrderLine { ProductionOrderId = s.OrderId, ItemId = s.Fg.Id, RequiredQty = 10, IssuedQty = 7 });   // NVL ghi 7 nhưng chưa có phiếu xuất
            await db.SaveChangesAsync(); return 0;
        });
        var row = (await With((sp, _) => sp.GetRequiredService<IntegrationService>().ReconcileAsync(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1)))).Single(r => r.Order.Id == s.OrderId);
        Assert.Equal(60m, row.MesGood); Assert.Equal(50m, row.ErpCompleted); Assert.Equal(0m, row.ErpReceived);
        Assert.Contains(row.Flags, f => f.Contains("Sản lượng MES")); Assert.Contains(row.Flags, f => f.Contains("Nhập kho")); Assert.Contains(row.Flags, f => f.Contains("NVL ghi trên lệnh"));
        var sum = await With((sp, _) => sp.GetRequiredService<IntegrationService>().SummaryAsync(DateTime.Today, DateTime.Today)); Assert.True(sum.Outputs >= 1);
        // lệnh khớp thì không có cờ: lệnh đang chạy, chưa xuất NVL
        var ok = await SetupAsync("I2"); await ReportAsync(ok, 10, 0, 10);
        var r2 = (await With((sp, _) => sp.GetRequiredService<IntegrationService>().ReconcileAsync(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1)))).Single(r => r.Order.Id == ok.OrderId);
        Assert.Empty(r2.Flags);
    }

    [Fact]
    public async Task ActualCost_UsesWorkedHoursAndMachineHours_TimesLineRates()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("C1");
        Assert.False((await With(async (sp, db) => await sp.GetRequiredService<ActualCostService>().ComputeAsync(await db.ProductionOrders.FindAsync(s.OrderId) ?? throw new Exception()))).HasMesData);   // chưa có dữ liệu MES
        await With(async (sp, _) => { await sp.GetRequiredService<DispatchService>().ReportAsync(s.JobId, 20, 0, 120, 3, false, null); return 0; });   // 2 giờ máy, 3 công nhân
        var a1 = await With(async (sp, db) => await sp.GetRequiredService<ActualCostService>().ComputeAsync(await db.ProductionOrders.FindAsync(s.OrderId) ?? throw new Exception()));
        Assert.True(a1.HasMesData); Assert.Equal(2m, a1.Hours); Assert.Equal(2m * 3 * 50000m, a1.Labor); Assert.Equal(2m * 30000m, a1.Overhead);
        // có thời gian làm việc thực tế của công nhân thì dùng thay cho số công nhân ghi nhận
        var emp = await _f.WithDbAsync(db => db.Employees.FirstAsync());
        await _f.WithDbAsync(async db => { db.WorkTimeEntries.Add(new WorkTimeEntry { EmployeeId = emp.Id, WorkJobId = s.JobId, ProductionOrderId = s.OrderId, WorkCenterId = s.Line.Id, StartAt = DateTime.Now.AddHours(-1), EndAt = DateTime.Now, Minutes = 60 }); await db.SaveChangesAsync(); return 0; });
        var a2 = await With(async (sp, db) => await sp.GetRequiredService<ActualCostService>().ComputeAsync(await db.ProductionOrders.FindAsync(s.OrderId) ?? throw new Exception()));
        Assert.Equal(50000m, a2.Labor); Assert.Equal(60000m, a2.Overhead); Assert.Contains("vào / ra việc", a2.Basis);
        // trang chi tiết lệnh điền sẵn chi phí thực tế
        var c = await _f.LoginAsync("sanxuat");
        var html = WebUtility.HtmlDecode(await c.GetStringAsync($"/Production/Details/{s.OrderId}"));
        Assert.Contains("chi phí thực tế từ MES", html); Assert.Matches(@"value=""50000(.0+)?""", html); Assert.Matches(@"value=""60000(.0+)?""", html);
    }

    // ------------------------------------------------------------------ phân quyền theo xưởng, nhật ký thay đổi
    [Fact]
    public async Task WorkshopScope_RestrictsShopAndAndon_AndAdminSeesAll()
    {
        if (!_f.Enabled) return;
        var a = await SetupAsync("W1"); var b = await SetupAsync("W2");
        var user = await _f.WithDbAsync(db => db.Users.FirstAsync(u => u.Username == "sanxuat"));
        try
        {
            var admin = await _f.LoginAsync("admin"); var sx = await _f.LoginAsync("sanxuat");
            Assert.True((await sx.GetAsync($"/Shop/State?workCenterId={b.Line.Id}")).IsSuccessStatusCode);                        // chưa gán xưởng: xem tất cả
            var r = await _f.PostAsync(admin, "/MesAdmin/Workshops", "/MesAdmin/SaveWorkshops", ("userId", user.Id.ToString()), ("workshopIds", a.Shop.Id.ToString()));
            Assert.True(r.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Found);
            Assert.Equal(1, await _f.WithDbAsync(db => db.WorkshopAccesses.CountAsync(x => x.UserId == user.Id)));
            Assert.True((await sx.GetAsync($"/Shop/State?workCenterId={a.Line.Id}")).IsSuccessStatusCode);
            var denied = await sx.GetAsync($"/Shop/State?workCenterId={b.Line.Id}"); Assert.False(denied.IsSuccessStatusCode && (denied.Content.Headers.ContentType?.MediaType ?? "").Contains("json"));
            var shopHtml = WebUtility.HtmlDecode(await sx.GetStringAsync("/Shop")); Assert.Contains("PLW1", shopHtml); Assert.DoesNotContain("PLW2", shopHtml);
            var andon = JsonDocument.Parse(await sx.GetStringAsync("/Andon/Data")).RootElement.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("code").GetString()).ToList();
            Assert.Contains("PLW1", andon); Assert.DoesNotContain("PLW2", andon);
            // đồng bộ thao tác cho chuyền ngoài phạm vi bị từ chối, hàng đợi điều độ chỉ có việc của xưởng được gán
            var tok = JsonDocument.Parse(await sx.GetStringAsync("/Shop/Token")).RootElement.GetProperty("token").GetString()!;
            var req = new HttpRequestMessage(HttpMethod.Post, "/Shop/Sync") { Content = System.Net.Http.Json.JsonContent.Create(new[] { new { uid = "ws-1", type = "report", jobId = b.JobId, workCenterId = b.Line.Id, good = 1m, scrap = 0m, minutes = 1m, workers = 1, finish = false, at = DateTime.Now } }) }; req.Headers.Add("RequestVerificationToken", tok);
            Assert.False((await sx.SendAsync(req)).IsSuccessStatusCode && (await _f.WithDbAsync(db => db.WorkJobs.FindAsync(b.JobId).AsTask()))!.GoodQty > 0);
            var queue = WebUtility.HtmlDecode(await sx.GetStringAsync("/Dispatch/Queue?all=true")); Assert.Contains("PLW1", queue); Assert.DoesNotContain("PLW2", queue);
            var adminAndon = JsonDocument.Parse(await admin.GetStringAsync("/Andon/Data")).RootElement.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("code").GetString()).ToList(); Assert.Contains("PLW2", adminAndon);
            // gỡ phân quyền → xem lại tất cả
            await _f.PostAsync(admin, "/MesAdmin/Workshops", "/MesAdmin/SaveWorkshops", ("userId", user.Id.ToString()));
            Assert.True((await sx.GetAsync($"/Shop/State?workCenterId={b.Line.Id}")).IsSuccessStatusCode);
        }
        finally { await _f.WithDbAsync(async db => { await db.WorkshopAccesses.Where(x => x.UserId == user.Id).ExecuteDeleteAsync(); return 0; }); }
    }

    [Fact]
    public async Task AuditTrail_RecordsMesDataChanges()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("U1", running: false);
        var qc = await _f.LoginAsync("qc"); var sx = await _f.LoginAsync("sanxuat");
        await _f.PostAsync(qc, "/QcMes/Holds", "/QcMes/Hold", ("itemId", s.Fg.Id.ToString()), ("lotNo", "AUD-" + s.Tag), ("reason", "kiểm thử nhật ký"));
        await _f.PostAsync(sx, "/Sop/Edit", "/Sop/Save", ("Code", "AU" + s.Tag), ("Title", "SOP audit"), ("Version", "1"), ("stepsText", "Bước 1"), ("IsActive", "true"));
        await _f.PostAsync(qc, "/Docs/Edit", "/Docs/Save", ("Code", "AUD" + s.Tag), ("Title", "Audit document"), ("Version", "1"), ("Kind", "4"), ("Note", "n"));
        await _f.PostAsync(sx, "/Dispatch", "/Dispatch/Recall", ("id", s.OrderId.ToString()));
        var logs = await _f.WithDbAsync(db => db.AuditLogs.Where(l => l.EntityType == nameof(LotHold) || l.EntityType == nameof(Sop) || l.EntityType == nameof(ControlledDoc) || l.EntityType == nameof(WorkJob)).ToListAsync());
        Assert.Contains(logs, l => l.EntityType == nameof(LotHold) && l.Action == "Tạo" && l.EntityName == "Giữ lô" && l.UserName != null);
        Assert.Contains(logs, l => l.EntityType == nameof(Sop) && l.Action == "Tạo");
        Assert.Contains(logs, l => l.EntityType == nameof(ControlledDoc) && l.Action == "Tạo");
        Assert.Contains(logs, l => l.EntityType == nameof(WorkJob) && l.Action != "Tạo");                              // thu hồi lệnh việc: đổi trạng thái
        var hold = await _f.WithDbAsync(db => db.LotHolds.FirstAsync(h => h.LotNo == "AUD-" + s.Tag));
        await _f.PostAsync(qc, "/QcMes/Holds", "/QcMes/Release", ("id", hold.Id.ToString()), ("note", "xong"));
        Assert.Contains(await _f.WithDbAsync(db => db.AuditLogs.Where(l => l.EntityType == nameof(LotHold) && l.EntityId == hold.Id.ToString()).ToListAsync()), l => l.Action != "Tạo");   // giải phóng cũng được ghi vết
    }

    // ------------------------------------------------------------------ trang
    [Fact]
    public async Task Pages_Render_ForPlantAreas()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("G1");
        var c = await _f.LoginAsync("sanxuat");
        await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "vi"), ("returnUrl", "/"));
        foreach (var url in new[] { "/MesMaint/HourPlans", "/MesMaint/Breakdowns", "/Docs", "/Docs?kind=1&status=3&q=BV", "/Docs/Edit", "/Ebr", $"/Ebr?id={s.OrderId}", $"/Ebr?number={s.OrderNo}", "/Analytics/Oee", $"/Analytics/Oee?workCenterId={s.Line.Id}&basis=calendar", "/Analytics/Output", "/Analytics/Output?dimension=shift", "/Analytics/Output?dimension=product", "/Analytics/Pareto", "/Analytics/Pareto?by=equipment", "/Analytics/Quality", "/Andon", "/Andon/Data", "/Integration", "/Shop" })
        {
            var r = await c.GetAsync(url);
            Assert.True(r.IsSuccessStatusCode, $"{url} -> {(int)r.StatusCode}");
        }
        var ebr = WebUtility.HtmlDecode(await c.GetStringAsync($"/Ebr?id={s.OrderId}")); Assert.Contains(s.OrderNo, ebr); Assert.Contains(s.LotNo, ebr); Assert.Contains("Chưa ký duyệt", ebr);
        var adm = await _f.LoginAsync("admin"); Assert.True((await adm.GetAsync("/MesAdmin/Workshops")).IsSuccessStatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await c.GetAsync("/MesAdmin/Workshops")).StatusCode);                          // chỉ quản trị
        var kd = await _f.LoginAsync("kinhdoanh");
        foreach (var url in new[] { "/Andon", "/Analytics/Oee", "/Docs", "/Ebr", "/Integration", "/MesMaint/HourPlans" }) Assert.NotEqual(HttpStatusCode.OK, (await kd.GetAsync(url)).StatusCode);
        // nhân viên sản xuất không phê duyệt / ký hồ sơ
        Assert.NotEqual(HttpStatusCode.OK, (await _f.PostAsync(c, "/Ebr", $"/Ebr/Sign/{s.OrderId}", ("remarks", "x"))).StatusCode);
        Assert.Null(await _f.WithDbAsync(db => db.EbrApprovals.FirstOrDefaultAsync(a => a.ProductionOrderId == s.OrderId)));
        // bảo dưỡng theo giờ chạy: trường nhập có trên biểu mẫu kế hoạch và hồ sơ thiết bị
        var qc = await _f.LoginAsync("admin");
        Assert.Contains("Chu kỳ theo giờ chạy", WebUtility.HtmlDecode(await qc.GetStringAsync("/MaintenancePlans/Create")));
        Assert.Contains("Giờ chạy ban đầu", WebUtility.HtmlDecode(await qc.GetStringAsync("/Equipment/Create")));
    }

    [Fact]
    public async Task Pages_AreTranslatedToEnglish()
    {
        if (!_f.Enabled) return;
        var s = await SetupAsync("G2");
        await ReportAsync(s, 20, 2, 30);
        var c = await _f.LoginAsync("sanxuat");
        await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "en"), ("returnUrl", "/"));
        var bad = new List<string>();
        try
        {
            foreach (var page in new[] { "/MesMaint/HourPlans", "/MesMaint/Breakdowns", "/Docs", "/Docs/Edit", "/Ebr", $"/Ebr?id={s.OrderId}", "/Analytics/Oee", "/Analytics/Output", "/Analytics/Pareto", "/Analytics/Quality", "/Andon", "/Integration" })
            {
                var html = WebUtility.HtmlDecode(await c.GetStringAsync(page));
                var text = Regex.Replace(Regex.Replace(html, @"<script[^>]*>.*?</script>|<style[^>]*>.*?</style>", " ", RegexOptions.Singleline), "<[^>]+>", " ");
                foreach (var w in new[] { "tài liệu", "sửa chữa", "hiệu suất", "dừng máy", "đối soát", "phân tích", "sản lượng", "thời gian", "kế hoạch" })
                {
                    var at = text.IndexOf(w, StringComparison.OrdinalIgnoreCase);
                    if (at >= 0) bad.Add($"{page}: …{Regex.Replace(text.Substring(Math.Max(0, at - 50), Math.Min(110, text.Length - Math.Max(0, at - 50))), @"\s+", " ")}…");
                }
            }
        }
        finally { await _f.PostAsync(c, "/Notifications", "/Org/Language", ("lang", "vi"), ("returnUrl", "/")); }
        Assert.True(bad.Count == 0, "Còn tiếng Việt chưa dịch:" + Environment.NewLine + string.Join(Environment.NewLine, bad));
    }
}
