using System.Text.Json;
using Stp.Core.CallOff;
using Stp.Core.Feasibility;
using Stp.Core.Storage;

namespace Stp.Web.Services;

public sealed class CallOffView
{
    public RmCallOffReport? Report { get; init; }
    public string? Error { get; init; }
    public CallOffSettings Settings { get; init; } = new();
    public IReadOnlyList<CallOffRecord> Records { get; init; } = Array.Empty<CallOffRecord>();
    public DatasetInfo? ProcessPlan { get; init; }
    public DatasetInfo? Procockpit { get; init; }
    public DatasetInfo? Bom { get; init; }
    public DatasetInfo? Ppds { get; init; }
}

/// <summary>Modul RM Call Off: pengaturan, catatan call off ke supplier, dan perhitungan kebutuhan dari jadwal processing.</summary>
public sealed class CallOffService(IStpStore store)
{
    private static readonly JsonSerializerOptions Json = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));

    public async Task<CallOffSettings> SettingsAsync(CancellationToken ct) =>
        await LoadLatest<CallOffSettings>(DatasetKinds.CallOffSettings, ct) ?? new CallOffSettings();

    public async Task<List<CallOffRecord>> RecordsAsync(CancellationToken ct) =>
        await LoadLatest<List<CallOffRecord>>(DatasetKinds.CallOff, ct) ?? new List<CallOffRecord>();

    public async Task<CallOffView> GetAsync(CancellationToken ct)
    {
        var settings = await SettingsAsync(ct);
        var records = await RecordsAsync(ct);
        var pp = await store.GetLatestAsync(DatasetKinds.ProcessPlan, DatasetKinds.CurrentPeriod, ct);
        var pc = await store.GetLatestAsync(DatasetKinds.Procockpit, DatasetKinds.CurrentPeriod, ct);
        var bom = await store.GetLatestAsync(DatasetKinds.Bom, DatasetKinds.CurrentPeriod, ct);
        var ppds = await store.GetLatestAsync(DatasetKinds.Ppds, DatasetKinds.CurrentPeriod, ct);
        var view = new CallOffView { Settings = settings, Records = records.OrderByDescending(r => r.ArrivalDate).ToList(), ProcessPlan = pp, Procockpit = pc, Bom = bom, Ppds = ppds };
        var missing = new[] { (pp, "Daily Plan Process & Weighing"), (pc, "Procockpit"), (bom, "BOM") }.Where(x => x.Item1 is null).Select(x => x.Item2).ToList();
        if (missing.Count > 0)
            return new CallOffView { Error = $"Data belum lengkap. Upload: {string.Join(", ", missing)}.", Settings = settings, Records = view.Records, ProcessPlan = pp, Procockpit = pc, Bom = bom, Ppds = ppds };

        var stockDate = DateOnly.FromDateTime(pc!.UploadedAtUtc.AddHours(7));
        var rep = RmCallOffCalculator.Calculate(Today, stockDate, settings,
            await Load<List<ProcessPlanEntry>>(pp!.Id, ct) ?? new(),
            await Load<List<BomLine>>(bom!.Id, ct) ?? new(),
            await Load<List<ProcockpitItem>>(pc.Id, ct) ?? new(),
            records,
            ppds is null ? null : await Load<List<PpdsOrder>>(ppds.Id, ct));
        return new CallOffView { Report = rep, Settings = settings, Records = view.Records, ProcessPlan = pp, Procockpit = pc, Bom = bom, Ppds = ppds };
    }

    public async Task<string?> AddAsync(string material, DateOnly requestDate, DateOnly arrival, double qty, string? reference, string? note,
        string user, CancellationToken ct)
    {
        material = material.Trim().ToUpperInvariant();
        if (material.Length == 0) return "RM wajib diisi.";
        if (qty <= 0) return "Qty harus lebih dari 0.";
        if (arrival < requestDate) return "Tanggal datang tidak boleh sebelum tanggal request.";
        await _gate.WaitAsync(ct);
        try
        {
            var list = await RecordsAsync(ct);
            list.Add(new CallOffRecord(Guid.NewGuid().ToString("N")[..10], material, requestDate, arrival, qty, reference?.Trim() ?? "",
                note?.Trim() ?? "", CallOffStatus.Requested, user, DateTime.UtcNow));
            await SaveRecordsAsync(list, user, ct);
        }
        finally { _gate.Release(); }
        return null;
    }

    public async Task SetStatusAsync(string id, CallOffStatus status, string user, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var list = await RecordsAsync(ct);
            var i = list.FindIndex(r => r.Id == id);
            if (i < 0) return;
            list[i] = list[i] with { Status = status };
            await SaveRecordsAsync(list, user, ct);
        }
        finally { _gate.Release(); }
    }

    public async Task SaveSettingsAsync(CallOffSettings s, string user, CancellationToken ct) =>
        await store.SaveDatasetAsync(new DatasetInfo
        {
            Kind = DatasetKinds.CallOffSettings, Period = "all", FileName = "pengaturan", UploadedBy = user,
            UploadedAtUtc = DateTime.UtcNow, RowCount = s.Materials.Count
        }, JsonSerializer.Serialize(s, Json), ct);

    private async Task SaveRecordsAsync(List<CallOffRecord> list, string user, CancellationToken ct) =>
        await store.SaveDatasetAsync(new DatasetInfo
        {
            Kind = DatasetKinds.CallOff, Period = "all", FileName = "input manual", UploadedBy = user,
            UploadedAtUtc = DateTime.UtcNow, RowCount = list.Count
        }, JsonSerializer.Serialize(list, Json), ct);

    private async Task<T?> LoadLatest<T>(string kind, CancellationToken ct) =>
        await store.GetLatestAsync(kind, "all", ct) is { } info ? await Load<T>(info.Id, ct) : default;

    private async Task<T?> Load<T>(long id, CancellationToken ct) =>
        JsonSerializer.Deserialize<T>(await store.GetPayloadAsync(id, ct) ?? "null", Json);
}
