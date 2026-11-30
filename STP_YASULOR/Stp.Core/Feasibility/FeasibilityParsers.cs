using System.Globalization;
using System.Text.RegularExpressions;
using Stp.Core.Parsing;
using Stp.Core.Xlsx;

namespace Stp.Core.Feasibility;

public static class FeasitoolParser
{
    private static readonly Regex WeekHeader = new(@"^(\d{1,2})\s*\((\d{4})\.(\d{2})\.(\d{2})\)", RegexOptions.Compiled);

    /// <summary>
    /// Zfeasitoolorig: baris "@3T@" = header FG/SF (plan per minggu), baris berikutnya dengan kolom Component terisi = komponen.
    /// Angka memakai format Eropa SAP ("18.684", "101.050-").
    /// </summary>
    public static (List<FeasWeek> Weeks, List<FeasGroup> Groups, List<string> Warnings) Parse(XlsxReader x, int maxWeeks = 6)
    {
        var warnings = new List<string>();
        using var rows = x.ReadRows().GetEnumerator();
        if (!rows.MoveNext()) throw new InvalidDataException("File Zfeasitoolorig kosong.");
        var header = rows.Current;
        var h = new HeaderMap(header);
        var cMat = h.Require("Material");
        var cLine = h.Require("Line");
        var cComp = h.Require("Component");
        var cPv = h.Find("Production Version");
        var cVendor = h.Find("Vendor");
        var cFeas = h.Find("Feasibility");
        var descIdx = Enumerable.Range(0, header.Length).Where(i => HeaderMap.Norm(header[i]?.ToString()) == "description").ToList();
        int? cDesc = descIdx.Count > 0 ? descIdx[0] : null, cCompDesc = descIdx.Count > 1 ? descIdx[1] : null;

        var weekCols = new List<int>();
        var weeks = new List<FeasWeek>();
        for (var i = 0; i < header.Length && weeks.Count < maxWeeks; i++)
        {
            var m = WeekHeader.Match(header[i]?.ToString() ?? "");
            if (!m.Success) continue;
            weekCols.Add(i);
            weeks.Add(new FeasWeek(m.Groups[1].Value.PadLeft(2, '0'),
                new DateOnly(int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value))));
        }
        if (weeks.Count == 0) throw new InvalidDataException("Kolom minggu seperti '48 (2026.11.23)' tidak ditemukan.");

        var groups = new List<FeasGroup>();
        FeasGroup? cur = null;
        while (rows.MoveNext())
        {
            var r = rows.Current;
            var icon = Cell.Str(r, 0);
            if (icon == "@3T@")
            {
                cur = new FeasGroup(Mb51Parser.NormalizeMaterial(Cell.Str(r, cMat)), Cell.Str(r, cDesc), Cell.Str(r, cLine),
                    Cell.Str(r, cPv), weekCols.Select(c => Cell.NumEu(r, c)).ToArray(), new List<FeasComponent>());
                groups.Add(cur);
                continue;
            }
            var comp = Cell.Str(r, cComp);
            if (comp.Length == 0) continue;
            if (cur is null) { warnings.Add($"Komponen {comp} muncul sebelum baris header @3T@, dilewati."); continue; }
            cur.Components.Add(new FeasComponent(Mb51Parser.NormalizeMaterial(comp), Cell.Str(r, cCompDesc), Cell.Str(r, cVendor),
                Cell.Str(r, cFeas), weekCols.Select(c => Cell.NumEu(r, c)).ToArray()));
        }
        return (weeks, groups, warnings);
    }
}

