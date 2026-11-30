namespace Stp.Core.Feasibility;

/// <summary>Status warna Gantt PPDS (mengikuti planning table SAP).</summary>
public enum GanttKind
{
    /// <summary>Sudah dikonvert STP (order 300000/400000) – abu-abu.</summary>
    Converted,
    /// <summary>Belum dikonvert, PM lengkap dari stock – biru.</summary>
    PlannedComplete,
    /// <summary>Belum dikonvert, PM belum lengkap – kuning.</summary>
    PlannedIncomplete
}

/// <param name="AvailableBefore">Stock tersisa setelah dipakai order-order sebelumnya.</param>
/// <param name="StockNow">Stock saat ini (snapshot Unrestricted + QI) material tersebut.</param>
public sealed record MaterialGap(string Component, string Description, double Need, double AvailableBefore, double StockNow = 0)
{
    public double Short => Math.Max(0, Need - Math.Max(0, AvailableBefore));
}

public sealed record OrderMaterialStatus(PpdsOrder Order, string? Alternative, bool HasBom, bool Complete,
    IReadOnlyList<MaterialGap> Gaps, string? ProductionVersion = null)
{
    public GanttKind Kind => Order.IsConverted ? GanttKind.Converted : Complete ? GanttKind.PlannedComplete : GanttKind.PlannedIncomplete;
    /// <summary>Order sudah dikonvert tapi PM belum lengkap: fill abu-abu, tulisan kuning.</summary>
    public bool ConvertedButIncomplete => Order.IsConverted && !Complete;
}

/// <summary>
/// Kelengkapan packaging material per order PPDS berdasarkan stock saja (Unrestricted + QI), tanpa rencana kedatangan.
/// Order diproses berurutan menurut waktu mulai; kebutuhan = qty order × qty BOM ÷ base × (1 + loss%).
/// Stock dipakai bergiliran (order lebih awal mendapat stock lebih dulu). Komponen di daftar exception
/// (box, cello, partisi, spout yang boleh menyusul) tidak menentukan status, sama seperti status KO "tanpa box".
/// Order bulk (produk ZZ…) tidak memakai PM sehingga dianggap lengkap.
/// Order yang selesai sebelum snapshot stock tidak memakai stock lagi (PM-nya sudah terpakai sebelum stock diambil);
/// order yang sedang berjalan hanya memakai porsi sisa waktunya.
/// </summary>
public static class OrderMaterialCheck
{
    public static bool IsPackaging(BomLine l) =>
        l.Item.StartsWith("36") && l.ItemType is "ZAC" or "ZPAC" or "";

    public static List<OrderMaterialStatus> Check(IReadOnlyList<PpdsOrder> orders, IReadOnlyList<BomLine> bom,
        IReadOnlyDictionary<string, double> stockOk, IReadOnlyCollection<string> exceptions,
        Func<PpdsOrder, string?> productionVersion, DateTime? stockAt = null)
    {
        var byHeader = bom.Where(IsPackaging).GroupBy(b => b.Header).ToDictionary(g => g.Key, g => g.ToList());
        var exc = exceptions as ISet<string> ?? exceptions.ToHashSet();
        var remaining = new Dictionary<string, double>(stockOk);
        var result = new List<OrderMaterialStatus>();

        foreach (var o in orders.OrderBy(o => o.Start).ThenBy(o => o.OrderNumber))
        {
            var pv = productionVersion(o);
            if (o.IsBulkOrder) { result.Add(new(o, null, true, true, Array.Empty<MaterialGap>(), pv)); continue; }
            var fraction = 1.0;
            if (stockAt is { } at)
            {
                if (o.End <= at) { result.Add(new(o, null, true, true, Array.Empty<MaterialGap>(), pv)); continue; }
                if (o.Start < at && o.End > o.Start) fraction = (o.End - at).TotalMinutes / (o.End - o.Start).TotalMinutes;
            }
            if (!byHeader.TryGetValue(o.Product, out var lines))
            {
                result.Add(new(o, null, false, true, Array.Empty<MaterialGap>(), pv));
                continue;
            }
            var alts = lines.Select(l => l.Alternative).Distinct().OrderBy(a => a).ToList();
            var alt = FeasibilityCalculator.AltFromPv(pv);
            if (alt is null || !alts.Contains(alt)) alt = alts[0];

            var gaps = new List<MaterialGap>();
            foreach (var comp in lines.Where(l => l.Alternative == alt).GroupBy(l => l.Item))
            {
                var need = comp.Sum(l => o.Quantity * fraction * l.Qty / l.BaseQty * (1 + l.LossPct / 100));
                if (need <= 0) continue;
                var before = remaining.GetValueOrDefault(comp.Key);
                remaining[comp.Key] = before - need;
                if (before + 1e-6 < need && !exc.Contains(comp.Key))
                    gaps.Add(new MaterialGap(comp.Key, comp.First().ItemDescription, need, before, stockOk.GetValueOrDefault(comp.Key)));
            }
            result.Add(new(o, alt, true, gaps.Count == 0, gaps, pv));
        }
        return result;
    }
}
