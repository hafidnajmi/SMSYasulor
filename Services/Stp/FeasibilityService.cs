using System.Collections.Concurrent;
using System.Text.Json;
using Stp.Core.Feasibility;
using Stp.Core.Storage;
using Stp.Core.Xlsx;

namespace Stp.Web.Services;

public sealed record FeasitoolPayload(List<FeasWeek> Weeks, List<FeasGroup> Groups);

public sealed class GanttView
{
    public string? Error { get; init; }
    public string? Warning { get; init; }
    public IReadOnlyList<OrderMaterialStatus> Orders { get; init; } = Array.Empty<OrderMaterialStatus>();
    public DateTime StockAt { get; init; }
    public DatasetInfo? Ppds { get; init; }
    public DatasetInfo? Stock { get; init; }
    public DatasetInfo? Bom { get; init; }
}

public sealed class FeasibilityView
{
    public FeasibilityReport? Report { get; init; }
    public string? Error { get; init; }
    public IReadOnlyDictionary<string, DatasetInfo?> Sources { get; init; } = new Dictionary<string, DatasetInfo?>();
    public IReadOnlyList<ProcessPlanEntry> ProcessPlan { get; init; } = Array.Empty<ProcessPlanEntry>();
}

/// <summary>Upload & perhitungan Modul C (feasibility PM, bulk, RM).</summary>
public sealed class FeasibilityService(IStpStore store)
{
    private static readonly JsonSerializerOptions Json = new();
    private readonly ConcurrentDictionary<string, FeasibilityReport> _cache = new();
    private readonly ConcurrentDictionary<string, List<ProcessPlanEntry>> _process = new();
    private readonly ConcurrentDictionary<string, GanttView> _gantt = new();

    public static readonly (string Kind, string Label, bool Required)[] Kinds =
    {
        (DatasetKinds.Feasitool, "Zfeasitoolorig", true),
        (DatasetKinds.Ppds, "PPDS", true),
        (DatasetKinds.Procockpit, "Procockpit", true),
        (DatasetKinds.Stock, "Stock", true),
        (DatasetKinds.Bom, "BOM", true),
        (DatasetKinds.PmException, "Daftar exception PM (box/cello/partisi/spout)", false),
        (DatasetKinds.ProcessPlan, "Jadwal processing bulk (Daily Plan Process & Weighing)", false),
    };

    public static bool Handles(string kind) => Kinds.Any(k => k.Kind == kind);

