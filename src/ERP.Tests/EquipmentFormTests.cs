using System.Net;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ERP.Tests;

/// <summary>Lưu hồ sơ thiết bị qua form: trường "Model" không được làm hỏng việc nhận dữ liệu form</summary>
[Collection("erp")]
public class EquipmentFormTests
{
    private readonly ErpFixture _f;
    public EquipmentFormTests(ErpFixture f) => _f = f;

    [Fact]
    public async Task Save_WithModelField_BindsAllFields()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin");
        var code = "EQT" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var r = await _f.PostAsync(admin, "/Equipment/Create", "/Equipment/Save",
            ("Id", "0"), ("Code", code), ("Name", "Máy kiểm thử"), ("Model", "XYZ-100"), ("Manufacturer", "Hãng A"), ("Criticality", "B"), ("Status", "Running"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var e = await _f.WithDbAsync(db => db.Equipments.FirstOrDefaultAsync(x => x.Code == code));
        Assert.NotNull(e);
        Assert.Equal("Máy kiểm thử", e!.Name);
        Assert.Equal("XYZ-100", e.Model);
        Assert.Equal("Hãng A", e.Manufacturer);
    }
}
