using Stp.Core.Calendar;
using Stp.Core.Models;

namespace Stp.Core.Realization;

/// <summary>Angka satu kelompok (SKU, line, format, UP, atau total) dalam unit 1-1 dan Eqv.</summary>
public sealed class Figures
{
    public double Plan { get; set; }
    public double Gross { get; set; }
    public double Net { get; set; }
    public double PlanEqv { get; set; }
    public double GrossEqv { get; set; }
    public double NetEqv { get; set; }

    public void Add(Figures o)
    {
        Plan += o.Plan; Gross += o.Gross; Net += o.Net;
        PlanEqv += o.PlanEqv; GrossEqv += o.GrossEqv; NetEqv += o.NetEqv;
    }
}

public sealed record WorkingDays(double Total, double Passed)
{
    public double Remaining => Math.Max(0, Total - Passed);
}

/// <summary>Metrik turunan, semuanya dalam Eqv (seperti sheet Realization_Resum & By Line).</summary>
public sealed class Kpi
{
    public required Figures Figures { get; init; }
    public double GrossPct => Ratio(Figures.GrossEqv, Figures.PlanEqv);
    public double NetPct => Ratio(Figures.NetEqv, Figures.PlanEqv);
    public double MtdTarget { get; init; }
    public double MtdGap => Figures.GrossEqv - MtdTarget;
    public double MtdTargetPct { get; init; }
    /// <summary>(Gross + Plan/WDtotal × WDsisa) / Plan — sisa hari diasumsikan sesuai plan harian.</summary>
    public double? Trend { get; init; }
    public double? RemainingPerDay { get; init; }

    private static double Ratio(double a, double b) => b == 0 ? 0 : a / b;
}

public sealed record SkuResult(PlanRow Plan, Figures Figures);

public sealed record GroupResult(string Key, string ProductionUnit, string CatLine, Kpi Kpi);

public sealed class RealizationReport
{
    public required int Year { get; init; }
    public required int Month { get; init; }
    public required DateOnly Cutoff { get; init; }
    public required WorkingDays WorkingDays { get; init; }
    public required IReadOnlyList<SkuResult> Skus { get; init; }
    public required IReadOnlyDictionary<string, Kpi> ByUnit { get; init; }   // UP1, UP2, Subcontracting UP, "UP1+UP2"
    public required IReadOnlyList<GroupResult> ByLine { get; init; }
    public required IReadOnlyList<GroupResult> ByFormat { get; init; }
    /// <summary>Output harian per tanggal produksi: "sf" = Inhouse + SF, "fg" = Inhouse FG declare (tanpa SF).</summary>
    public required IReadOnlyList<DailyView> DailyViews { get; init; }
    /// <summary>True bila line aktual per order (V_UP_PROD_REALIZATION) dipakai; false = line dari plan.</summary>
    public bool UsesActualLines { get; init; }
    /// <summary>Baris SF yang tidak punya FG di BOM sehingga tidak bisa dikonversi ke Eqv (tidak masuk grafik harian).</summary>
    public int DailyUnmappedSfRows { get; init; }
    public required IReadOnlyList<string> UnplannedMaterials { get; init; }
    public required double UnplannedQty { get; init; }
    /// <summary>Realisasi Mitrapak (SKU resource SCMITRA); null bila tidak ada SKU Mitrapak di plan.</summary>
    public MitrapakSummary? Mitrapak { get; init; }
    /// <summary>Net Eqv UP1+UP2 ditambah PO Mitrapak yang masih berjalan ("MTD with PO").</summary>
    public double NetWithPoEqv { get; init; }
}

public static class RealizationCalculator
{
    public const string InHouseTotal = "UP1+UP2";
    private static readonly string[] InHouseUnits = { "UP1", "UP2" };

