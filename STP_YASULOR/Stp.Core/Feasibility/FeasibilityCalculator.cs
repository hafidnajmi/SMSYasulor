namespace Stp.Core.Feasibility;

public sealed class FeasibilityInput
{
    public required DateOnly AsOf { get; init; }
    public required IReadOnlyList<FeasWeek> Weeks { get; init; }
    public required IReadOnlyList<FeasGroup> Groups { get; init; }
    public IReadOnlyList<ProcockpitItem> Procockpit { get; init; } = Array.Empty<ProcockpitItem>();
    public IReadOnlyList<StockItem> Stock { get; init; } = Array.Empty<StockItem>();
    public IReadOnlyList<BomLine> Bom { get; init; } = Array.Empty<BomLine>();
    public IReadOnlyList<PpdsOrder> Orders { get; init; } = Array.Empty<PpdsOrder>();
    public IReadOnlyCollection<string> Exceptions { get; init; } = Array.Empty<string>();
    /// <summary>Jadwal processing bulk manual; bila ada, menggantikan jadwal order bulk di PPDS sebagai pasokan bulk.</summary>
    public IReadOnlyList<ProcessPlanEntry> ProcessPlan { get; init; } = Array.Empty<ProcessPlanEntry>();
    /// <summary>Waktu snapshot stock; bulk yang siap sebelum waktu ini dianggap sudah masuk stock.</summary>
    public DateTime? StockSnapshotAt { get; init; }
    /// <summary>Selisih bulk di bawah persentase ini (efek loss/pembulatan) tidak dianggap KO.</summary>
    public double BulkTolerancePct { get; init; } = 1.0;
}