public static class ProcockpitParser
{
    public static List<ProcockpitItem> Parse(XlsxReader x)
    {
        using var rows = x.ReadRows().GetEnumerator();
        if (!rows.MoveNext()) throw new InvalidDataException("File Procockpit kosong.");
        var header = rows.Current;
        var h = new HeaderMap(header);
        var cMat = h.Require("Material");
        var cDesc = h.Find("Material Description");
        var cData = h.Require("Data Name");
        var cVendor = h.Find("Vendor Name");
        var cMrp = h.Find("MRP group");
        var cStock = h.Find("STOCK OK");
        var cSup = h.Find("Supplier Stock");
        var cLt = h.Find("GR processing time");
        var cRound = h.Find("Rounding value");
        var cMoq = h.Find("Minimum Order Qty (SKU)", "Minimum Lot Size");
        var weekCols = Enumerable.Range(0, header.Length)
            .Where(i => Regex.IsMatch(header[i]?.ToString() ?? "", @"^W\d{2}$")).ToList();

        var items = new Dictionary<string, ProcockpitItem>();
        while (rows.MoveNext())
        {
            var r = rows.Current;
            var mat = Mb51Parser.NormalizeMaterial(Cell.Str(r, cMat));
            if (mat.Length == 0) continue;
            var dn = Cell.Str(r, cData);
            var isProj = dn.StartsWith("projected stock", StringComparison.OrdinalIgnoreCase);
            var isReq = dn.Equals("Requirements", StringComparison.OrdinalIgnoreCase);
            var isSched = dn.StartsWith("Current Sched. Line", StringComparison.OrdinalIgnoreCase);
            if (!isProj && !isReq && !isSched) continue;
            if (!items.TryGetValue(mat, out var it))
            {
                it = new ProcockpitItem(mat, Cell.Str(r, cDesc), "", "", 0, 0, 0, new(), new(), ScheduledLines: new());
                items[mat] = it;
            }
            var target = isProj ? it.Projected : isReq ? it.Requirements : it.ScheduledLines!;
            foreach (var c in weekCols) target[header[c]!.ToString()![1..]] = Cell.Num(r, c);
            if (isProj)
                items[mat] = it with
                {
                    Vendor = Cell.Str(r, cVendor), MrpGroup = Cell.Str(r, cMrp),
                    StockOk = Cell.Num(r, cStock), SupplierStock = Cell.Num(r, cSup), LeadTimeDays = Cell.Num(r, cLt),
                    RoundingValue = Cell.Num(r, cRound), MinOrderQty = Cell.Num(r, cMoq)
                };
        }
        return items.Values.ToList();
    }
}

public static class StockParser
{
    public static List<StockItem> Parse(XlsxReader x)
    {
        using var rows = x.ReadRows().GetEnumerator();
        if (!rows.MoveNext()) throw new InvalidDataException("File Stock kosong.");
        var h = new HeaderMap(rows.Current);
        var cMat = h.Require("Material");
        var cDesc = h.Find("Material Description");
        var cType = h.Find("Material Type");
        var cUu = h.Require("Unrestricted");
        var cQi = h.Find("In Quality Insp.", "Quality Inspection");
        var cBl = h.Find("Blocked");
        var cRu = h.Find("Restricted-Use Stock", "Restricted");
        var agg = new Dictionary<string, StockItem>();
        while (rows.MoveNext())
        {
            var r = rows.Current;
            var mat = Mb51Parser.NormalizeMaterial(Cell.Str(r, cMat));
            if (mat.Length == 0) continue;
            var s = new StockItem(mat, Cell.Str(r, cDesc), Cell.Str(r, cType), Cell.Num(r, cUu), Cell.Num(r, cQi), Cell.Num(r, cBl), Cell.Num(r, cRu));
            agg[mat] = agg.TryGetValue(mat, out var e)
                ? e with { Unrestricted = e.Unrestricted + s.Unrestricted, QualityInspection = e.QualityInspection + s.QualityInspection,
                           Blocked = e.Blocked + s.Blocked, Restricted = e.Restricted + s.Restricted }
                : s;
        }
        return agg.Values.ToList();
    }
}

public static class BomParser
{
    /// <summary>Export BOM SAP. Kuantitas & loss dalam format Eropa ("7,190", "4,00").</summary>
    public static List<BomLine> Parse(XlsxReader x)
    {
        using var rows = x.ReadRows().GetEnumerator();
        if (!rows.MoveNext()) throw new InvalidDataException("File BOM kosong.");
        var h = new HeaderMap(rows.Current);
        var cHead = h.Require("BOM Header Material");
        var cHeadDesc = h.Find("BOM Header Material Description");
        var cAlt = h.Find("BOM Alternative");
        var cBase = h.Find("BOM Base Quantity");
        var cItem = h.Require("BOM Item (Material)");
        var cItemDesc = h.Find("BOM Item description (Material)");
        var cQty = h.Require("BOM Item quantity");
        var cUnit = h.Find("BOM Item quantity unit");
        var cType = h.Find("BOM Item Material Type");
        var cLoss = h.Find("BOM Item Loss %");
        var list = new List<BomLine>();
        while (rows.MoveNext())
        {
            var r = rows.Current;
            var head = Mb51Parser.NormalizeMaterial(Cell.Str(r, cHead));
            var item = Mb51Parser.NormalizeMaterial(Cell.Str(r, cItem));
            if (head.Length == 0 || item.Length == 0) continue;
            var baseQty = Cell.NumEu(r, cBase);
            list.Add(new BomLine(head, Cell.Str(r, cHeadDesc), Cell.Str(r, cAlt).PadLeft(2, '0'), baseQty <= 0 ? 1 : baseQty,
                item, Cell.Str(r, cItemDesc), Cell.NumEu(r, cQty), Cell.Str(r, cUnit), Cell.Str(r, cType), Cell.NumEu(r, cLoss)));
        }
        return list;
    }
}

