using Stp.Core.Calendar;
using Stp.Core.Collaboration;
using Stp.Core.Feasibility;
using Stp.Core.Models;
using Stp.Core.Parsing;
using Stp.Core.Xlsx;

namespace Stp.Core.Capacity;

/// <summary>Parameter line per SKU: dari sheet "Format Code" (item → line, format) dan sheet "Code" (MOD/Speed/EEM per bulan).</summary>
public sealed record FormatItem(string Item, string Line, string FormatName, string FormatCode, double Eqv, double Mod, double Speed, double Eem);

/// <summary>Record (bukan tuple) supaya ikut tersimpan saat diserialisasi ke JSON.</summary>
public sealed record MonthParams(double Mod, double Speed, double Eem);

public sealed record FormatMonthly(string FormatCode, Dictionary<string, MonthParams> ByMonth);

public sealed record FormatCodeData(List<FormatItem> Items, List<FormatMonthly> Monthly)
{
    /// <summary>Speed & EEM untuk bulan tertentu: sheet Code bulan itu (perbaikan/penyesuaian), fallback nilai item.</summary>
    public (double Speed, double Eem, double Mod, string Source)? Params(string item, string period)
    {
        var it = Items.FirstOrDefault(i => i.Item == item);
        if (it is null) return null;
        var m = Monthly.FirstOrDefault(x => x.FormatCode == it.FormatCode);
        if (m is not null && m.ByMonth.TryGetValue(period, out var v) && v.Speed > 0 && v.Eem > 0)
            return (v.Speed, v.Eem, v.Mod, "Code " + period);
        if (it.Speed > 0 && it.Eem > 0) return (it.Speed, it.Eem, it.Mod, "Format Code");
        return null;
    }
}

public static class FormatCodeParser
{
    public static FormatCodeData Parse(XlsxReader x)
    {
        var items = new List<FormatItem>();
        var fcSheet = x.SheetNames.FirstOrDefault(n => n.Equals("Format Code", StringComparison.OrdinalIgnoreCase)) ?? x.SheetNames[0];
        using (var rows = x.ReadRows(fcSheet).GetEnumerator())
        {
            // header bisa di baris 1 atau beberapa baris di bawahnya
            HeaderMap? h = null;
            for (var n = 0; n < 15 && rows.MoveNext(); n++)
            {
                var probe = new HeaderMap(rows.Current);
                if (probe.Find("Item Code") is not null) { h = probe; break; }
            }
            if (h is null) throw new InvalidDataException("Header 'Item Code' tidak ditemukan di sheet Format Code.");
            var cItem = h.Require("Item Code");
            var cLine = h.Require("Line UP");
            var cName = h.Find("Format Name");
            var cCode = h.Find("Format Code");
            var cEqv = h.Find("Eqv");
            var cMod = h.Find("MOD");
            var cSp = h.Find("SPEED");
            var cEem = h.Find("EEM");
            while (rows.MoveNext())
            {
                var r = rows.Current;
                var item = Mb51Parser.NormalizeMaterial(Cell.Str(r, cItem));
                if (item.Length == 0) continue;
                items.Add(new FormatItem(item, Cell.Str(r, cLine).ToUpperInvariant(), Cell.Str(r, cName), Cell.Str(r, cCode),
                    Cell.Num(r, cEqv), Cell.Num(r, cMod), Cell.Num(r, cSp), Cell.Num(r, cEem)));
            }
        }

        var monthly = new List<FormatMonthly>();
        var codeSheet = x.SheetNames.FirstOrDefault(n => n.Equals("Code", StringComparison.OrdinalIgnoreCase));
        if (codeSheet is not null)
        {
            var all = x.ReadRows(codeSheet).ToList();
            if (all.Count > 2)
            {
                // baris 1: tanggal bulan; baris 2: "MOD-45778", "Speed-45778", "EEM-45778"
                var cols = new List<(int Col, string Period, string Field)>();
                for (var i = 0; i < Math.Min(all[0].Length, all[1].Length); i++)
                {
                    if (all[0][i] is not DateTime d) continue;
                    var field = (all[1][i]?.ToString() ?? "").Split('-')[0];
                    if (field is "MOD" or "Speed" or "EEM") cols.Add((i, d.ToString("yyyy-MM"), field));
                }
                var byCode = new Dictionary<string, Dictionary<string, MonthParams>>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in all.Skip(2))
                {
                    var code = Cell.Str(r, 0);
                    if (code.Length == 0) continue;
                    if (!byCode.TryGetValue(code, out var by))
                        byCode[code] = by = new Dictionary<string, MonthParams>();
                    foreach (var grp in cols.GroupBy(c => c.Period))
                    {
                        double Get(string f) => grp.Where(c => c.Field == f).Select(c => Cell.Num(r, c.Col)).FirstOrDefault();
                        by[grp.Key] = new MonthParams(Get("MOD"), Get("Speed"), Get("EEM"));
                    }
                }
                foreach (var kv in byCode)
                    monthly.Add(new FormatMonthly(kv.Key, kv.Value));
            }
        }
        return new FormatCodeData(items, monthly);
    }
}