/// <summary>
/// Logika mengikuti FeasitoolRPM (divalidasi 27 Nov 2026: 2.460/2.460 status cocok):
/// - Komponen packaging (kode 36…): proyeksi stock per minggu dari Procockpit ("projected stock A + B" − Supplier Stock).
/// - Komponen SF (kode 125…): Stock OK (UU + QI) dikurangi plan kumulatif kelompoknya.
/// - Komponen KO di minggu dengan nilai &lt; 0. Material KO di minggu w bila ada plan di minggu itu dan salah satu
///   komponennya (di kelompok mana pun untuk material itu) KO. Plan 0 = NA.
/// - Versi "tanpa box": komponen di daftar Exception (box, cellophane, partisi, spout) diabaikan.
/// </summary>
public static class FeasibilityCalculator
{
    public static FeasibilityReport Calculate(FeasibilityInput input)
    {
        var weeks = input.Weeks;
        var n = weeks.Count;
        var warnings = new List<string>();
        var exceptions = input.Exceptions.ToHashSet();
        var stock = input.Stock.GroupBy(s => s.Material).ToDictionary(g => g.Key, g => g.First());
        var pc = input.Procockpit.GroupBy(p => p.Material).ToDictionary(g => g.Key, g => g.First());

        // ---------- PM ----------
        var koWith = new Dictionary<string, bool[]>();
        var koWithout = new Dictionary<string, bool[]>();
        var compInfo = new Dictionary<string, (FeasComponent C, double[] Proj, HashSet<string> Mats, bool[] RelevantKo)>();

        foreach (var g in input.Groups)
        {
            var kw = Get(koWith, g.Material, n);
            var kwo = Get(koWithout, g.Material, n);
            foreach (var c in g.Components)
            {
                double[] vals;
                if (c.Code.StartsWith("36"))
                {
                    vals = new double[n];
                    if (pc.TryGetValue(c.Code, out var p))
                        for (var i = 0; i < n; i++)
                            vals[i] = p.Projected.GetValueOrDefault(weeks[i].Label) - p.SupplierStock;
                }
                else if (c.Code.StartsWith("125"))
                {
                    vals = new double[n];
                    var v = stock.TryGetValue(c.Code, out var s) ? s.StockOk : 0;
                    for (var i = 0; i < n; i++) { v -= g.Plan[i]; vals[i] = v; }
                }
                else continue; // bulk (ZZ) & lainnya dinilai di cek bulk

                if (!compInfo.TryGetValue(c.Code, out var info))
                    compInfo[c.Code] = info = (c, vals, new HashSet<string>(), new bool[n]);
                info.Mats.Add(g.Material);

                for (var i = 0; i < n; i++)
                {
                    if (vals[i] >= 0) continue;
                    kw[i] = true;
                    if (!exceptions.Contains(c.Code)) kwo[i] = true;
                    if (g.Plan[i] > 0) info.RelevantKo[i] = true;
                }
            }
        }

        var planByMatLine = new Dictionary<(string, string), double[]>();
        var planByMat = new Dictionary<string, double[]>();
        foreach (var g in input.Groups)
        {
            Add(Get(planByMatLine, (g.Material, g.Line), n), g.Plan);
            Add(Get(planByMat, g.Material, n), g.Plan);
        }

        Status St(double plan, bool ko) => plan == 0 ? Status.NA : ko ? Status.KO : Status.OK;
        var materials = planByMatLine.Where(kv => kv.Value.Sum() > 0).Select(kv =>
        {
            var (mat, line) = kv.Key;
            var kw = koWith.GetValueOrDefault(mat) ?? new bool[n];
            var kwo = koWithout.GetValueOrDefault(mat) ?? new bool[n];
            return new MaterialWeekStatus(mat, line, kv.Value,
                Enumerable.Range(0, n).Select(i => St(kv.Value[i], kw[i])).ToArray(),
                Enumerable.Range(0, n).Select(i => St(kv.Value[i], kwo[i])).ToArray());
        }).OrderBy(m => m.Line).ThenBy(m => m.Material).ToList();

        var shortages = compInfo.Values.Where(ci => ci.RelevantKo.Any(b => b)).Select(ci =>
        {
            stock.TryGetValue(ci.C.Code, out var s);
            var first = Enumerable.Range(0, n).FirstOrDefault(i => ci.RelevantKo[i], -1);
            return new ComponentShortage(ci.C.Code, ci.C.Description, ci.C.Vendor, ci.C.Code.StartsWith("125") ? "SF" : "PM",
                s?.Unrestricted ?? 0, s?.QualityInspection ?? 0, ci.Proj, exceptions.Contains(ci.C.Code),
                ci.Mats.OrderBy(x => x).ToList(), first < 0 ? null : weeks[first].Label);
        }).OrderBy(s => s.FirstKoWeek).ThenBy(s => s.IsException).ThenBy(s => s.Component).ToList();

        // ---------- BOM ----------
        var bom = input.Bom.GroupBy(b => b.Header).ToDictionary(g => g.Key, g => g.ToList());
        var pvByMat = input.Groups.GroupBy(g => g.Material).ToDictionary(g => g.Key, g => g.First().ProductionVersion);
        var bulkDesc = new Dictionary<string, string>();

        Dictionary<string, double> BulkPerUnit(string mat, int depth = 0)
        {
            var res = new Dictionary<string, double>();
            if (depth > 4 || !bom.TryGetValue(mat, out var lines)) return res;
            // hanya alternative yang memuat bulk/SF; utamakan yang sesuai production version
            var alts = lines.Where(l => l.ItemType is "ZBUL" or "ZSF" || l.Item.StartsWith("ZZ") || l.Item.StartsWith("125"))
                .Select(l => l.Alternative).Distinct().OrderBy(a => a).ToList();
            if (alts.Count == 0) return res;
            var alt = AltFromPv(pvByMat.GetValueOrDefault(mat));
            if (alt is null || !alts.Contains(alt)) alt = alts[0];
            foreach (var l in lines.Where(l => l.Alternative == alt))
            {
                if (l.ItemType == "ZBUL" || l.Item.StartsWith("ZZ"))
                {
                    var kg = l.Unit.Equals("G", StringComparison.OrdinalIgnoreCase) ? l.Qty / 1000
                           : l.Unit.Equals("MG", StringComparison.OrdinalIgnoreCase) ? l.Qty / 1_000_000 : l.Qty;
                    res[l.Item] = res.GetValueOrDefault(l.Item) + kg * (1 + l.LossPct / 100) / l.BaseQty;
                    bulkDesc.TryAdd(l.Item, l.ItemDescription);
                }
                else if (l.ItemType is "ZSF" || l.Item.StartsWith("125"))
                {
                    foreach (var (b, v) in BulkPerUnit(l.Item, depth + 1))
                        res[b] = res.GetValueOrDefault(b) + v * l.Qty / l.BaseQty;
                }
            }
            return res;
        }

        // ---------- RM ----------
        var rmKoWeeks = new Dictionary<string, bool[]>();
        foreach (var p in input.Procockpit.Where(p => !p.Material.StartsWith("36")))
        {
            var ko = new bool[n];
            for (var i = 0; i < n; i++)
                ko[i] = p.Projected.GetValueOrDefault(weeks[i].Label) - p.SupplierStock < 0
                        && p.Requirements.GetValueOrDefault(weeks[i].Label) != 0;
            if (ko.Any(b => b)) rmKoWeeks[p.Material] = ko;
        }
        List<string> RmOfBulk(string bulk) =>
            bom.TryGetValue(bulk, out var lines)
                ? lines.Where(l => l.Alternative == lines.Min(x => x.Alternative) && !l.Item.StartsWith("ZZ") && !l.Item.StartsWith("36"))
                       .Select(l => l.Item).Distinct().ToList()
                : new List<string>();

        // ---------- Orders ----------
        int WeekIdx(DateTime d)
        {
            var day = DateOnly.FromDateTime(d);
            if (n == 0 || day >= weeks[^1].Start.AddDays(7)) return -1;
            var idx = 0;
            for (var i = 0; i < n; i++) if (weeks[i].Start <= day) idx = i;
            return idx;
        }

        var snapshot = input.StockSnapshotAt ?? input.AsOf.ToDateTime(TimeOnly.FromTimeSpan(Stp.Core.Models.ShiftRules.DayStart));
        var bulkSupply = BulkSupply(input.ProcessPlan, input.Orders, snapshot, out var supplyNote);
        if (supplyNote is not null) warnings.Add(supplyNote);
        var consumed = new Dictionary<string, double>();
        var firstShort = new Dictionary<string, DateTime>();
        var needTotal = new Dictionary<string, double>();
        var orderCount = new Dictionary<string, int>();
        var results = new List<OrderFeasibility>();
        var bomMissing = new HashSet<string>();

        foreach (var o in input.Orders.OrderBy(o => o.Start))
        {
            var wi = WeekIdx(o.Start);
            var week = wi < 0 ? "" : weeks[wi].Label;

            if (o.IsBulkOrder)
            {
                var rmKo = RmOfBulk(o.Product).Where(rm => wi >= 0 && rmKoWeeks.TryGetValue(rm, out var k) && k[wi]).ToList();
                results.Add(new OrderFeasibility(o, week, Status.NA, Status.NA, Array.Empty<string>(), Array.Empty<BulkCheck>(), Status.NA,
                    wi < 0 || !bom.ContainsKey(o.Product) ? Status.NA : rmKo.Count > 0 ? Status.KO : Status.OK, rmKo));
                continue;
            }

            // PM status per material (semua line), seperti XLOOKUP PPDS -> Pvt
            Status pmW = Status.NA, pmWo = Status.NA;
            var koComps = new List<string>();
            if (wi >= 0 && planByMat.TryGetValue(o.Product, out var pl) && pl[wi] > 0)
            {
                pmW = koWith.GetValueOrDefault(o.Product)?[wi] == true ? Status.KO : Status.OK;
                pmWo = koWithout.GetValueOrDefault(o.Product)?[wi] == true ? Status.KO : Status.OK;
                koComps = shortages.Where(s => s.AffectedMaterials.Contains(o.Product) && s.Projection[wi] < 0)
                    .Select(s => s.Component).ToList();
            }

            // Bulk
            var per = BulkPerUnit(o.Product);
            if (per.Count == 0 && !bom.ContainsKey(o.Product)) bomMissing.Add(o.Product);
            var checks = new List<BulkCheck>();
            var rmKoList = new List<string>();
            foreach (var (b, kgPerUnit) in per)
            {
                var need = kgPerUnit * o.Quantity;
                var avail = (stock.TryGetValue(b, out var s) ? s.StockOk : 0)
                            // bulk yang selesai sebelum order filling selesai dianggap bisa dipakai
                            + bulkSupply.Where(x => x.Bulk == b && x.At <= o.End).Sum(x => x.Kg)
                            - consumed.GetValueOrDefault(b);
                var st = avail + 1e-9 >= need * (1 - input.BulkTolerancePct / 100) ? Status.OK : Status.KO;
                consumed[b] = consumed.GetValueOrDefault(b) + need;
                needTotal[b] = needTotal.GetValueOrDefault(b) + need;
                orderCount[b] = orderCount.GetValueOrDefault(b) + 1;
                if (st == Status.KO) firstShort.TryAdd(b, o.Start);
                checks.Add(new BulkCheck(b, bulkDesc.GetValueOrDefault(b, ""), need, avail, st));
                if (st == Status.KO && wi >= 0)
                    rmKoList.AddRange(RmOfBulk(b).Where(rm => rmKoWeeks.TryGetValue(rm, out var k) && k[wi]));
            }
            var bulkStatus = checks.Count == 0 ? Status.NA : checks.Any(c => c.Status == Status.KO) ? Status.KO : Status.OK;
            // RM hanya relevan bila bulk belum tersedia (harus diproses)
            var rmStatus = checks.Count == 0 ? Status.NA : rmKoList.Count > 0 ? Status.KO : Status.OK;
            results.Add(new OrderFeasibility(o, week, pmW, pmWo, koComps, checks, bulkStatus, rmStatus, rmKoList.Distinct().ToList()));
        }
        if (bomMissing.Count > 0)
            warnings.Add($"{bomMissing.Count} produk di PPDS tidak ada di BOM (bulk tidak bisa dicek): {string.Join(", ", bomMissing.Take(15))}{(bomMissing.Count > 15 ? " …" : "")}");

        var asOfDt = input.AsOf.ToDateTime(TimeOnly.MinValue);
        var covers = needTotal.Keys.Select(b =>
        {
            var st = stock.TryGetValue(b, out var s) ? s.StockOk : 0;
            var prod = bulkSupply.Where(x => x.Bulk == b).Sum(x => x.Kg);
            DateOnly? fs = firstShort.TryGetValue(b, out var d) ? DateOnly.FromDateTime(d) : null;
            double? cover = fs is null ? null : Math.Max(0, (d - asOfDt).TotalDays);
            return new BulkCover(b, bulkDesc.GetValueOrDefault(b, ""), st, prod, needTotal[b], cover, fs, orderCount[b]);
        }).OrderBy(c => c.FirstShortDate ?? DateOnly.MaxValue).ThenBy(c => c.Bulk).ToList();

        var bulksInOrders = results.SelectMany(r => r.Bulks.Select(b => b.Bulk))
            .Concat(input.Orders.Where(o => o.IsBulkOrder).Select(o => o.Product)).ToHashSet();
        var rmShort = rmKoWeeks.Select(kv =>
        {
            var p = pc[kv.Key];
            var first = Enumerable.Range(0, n).First(i => kv.Value[i]);
            var affected = bulksInOrders.Where(b => RmOfBulk(b).Contains(kv.Key)).OrderBy(b => b).ToList();
            return new RmShortage(p.Material, p.Description, p.Vendor, p.StockOk,
                weeks.GroupBy(w => w.Label).ToDictionary(g => g.Key, g => p.Projected.GetValueOrDefault(g.Key) - p.SupplierStock),
                weeks[first].Label, affected);
        }).OrderByDescending(r => r.AffectedBulks.Count > 0).ThenBy(r => r.FirstKoWeek).ThenBy(r => r.Material).ToList();

        return new FeasibilityReport
        {
            AsOf = input.AsOf, Weeks = weeks, Materials = materials, ComponentShortages = shortages,
            Orders = results.OrderBy(r => r.Order.Line).ThenBy(r => r.Order.Start).ToList(),
            BulkCovers = covers, RmShortages = rmShort, Warnings = warnings
        };
    }