public static class PpdsParser
{
    /// <summary>Export PPDS mentah (sheet "ORIG" bila ada). Baris per operasi digabung per order.</summary>
    public static List<PpdsOrder> Parse(XlsxReader x)
    {
        var sheet = x.SheetNames.FirstOrDefault(n => n.Equals("ORIG", StringComparison.OrdinalIgnoreCase)) ?? x.SheetNames[0];
        using var rows = x.ReadRows(sheet).GetEnumerator();
        if (!rows.MoveNext()) throw new InvalidDataException("File PPDS kosong.");
        var h = new HeaderMap(rows.Current);
        var cRes = h.Require("Resource");
        var cSd = h.Require("Start Date");
        var cSt = h.Find("Start Time");
        var cEd = h.Require("End Date");
        var cEt = h.Find("End Time");
        var cOrd = h.Require("Order Number");
        var cProd = h.Require("Product Number");
        var cDesc = h.Find("Product Short Description");
        var cQty = h.Require("Total Quantity");
        var cUnit = h.Find("Base Unit of Measure");
        var cRel = h.Find("Released");
        var cFix = h.Find("Fixed");
        var byOrder = new Dictionary<string, PpdsOrder>();
        while (rows.MoveNext())
        {
            var r = rows.Current;
            var ord = Cell.Str(r, cOrd).TrimStart('0');
            if (ord.Length == 0) continue;
            var sd = Cell.Date(r, cSd); var ed = Cell.Date(r, cEd);
            if (sd is null || ed is null) continue;
            var start = sd.Value.Date + (Cell.Time(r, cSt) ?? TimeSpan.Zero);
            var end = ed.Value.Date + (Cell.Time(r, cEt) ?? TimeSpan.Zero);
            var o = new PpdsOrder(Cell.Str(r, cRes), start, end, ord, Mb51Parser.NormalizeMaterial(Cell.Str(r, cProd)),
                Cell.Str(r, cDesc), Cell.Num(r, cQty), Cell.Str(r, cUnit),
                Truthy(Cell.Str(r, cRel)), Truthy(Cell.Str(r, cFix)));
            byOrder[ord] = byOrder.TryGetValue(ord, out var e)
                ? e with { Start = e.Start < start ? e.Start : start, End = e.End > end ? e.End : end }
                : o;
        }
        return byOrder.Values.OrderBy(o => o.Resource).ThenBy(o => o.Start).ToList();
    }

    private static bool Truthy(string s) => s.Equals("true", StringComparison.OrdinalIgnoreCase)
        || s.Equals("correct", StringComparison.OrdinalIgnoreCase) || s.Equals("yes", StringComparison.OrdinalIgnoreCase) || s == "X";
}

public static class ExceptionListParser
{
    /// <summary>Daftar komponen yang boleh menyusul (box, cellophane, partisi, spout): kolom Component + EXCEPTION = OK.</summary>
    public static List<string> Parse(XlsxReader x)
    {
        var sheet = x.SheetNames.FirstOrDefault(n => n.Equals("Exception PM", StringComparison.OrdinalIgnoreCase)) ?? x.SheetNames[0];
        using var rows = x.ReadRows(sheet).GetEnumerator();
        if (!rows.MoveNext()) return new();
        var h = new HeaderMap(rows.Current);
        var cComp = h.Require("Component");
        var cExc = h.Find("EXCEPTION");
        var list = new List<string>();
        while (rows.MoveNext())
        {
            var r = rows.Current;
            var c = Mb51Parser.NormalizeMaterial(Cell.Str(r, cComp));
            if (c.Length == 0) continue;
            if (cExc is null || Cell.Str(r, cExc).Equals("OK", StringComparison.OrdinalIgnoreCase)) list.Add(c);
        }
        return list.Distinct().ToList();
    }
}
