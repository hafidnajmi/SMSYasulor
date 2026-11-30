using Stp.Core.Feasibility;
using Stp.Core.Models;
using Stp.Core.Parsing;
using Stp.Core.Xlsx;

namespace Stp.Core.Realization;

/// <summary>Satu baris PO subcon (export SAP PO Mitrapak).</summary>
public sealed record MitrapakPo(string Vendor, string PoNumber, string Material, string Description,
    double OrderQty, DateOnly DeliveryDate, double OpenQty);

public static class MitrapakPoParser
{
    public static ParseResult<MitrapakPo> Parse(XlsxReader x, string? sheet = null)
    {
        var res = new ParseResult<MitrapakPo>();
        HeaderMap? h = null;
        int cVen = 0, cPo = 0, cMat = 0, cQty = 0, cDel = 0, cOpen = 0;
        int? cDesc = null;
        var line = 0;
        foreach (var r in x.ReadRows(sheet))
        {
            line++;
            if (h is null)
            {
                if (line > 10) throw new InvalidDataException("Header 'Purchasing Document' / 'Still to be delivered (qty)' tidak ditemukan.");
                var m = new HeaderMap(r);
                if (m.Find("Purchasing Document") is null || m.Find("Material") is null) continue;
                h = m;
                cVen = h.Find("Vendor/supplying plant", "Vendor", "Supplier") ?? -1;
                cPo = h.Require("Purchasing Document");
                cMat = h.Require("Material");
                cDesc = h.Find("Short Text", "Material Description");
                cQty = h.Require("Order Quantity");
                cDel = h.Require("Delivery Date");
                cOpen = h.Require("Still to be delivered (qty)", "Still to be delivered");
                continue;
            }
            var mat = Mb51Parser.NormalizeMaterial(Cell.Str(r, cMat));
            if (mat.Length == 0) continue;
            var del = Cell.Date(r, cDel);
            if (del is null) { res.Warnings.Add($"Baris {line}: Delivery Date kosong ({mat}), dilewati."); continue; }
            res.Rows.Add(new MitrapakPo(Cell.Str(r, cVen), Cell.Str(r, cPo), mat, Cell.Str(r, cDesc),
                Cell.Num(r, cQty), DateOnly.FromDateTime(del.Value), Cell.Num(r, cOpen)));
        }
        if (h is null) throw new InvalidDataException("File PO tidak memiliki header yang dikenali.");
        return res;
    }
}

/// <summary>FG Mitrapak -> SF (125…) yang diproduksi in-house, dan line tempat SF itu dibuat.</summary>
public sealed record SfLink(string Fg, string Sf, string? Line, string Source);

public static class MitrapakLinker
{
    public const string Resource = "SCMITRA";

    public static bool IsMitrapak(PlanRow p) =>
        p.ResourceCode.Equals(Resource, StringComparison.OrdinalIgnoreCase) && p.ProductionUnit != "Subcontracting UP";

    /// <summary>"LB16SF" (resource WLB16SF_800_001) -> "LB16".</summary>
    public static string InHouseLine(string ppdsLine) =>
        ppdsLine.EndsWith("SF", StringComparison.OrdinalIgnoreCase) && ppdsLine.Length > 2 ? ppdsLine[..^2] : ppdsLine;

    /// <summary>
    /// SF diambil dari BOM FG (item 125…) pada alternative sesuai production version di Feasitool/PPDS.
    /// Bila PV tidak ada: SF yang punya order di PPDS, lalu alternative terakhir.
    /// Line = line order PPDS untuk SF tersebut (qty terbesar).
    /// </summary>
    public static Dictionary<string, SfLink> Link(IEnumerable<string> fgs, IReadOnlyList<BomLine> bom,
        IReadOnlyDictionary<string, string> pvByMaterial, IReadOnlyList<PpdsOrder> orders)
    {
        var byHeader = bom.Where(b => b.Item.StartsWith("125")).GroupBy(b => b.Header).ToDictionary(g => g.Key, g => g.ToList());
        var lineBySf = orders.Where(o => o.Product.StartsWith("125"))
            .GroupBy(o => o.Product)
            .ToDictionary(g => g.Key, g => InHouseLine(g.GroupBy(o => o.Line).OrderByDescending(l => l.Sum(o => o.Quantity)).First().Key));
        var result = new Dictionary<string, SfLink>();
        foreach (var fg in fgs.Distinct())
        {
            if (!byHeader.TryGetValue(fg, out var cands)) continue;
            var alt = FeasibilityCalculator.AltFromPv(pvByMaterial.GetValueOrDefault(fg));
            BomLine? pick = null; string src;
            if (alt is not null && (pick = cands.FirstOrDefault(c => c.Alternative == alt)) is not null) src = $"BOM alt {alt} (PV)";
            else if ((pick = cands.Where(c => lineBySf.ContainsKey(c.Item)).OrderByDescending(c => c.Alternative).FirstOrDefault()) is not null) src = "BOM, SF ada di PPDS";
            else { pick = cands.OrderByDescending(c => c.Alternative).First(); src = $"BOM alt {pick.Alternative} (terakhir)"; }
            result[fg] = new SfLink(fg, pick.Item, lineBySf.GetValueOrDefault(pick.Item), src);
        }
        return result;
    }

    /// <summary>Line SKU Mitrapak diganti dengan line produksi SF (dari PPDS) bila diketahui.</summary>
    public static List<PlanRow> ApplyLines(IEnumerable<PlanRow> plan, IReadOnlyDictionary<string, SfLink> links) =>
        plan.Select(p => IsMitrapak(p) && links.TryGetValue(p.MaterialCode, out var l) && l.Line is { Length: > 0 } ln && ln != p.Line
            ? p with { Line = ln, CatLine = PlanParser.CatLineFor(ln, p.IndustrialFormat) }
            : p).ToList();
}

/// <summary>Realisasi satu SKU Mitrapak: FG diterima dari Mitrapak, SF yang sudah diproduksi in-house, dan PO berjalan.</summary>
public sealed record MitrapakSku(PlanRow Plan, string? Sf, double FgReceived, double SfProduced, double OpenPo,
    double PoCounted, double SfStockOk)
{
    public double Eqv => Plan.Eqv;
}

public sealed class MitrapakSummary
{
    public required IReadOnlyList<MitrapakSku> Skus { get; init; }
    public required Kpi Kpi { get; init; }
    public double SfProducedEqv { get; init; }
    public double PoCountedEqv { get; init; }
    public double OpenPoEqv { get; init; }
    public int SkusWithoutSf { get; init; }
    public bool HasPo { get; init; }
}

public sealed record MitrapakInput(IReadOnlyDictionary<string, SfLink> Links, IReadOnlyList<MitrapakPo>? Pos,
    IReadOnlyDictionary<string, double>? SfStockOk);