    /// <param name="cutoff">Tanggal produksi terakhir yang sudah lengkap. Default: tanggal produksi terakhir di MB51.</param>
    public static RealizationReport Calculate(
        int year, int month,
        IReadOnlyList<PlanRow> plan,
        IReadOnlyList<Mb51Row> mb51,
        WorkingCalendar calendar,
        DateOnly? cutoff = null,
        MitrapakInput? mitrapak = null,
        RealizationExtras? extras = null)
    {
        extras ??= new RealizationExtras();
        var orderLines = extras.OrderLines is { Count: > 0 } ol ? ol : null;
        string? ActualLine(Mb51Row r) =>
            orderLines is not null && r.Order.Length > 0 && orderLines.TryGetValue(r.Order, out var l) ? MitrapakLinker.InHouseLine(l) : null;

        // MB51 bulan ini menurut tanggal produksi (07:00–07:00; entry < 07:00 = Shift 3 hari sebelumnya),
        // jadi Shift 3 tanggal terakhir yang di-entry pagi tanggal 1 bulan berikutnya tetap masuk bulan ini.
        // Reversal 102 ikut mengurangi.
        var monthRows = mb51.Where(r => r.ProductionDate.Year == year && r.ProductionDate.Month == month).ToList();
        var grossByMat = monthRows.GroupBy(r => r.Material).ToDictionary(g => g.Key, g => g.Sum(r => r.Quantity));

        // Default cutoff = tanggal produksi terakhir (entry < 07:00 = Shift 3 hari sebelumnya),
        // karena MB51 diunduh pagi hari sebelum shift 1 selesai.
        var cut = cutoff ?? (monthRows.Count > 0
            ? monthRows.Max(r => r.ProductionDate)
            : new DateOnly(year, month, 1));
        if (cut.Year != year || cut.Month != month)
            cut = cut < new DateOnly(year, month, 1) ? new DateOnly(year, month, 1) : new DateOnly(year, month, 1).AddMonths(1).AddDays(-1);
        var wd = new WorkingDays(calendar.TotalWorkingDays(year, month), calendar.PassedWorkingDays(cut));

        // SKU yang diplan di beberapa line/resource: gross MB51 dibagi sesuai line aktual order (V_UP_PROD_REALIZATION)
        // bila ada; kalau tidak, sebanding plan bulan ini (bila semua plan 0, gross masuk ke baris pertama),
        // supaya tidak terhitung ganda.
        var actualByMatLine = new Dictionary<(string, string), double>();
        if (orderLines is not null)
            foreach (var r in monthRows.Where(r => !r.Material.StartsWith("125")))
                if (ActualLine(r) is { } al)
                    actualByMatLine[(r.Material, al)] = actualByMatLine.GetValueOrDefault((r.Material, al)) + r.Quantity;
        var share = new Dictionary<PlanRow, double>(ReferenceEqualityComparer.Instance);
        foreach (var grp in plan.GroupBy(p => p.MaterialCode))
        {
            var rows = grp.ToList();
            var total = rows.Sum(r => Math.Max(0, r.PlanM0));
            var actual = rows.Select(r => Math.Max(0, actualByMatLine.GetValueOrDefault((r.MaterialCode, r.Line)))).ToList();
            var actualTotal = actual.Sum();
            for (var i = 0; i < rows.Count; i++)
                share[rows[i]] = rows.Count == 1 ? 1
                    : actualTotal > 0 ? actual[i] / actualTotal
                    : total > 0 ? Math.Max(0, rows[i].PlanM0) / total : i == 0 ? 1 : 0;
        }

        // Hari kerja per line = kalender + lembur manual line itu (3 shift = 1 hari).
        var ot = extras.Overtime.Where(o => o.Date.Year == year && o.Date.Month == month).ToList();
        WorkingDays LineWd(string line)
        {
            var mine = ot.Where(o => o.Line.Equals(line, StringComparison.OrdinalIgnoreCase)).ToList();
            return new WorkingDays(wd.Total + mine.Sum(o => o.Weight), wd.Passed + mine.Where(o => o.Date <= cut).Sum(o => o.Weight));
        }
        Kpi KpiOf(IEnumerable<SkuResult> rows) =>
            BuildKpiLines(rows.GroupBy(s => s.Plan.Line).Select(g => (Sum(g), LineWd(g.Key))).ToList(), wd);

        // Net SKU = min(gross, plan) di level SKU; untuk SKU di beberapa line, Net dibagi dengan porsi gross yang sama
        // (total Net tetap sama dengan perhitungan per SKU walaupun gross dibagi menurut line aktual).
        var planByMat = plan.GroupBy(p => p.MaterialCode).ToDictionary(g => g.Key, g => (Plan: g.Sum(p => p.PlanM0), Rows: g.Count()));
        var skus = plan.Select(p =>
        {
            var total = grossByMat.GetValueOrDefault(p.MaterialCode);
            var g = total * share[p];
            var pm = planByMat[p.MaterialCode];
            var n = pm.Rows == 1 ? Math.Min(p.PlanM0, g) : Math.Min(pm.Plan, total) * share[p];
            return new SkuResult(p, new Figures
            {
                Plan = p.PlanM0, Gross = g, Net = n,
                PlanEqv = p.PlanM0 * p.Eqv, GrossEqv = g * p.Eqv, NetEqv = n * p.Eqv
            });
        }).ToList();

        var byUnit = new Dictionary<string, Kpi>();
        foreach (var grp in skus.GroupBy(s => s.Plan.ProductionUnit))
            byUnit[grp.Key] = KpiOf(grp);
        byUnit[InHouseTotal] = KpiOf(skus.Where(s => InHouseUnits.Contains(s.Plan.ProductionUnit)));

        // Subcontracting UP (Kolmar, Kovas, dll.) dikerjakan pihak eksternal: tidak ditampilkan di laporan per line/format.
        var reported = skus.Where(s => s.Plan.ProductionUnit != "Subcontracting UP").ToList();
        var byLine = reported.GroupBy(s => s.Plan.Line)
            .Select(g => new GroupResult(g.Key, g.First().Plan.ProductionUnit, g.First().Plan.CatLine, KpiOf(g)))
            .OrderBy(g => g.ProductionUnit).ThenBy(g => g.CatLine).ThenBy(g => g.Key).ToList();

        var byFormat = reported.GroupBy(s => (s.Plan.ProductionUnit, s.Plan.CatLine))
            .Select(g => new GroupResult(g.Key.CatLine, g.Key.ProductionUnit, g.Key.CatLine, KpiOf(g)))
            .OrderBy(g => g.ProductionUnit).ThenBy(g => g.Key).ToList();

        var (dailyViews, unmappedSf) = BuildDaily(year, month, plan, skus, monthRows, calendar, wd, ot, extras, ActualLine, LineWd);

        var mitra = BuildMitrapak(year, month, skus, monthRows, mitrapak, KpiOf);

        var planned = plan.Select(p => p.MaterialCode).ToHashSet();
        if (mitrapak is not null) planned.UnionWith(mitrapak.Links.Values.Select(l => l.Sf));
        var unplanned = grossByMat.Where(kv => !planned.Contains(kv.Key) && kv.Value != 0).ToList();

        return new RealizationReport
        {
            Year = year, Month = month, Cutoff = cut, WorkingDays = wd,
            Skus = skus, ByUnit = byUnit, ByLine = byLine, ByFormat = byFormat, DailyViews = dailyViews,
            UsesActualLines = orderLines is not null, DailyUnmappedSfRows = unmappedSf,
            UnplannedMaterials = unplanned.Select(kv => kv.Key).OrderBy(k => k).ToList(),
            UnplannedQty = unplanned.Sum(kv => kv.Value),
            Mitrapak = mitra,
            NetWithPoEqv = byUnit[InHouseTotal].Figures.NetEqv + (mitra?.PoCountedEqv ?? 0)
        };
    }

