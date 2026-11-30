using System.Globalization;
using System.Text.Json;
using Stp.Core.Calendar;
using Stp.Core.Capacity;
using Stp.Core.Collaboration;
using Stp.Core.Feasibility;
using Stp.Core.Models;
using Stp.Core.Realization;
using Stp.Core.Storage;
using Stp.Core.Xlsx;

namespace Stp.Web.Services;

public sealed class PlanView
{
    public string Period { get; init; } = "";
    public IReadOnlyList<string> Periods { get; init; } = Array.Empty<string>();
    public CapacityReport? Report { get; init; }
    public string? Error { get; init; }
    public DatasetInfo? Plan { get; init; }
    public DatasetInfo? PreviousPlan { get; init; }
    public DatasetInfo? FormatCode { get; init; }
}

/// <summary>Modul B: plan bulan berjalan + 2 bulan ke depan per line dan saturation.</summary>
public sealed class PlanService(IStpStore store, CollaborationService collab, MitrapakService mitrapak, OvertimeService overtime)
{
    private static readonly JsonSerializerOptions Json = new();

    public async Task<UploadOutcome> UploadFormatCodeAsync(XlsxReader x, string fileName, string user, CancellationToken ct)
    {
        var data = FormatCodeParser.Parse(x);
        if (data.Items.Count == 0) return new(false, "Tidak ada item di sheet Format Code.", Array.Empty<string>());
        await store.SaveDatasetAsync(new DatasetInfo
        {
            Kind = DatasetKinds.FormatCode, Period = DatasetKinds.CurrentPeriod, FileName = Path.GetFileName(fileName),
            UploadedBy = user, UploadedAtUtc = DateTime.UtcNow, RowCount = data.Items.Count
        }, JsonSerializer.Serialize(data, Json), ct);
        var months = data.Monthly.SelectMany(m => m.ByMonth.Keys).Distinct().OrderBy(k => k).ToList();
        return new(true, $"Format Code: {data.Items.Count:N0} SKU, {data.Monthly.Count:N0} format dengan parameter bulanan"
                         + (months.Count > 0 ? $" ({months[0]} s.d. {months[^1]})." : "."), Array.Empty<string>());
    }

    /// <summary>Material -> "Line UP" dari Format Code terbaru (untuk SKU Mitrapak/subcon di file plan CP).</summary>
    public async Task<IReadOnlyDictionary<string, string>?> LineByMaterialAsync(CancellationToken ct)
    {
        var fc = await store.GetLatestAsync(DatasetKinds.FormatCode, DatasetKinds.CurrentPeriod, ct);
        if (fc is null) return null;
        var data = await Load<FormatCodeData>(fc.Id, ct);
        if (data is null) return null;
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in data.Items)
            if (!string.IsNullOrWhiteSpace(i.Line))
                map.TryAdd(Stp.Core.Parsing.Mb51Parser.NormalizeMaterial(i.Item), i.Line.Trim());
        return map;
    }

    public async Task<PlanView> GetAsync(string? period, CancellationToken ct)
    {
        var periods = await store.ListPeriodsAsync(DatasetKinds.Plan, ct);
        var p = period ?? periods.FirstOrDefault() ?? DateTime.Today.ToString("yyyy-MM");
        var planVersions = (await store.ListDatasetsAsync(500, ct))
            .Where(d => d.Kind == DatasetKinds.Plan && d.Period == p).OrderByDescending(d => d.UploadedAtUtc).ToList();
        var plan = planVersions.FirstOrDefault();
        var prev = planVersions.Skip(1).FirstOrDefault();
        var fc = await store.GetLatestAsync(DatasetKinds.FormatCode, DatasetKinds.CurrentPeriod, ct);
        var cal = await store.GetLatestAsync(DatasetKinds.Calendar, "all", ct);

        string? missing = plan is null ? $"Plan untuk {p} belum diupload."
            : fc is null ? "Format Code belum diupload."
            : cal is null ? "Kalender kerja belum diupload." : null;
        if (missing is not null)
            return new PlanView { Period = p, Periods = periods, Error = missing, Plan = plan, FormatCode = fc };

        var first = DateOnly.ParseExact(p + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var pm = await collab.PmScheduleAsync(first, first.AddMonths(3).AddDays(-1), ct);
        var ppdsInfo = await store.GetLatestAsync(DatasetKinds.Ppds, DatasetKinds.CurrentPeriod, ct);
        var labels = Enumerable.Range(0, 3).Select(i => first.AddMonths(i).ToString("MMMM yyyy", CultureInfo.GetCultureInfo("id-ID"))).ToArray();

        // SKU Mitrapak: SF-nya diproduksi in-house, jadi bebannya masuk ke line produksi SF (dari PPDS)
        var planRows = await Load<List<PlanRow>>(plan!.Id, ct) ?? new();
        planRows = MitrapakLinker.ApplyLines(planRows, (await mitrapak.GetAsync(planRows, ct)).Input.Links);
        var prevRows = prev is null ? null : await Load<List<PlanRow>>(prev.Id, ct);
        if (prevRows is not null) prevRows = MitrapakLinker.ApplyLines(prevRows, (await mitrapak.GetAsync(prevRows, ct)).Input.Links);
        var rep = CapacityCalculator.Calculate(p,
            planRows, labels,
            await Load<FormatCodeData>(fc!.Id, ct) ?? new FormatCodeData(new(), new()),
            new WorkingCalendar(await Load<List<CalendarDay>>(cal!.Id, ct) ?? new()),
            pm,
            ppdsInfo is null ? null : await Load<List<PpdsOrder>>(ppdsInfo.Id, ct),
            prevRows, await overtime.ListAsync(ct));
        return new PlanView { Period = p, Periods = periods, Report = rep, Plan = plan, PreviousPlan = prev, FormatCode = fc };
    }

    /// <summary>Material → Production Unit dari plan terbaru periode itu (atau periode terakhir), termasuk SKU tanpa plan 3 bulan.</summary>
    public async Task<Dictionary<string, string>> UnitByMaterialAsync(string period, CancellationToken ct)
    {
        var info = await store.GetLatestAsync(DatasetKinds.Plan, period, ct);
        if (info is null && (await store.ListPeriodsAsync(DatasetKinds.Plan, ct)).FirstOrDefault() is { } last)
            info = await store.GetLatestAsync(DatasetKinds.Plan, last, ct);
        var rows = info is null ? new List<PlanRow>() : await Load<List<PlanRow>>(info.Id, ct) ?? new();
        var map = new Dictionary<string, string>();
        foreach (var r in rows.OrderBy(r => r.ProductionUnit == "Subcontracting UP" ? 1 : 0)) map.TryAdd(r.MaterialCode, r.ProductionUnit);
        return map;
    }

    private async Task<T?> Load<T>(long id, CancellationToken ct) =>
        JsonSerializer.Deserialize<T>(await store.GetPayloadAsync(id, ct) ?? "null", Json);
}