    public async Task<UploadOutcome> UploadAsync(string kind, XlsxReader x, string fileName, string user, CancellationToken ct)
    {
        object payload; int count; string msg; var warnings = new List<string>();
        switch (kind)
        {
            case DatasetKinds.Feasitool:
            {
                var (weeks, groups, w) = FeasitoolParser.Parse(x);
                warnings.AddRange(w);
                if (weeks.Count == 0 || groups.Count == 0)
                    return new(false, "Tidak ada data FG/SF atau minggu yang terbaca dari file Zfeasitoolorig.", warnings);
                payload = new FeasitoolPayload(weeks, groups); count = groups.Count;
                msg = $"Zfeasitoolorig: {groups.Count:N0} FG/SF, {groups.Sum(g => g.Components.Count):N0} komponen, minggu {weeks[0].Label}–{weeks[^1].Label}.";
                break;
            }
            case DatasetKinds.Procockpit:
            {
                var items = ProcockpitParser.Parse(x);
                payload = items; count = items.Count;
                msg = $"Procockpit: {items.Count:N0} material ({items.Count(i => i.Material.StartsWith("36")):N0} PM, {items.Count(i => !i.Material.StartsWith("36")):N0} RM).";
                break;
            }
            case DatasetKinds.Stock:
            {
                var items = StockParser.Parse(x);
                payload = items; count = items.Count;
                msg = $"Stock: {items.Count:N0} material.";
                break;
            }
            case DatasetKinds.Bom:
            {
                // simpan yang dibutuhkan saja: jalur FG -> SF -> bulk -> RM
                var all = BomParser.Parse(x);
                var lines = all.Where(l => l.ItemType is "ZBUL" or "ZSF" || l.Item.StartsWith("ZZ") || l.Item.StartsWith("125")
                                           || l.Header.StartsWith("ZZ") || OrderMaterialCheck.IsPackaging(l)).ToList();
                payload = lines; count = lines.Count;
                msg = $"BOM: {all.Select(l => l.Header).Distinct().Count():N0} header, {lines.Count:N0} baris relevan disimpan (dari {all.Count:N0}; bulk, SF, dan packaging material).";
                break;
            }
            case DatasetKinds.Ppds:
            {
                var orders = PpdsParser.Parse(x);
                if (orders.Count == 0)
                    return new(false, "Tidak ada order PPDS yang terbaca dari file.", warnings);
                payload = orders; count = orders.Count;
                msg = $"PPDS: {orders.Count:N0} order ({orders.Count(o => o.IsBulkOrder):N0} bulk), {orders.Min(o => o.Start):dd MMM}–{orders.Max(o => o.End):dd MMM yyyy}.";
                break;
            }
            case DatasetKinds.ProcessPlan:
            {
                // simpan 14 hari ke belakang s.d. akhir jadwal; histori lama tidak dibutuhkan untuk cek bulk
                var from = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7)).AddDays(-14);
                var list = ProcessPlanParser.Parse(x, from);
                payload = list; count = list.Count;
                var future = list.Where(e => e.Date >= from.AddDays(14)).ToList();
                msg = $"Jadwal processing: {list.Count:N0} batch sejak {from:dd MMM} ({future.Count:N0} mulai hari ini, {future.Select(e => e.Skid).Distinct().Count()} skid)"
                      + (future.Count > 0 ? $", terakhir {future.Max(e => e.Date):dd MMM yyyy}." : ".");
                break;
            }
            case DatasetKinds.PmException:
            {
                var list = ExceptionListParser.Parse(x);
                payload = list; count = list.Count;
                msg = $"Exception PM: {list.Count:N0} komponen boleh menyusul.";
                break;
            }
            default:
                return new(false, $"Jenis data '{kind}' tidak dikenal.", Array.Empty<string>());
        }
        if (count == 0) return new(false, "Tidak ada data yang terbaca dari file.", warnings);

        await store.SaveDatasetAsync(new DatasetInfo
        {
            Kind = kind, Period = DatasetKinds.CurrentPeriod, FileName = Path.GetFileName(fileName), UploadedBy = user,
            UploadedAtUtc = DateTime.UtcNow, RowCount = count
        }, JsonSerializer.Serialize(payload, Json), ct);
        await store.DeleteDatasetsOlderThanAsync(DateTime.UtcNow.AddMonths(-DatasetService.RetentionMonths), ct);
        _cache.Clear();
        _process.Clear();
        _gantt.Clear();
        return new(true, msg, warnings);
    }

    public async Task<FeasibilityView> GetAsync(CancellationToken ct)
    {
        var src = new Dictionary<string, DatasetInfo?>();
        foreach (var (kind, _, _) in Kinds)
            src[kind] = await store.GetLatestAsync(kind, DatasetKinds.CurrentPeriod, ct);

        var missing = Kinds.Where(k => k.Required && src[k.Kind] is null).Select(k => k.Label).ToList();
        if (missing.Count > 0)
            return new FeasibilityView { Error = $"Data belum lengkap. Upload: {string.Join(", ", missing)}.", Sources = src };

        var key = string.Join("|", src.Values.Select(v => v?.Id ?? 0));
        if (!_cache.TryGetValue(key, out var rep))
        {
            var feas = await Load<FeasitoolPayload>(src[DatasetKinds.Feasitool]!.Id, ct);
            var asOf = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(src[DatasetKinds.Ppds]!.UploadedAtUtc, "Asia/Jakarta"));
            // stock diunduh pagi hari: snapshot dianggap pukul 07:00 (awal hari produksi) di tanggal upload
            var stockAt = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.SpecifyKind(src[DatasetKinds.Stock]!.UploadedAtUtc, DateTimeKind.Utc), "Asia/Jakarta")
                .Date + Stp.Core.Models.ShiftRules.DayStart;
            var process = src[DatasetKinds.ProcessPlan] is { } pp ? await Load<List<ProcessPlanEntry>>(pp.Id, ct) ?? new() : new List<ProcessPlanEntry>();
            rep = FeasibilityCalculator.Calculate(new FeasibilityInput
            {
                AsOf = asOf,
                Weeks = feas!.Weeks, Groups = feas.Groups,
                Procockpit = await Load<List<ProcockpitItem>>(src[DatasetKinds.Procockpit]!.Id, ct) ?? new(),
                Stock = await Load<List<StockItem>>(src[DatasetKinds.Stock]!.Id, ct) ?? new(),
                Bom = await Load<List<BomLine>>(src[DatasetKinds.Bom]!.Id, ct) ?? new(),
                Orders = await Load<List<PpdsOrder>>(src[DatasetKinds.Ppds]!.Id, ct) ?? new(),
                Exceptions = src[DatasetKinds.PmException] is { } ex ? await Load<List<string>>(ex.Id, ct) ?? new() : new List<string>(),
                ProcessPlan = process,
                StockSnapshotAt = stockAt
            });
            _cache[key] = rep;
            _process[key] = process;
        }
        return new FeasibilityView { Report = rep, Sources = src, ProcessPlan = _process.GetValueOrDefault(key) ?? new List<ProcessPlanEntry>() };
    }

    public async Task<List<Stp.Core.Models.CalendarDay>> CalendarAsync(CancellationToken ct)
    {
        var cal = await store.GetLatestAsync(DatasetKinds.Calendar, "all", ct);
        return cal is null ? new() : await Load<List<Stp.Core.Models.CalendarDay>>(cal.Id, ct) ?? new();
    }

    /// <summary>Gantt PPDS: status kelengkapan PM per order dari stock saja.</summary>
    public async Task<GanttView> GetGanttAsync(CancellationToken ct)
    {
        var ppds = await store.GetLatestAsync(DatasetKinds.Ppds, DatasetKinds.CurrentPeriod, ct);
        var bom = await store.GetLatestAsync(DatasetKinds.Bom, DatasetKinds.CurrentPeriod, ct);
        var stock = await store.GetLatestAsync(DatasetKinds.Stock, DatasetKinds.CurrentPeriod, ct);
        var feas = await store.GetLatestAsync(DatasetKinds.Feasitool, DatasetKinds.CurrentPeriod, ct);
        var exc = await store.GetLatestAsync(DatasetKinds.PmException, DatasetKinds.CurrentPeriod, ct);
        var missing = new[] { (ppds, "PPDS"), (bom, "BOM"), (stock, "Stock") }.Where(x => x.Item1 is null).Select(x => x.Item2).ToList();
        if (missing.Count > 0) return new GanttView { Error = $"Data belum lengkap. Upload: {string.Join(", ", missing)}." };

        var key = "gantt|" + string.Join("|", new[] { ppds, bom, stock, feas, exc }.Select(d => d?.Id ?? 0));
        if (!_gantt.TryGetValue(key, out var view))
        {
            var orders = await Load<List<PpdsOrder>>(ppds!.Id, ct) ?? new();
            var bomLines = await Load<List<BomLine>>(bom!.Id, ct) ?? new();
            var stockOk = (await Load<List<StockItem>>(stock!.Id, ct) ?? new())
                .GroupBy(s => s.Material).ToDictionary(g => g.Key, g => g.Sum(s => s.StockOk));
            var exceptions = exc is null ? new List<string>() : await Load<List<string>>(exc.Id, ct) ?? new();
            var pvByMatLine = new Dictionary<(string, string), string>();
            var pvByMat = new Dictionary<string, string>();
            if (feas is not null && await Load<FeasitoolPayload>(feas.Id, ct) is { } f)
                foreach (var g in f.Groups)
                {
                    pvByMatLine.TryAdd((g.Material, g.Line), g.ProductionVersion);
                    pvByMat.TryAdd(g.Material, g.ProductionVersion);
                }
            var stockAt = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.SpecifyKind(stock.UploadedAtUtc, DateTimeKind.Utc), "Asia/Jakarta").Date
                          + Stp.Core.Models.ShiftRules.DayStart;
            var status = OrderMaterialCheck.Check(orders, bomLines, stockOk, exceptions,
                o => pvByMatLine.GetValueOrDefault((o.Product, o.Line)) ?? pvByMat.GetValueOrDefault(o.Product), stockAt);
            var pmLines = bomLines.Count(OrderMaterialCheck.IsPackaging);
            view = new GanttView
            {
                Orders = status,
                StockAt = stockAt,
                Ppds = ppds, Stock = stock, Bom = bom,
                Warning = pmLines == 0 ? "BOM tersimpan belum memuat packaging material (versi upload lama). Upload ulang file BOM supaya kelengkapan PM bisa dicek." : null
            };
            _gantt.Clear();
            _gantt[key] = view;
        }
        return view;
    }

    private async Task<T?> Load<T>(long id, CancellationToken ct) =>
        JsonSerializer.Deserialize<T>(await store.GetPayloadAsync(id, ct) ?? "null", Json);
}
