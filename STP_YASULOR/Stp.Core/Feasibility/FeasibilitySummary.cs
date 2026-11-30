namespace Stp.Core.Feasibility;

/// <summary>Kapasitas satu line untuk ringkasan feasibility: B50 = output/hari @100%, saturation bulan berjalan.</summary>
public sealed record LineCapacityInfo(double? B50, double? Saturation);

/// <summary>Satu baris ringkasan PM feasibility per line (seperti sheet Summary di FeasitoolRPM).</summary>
public sealed record FeasSummaryRow(
    string Unit, string LineGroup, string Line, double? B50, double? StockCoverDays, double? StockCoverDaysExBox, double? Saturation,
    double?[] WithBox, double?[] WithoutBox, double? TotalWithBox, double? TotalWithoutBox, double? TwoWeeks, int Materials);

public sealed record RmWeekCount(int Ok, int Ko, int Na)
{
    public int Total => Ok + Ko;
    public double? Availability => Total == 0 ? null : Ok / (double)Total;
}

public sealed class FeasibilitySummaryReport
{
    public required IReadOnlyList<FeasWeek> Weeks { get; init; }
    /// <summary>Baris per line, urut UP lalu line; baris total UP punya Line = "" dan LineGroup = "UP1 Total".</summary>
    public required IReadOnlyList<FeasSummaryRow> Lines { get; init; }
    public required IReadOnlyList<FeasSummaryRow> Units { get; init; }
    public required FeasSummaryRow Grand { get; init; }
    public required IReadOnlyList<RmWeekCount> Rm { get; init; }
    public required RmWeekCount RmTotal { get; init; }
    /// <summary>Line yang tidak masuk ringkasan (subcon eksternal / tanpa UP), dengan jumlah FG/SF.</summary>
    public IReadOnlyList<string> Excluded { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Ringkasan PM feasibility per UP & line seperti sheet "Summary" FeasitoolRPM:
/// availability per minggu = jumlah FG/SF OK ÷ (OK + KO) di antara yang ada plan minggu itu (dengan box & tanpa box/cello/partisi/spout);
/// Total = FG/SF yang OK di semua minggu ber-plan; 2W = sama untuk 2 minggu pertama (tanpa box);
/// Stock cover (hari) = plan 3 minggu pertama yang OK ÷ B50 (output/hari @100%).
/// RM feasibility = jumlah order PPDS per minggu dengan RM OK / KO / NA.
/// </summary>
public static class FeasibilitySummary
{
    public static FeasibilitySummaryReport Build(FeasibilityReport r, Func<MaterialWeekStatus, string> unitOf,
        IReadOnlyDictionary<string, LineCapacityInfo> capacityByLineGroup, Func<string, bool>? includeUnit = null)
    {
        var n = r.Weeks.Count;
        string Group(string line) => line.EndsWith("SF", StringComparison.OrdinalIgnoreCase) && line.Length > 2 ? line[..^2] : line;
        var all = r.Materials.Where(m => m.Plan.Any(p => p > 0)).Select(m => (M: m, Unit: unitOf(m))).ToList();
        var mats = all.Where(x => includeUnit?.Invoke(x.Unit) ?? true).ToList();

        FeasSummaryRow Row(string unit, string group, string line, List<MaterialWeekStatus> ms, LineCapacityInfo? cap)
        {
            double? Avail(Func<MaterialWeekStatus, Status[]> sel, int w)
            {
                var st = ms.Select(m => sel(m)[w]).Where(s => s != Status.NA).ToList();
                return st.Count == 0 ? null : st.Count(s => s == Status.OK) / (double)st.Count;
            }
            double? AllOk(Func<MaterialWeekStatus, Status[]> sel, int weeks)
            {
                var rel = ms.Where(m => sel(m).Take(weeks).Any(s => s != Status.NA)).ToList();
                return rel.Count == 0 ? null : rel.Count(m => sel(m).Take(weeks).All(s => s != Status.KO)) / (double)rel.Count;
            }
            double? Cover(Func<MaterialWeekStatus, Status[]> sel)
            {
                if (cap?.B50 is not { } b50 || b50 <= 0) return null;
                var ok = ms.Sum(m => Enumerable.Range(0, Math.Min(3, n)).Sum(w => sel(m)[w] == Status.OK ? m.Plan[w] : 0));
                return ok / b50;
            }
            return new FeasSummaryRow(unit, group, line, cap?.B50, Cover(m => m.WithBox), Cover(m => m.WithoutBox), cap?.Saturation,
                Enumerable.Range(0, n).Select(w => Avail(m => m.WithBox, w)).ToArray(),
                Enumerable.Range(0, n).Select(w => Avail(m => m.WithoutBox, w)).ToArray(),
                AllOk(m => m.WithBox, n), AllOk(m => m.WithoutBox, n), AllOk(m => m.WithoutBox, Math.Min(2, n)), ms.Count);
        }

        var lines = mats.GroupBy(x => (x.Unit, x.M.Line))
            .Select(g => Row(g.Key.Unit, Group(g.Key.Line), g.Key.Line, g.Select(x => x.M).ToList(),
                capacityByLineGroup.GetValueOrDefault(Group(g.Key.Line))))
            .OrderBy(x => x.Unit).ThenBy(x => x.LineGroup, StringComparer.Ordinal).ThenBy(x => x.Line.Length).ThenBy(x => x.Line).ToList();
        var units = mats.GroupBy(x => x.Unit).OrderBy(g => g.Key)
            .Select(g => Row(g.Key, g.Key + " Total", "", g.Select(x => x.M).ToList(), null)).ToList();
        var grand = Row("", "Grand Total", "", mats.Select(x => x.M).ToList(), null);

        var rm = Enumerable.Range(0, n).Select(w =>
        {
            var os = r.Orders.Where(o => !o.Order.IsBulkOrder && o.Week == r.Weeks[w].Label).ToList();
            return new RmWeekCount(os.Count(o => o.RmStatus == Status.OK), os.Count(o => o.RmStatus == Status.KO), os.Count(o => o.RmStatus == Status.NA));
        }).ToList();
        var rmTotal = new RmWeekCount(rm.Sum(x => x.Ok), rm.Sum(x => x.Ko), rm.Sum(x => x.Na));

        return new FeasibilitySummaryReport
        {
            Weeks = r.Weeks, Lines = lines, Units = units, Grand = grand, Rm = rm, RmTotal = rmTotal,
            Excluded = all.Where(x => !(includeUnit?.Invoke(x.Unit) ?? true)).GroupBy(x => x.M.Line).Select(g => $"{g.Key} ({g.Count()})").OrderBy(s => s).ToList()
        };
    }
}