    /// <summary>
    /// SKU Mitrapak: FG diterima (MB51 FG), SF diproduksi in-house (MB51 kode SF; SF yang dipakai beberapa FG dibagi
    /// sebanding plan), dan PO berjalan = sisa PO (delivery s.d. akhir bulan) dibatasi sisa plan (plan − FG diterima).
    /// </summary>
    private static MitrapakSummary? BuildMitrapak(int year, int month, List<SkuResult> skus, List<Mb51Row> monthRows,
        MitrapakInput? input, Func<IEnumerable<SkuResult>, Kpi> kpiOf)
    {
        var mitraSkus = skus.Where(s => MitrapakLinker.IsMitrapak(s.Plan)).ToList();
        if (mitraSkus.Count == 0) return null;
        var links = input?.Links ?? new Dictionary<string, SfLink>();
        var monthEnd = new DateOnly(year, month, 1).AddMonths(1).AddDays(-1);
        var sfQty = monthRows.Where(r => r.Material.StartsWith("125")).GroupBy(r => r.Material).ToDictionary(g => g.Key, g => g.Sum(r => r.Quantity));
        var openPo = (input?.Pos ?? Array.Empty<MitrapakPo>()).Where(p => p.DeliveryDate <= monthEnd)
            .GroupBy(p => p.Material).ToDictionary(g => g.Key, g => g.Sum(p => p.OpenQty));
        var sharers = mitraSkus.Where(s => links.ContainsKey(s.Plan.MaterialCode))
            .GroupBy(s => links[s.Plan.MaterialCode].Sf).ToDictionary(g => g.Key, g => g.ToList());

        var rows = mitraSkus.Select(s =>
        {
            var p = s.Plan;
            var sf = links.TryGetValue(p.MaterialCode, out var l) ? l.Sf : null;
            var sfProd = 0.0;
            if (sf is not null && sfQty.TryGetValue(sf, out var q))
            {
                var group = sharers[sf];
                var totalPlan = group.Sum(g => g.Plan.PlanM0);
                sfProd = group.Count == 1 ? q : totalPlan > 0 ? q * p.PlanM0 / totalPlan : q / group.Count;
            }
            var open = openPo.GetValueOrDefault(p.MaterialCode);
            var counted = Math.Min(open, Math.Max(0, p.PlanM0 - s.Figures.Gross));
            var stock = sf is not null && input?.SfStockOk is { } st ? st.GetValueOrDefault(sf) : 0;
            return new MitrapakSku(p, sf, s.Figures.Gross, sfProd, open, counted, stock);
        }).OrderByDescending(r => r.Plan.PlanM0 * r.Eqv).ThenBy(r => r.Plan.MaterialCode).ToList();

        return new MitrapakSummary
        {
            Skus = rows,
            Kpi = kpiOf(mitraSkus),
            SfProducedEqv = rows.Sum(r => r.SfProduced * r.Eqv),
            PoCountedEqv = rows.Sum(r => r.PoCounted * r.Eqv),
            OpenPoEqv = rows.Sum(r => r.OpenPo * r.Eqv),
            SkusWithoutSf = rows.Count(r => r.Sf is null && r.Plan.PlanM0 > 0),
            HasPo = input?.Pos is not null
        };
    }

