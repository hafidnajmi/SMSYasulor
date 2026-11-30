using Stp.Core.Feasibility;

namespace Stp.Core.CallOff;

/// <summary>Pengaturan modul RM Call Off (disimpan dari halaman RM Call Off, hanya STP).</summary>
public sealed class CallOffSettings
{
    public static readonly string[] DefaultMaterials = { "79943", "53", "115B" };

    /// <summary>RM yang wajib di-call off oleh STP.</summary>
    public List<string> Materials { get; set; } = DefaultMaterials.ToList();
    /// <summary>Call off minimal sekian hari kalender sebelum kedatangan.</summary>
    public int LeadDays { get; set; } = 7;
    /// <summary>RM harus datang sekian hari sebelum tanggal processing/weighing.</summary>
    public int BufferDays { get; set; } = 1;
    /// <summary>Stock minimum per RM (kg); projected stock di bawah ini memicu usulan call off.</summary>
    public Dictionary<string, double> SafetyKg { get; set; } = new();
    /// <summary>Kelipatan qty call off per RM (kg); kosong = rounding value Procockpit.</summary>
    public Dictionary<string, double> RoundingKg { get; set; } = new();
    /// <summary>Kapasitas tangki per RM (kg). Stock setelah kedatangan tidak boleh melebihi ini.</summary>
    public Dictionary<string, double> TankKg { get; set; } = new() { ["53"] = 46000, ["79943"] = 45000, ["115B"] = 24000 };
    /// <summary>Isi ulang begitu tangki punya ruang untuk 1 truk (untuk tanggal yang masih bisa direquest tepat waktu).</summary>
    public bool KeepTankFull { get; set; } = true;
    /// <summary>Tambahkan order bulk PPDS setelah horizon jadwal manual (karena jadwal manual biasanya hanya ±2 minggu).</summary>
    public bool ExtendWithPpds { get; set; } = true;
}

public enum CallOffStatus { Requested, Confirmed, Arrived, Cancelled }

/// <summary>Call off yang sudah direquest STP ke supplier.</summary>
public sealed record CallOffRecord(string Id, string Material, DateOnly RequestDate, DateOnly ArrivalDate, double QtyKg,
    string Reference, string Note, CallOffStatus Status, string CreatedBy, DateTime CreatedAtUtc)
{
    public int LeadDays => ArrivalDate.DayNumber - RequestDate.DayNumber;
}

/// <summary>Kebutuhan RM dari satu batch bulk.</summary>
public sealed record RmNeed(string Material, DateOnly Date, string Source, string Skid, string Bulk, string BulkDescription,
    string Order, double BulkKg, double RmKg);

/// <param name="StartKg">Stock awal hari (sebelum kedatangan).</param>
/// <param name="PeakKg">Stock tepat setelah kedatangan hari itu (dibandingkan dengan kapasitas tangki).</param>
public sealed record RmDay(DateOnly Date, double NeedKg, double ArrivalKg, double SuggestedKg, double ProjectedKg, double StartKg = 0, double PeakKg = 0);

public enum SuggestionUrgency { Late, Today, Soon, Planned }

/// <summary>Usulan call off: datang paling lambat <see cref="ArrivalDate"/>, request paling lambat <see cref="RequestBy"/>.</summary>
public sealed record CallOffSuggestion(string Material, DateOnly NeededDate, DateOnly ArrivalDate, DateOnly RequestBy,
    double ShortKg, double QtyKg, SuggestionUrgency Urgency, bool TankRefill = false, bool OverCapacity = false);

public sealed record RmCallOffPlan(string Material, string Description, string Supplier, double StockOkKg, double RoundingKg,
    double SafetyKg, double TankKg, IReadOnlyList<RmDay> Days, IReadOnlyList<RmNeed> Needs, IReadOnlyList<CallOffSuggestion> Suggestions,
    IReadOnlyList<CallOffRecord> OpenCallOffs, IReadOnlyDictionary<string, double> SapScheduleLines, bool InProcockpit)
{
    /// <summary>Hari sampai projected stock (tanpa usulan baru) pertama kali di bawah safety stock.</summary>
    public DateOnly? FirstShortDate { get; init; }
    public double? CoverDays { get; init; }
}

