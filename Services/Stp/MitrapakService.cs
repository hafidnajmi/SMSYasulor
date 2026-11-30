using System.Collections.Concurrent;
using System.Text.Json;
using Stp.Core.Feasibility;
using Stp.Core.Models;
using Stp.Core.Realization;
using Stp.Core.Storage;
using Stp.Core.Xlsx;

namespace Stp.Web.Services;

/// <summary>Data pendukung Mitrapak: FG -> SF + line (dari BOM, Feasitool, PPDS), PO Mitrapak, dan stock SF.</summary>
public sealed record MitrapakContext(string Key, MitrapakInput Input, DatasetInfo? Po, IReadOnlyList<string> Missing);

public sealed class MitrapakService(IStpStore store)
{
    private static readonly JsonSerializerOptions Json = new();
    private readonly ConcurrentDictionary<string, MitrapakContext> _cache = new();

    public async Task<UploadOutcome> UploadPoAsync(XlsxReader x, string fileName, string user, CancellationToken ct)
    {
        var res = MitrapakPoParser.Parse(x);
        if (res.Rows.Count == 0) return new(false, "Tidak ada baris PO yang terbaca.", res.Warnings);
        await store.SaveDatasetAsync(new DatasetInfo
        {
            Kind = DatasetKinds.PoMitrapak, Period = DatasetKinds.CurrentPeriod, FileName = Path.GetFileName(fileName),
            UploadedBy = user, UploadedAtUtc = DateTime.UtcNow, RowCount = res.Rows.Count
        }, JsonSerializer.Serialize(res.Rows, Json), ct);
        _cache.Clear();
        var open = res.Rows.Where(r => r.OpenQty > 0).ToList();
        return new(true, $"PO Mitrapak: {res.Rows.Count:N0} PO, {open.Count:N0} masih berjalan (sisa {open.Sum(r => r.OpenQty):N0} pcs, "
                         + $"{open.Select(r => r.Material).Distinct().Count():N0} SKU).", res.Warnings);
    }

    public async Task<MitrapakContext> GetAsync(IEnumerable<PlanRow> plan, CancellationToken ct)
    {
        var bom = await store.GetLatestAsync(DatasetKinds.Bom, DatasetKinds.CurrentPeriod, ct);
        var ppds = await store.GetLatestAsync(DatasetKinds.Ppds, DatasetKinds.CurrentPeriod, ct);
        var feas = await store.GetLatestAsync(DatasetKinds.Feasitool, DatasetKinds.CurrentPeriod, ct);
        var stock = await store.GetLatestAsync(DatasetKinds.Stock, DatasetKinds.CurrentPeriod, ct);
        var po = await store.GetLatestAsync(DatasetKinds.PoMitrapak, DatasetKinds.CurrentPeriod, ct);
        var fgs = plan.Where(MitrapakLinker.IsMitrapak).Select(p => p.MaterialCode).Distinct().OrderBy(m => m).ToList();
        var key = string.Join("|", new[] { bom, ppds, feas, stock, po }.Select(d => d?.Id ?? 0)) + "|" + string.Join(",", fgs).GetHashCode();
        if (_cache.TryGetValue(key, out var hit)) return hit;

        var missing = new List<string>();
        if (bom is null) missing.Add("BOM");
        if (ppds is null) missing.Add("PPDS");
        if (feas is null) missing.Add("Zfeasitoolorig");
        if (po is null) missing.Add("PO Mitrapak");

        var links = new Dictionary<string, SfLink>();
        if (bom is not null && fgs.Count > 0)
        {
            var bomLines = await Load<List<BomLine>>(bom.Id, ct) ?? new();
            var orders = ppds is null ? new List<PpdsOrder>() : await Load<List<PpdsOrder>>(ppds.Id, ct) ?? new();
            var pv = new Dictionary<string, string>();
            if (feas is not null && await Load<FeasitoolPayload>(feas.Id, ct) is { } f)
                foreach (var g in f.Groups) pv.TryAdd(g.Material, g.ProductionVersion);
            links = MitrapakLinker.Link(fgs, bomLines, pv, orders);
        }
        Dictionary<string, double>? sfStock = null;
        if (stock is not null && await Load<List<StockItem>>(stock.Id, ct) is { } items)
            sfStock = items.Where(i => i.Material.StartsWith("125")).GroupBy(i => i.Material).ToDictionary(g => g.Key, g => g.Sum(i => i.StockOk));
        var pos = po is null ? null : await Load<List<MitrapakPo>>(po.Id, ct);

        var ctx = new MitrapakContext(key, new MitrapakInput(links, pos, sfStock), po, missing);
        _cache[key] = ctx;
        return ctx;
    }

    private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> _sfFgCache = new();

    /// <summary>SF (125…) → FG yang memakainya, dari BOM pada production version (semua FG di plan, bukan hanya Mitrapak).</summary>
    public async Task<IReadOnlyDictionary<string, string>> SfToFgAsync(IEnumerable<PlanRow> plan, CancellationToken ct)
    {
        var bom = await store.GetLatestAsync(DatasetKinds.Bom, DatasetKinds.CurrentPeriod, ct);
        var ppds = await store.GetLatestAsync(DatasetKinds.Ppds, DatasetKinds.CurrentPeriod, ct);
        var feas = await store.GetLatestAsync(DatasetKinds.Feasitool, DatasetKinds.CurrentPeriod, ct);
        if (bom is null) return new Dictionary<string, string>();
        var fgs = plan.Where(p => p.ProductionUnit != "Subcontracting UP").GroupBy(p => p.MaterialCode)
            .OrderByDescending(g => g.Sum(p => p.PlanM0 * p.Eqv)).Select(g => g.Key).ToList();
        var key = $"{bom.Id}|{ppds?.Id}|{feas?.Id}|{string.Join(",", fgs).GetHashCode()}";
        if (_sfFgCache.TryGetValue(key, out var hit)) return hit;
        var bomLines = await Load<List<BomLine>>(bom.Id, ct) ?? new();
        var orders = ppds is null ? new List<PpdsOrder>() : await Load<List<PpdsOrder>>(ppds.Id, ct) ?? new();
        var pv = new Dictionary<string, string>();
        if (feas is not null && await Load<FeasitoolPayload>(feas.Id, ct) is { } f)
            foreach (var g in f.Groups) pv.TryAdd(g.Material, g.ProductionVersion);
        var links = MitrapakLinker.Link(fgs, bomLines, pv, orders);
        var map = new Dictionary<string, string>();
        foreach (var fg in fgs)   // FG dengan Eqv×plan terbesar menang bila SF dipakai bersama
            if (links.TryGetValue(fg, out var l)) map.TryAdd(l.Sf, fg);
        _sfFgCache.Clear();
        return _sfFgCache[key] = map;
    }

    private async Task<T?> Load<T>(long id, CancellationToken ct) =>
        JsonSerializer.Deserialize<T>(await store.GetPayloadAsync(id, ct) ?? "null", Json);
}
