using ERP.Web.Services.Reporting;

namespace ERP.Web.Services;

/// <summary>Vị thế ngoại tệ: phải thu, phải trả và tiền bằng ngoại tệ theo loại tiền, quy đổi theo tỷ giá ngày báo cáo; vị thế ròng cho biết rủi ro tỷ giá</summary>
public class FxPositionReport
{
    private readonly FxService _fx;
    public FxPositionReport(FxService fx) => _fx = fx;

    public async Task<ReportTable> BuildAsync(AssetQuery q)
    {
        var t = new ReportTable { Action = "Index", Title = "BÁO CÁO VỊ THẾ NGOẠI TỆ", ExportName = "Vi_the_ngoai_te", Query = q, Filters = TFilter.At, Nav = "_NoNav" };
        t.Sub.Add($"Tại ngày {q.At:dd/MM/yyyy}");
        t.Cols = new() { new("Loại tiền", FieldKind.Text), new("Khoản mục", FieldKind.Text), new("Số tiền ngoại tệ", FieldKind.Qty), new("Tỷ giá", FieldKind.Money), new("Giá trị quy đổi (VND)", FieldKind.Money), new("Giá trị ghi sổ (VND)", FieldKind.Money), new("Chênh lệch đánh giá lại", FieldKind.Money) };
        var lines = await _fx.PreviewAsync(q.At, includeUnchanged: true);
        decimal net = 0;
        foreach (var g in lines.GroupBy(l => l.Currency).OrderBy(g => g.Key))
        {
            foreach (var k in new[] { "Tiền", "Phải thu", "Phải trả" })
            {
                var ls = g.Where(l => l.Kind == k).ToList(); if (ls.Count == 0) continue;
                t.Add(new object?[] { g.Key, k, ls.Sum(l => l.FcOpen), ls.Average(l => l.Rate), ls.Sum(l => l.NewBook), ls.Sum(l => l.Book), ls.Sum(l => l.Diff) });
            }
            var fcNet = g.Sum(l => l.Kind == "Phải trả" ? -l.FcOpen : l.FcOpen); var vndNet = g.Sum(l => l.Kind == "Phải trả" ? -l.NewBook : l.NewBook); net += vndNet;
            t.Add(new object?[] { g.Key, "Vị thế ròng (tiền + phải thu − phải trả)", fcNet, g.Average(l => l.Rate), vndNet, null, null }, null, "sub");
        }
        t.Totals = new object?[] { "Tổng vị thế ròng quy đổi", null, null, null, net, null, null };
        t.Note = lines.Count == 0 ? "Không có khoản mục ngoại tệ nào còn số dư." : "Vị thế ròng dương: tỷ giá giảm sẽ gây lỗ; âm: tỷ giá tăng sẽ gây lỗ. Dùng Đánh giá tỷ giá cuối kỳ để ghi nhận chênh lệch.";
        return t;
    }
}