public sealed class RmCallOffReport
{
    public required DateOnly Today { get; init; }
    public required DateOnly StockDate { get; init; }
    public required DateOnly HorizonEnd { get; init; }
    public required DateOnly? ManualPlanEnd { get; init; }
    public required IReadOnlyList<RmCallOffPlan> Materials { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }
    public IEnumerable<CallOffSuggestion> Suggestions => Materials.SelectMany(m => m.Suggestions);
}

/// <summary>
/// RM Call Off: kebutuhan RM harian = batch di jadwal processing (Daily Plan Process &amp; Weighing) × BOM bulk
/// (qty ÷ base × (1 + loss%)), pada tanggal processing. Batch yang sudah DONE tidak dihitung (sudah keluar dari stock).
/// Setelah horizon jadwal manual, opsional order bulk PPDS. Projected stock = Stock OK Procockpit + call off tercatat
/// (status Requested/Confirmed, tanggal datang ≥ tanggal stock) − kebutuhan kumulatif. Bila projected &lt; safety stock,
/// diusulkan call off yang datang <c>BufferDays</c> sebelum tanggal kekurangan, qty dibulatkan ke kelipatan rounding,
/// dan harus direquest paling lambat <c>LeadDays</c> hari kalender sebelum kedatangan.
/// </summary>
public static class RmCallOffCalculator
{
    public static RmCallOffReport Calculate(DateOnly today, DateOnly stockDate, CallOffSettings settings,
        IReadOnlyList<ProcessPlanEntry> processPlan, IReadOnlyList<BomLine> bom, IReadOnlyList<ProcockpitItem> procockpit,
        IReadOnlyList<CallOffRecord> callOffs, IReadOnlyList<PpdsOrder>? ppds = null, int horizonDays = 35)
    {
        var warnings = new List<string>();
        var mats = settings.Materials.Select(m => m.Trim().ToUpperInvariant()).Where(m => m.Length > 0).Distinct().ToList();
        var matSet = mats.ToHashSet();

        // RM kg per kg bulk, per bulk header & alternative (hanya RM yang dipantau)
        var perKg = bom.Where(b => matSet.Contains(b.Item.ToUpperInvariant()) && b.Header.StartsWith("ZZ", StringComparison.OrdinalIgnoreCase))
            .GroupBy(b => b.Header.ToUpperInvariant())
            .ToDictionary(g => g.Key, g => g.GroupBy(b => b.Alternative).OrderBy(a => a.Key)
                .Select(a => (Alt: a.Key, Items: a.GroupBy(b => b.Item.ToUpperInvariant())
                    .ToDictionary(i => i.Key, i => i.Sum(b => ToKg(b.Qty, b.Unit) * (1 + b.LossPct / 100) / b.BaseQty)))).ToList());
        Dictionary<string, double>? RmPerKg(string bulk) =>
            perKg.TryGetValue(bulk.ToUpperInvariant(), out var alts) ? alts[0].Items : null;

        var needs = new List<RmNeed>();
        var manual = processPlan.Where(e => !e.Done).ToList();
        DateOnly? manualEnd = processPlan.Count == 0 ? null : processPlan.Max(e => e.Date);
        foreach (var e in manual)
        {
            if (RmPerKg(e.Bulk) is not { } items) continue;
            var day = e.Date < today ? today : e.Date;   // belum DONE padahal tanggal lewat = masih harus dibuat
            foreach (var (m, k) in items)
                needs.Add(new RmNeed(m, day, e.Date < today ? "Jadwal manual (terlambat)" : "Jadwal manual", e.Skid, e.Bulk, e.Description, e.Order, e.QtyKg, e.QtyKg * k));
        }
        if (settings.ExtendWithPpds && ppds is not null)
        {
            var after = manualEnd ?? today.AddDays(-1);
            var known = processPlan.Select(e => e.Order).Where(o => o.Length > 0).ToHashSet();
            foreach (var o in ppds.Where(o => o.IsBulkOrder && !known.Contains(o.OrderNumber)))
            {
                var d = DateOnly.FromDateTime(o.Start);
                if (d <= after) continue;
                if (RmPerKg(o.Product) is not { } items) continue;
                var kg = o.Unit.Equals("G", StringComparison.OrdinalIgnoreCase) ? o.Quantity / 1000 : o.Quantity;
                foreach (var (m, k) in items)
                    needs.Add(new RmNeed(m, d, "PPDS (setelah jadwal manual)", o.Line, o.Product, o.Description, o.OrderNumber, kg, kg * k));
            }
        }

        var horizonEnd = new[] { today.AddDays(horizonDays), needs.Count == 0 ? today : needs.Max(n => n.Date) }.Min();
        if (horizonEnd < today.AddDays(settings.LeadDays + 7)) horizonEnd = today.AddDays(settings.LeadDays + 7);
        var procByMat = procockpit.GroupBy(p => p.Material.ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First());

        var plans = new List<RmCallOffPlan>();
        foreach (var m in mats)
        {
            var pc = procByMat.GetValueOrDefault(m);
            if (pc is null) warnings.Add($"RM {m} tidak ada di Procockpit: stock dianggap 0.");
            if (!perKg.Values.Any(alts => alts.Any(a => a.Items.ContainsKey(m)))) warnings.Add($"RM {m} tidak ditemukan di BOM bulk.");
            var rounding = settings.RoundingKg.TryGetValue(m, out var rk) && rk > 0 ? rk : pc?.RoundingValue ?? 0;
            var minQty = Math.Max(pc?.MinOrderQty ?? 0, 0);
            var safety = settings.SafetyKg.GetValueOrDefault(m);
            var open = callOffs.Where(c => c.Material.Equals(m, StringComparison.OrdinalIgnoreCase)
                                           && c.Status is CallOffStatus.Requested or CallOffStatus.Confirmed
                                           && c.ArrivalDate >= stockDate).OrderBy(c => c.ArrivalDate).ToList();
            var mine = needs.Where(n => n.Material == m && n.Date <= horizonEnd).OrderBy(n => n.Date).ThenBy(n => n.Skid).ToList();
            var needByDay = mine.GroupBy(n => n.Date).ToDictionary(g => g.Key, g => g.Sum(n => n.RmKg));
            var arrByDay = open.GroupBy(c => c.ArrivalDate < today ? today : c.ArrivalDate).ToDictionary(g => g.Key, g => g.Sum(c => c.QtyKg));

            var tank = settings.TankKg.TryGetValue(m, out var tk) && tk > 0 ? tk : 0;
            var truck = rounding > 0 ? rounding : minQty;
            var stock = pc?.StockOk ?? 0;
            if (tank > 0 && stock > tank + 1e-6) warnings.Add($"Stock OK RM {m} ({stock:N0} kg) melebihi kapasitas tangki ({tank:N0} kg).");
            double proj = stock, projNoSug = stock;
            DateOnly? firstShort = null;
            var suggestions = new List<CallOffSuggestion>();
            var sugByDay = new Dictionary<DateOnly, double>();
            var days = new List<RmDay>();
            var onTimeFrom = today.AddDays(settings.LeadDays);

            CallOffSuggestion Make(DateOnly needed, DateOnly arrival, double shortKg, double qty, bool refill, bool over)
            {
                var requestBy = arrival.AddDays(-settings.LeadDays);
                var urg = requestBy < today ? SuggestionUrgency.Late : requestBy == today ? SuggestionUrgency.Today
                    : requestBy <= today.AddDays(3) ? SuggestionUrgency.Soon : SuggestionUrgency.Planned;
                return new CallOffSuggestion(m, needed, arrival, requestBy, shortKg, qty, urg, refill, over);
            }

            for (var d = today; d <= horizonEnd; d = d.AddDays(1))
            {
                var need = needByDay.GetValueOrDefault(d);
                var arr = arrByDay.GetValueOrDefault(d);
                projNoSug += arr - need;
                if (firstShort is null && projNoSug < safety - 1e-6) firstShort = d;

                var start = proj;
                // Isi tangki: begitu ada ruang untuk 1 truk, jadwalkan kedatangan (hanya tanggal yang masih bisa direquest ≥ lead time)
                if (settings.KeepTankFull && tank > 0 && truck > 0 && d >= onTimeFrom)
                    while (start + arr + sugByDay.GetValueOrDefault(d) + truck <= tank + 1e-6)
                    {
                        suggestions.Add(Make(d, d, 0, truck, true, false));
                        sugByDay[d] = sugByDay.GetValueOrDefault(d) + truck;
                    }
                proj = start + arr + sugByDay.GetValueOrDefault(d) - need;

                if (proj < safety - 1e-6)
                {
                    // stock kurang (biasanya di dalam lead time): datang BufferDays sebelum hari kekurangan
                    var arrival = d.AddDays(-Math.Max(0, settings.BufferDays));
                    if (arrival < today) arrival = today;
                    var shortKg = safety - proj;
                    var qty = Math.Max(minQty, rounding > 0 ? Math.Ceiling(shortKg / rounding - 1e-9) * rounding : shortKg);
                    var idx = days.FindIndex(x => x.Date == arrival);
                    var peakAtArrival = idx < 0 ? start + arr + sugByDay.GetValueOrDefault(d) : days[idx].PeakKg;
                    var over = tank > 0 && peakAtArrival + qty > tank + 1e-6;
                    suggestions.Add(Make(d, arrival, shortKg, qty, false, over));
                    sugByDay[arrival] = sugByDay.GetValueOrDefault(arrival) + qty;
                    proj += qty;
                    if (idx >= 0)
                        for (var i = idx; i < days.Count; i++)
                            days[i] = days[i] with
                            {
                                ProjectedKg = days[i].ProjectedKg + qty, PeakKg = days[i].PeakKg + qty,
                                StartKg = i == idx ? days[i].StartKg : days[i].StartKg + qty
                            };
                    if (idx >= 0) start += qty;
                }
                days.Add(new RmDay(d, need, arr, 0, proj, start, start + arr + sugByDay.GetValueOrDefault(d)));
            }
            // SuggestedKg per hari = total usulan dengan tanggal datang itu
            days = days.Select(x => x with { SuggestedKg = sugByDay.GetValueOrDefault(x.Date) }).ToList();
            if (tank > 0 && days.FirstOrDefault(x => x.ArrivalKg > 0 && x.PeakKg > tank + 1e-6) is { } ovf)
                warnings.Add($"Call off RM {m} tanggal {ovf.Date:dd MMM} membuat stock {ovf.PeakKg:N0} kg, melebihi tangki {tank:N0} kg.");

            var avgNeed = mine.Count == 0 ? 0 : mine.Sum(n => n.RmKg) / Math.Max(1, horizonEnd.DayNumber - today.DayNumber + 1);
            plans.Add(new RmCallOffPlan(m, pc?.Description ?? m, pc?.Vendor ?? "", stock, rounding, safety, tank,
                days, mine, suggestions, open, pc?.ScheduledLines ?? new Dictionary<string, double>(), pc is not null)
            {
                FirstShortDate = firstShort,
                CoverDays = avgNeed <= 0 ? null : stock / avgNeed
            });
        }
        if (processPlan.Count == 0) warnings.Add("Jadwal processing (Daily Plan Process & Weighing) belum diupload: kebutuhan hanya dari PPDS.");

        return new RmCallOffReport
        {
            Today = today, StockDate = stockDate, HorizonEnd = horizonEnd, ManualPlanEnd = manualEnd,
            Materials = plans, Warnings = warnings
        };
    }

    private static double ToKg(double qty, string unit) =>
        unit.Equals("G", StringComparison.OrdinalIgnoreCase) ? qty / 1000
        : unit.Equals("MG", StringComparison.OrdinalIgnoreCase) ? qty / 1_000_000
        : unit.Equals("T", StringComparison.OrdinalIgnoreCase) || unit.Equals("TO", StringComparison.OrdinalIgnoreCase) ? qty * 1000
        : qty;
}