    /// <summary>KPI gabungan beberapa line yang masing-masing punya hari kerja sendiri (lembur manual).</summary>
    public static Kpi BuildKpiLines(IReadOnlyList<(Figures F, WorkingDays Wd)> parts, WorkingDays global)
    {
        var f = new Figures();
        double target = 0, perDay = 0, remainingPlan = 0;
        foreach (var (p, w) in parts)
        {
            f.Add(p);
            var ppd = w.Total == 0 ? 0 : p.PlanEqv / w.Total;
            target += ppd * w.Passed;
            remainingPlan += ppd * w.Remaining;
            perDay += ppd;
        }
        var effRemaining = perDay == 0 ? global.Remaining : remainingPlan / perDay;
        return new Kpi
        {
            Figures = f,
            MtdTarget = target,
            MtdTargetPct = f.PlanEqv == 0 ? (global.Total == 0 ? 0 : global.Passed / global.Total) : target / f.PlanEqv,
            Trend = f.PlanEqv == 0 ? null : (f.GrossEqv + remainingPlan) / f.PlanEqv,
            RemainingPerDay = effRemaining <= 0 ? null : (f.PlanEqv - f.GrossEqv) / effRemaining
        };
    }

    /// <summary>
    /// Output harian per tanggal produksi (Eqv). "sf" = FG in-house + SF (Notes Inhouse + SF di Excel), "fg" = FG in-house saja.
    /// FG Mitrapak yang diterima (bukan produksi in-house) tidak dihitung. Line = line aktual order (V_UP_PROD_REALIZATION),
    /// cadangan: line di plan. SF dikonversi dengan Eqv FG yang memakai SF itu (BOM).
    /// </summary>
    private static (List<DailyView>, int) BuildDaily(int year, int month, IReadOnlyList<PlanRow> plan, List<SkuResult> skus,
        List<Mb51Row> monthRows, WorkingCalendar calendar, WorkingDays wd, List<OvertimeDay> ot, RealizationExtras extras,
        Func<Mb51Row, string?> actualLine, Func<string, WorkingDays> lineWd)
    {
        var inHouse = plan.Where(p => InHouseUnits.Contains(p.ProductionUnit)).ToList();
        var planByMat = plan.GroupBy(p => p.MaterialCode).ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.PlanM0).First());
        var lineUnit = inHouse.GroupBy(p => p.Line).ToDictionary(g => g.Key, g => g.First().ProductionUnit, StringComparer.OrdinalIgnoreCase);
        var sfToFg = extras.SfToFg;

        var sf = new Dictionary<(string Line, string Unit), Dictionary<DateOnly, double>>();
        var fg = new Dictionary<(string Line, string Unit), Dictionary<DateOnly, double>>();
        var unmapped = 0;
        static void Add(Dictionary<(string, string), Dictionary<DateOnly, double>> d, string line, string unit, DateOnly day, double v)
        {
            if (!d.TryGetValue((line, unit), out var m)) d[(line, unit)] = m = new();
            m[day] = m.GetValueOrDefault(day) + v;
        }

        foreach (var r in monthRows)
        {
            var isSf = r.Material.StartsWith("125");
            PlanRow? p;
            if (isSf)
            {
                var fgCode = sfToFg?.GetValueOrDefault(r.Material);
                if (fgCode is null || !planByMat.TryGetValue(fgCode, out p)) { unmapped++; continue; }
            }
            else
            {
                if (!planByMat.TryGetValue(r.Material, out p) || MitrapakLinker.IsMitrapak(p)) continue;
            }
            var line = actualLine(r) ?? p.Line;
            var unit = lineUnit.GetValueOrDefault(line) ?? p.ProductionUnit;
            if (!InHouseUnits.Contains(unit)) continue;
            var v = r.Quantity * p.Eqv;
            Add(sf, line, unit, r.ProductionDate, v);
            if (!isSf) Add(fg, line, unit, r.ProductionDate, v);
        }

        var planEqvByLine = skus.Where(s => InHouseUnits.Contains(s.Plan.ProductionUnit))
            .GroupBy(s => s.Plan.Line).ToDictionary(g => g.Key, g => g.Sum(s => s.Figures.PlanEqv));
        var first = new DateOnly(year, month, 1);
        var days = Enumerable.Range(0, DateTime.DaysInMonth(year, month)).Select(i => first.AddDays(i)).ToList();
        var targets = new Dictionary<DateOnly, double>();
        foreach (var d in days)
        {
            var cal = calendar.Covers(d) ? calendar.WeightOf(d) : 0;
            double t = 0;
            foreach (var (line, pe) in planEqvByLine)
            {
                var tot = lineWd(line).Total;
                if (tot == 0) continue;
                var w = cal + ot.Where(o => o.Date == d && o.Line.Equals(line, StringComparison.OrdinalIgnoreCase)).Sum(o => o.Weight);
                t += pe / tot * w;
            }
            targets[d] = t;
        }

        DailyView Make(string key, string label, Dictionary<(string Line, string Unit), Dictionary<DateOnly, double>> data)
        {
            double Sum(DateOnly d, string unit) => data.Where(k => k.Key.Unit == unit).Sum(k => k.Value.GetValueOrDefault(d));
            var points = days.Select(d => new DailyPoint(d, Sum(d, "UP1"), Sum(d, "UP2"), targets[d],
                calendar.Covers(d) ? calendar.WeightOf(d) : 0, calendar.Covers(d) && !calendar.IsWorking(d),
                ot.Where(o => o.Date == d).Select(o => o.Line).Distinct().OrderBy(l => l).ToList())).ToList();
            var lines = data.Select(k => (k.Key.Line, k.Key.Unit, Vals: k.Value))
                .Concat(planEqvByLine.Keys.Where(l => !data.Keys.Any(k => k.Line == l)).Select(l => (Line: l, Unit: lineUnit.GetValueOrDefault(l) ?? "", Vals: new Dictionary<DateOnly, double>())))
                .GroupBy(x => (x.Line, x.Unit))
                .Select(g => new DailyLine(g.Key.Line, g.Key.Unit, g.SelectMany(x => x.Vals).GroupBy(kv => kv.Key).ToDictionary(x => x.Key, x => x.Sum(kv => kv.Value))))
                .Where(l => l.Unit.Length > 0).OrderBy(l => l.Unit).ThenBy(l => l.Line).ToList();
            return new DailyView { Key = key, Label = label, Points = points, Lines = lines };
        }

        return (new List<DailyView>
        {
            Make("sf", "Inhouse + SF", sf),
            Make("fg", "Inhouse FG declare (sheet Summary Inhouse+SCMITRA)", fg)
        }, unmapped);
    }

    private static Figures Sum(IEnumerable<SkuResult> rows)
    {
        var f = new Figures();
        foreach (var r in rows) f.Add(r.Figures);
        return f;
    }

    public static Kpi BuildKpi(Figures f, WorkingDays wd)
    {
        var planPerDay = wd.Total == 0 ? 0 : f.PlanEqv / wd.Total;
        return new Kpi
        {
            Figures = f,
            MtdTarget = planPerDay * wd.Passed,
            MtdTargetPct = wd.Total == 0 ? 0 : wd.Passed / wd.Total,
            Trend = f.PlanEqv == 0 ? null : (f.GrossEqv + planPerDay * wd.Remaining) / f.PlanEqv,
            RemainingPerDay = wd.Remaining <= 0 ? null : (f.PlanEqv - f.GrossEqv) / wd.Remaining
        };
    }
}