public sealed record MonthCapacity(string Period, double PlanQty, double PlanEqv, double RequiredShifts,
    double WorkingDays, double PmShifts, double AvailableShifts, double PpdsQty)
{
    public double? Saturation => AvailableShifts <= 0 ? null : RequiredShifts / AvailableShifts;
    /// <summary>Output per hari pada 100% (rata-rata tertimbang SKU di line), seperti "Daily Output" di By Line.</summary>
    public double? DailyOutput => RequiredShifts <= 0 ? null : PlanQty / RequiredShifts * ShiftRules.ShiftsPerDay;
}

public sealed record SkuCapacity(PlanRow Plan, double? Speed, double? Eem, string Source, double[] RequiredShifts, double PpdsQtyM0, double? PrevPlanM0)
{
    public double? ShiftlyOutput => Speed is null || Eem is null ? null : Speed * Eem * ShiftRules.MinutesPerShift;
}

public sealed record LineCapacity(string ProductionUnit, string Line, string CatLine, MonthCapacity[] Months,
    IReadOnlyList<SkuCapacity> Skus, int SkusWithoutParams);

public sealed class CapacityReport
{
    public required string[] Periods { get; init; }
    public required string[] MonthLabels { get; init; }
    public required IReadOnlyList<LineCapacity> Lines { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }
    public bool HasPreviousPlan { get; init; }

    public IEnumerable<(string Unit, MonthCapacity[] Months)> ByUnit() =>
        Lines.GroupBy(l => l.ProductionUnit).Select(g => (g.Key, Enumerable.Range(0, Periods.Length).Select(i => new MonthCapacity(
            Periods[i], g.Sum(l => l.Months[i].PlanQty), g.Sum(l => l.Months[i].PlanEqv), g.Sum(l => l.Months[i].RequiredShifts),
            g.First().Months[i].WorkingDays, g.Sum(l => l.Months[i].PmShifts), g.Sum(l => l.Months[i].AvailableShifts),
            g.Sum(l => l.Months[i].PpdsQty))).ToArray()));
}

/// <summary>
/// Modul B: plan M, M+1, M+2 per line + saturation.
/// Shift dibutuhkan per SKU = plan ÷ (Speed × EEM × 430 menit); shift tersedia = 3 × hari kerja − shift PM (P/E 1, O 3).
/// Saturation = Σ shift dibutuhkan ÷ shift tersedia.
/// </summary>
public static class CapacityCalculator
{
    /// <summary>Bila jadwal PM bulan itu belum diupload: setiap line dianggap PM 2 shift (keputusan STP 29 Nov 2026).</summary>
    public const double DefaultPmShiftsPerMonth = 2;