    /// <summary>
    /// Pasokan bulk = gabungan jadwal processing manual dan order bulk PPDS:
    /// order yang ada di jadwal manual memakai jam siap dari jadwal manual; order PPDS yang belum dijadwalkan manual tetap
    /// dihitung dengan jam selesai PPDS; baris manual tanpa nomor order dicocokkan ke order PPDS bulk yang sama (±3 hari)
    /// supaya tidak dobel. Hanya pasokan yang siap setelah snapshot stock yang dihitung (sebelumnya sudah masuk stock).
    /// </summary>
    public static List<(string Bulk, DateTime At, double Kg)> BulkSupply(IReadOnlyList<ProcessPlanEntry> plan,
        IReadOnlyList<PpdsOrder> orders, DateTime snapshot, out string? note)
    {
        var ppds = orders.Where(o => o.IsBulkOrder)
            .Select(o => (Order: o.OrderNumber.TrimStart('0'), Bulk: o.Product, At: o.End,
                          Kg: o.Unit.Equals("G", StringComparison.OrdinalIgnoreCase) ? o.Quantity / 1000 : o.Quantity))
            .ToList();
        note = null;
        if (plan.Count == 0)
            return ppds.Where(x => x.At > snapshot).Select(x => (x.Bulk, x.At, x.Kg)).ToList();

        var manual = ProcessSupply(plan, DateTime.MinValue);   // sudah dedup order yang dijadwal ulang
        var planOrders = plan.Select(e => e.Order.TrimStart('0')).Where(o => o.StartsWith("4000")).ToHashSet();
        var remaining = ppds.Where(x => !planOrders.Contains(x.Order)).ToList();
        var matched = 0;
        foreach (var e in plan.Where(e => !e.Order.StartsWith("4000")))
        {
            var cand = remaining.Where(x => x.Bulk == e.Bulk && Math.Abs((DateOnly.FromDateTime(x.At).DayNumber - e.Date.DayNumber)) <= 3)
                .OrderBy(x => Math.Abs((x.At - e.ReadyAt).TotalHours)).FirstOrDefault();
            if (cand.Order is not null) { remaining.Remove(cand); matched++; }
        }
        var supply = manual.Where(m => m.At > snapshot)
            .Concat(remaining.Where(x => x.At > snapshot).Select(x => (x.Bulk, x.At, x.Kg))).ToList();
        note = $"Pasokan bulk: {manual.Count(m => m.At > snapshot)} batch dari jadwal processing manual + {remaining.Count(x => x.At > snapshot)} order bulk PPDS yang belum dijadwalkan manual"
               + $" (snapshot stock {snapshot:dd/MM HH:mm}; {matched} baris manual tanpa nomor order dicocokkan ke order PPDS).";
        return supply;
    }

