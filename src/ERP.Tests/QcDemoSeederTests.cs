using Microsoft.EntityFrameworkCore;
using ERP.Web.Models.Entities;
using Xunit;

namespace ERP.Tests;

/// <summary>Dữ liệu mẫu quản lý chất lượng nạp được trên database mới (seeder lỗi thì chỉ ghi log và hoàn tác, nên cần kiểm tra riêng)</summary>
[Collection("erp")]
public class QcDemoSeederTests
{
    private readonly ErpFixture _f;
    public QcDemoSeederTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task ReworkNcrs_AreClosed_WithPassedReinspection()
    {
        if (!_f.Enabled) return;
        var closed = await _f.WithDbAsync(db => db.QcNonconformances
            .Where(n => n.Disposition == NcrDisposition.Rework && n.Status != NcrStatus.Open && n.ReinspectionId != null)
            .Select(n => n.ReinspectionId!.Value).ToListAsync());
        Assert.True(closed.Count >= 2, "Số NCR sửa chữa / làm lại đã đóng: " + closed.Count + " (dữ liệu mẫu QC không nạp được?)");
        var passed = await _f.WithDbAsync(db => db.QcInspections.CountAsync(i => closed.Contains(i.Id) && i.Status == QcStatus.Completed && i.Result == QcResult.Pass));
        Assert.Equal(closed.Count, passed);
    }
}