    public static CapacityReport Calculate(string period, IReadOnlyList<PlanRow> plan, string[] monthLabels,
        FormatCodeData formats, WorkingCalendar calendar, IReadOnlyList<PmScheduleEntry> pm,
        IReadOnlyList<PpdsOrder>? ppds = null, IReadOnlyList<PlanRow>? previousPlan = null,
        IReadOnlyList<Stp.Core.Realization.OvertimeDay>? overtime = null)
    {
        var warnings = new List<string>();
        var first = DateOnly.ParseExact(period + "-01", "yyyy-MM-dd");
        var periods = Enumerable.Range(0, 3).Select(i => first.AddMonths(i).ToString("yyyy-MM")).ToArray();
        var wd = periods.Select(p =>
        {
            var d = DateOnly.ParseExact(p + "-01", "yyyy-MM-dd");
            if (!calendar.Covers(d) || !calendar.Covers(d.AddMonths(1).AddDays(-1)))
            {
                warnings.Add($"Kalender belum mencakup {p}; hari kerja dianggap 0.");
                return 0.0;
            }
            return calendar.TotalWorkingDays(d.Year, d.Month);
        }).ToArray();
        var pmMonths = pm.Select(e => e.Date.ToString("yyyy-MM")).ToHashSet();
        foreach (var p in periods.Where(p => !pmMonths.Contains(p)))
            warnings.Add($"Jadwal PM {p} belum diupload; dipakai default {DefaultPmShiftsPerMonth} shift PM per line.");

        var ppdsByMat = (ppds ?? Array.Empty<PpdsOrder>()).Where(o => !o.IsBulkOrder && o.Start.ToString("yyyy-MM") == period)
            .GroupBy(o => o.Product).ToDictionary(g => g.Key, g => g.Sum(o => o.Quantity));
        var prev = previousPlan?.GroupBy(p => p.MaterialCode).ToDictionary(g => g.Key, g => g.Sum(p => p.PlanM0));

        var lines = new List<LineCapacity>();
        foreach (var g in plan.Where(p => p.ProductionUnit != "Subcontracting UP").GroupBy(p => p.Line))
        {
            var skus = new List<SkuCapacity>();
            var missing = 0;
            foreach (var p in g)
            {
                var q = new[] { p.PlanM0, p.PlanM1, p.PlanM2 };
                var req = new double[3];
                double? sp = null, eem = null; var src = "";
                for (var i = 0; i < 3; i++)
                {
                    var par = formats.Params(p.MaterialCode, periods[i]);
                    if (par is null) continue;
                    if (i == 0 || sp is null) { sp = par.Value.Speed; eem = par.Value.Eem; src = par.Value.Source; }
                    req[i] = q[i] / (par.Value.Speed * par.Value.Eem * ShiftRules.MinutesPerShift);
                }
                if (sp is null && q.Sum() > 0) missing++;
                if (q.Sum() > 0 || ppdsByMat.ContainsKey(p.MaterialCode))
                    skus.Add(new SkuCapacity(p, sp, eem, src, req, ppdsByMat.GetValueOrDefault(p.MaterialCode),
                        prev is null ? null : prev.GetValueOrDefault(p.MaterialCode)));
            }
            if (skus.Count == 0) continue;

            var months = Enumerable.Range(0, 3).Select(i =>
            {
                var pmShifts = !pmMonths.Contains(periods[i]) ? (wd[i] > 0 ? DefaultPmShiftsPerMonth : 0)
                    : pm.Where(e => e.Date.ToString("yyyy-MM") == periods[i] && SameLine(g.Key, e.Line)
                                    && calendar.IsWorking(e.Date)).Sum(e => e.Shifts);
                // lembur manual: shift tambahan di hari libur/weekend untuk line ini
                var otShifts = (overtime ?? Array.Empty<Stp.Core.Realization.OvertimeDay>())
                    .Where(o => o.Date.ToString("yyyy-MM") == periods[i] && SameLine(g.Key, o.Line)).Sum(o => (double)Math.Clamp(o.Shifts, 1, 3));
                var avail = Math.Max(0, ShiftRules.ShiftsPerDay * wd[i] - pmShifts + otShifts);
                return new MonthCapacity(periods[i],
                    skus.Sum(s => i == 0 ? s.Plan.PlanM0 : i == 1 ? s.Plan.PlanM1 : s.Plan.PlanM2),
                    skus.Sum(s => (i == 0 ? s.Plan.PlanM0 : i == 1 ? s.Plan.PlanM1 : s.Plan.PlanM2) * s.Plan.Eqv),
                    skus.Sum(s => s.RequiredShifts[i]), wd[i], pmShifts, avail,
                    i == 0 ? skus.Sum(s => s.PpdsQtyM0) : 0);
            }).ToArray();
            lines.Add(new LineCapacity(g.First().ProductionUnit, g.Key, g.First().CatLine, months,
                skus.OrderByDescending(s => s.RequiredShifts.Sum()).ToList(), missing));
        }
        var noParam = lines.Sum(l => l.SkusWithoutParams);
        if (noParam > 0) warnings.Add($"{noParam} SKU ber-plan tidak punya Speed/EEM di Format Code (tidak masuk saturation).");

        return new CapacityReport
        {
            Periods = periods, MonthLabels = monthLabels, Warnings = warnings, HasPreviousPlan = previousPlan is not null,
            Lines = lines.OrderBy(l => l.ProductionUnit).ThenBy(l => l.CatLine).ThenBy(l => l.Line).ToList()
        };
    }

    /// <summary>Line SF (LS19SF) ikut jadwal PM line induknya (LS19) dan sebaliknya.</summary>
    public static bool SameLine(string a, string b) =>
        a.Equals(b, StringComparison.OrdinalIgnoreCase) || a.Equals(b + "SF", StringComparison.OrdinalIgnoreCase)
        || (a + "SF").Equals(b, StringComparison.OrdinalIgnoreCase);
}