    /// <summary>
    /// Batch dari jadwal processing yang siap setelah snapshot stock. Order yang dijadwal ulang (muncul di beberapa hari)
    /// hanya dihitung sekali, memakai jadwal terakhir.
    /// </summary>
    public static List<(string Bulk, DateTime At, double Kg)> ProcessSupply(IReadOnlyList<ProcessPlanEntry> plan, DateTime snapshot)
    {
        var withOrder = plan.Where(e => e.Order.StartsWith("4000"))
            .GroupBy(e => e.Order).Select(g => g.OrderByDescending(e => e.Date).First());
        var noOrder = plan.Where(e => !e.Order.StartsWith("4000"));
        return withOrder.Concat(noOrder).Where(e => e.ReadyAt > snapshot && e.QtyKg > 0)
            .Select(e => (e.Bulk, e.ReadyAt, e.QtyKg)).ToList();
    }

    /// <summary>Production version "S001" -> BOM alternative "01".</summary>
    public static string? AltFromPv(string? pv)
    {
        if (string.IsNullOrWhiteSpace(pv)) return null;
        var digits = new string(pv.Where(char.IsDigit).ToArray());
        return digits.Length == 0 ? null : (int.Parse(digits) % 100).ToString("00");
    }

    private static T[] Get<TK, T>(Dictionary<TK, T[]> d, TK key, int n) where TK : notnull
    {
        if (!d.TryGetValue(key, out var a)) d[key] = a = new T[n];
        return a;
    }

    private static void Add(double[] acc, double[] v)
    {
        for (var i = 0; i < acc.Length && i < v.Length; i++) acc[i] += v[i];
    }
}
