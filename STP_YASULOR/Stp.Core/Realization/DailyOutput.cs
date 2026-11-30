using Stp.Core.Models;
using Stp.Core.Parsing;
using Stp.Core.Xlsx;

namespace Stp.Core.Realization;

/// <summary>Satu order produksi dari sheet V_UP_PROD_REALIZATION: tempat (line) order itu benar-benar dijalankan.</summary>
public sealed record VupProdRow(string Order, string Line, string Product);

public static class VupProdParser
{
    public const string SheetName = "V_UP_PROD_REALIZATION";

    /// <summary>Membaca sheet V_UP_PROD_REALIZATION (atau sheet pertama yang punya kolom OCNumber + ProductionLine).</summary>
    public static ParseResult<VupProdRow> Parse(XlsxReader x, string? sheet = null)
    {
        var res = new ParseResult<VupProdRow>();
        var candidates = sheet is not null ? new[] { sheet }
            : x.SheetNames.OrderByDescending(n => n.Equals(SheetName, StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var name in candidates)
        {
            using var rows = x.ReadRows(name).GetEnumerator();
            if (!rows.MoveNext()) continue;
            var h = new HeaderMap(rows.Current);
            var cLine = h.Find("ProductionLine", "Production Line", "Line");
            var cOrder = h.Find("OCNumber", "OC Number", "Order");
            if (cLine is null || cOrder is null) continue;
            var cProd = h.Find("ProductNo", "Product No", "Material");
            var seen = new HashSet<string>();
            while (rows.MoveNext())
            {
                var order = Cell.Str(rows.Current, cOrder);
                var line = Cell.Str(rows.Current, cLine);
                if (order.Length == 0 || line.Length == 0 || !seen.Add(order)) continue;
                res.Rows.Add(new VupProdRow(order, line, Mb51Parser.NormalizeMaterial(Cell.Str(rows.Current, cProd))));
            }
            return res;
        }
        throw new InvalidDataException("Sheet dengan kolom 'ProductionLine' dan 'OCNumber' (V_UP_PROD_REALIZATION) tidak ditemukan.");
    }
}

/// <summary>Hari lembur manual: line tertentu boleh jalan di tanggal libur/weekend sebanyak <see cref="Shifts"/> shift.</summary>
public sealed record OvertimeDay(DateOnly Date, string Line, int Shifts = 3)
{
    /// <summary>Bobot hari kerja tambahan (3 shift = 1 hari).</summary>
    public double Weight => Math.Clamp(Shifts, 1, 3) / 3.0;
}

/// <summary>Data tambahan untuk laporan realisasi: line aktual per order, SF → FG, dan lembur manual.</summary>
public sealed class RealizationExtras
{
    /// <summary>Nomor order produksi → line aktual (V_UP_PROD_REALIZATION). Null/kosong = belum diupload.</summary>
    public IReadOnlyDictionary<string, string>? OrderLines { get; init; }
    /// <summary>SF (125…) → FG yang memakai SF itu (dari BOM), untuk konversi Eqv SF.</summary>
    public IReadOnlyDictionary<string, string>? SfToFg { get; init; }
    public IReadOnlyList<OvertimeDay> Overtime { get; init; } = Array.Empty<OvertimeDay>();
}

public sealed record DailyPoint(DateOnly Date, double Up1Eqv, double Up2Eqv, double TargetEqv, double DayWeight,
    bool OffDay, IReadOnlyList<string> OvertimeLines)
{
    public double TotalEqv => Up1Eqv + Up2Eqv;
}

public sealed record DailyLine(string Line, string Unit, IReadOnlyDictionary<DateOnly, double> Eqv);

/// <summary>Output harian per tanggal produksi untuk satu definisi (mengikuti sheet Summary di Daily Realization_MB51).</summary>
public sealed class DailyView
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    public required IReadOnlyList<DailyPoint> Points { get; init; }
    public required IReadOnlyList<DailyLine> Lines { get; init; }
}
