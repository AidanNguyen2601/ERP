namespace ERP.Web.Services;

public record TripItem(int Id, string Route, decimal WeightKg);
public record TripVehicle(int Id, decimal CapacityKg);
public record TripGroup(int? VehicleId, string Route, List<int> Ids, decimal WeightKg, decimal CapacityKg)
{
    public bool Overloaded => CapacityKg > 0 && WeightKg > CapacityKg;
}

/// <summary>Gợi ý gom vận đơn lên xe: cùng tuyến đi chung; chọn xe nhỏ nhất đủ tải, không đủ thì xe lớn nhất rồi xếp phần còn lại sang xe kế tiếp</summary>
public static class TripPlanner
{
    public static string RouteKey(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return "(chưa có địa chỉ)";
        var parts = address.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 0 ? "(chưa có địa chỉ)" : parts[^1];
    }

    public static List<TripGroup> Plan(IEnumerable<TripItem> items, IEnumerable<TripVehicle> vehicles)
    {
        var unused = vehicles.Where(v => v.CapacityKg > 0).ToList(); var res = new List<TripGroup>();
        foreach (var route in items.GroupBy(i => i.Route, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Sum(i => i.WeightKg)))
        {
            var remaining = route.OrderByDescending(i => i.WeightKg).ToList();
            while (remaining.Count > 0)
            {
                var total = remaining.Sum(i => i.WeightKg);
                var v = unused.Where(x => x.CapacityKg >= total).OrderBy(x => x.CapacityKg).FirstOrDefault() ?? unused.OrderByDescending(x => x.CapacityKg).FirstOrDefault();
                if (v == null) { res.Add(new TripGroup(null, route.Key, remaining.Select(i => i.Id).ToList(), total, 0)); break; }
                unused.Remove(v);
                var chosen = new List<TripItem>(); decimal load = 0;
                foreach (var it in remaining) if (load + it.WeightKg <= v.CapacityKg) { chosen.Add(it); load += it.WeightKg; }
                if (chosen.Count == 0) { chosen.Add(remaining[0]); load = remaining[0].WeightKg; }   // một kiện nặng hơn tải trọng: đi riêng, đánh dấu quá tải
                res.Add(new TripGroup(v.Id, route.Key, chosen.Select(i => i.Id).ToList(), load, v.CapacityKg));
                remaining = remaining.Where(i => !chosen.Contains(i)).ToList();
            }
        }
        return res;
    }
}
