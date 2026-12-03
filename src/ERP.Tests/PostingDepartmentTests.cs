using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ERP.Web.Data;
using ERP.Web.Models.Entities;
using ERP.Web.Services;
using Xunit;

namespace ERP.Tests;

[Collection("erp")]
public class PostingDepartmentTests
{
    private readonly ErpFixture _f;
    public PostingDepartmentTests(ErpFixture f) => _f = f;

    private async Task<T> Scoped<T>(Func<IServiceProvider, ErpDbContext, Task<T>> f)
    {
        using var scope = _f.Factory!.Services.CreateScope();
        return await f(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    [Fact]
    public async Task DepartmentCondition_BeatsBranch_ForDepreciation_AndPriorityIsPartnerWarehouseDepartmentBranch()
    {
        if (!_f.Enabled) return;
        var admin = await _f.LoginAsync("admin"); var tag = Guid.NewGuid().ToString("N")[..5].ToUpper(); var year = DateTime.Today.Year + 7;
        int brId = 0, deptId = 0, assetId = 0, whId = 0; var ids = new List<int>(); var deptName = "BP thu " + tag;
        string C() => "6424" + Random.Shared.Next(1000, 9999);
        var codes = new[] { C(), C(), C(), C(), C() };
        await _f.WithDbAsync(async db =>
        {
            foreach (var code in codes) { var a = new Account { Code = code, Name = "TK thu " + code, Type = AccountType.Expense, IsPostable = true, IsActive = true }; db.Accounts.Add(a); await db.SaveChangesAsync(); ids.Add(a.Id); }
            var co = await db.Companies.FirstAsync(); var br = new Branch { CompanyId = co.Id, Code = "BD" + tag, Name = "CN " + tag, IsActive = true }; db.Branches.Add(br);
            var wh = new Warehouse { Code = "WD" + tag, Name = "Kho " + tag }; db.Warehouses.Add(wh);
            var dept = new CatalogItem { Type = CatalogType.Department, Code = "BP" + tag, Name = deptName, IsActive = true }; db.CatalogItems.Add(dept); await db.SaveChangesAsync(); brId = br.Id; deptId = dept.Id; whId = wh.Id;
            var cat = await db.AssetCategories.FirstAsync();
            var fa = new FixedAsset { Code = "TD" + tag, Name = "May bo phan " + tag, CategoryId = cat.Id, Department = deptName, AcquisitionDate = new DateTime(year, 1, 1), DepreciationStartDate = new DateTime(year, 1, 1), OriginalCost = 60_000_000, UsefulLifeMonths = 60, Status = AssetStatus.InUse, BranchId = br.Id };
            db.FixedAssets.Add(fa); await db.SaveChangesAsync(); assetId = fa.Id;
            db.PostingRuleConditions.Add(new PostingRuleCondition { Key = PostingCatalog.DepExpense, Scope = PostingScope.Branch, ScopeId = br.Id, AccountId = ids[0] });
            await db.SaveChangesAsync(); return 0;
        });
        try
        {
            // chỉ có điều kiện chi nhánh: dùng TK của chi nhánh
            var html = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Posting/Period?type=depreciation&year={year}&month=2&run=true"));
            Assert.Contains(codes[0], html); Assert.DoesNotContain(codes[1], html);
            // thêm điều kiện bộ phận qua màn hình cấu hình: bộ phận thắng chi nhánh
            var add = await _f.PostAsync(admin, "/PostingRules", "/PostingRules/AddCondition", ("tx", "depreciation"), ("key", PostingCatalog.DepExpense), ("scope", "Department"), ("scopeId", deptId.ToString()), ("accountId", ids[1].ToString()));
            Assert.Equal(HttpStatusCode.Redirect, add.StatusCode);
            Assert.Contains(deptName, WebUtility.HtmlDecode(await admin.GetStringAsync("/PostingRules")));
            html = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Posting/Period?type=depreciation&year={year}&month=2&run=true"));
            Assert.Contains(codes[1], html); Assert.DoesNotContain(codes[0], html);
            Assert.Contains("Bộ phận / phòng ban", WebUtility.HtmlDecode(await admin.GetStringAsync("/PostingRules/History?tx=depreciation")));

            // thứ tự ưu tiên ở mức dịch vụ: đối tượng → kho → bộ phận → chi nhánh
            async Task<string> Resolve(int? branch, int? wh, string? dept) => await Scoped(async (sp, db) => { var acc = sp.GetRequiredService<AccountingService>(); using var _ = acc.Context(branch, wh, null, dept); return (await acc.ConditionAccountAsync(PostingCatalog.DepExpense))?.Code ?? "-"; });
            Assert.Equal(codes[0], await Resolve(brId, null, null));
            Assert.Equal(codes[1], await Resolve(brId, null, deptName));
            Assert.Equal(codes[1], await Resolve(brId, null, deptName.ToUpper()));           // không phân biệt hoa thường
            Assert.Equal(codes[0], await Resolve(brId, null, "Bo phan khac"));               // bộ phận không có điều kiện → rơi về chi nhánh
            await _f.WithDbAsync(async db => { db.PostingRuleConditions.Add(new PostingRuleCondition { Key = PostingCatalog.DepExpense, Scope = PostingScope.Warehouse, ScopeId = whId, AccountId = ids[2] }); await db.SaveChangesAsync(); return 0; });
            Assert.Equal(codes[2], await Resolve(brId, whId, deptName));                      // kho thắng bộ phận
            Assert.Equal("-", await Resolve(null, null, null));
        }
        finally
        {
            await _f.WithDbAsync(async db =>
            {
                await db.PostingRuleConditions.Where(c => ids.Contains(c.AccountId)).ExecuteDeleteAsync(); await db.FixedAssets.Where(x => x.Id == assetId).ExecuteDeleteAsync();
                await db.Branches.Where(b => b.Id == brId).ExecuteDeleteAsync(); await db.Warehouses.Where(w => w.Id == whId).ExecuteDeleteAsync(); await db.CatalogItems.Where(x => x.Id == deptId).ExecuteDeleteAsync();
                await db.Accounts.Where(a => ids.Contains(a.Id)).ExecuteDeleteAsync(); return 0;
            });
        }
    }
}
