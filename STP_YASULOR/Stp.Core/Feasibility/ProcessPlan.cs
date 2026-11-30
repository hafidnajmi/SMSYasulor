using Stp.Core.Models;
using Stp.Core.Parsing;
using Stp.Core.Xlsx;

namespace Stp.Core.Feasibility;

/// <summary>
/// Satu baris jadwal processing bulk manual ("Daily Plan Process &amp; Weighing", sheet Planning).
/// Kolom tangki, inisial operator, dan CM/SD/CT tidak dipakai; yang penting kapan bulk siap.
/// </summary>
public sealed record ProcessPlanEntry(DateOnly Date, string Skid, int RowInSkid, string Bulk, string Description,
    double QtyKg, string Order, int[] ShiftsAssigned, bool Done, DateTime ReadyAt)
{
    /// <summary>Skid "P29" = resource PPDS "WMVP29_800_001" (line "MVP29").</summary>
    public string PpdsLine => "MV" + Skid;
}

public static class ProcessPlanParser
{
    private const int BlockWidth = 11;

    /// <summary>
    /// Blok per hari: baris 3 berisi tanggal di kolom kode bulk (d). Kolom relatif terhadap d:
    /// d-1 skid, d bulk, d+1 deskripsi, d+2 qty (kg), d+3 order, d+4 tangki, d+5..d+7 shift 1..3 (inisial), d+8 status (DONE), d+9 catatan.
    /// Siap = akhir shift terakhir yang diberi inisial; tanpa inisial = akhir shift ke-n untuk baris ke-n skid itu.
    /// </summary>
    public static List<ProcessPlanEntry> Parse(XlsxReader x, DateOnly? from = null)
    {
        var sheet = x.SheetNames.FirstOrDefault(n => n.StartsWith("Planning", StringComparison.OrdinalIgnoreCase)) ?? x.SheetNames[0];
        var rows = x.ReadRows(sheet).ToList();
        if (rows.Count < 4) throw new InvalidDataException("Sheet planning process kosong.");

        var dateCols = new List<(int Col, DateOnly Date)>();
        for (var r = 0; r < Math.Min(6, rows.Count) && dateCols.Count == 0; r++)
            for (var c = 0; c < rows[r].Length; c++)
                if (rows[r][c] is DateTime dt) dateCols.Add((c, DateOnly.FromDateTime(dt)));
        if (dateCols.Count == 0) throw new InvalidDataException("Tanggal blok harian tidak ditemukan di baris atas sheet planning.");
        var headerRow = Enumerable.Range(0, 6).First(r => rows[r].Any(v => v is DateTime));

        var list = new List<ProcessPlanEntry>();
        foreach (var (d, date) in dateCols)
        {
            if (from is not null && date < from) continue;
            string? lastSkid = null; var rowInSkid = 0;
            for (var r = headerRow + 1; r < rows.Count; r++)
            {
                var row = rows[r];
                var skid = Cell.Str(row, d - 1).ToUpperInvariant();
                if (!System.Text.RegularExpressions.Regex.IsMatch(skid, @"^P\d+$")) { lastSkid = null; continue; }
                rowInSkid = skid == lastSkid ? rowInSkid + 1 : 1;
                lastSkid = skid;
                var bulk = Cell.Str(row, d).ToUpperInvariant();
                if (!bulk.StartsWith("ZZ")) continue;   // baris kosong / catatan (cleaning, repair)

                var shifts = Enumerable.Range(0, 3).Where(i => Cell.Str(row, d + 5 + i).Length > 0).Select(i => i + 1).ToArray();
                var lastShift = shifts.Length > 0 ? shifts.Max() : Math.Min(rowInSkid, 3);
                var done = Cell.Str(row, d + 8).Equals("DONE", StringComparison.OrdinalIgnoreCase);
                list.Add(new ProcessPlanEntry(date, skid, rowInSkid, bulk, Cell.Str(row, d + 1), Cell.Num(row, d + 2),
                    Cell.Str(row, d + 3), shifts, done, ShiftEnd(date, lastShift)));
            }
        }
        return list.OrderBy(e => e.ReadyAt).ThenBy(e => e.Skid).ToList();
    }

    /// <summary>Akhir shift: S1 15:00, S2 23:00, S3 07:00 hari berikutnya.</summary>
    public static DateTime ShiftEnd(DateOnly date, int shift) => shift switch
    {
        1 => date.ToDateTime(new TimeOnly(15, 0)),
        2 => date.ToDateTime(new TimeOnly(23, 0)),
        _ => date.AddDays(1).ToDateTime(TimeOnly.FromTimeSpan(ShiftRules.DayStart))
    };
}
