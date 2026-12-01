using System.Globalization;
using Stp.Core.Models;
using Stp.Core.Xlsx;

namespace Stp.Core.Parsing;

public sealed class ParseResult<T>
{
    public List<T> Rows { get; } = new();
    public List<string> Warnings { get; } = new();
}

/// <summary>Pencarian kolom berdasarkan nama header (tidak peka huruf besar/kecil & spasi).</summary>
public sealed class HeaderMap
{
    private readonly Dictionary<string, int> _map = new();

    public HeaderMap(object?[] header)
    {
        for (var i = 0; i < header.Length; i++)
        {
            var key = Norm(header[i]?.ToString());
            if (key.Length > 0 && !_map.ContainsKey(key)) _map[key] = i;
        }
    }

    public int Require(params string[] names) =>
        Find(names) ?? throw new InvalidDataException($"Kolom '{names[0]}' tidak ditemukan di header.");

    public int? Find(params string[] names)
    {
        foreach (var n in names)
            if (_map.TryGetValue(Norm(n), out var i)) return i;
        return null;
    }

    public static string Norm(string? s) =>
        new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
}

public static class Cell
{
    public static object? At(object?[] row, int i) => i >= 0 && i < row.Length ? row[i] : null;

    public static string Str(object?[] row, int? i) => i is null ? "" : At(row, i.Value) switch
    {
        null => "",
        double d => d.ToString("0.##########", CultureInfo.InvariantCulture),
        DateTime dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        var o => o.ToString()!.Trim().Replace("\0", "")
    };

    public static double Num(object?[] row, int? i)
    {
        if (i is null) return 0;
        return At(row, i.Value) switch
        {
            double d => d,
            string s when TryNum(s, out var v) => v,
            _ => 0
        };
    }

    /// <summary>Menerima "1.234,5", "1,234.5", "4,00" dan format negatif SAP "101.050-".</summary>
    public static bool TryNum(string s, out double v)
    {
        s = s.Trim();
        var neg = s.EndsWith('-');
        if (neg) s = s[..^1];
        if (s.Contains(',') && s.Contains('.'))
            s = s.LastIndexOf(',') > s.LastIndexOf('.') ? s.Replace(".", "").Replace(',', '.') : s.Replace(",", "");
        else if (s.Contains(','))
            s = s.Replace(',', '.');
        var ok = double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        if (ok && neg) v = -v;
        return ok;
    }

    /// <summary>Format angka Eropa ala SAP: titik = ribuan, koma = desimal, minus di belakang ("18.684", "101.050-", "4,00").</summary>
    public static bool TryNumEu(string s, out double v)
    {
        s = s.Trim();
        var neg = s.EndsWith('-');
        if (neg) s = s[..^1];
        s = s.Replace(".", "").Replace(',', '.');
        var ok = double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        if (ok && neg) v = -v;
        return ok;
    }

    public static double NumEu(object?[] row, int? i)
    {
        if (i is null) return 0;
        return At(row, i.Value) switch
        {
            double d => d,
            string s when TryNumEu(s, out var v) => v,
            _ => 0
        };
    }

    public static DateTime? Date(object?[] row, int? i)
    {
        if (i is null) return null;
        return At(row, i.Value) switch
        {
            DateTime dt => dt,
            double d when d > 0 && d < 2958466 => DateTime.FromOADate(d),
            string s when DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) => dt,
            string s when DateTime.TryParseExact(s, new[] { "dd.MM.yyyy", "yyyy.MM.dd", "dd/MM/yyyy" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt2) => dt2,
            _ => null
        };
    }

    public static TimeSpan? Time(object?[] row, int? i)
    {
        if (i is null) return null;
        return At(row, i.Value) switch
        {
            double d => TimeSpan.FromDays(d - Math.Floor(d)),
            DateTime dt => dt.TimeOfDay,
            string s when TimeSpan.TryParse(s, CultureInfo.InvariantCulture, out var t) => t,
            _ => null
        };
    }
}

public static class Mb51Parser
{
    public static ParseResult<Mb51Row> Parse(XlsxReader x, string? sheet = null)
    {
        var res = new ParseResult<Mb51Row>();
        var sheetName = sheet ?? x.SheetNames.FirstOrDefault(n => n.Equals("MB51", StringComparison.OrdinalIgnoreCase))
                        ?? x.SheetNames[0];
        using var rows = x.ReadRows(sheetName).GetEnumerator();
        if (!rows.MoveNext()) throw new InvalidDataException("File MB51 kosong.");
        var h = new HeaderMap(rows.Current);
        var cMat = h.Require("Material");
        var cDesc = h.Find("Material Description");
        var cQty = h.Require("Qty in unit of entry", "Quantity");
        var cMvt = h.Find("Movement Type");
        var cPost = h.Require("Posting Date");
        var cEntry = h.Find("Entry Date");
        var cTime = h.Find("Time of Entry");
        var cOrder = h.Find("Order");
        var cSloc = h.Find("Storage Location");
        var cDoc = h.Find("Material Document");
        var cItem = h.Find("Material Doc.Item", "Material Doc Item");

        var seen = new HashSet<(string, string)>();
        var line = 1;
        while (rows.MoveNext())
        {
            line++;
            var r = rows.Current;
            var mat = Cell.Str(r, cMat);
            if (mat.Length == 0) continue;
            var post = Cell.Date(r, cPost);
            if (post is null) { res.Warnings.Add($"Baris {line}: Posting Date kosong, dilewati."); continue; }

            var doc = Cell.Str(r, cDoc);
            var item = Cell.Str(r, cItem);
            if (doc.Length > 0 && !seen.Add((doc, item)))
            {
                res.Warnings.Add($"Baris {line}: dokumen {doc}/{item} duplikat, dilewati.");
                continue;
            }

            res.Rows.Add(new Mb51Row(
                NormalizeMaterial(mat), Cell.Str(r, cDesc), Cell.Num(r, cQty), Cell.Str(r, cMvt),
                post.Value, Cell.Time(r, cTime), Cell.Str(r, cOrder), Cell.Str(r, cSloc), doc, item,
                Cell.Date(r, cEntry)));
        }
        return res;
    }

    /// <summary>SAP kadang mengekspor nomor material dengan nol di depan (000000000125000917).</summary>
    public static string NormalizeMaterial(string m)
    {
        m = m.Trim();
        return m.Length > 0 && m.All(char.IsDigit) ? m.TrimStart('0') : m.ToUpperInvariant();
    }
}

public static class PlanParser
{
    /// <summary>
    /// Membaca sheet "Production Plan" versi STP: header berisi Production Unit Name, Resource Code, Line,
    /// Material Code, Eqv, Cat.Line, lalu kolom bulan (M, M+1, M+2) tepat setelah "Line Mitrapak".
    /// </summary>
    public const string CpQtySheet = "Monthly (1-1)";
    public const string CpEqvSheet = "Monthly (Eqv)";

    /// <summary>Line yang memakai label "Bottle Hair Care"/"Micellar"; line bottle lain = "Bottle Skin Care".</summary>
    private static readonly HashSet<string> HairCareLines = new(StringComparer.OrdinalIgnoreCase) { "LB17", "LB18", "LB22", "LB24" };
    private static readonly HashSet<string> MicellarLines = new(StringComparer.OrdinalIgnoreCase) { "LB19", "LB20", "LB21" };

    /// <summary>
    /// Membaca file plan. Mendukung dua format:
    /// (1) file asli CP "Detail Production Plan_Snapshot" (sheet "Monthly (1-1)" + "Monthly (Eqv)"), dan
    /// (2) workbook olahan STP dengan sheet "Production Plan".
    /// <paramref name="lineByMaterial"/> (dari Format Code) dipakai untuk menentukan line SKU Mitrapak/subcon.
    /// </summary>
    public static (ParseResult<PlanRow> Result, string[] MonthLabels) Parse(XlsxReader x, string? sheet = null,
        IReadOnlyDictionary<string, string>? lineByMaterial = null, string? period = null)
    {
        if (sheet is null
            && !x.SheetNames.Any(n => n.Equals("Production Plan", StringComparison.OrdinalIgnoreCase))
            && x.SheetNames.Any(n => n.Equals(CpQtySheet, StringComparison.OrdinalIgnoreCase)))
            return ParseCp(x, lineByMaterial, period);

        var res = new ParseResult<PlanRow>();
        var sheetName = sheet ?? x.SheetNames.FirstOrDefault(n => n.Equals("Production Plan", StringComparison.OrdinalIgnoreCase))
                        ?? x.SheetNames[0];

        HeaderMap? h = null;
        object?[]? header = null;
        var line = 0;
        int cUp = 0, cRes = 0, cLine = 0, cMat = 0, cM0 = 0;
        int? cDesc = null, cFmt = null, cEqv = null, cCat = null;
        string[] months = Array.Empty<string>();

        foreach (var r in x.ReadRows(sheetName))
        {
            line++;
            if (h is null)
            {
                if (line > 20) throw new InvalidDataException("Header 'Production Unit Name' tidak ditemukan di 20 baris pertama.");
                var probe = new HeaderMap(r);
                if (probe.Find("Production Unit Name") is null || probe.Find("Material Code") is null) continue;
                h = probe; header = r;
                cUp = h.Require("Production Unit Name");
                cRes = h.Require("Resource Code");
                cLine = h.Find("Line") ?? cRes;
                cMat = h.Require("Material Code");
                cDesc = h.Find("Material Description");
                cFmt = h.Find("Industrial Format Description");
                cEqv = h.Find("Eqv");
                cCat = h.Find("Cat.Line", "Cat Line");
                var anchor = h.Find("Line Mitrapak") ?? cCat ?? cEqv ?? cMat;
                cM0 = anchor + 1;
                months = Enumerable.Range(cM0, 3).Select(i => Cell.Str(header, i)).ToArray();
                continue;
            }

            var up = Cell.Str(r, cUp);
            var mat = Cell.Str(r, cMat);
            if (up.Length == 0 || mat.Length == 0) continue;
            var eqv = cEqv is null ? 1.0 : Cell.Num(r, cEqv);
            if (cEqv is not null && Cell.At(r, cEqv.Value) is null)
            {
                res.Warnings.Add($"Baris {line}: Eqv kosong untuk {mat}, dipakai 1.");
                eqv = 1.0;
            }

            res.Rows.Add(new PlanRow(up, Cell.Str(r, cRes), Cell.Str(r, cLine), Mb51Parser.NormalizeMaterial(mat),
                Cell.Str(r, cDesc), Cell.Str(r, cFmt), eqv, Cell.Str(r, cCat),
                Cell.Num(r, cM0), Cell.Num(r, cM0 + 1), Cell.Num(r, cM0 + 2)));
        }
        if (h is null) throw new InvalidDataException("Sheet plan tidak memiliki header yang dikenali.");
        return (res, months);
    }

    /// <summary>Kategori line untuk laporan "By Format", diturunkan dari format industri + line.</summary>
    public static string CatLineFor(string line, string industrialFormat)
    {
        var f = industrialFormat.Trim().ToUpperInvariant();
        if (f.StartsWith("SACHET")) return "Sachet";
        if (f.StartsWith("TUBE")) return "Tube";
        if (f.StartsWith("JAR")) return "Jar";
        if (f.StartsWith("BOTTLE"))
            return HairCareLines.Contains(line) ? "Bottle Hair Care" : MicellarLines.Contains(line) ? "Micellar" : "Bottle Skin Care";
        return f.Length == 0 ? "Lainnya" : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(f.ToLowerInvariant());
    }

    private static (int Header, HeaderMap Map, object?[] Row, List<object?[]> Data) ReadCpSheet(XlsxReader x, string sheet)
    {
        var name = x.SheetNames.First(n => n.Equals(sheet, StringComparison.OrdinalIgnoreCase));
        var rows = x.ReadRows(name).ToList();
        for (var i = 0; i < Math.Min(rows.Count, 20); i++)
        {
            var m = new HeaderMap(rows[i]);
            if (m.Find("Production Unit Name") is not null && m.Find("Material Code") is not null)
                return (i, m, rows[i], rows.Skip(i + 1).ToList());
        }
        throw new InvalidDataException($"Header 'Production Unit Name' tidak ditemukan di sheet '{sheet}'.");
    }

    /// <summary>"November, 2026" / "Nov 2026" / tanggal Excel -> "2026-11".</summary>
    public static string? MonthKey(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        var s = label.Replace("_Eqv", "").Replace("Sum of", "").Trim();
        foreach (var fmt in new[] { "MMMM, yyyy", "MMMM yyyy", "MMM yyyy", "MMM, yyyy", "yyyy-MM-dd", "yyyy-MM" })
            if (DateTime.TryParseExact(s, fmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                return d.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        return null;
    }

    private static (ParseResult<PlanRow>, string[]) ParseCp(XlsxReader x, IReadOnlyDictionary<string, string>? lineByMaterial, string? period)
    {
        var res = new ParseResult<PlanRow>();
        var (_, h, header, data) = ReadCpSheet(x, CpQtySheet);
        int cUp = h.Require("Production Unit Name"), cRes = h.Require("Resource Code"), cMat = h.Require("Material Code");
        var cDesc = h.Find("Material Description");
        var cFmt = h.Require("Industrial Format Description");
        var cM0 = cFmt + 1;
        if (period is not null)
        {
            // bulan dipilih manual: ambil kolom bulan itu (mis. plan bulan lalu dari file yang masih memuatnya)
            var found = Enumerable.Range(cFmt + 1, Math.Max(0, header.Length - cFmt - 1)).FirstOrDefault(i => MonthKey(Cell.Str(header, i)) == period, -1);
            if (found < 0)
                throw new InvalidDataException($"File plan tidak memuat kolom bulan {period}. Kolom bulan pertama di file: {Cell.Str(header, cFmt + 1)}.");
            cM0 = found;
        }
        var months = Enumerable.Range(cM0, 3).Select(i => Cell.Str(header, i)).ToArray();

        // Eqv = qty eqv / qty 1-1, per SKU + resource (sama seperti kolom Eqv di workbook olahan).
        var eqv = new Dictionary<(string, string), double>();
        if (x.SheetNames.Any(n => n.Equals(CpEqvSheet, StringComparison.OrdinalIgnoreCase)))
        {
            var (_, he, _, dataE) = ReadCpSheet(x, CpEqvSheet);
            int eRes = he.Require("Resource Code"), eMat = he.Require("Material Code"), eM0 = he.Require("Industrial Format Description") + 1;
            // Rasio total (semua bulan) per SKU + resource; baris duplikat ikut dijumlah.
            static Dictionary<(string, string), double> Totals(List<object?[]> rows, int cMat, int cRes, int c0)
            {
                var t = new Dictionary<(string, string), double>();
                foreach (var r in rows)
                {
                    var key = (Mb51Parser.NormalizeMaterial(Cell.Str(r, cMat)), Cell.Str(r, cRes));
                    var sum = 0.0;
                    for (var i = 0; i < 12; i++) sum += Cell.Num(r, c0 + i);
                    t[key] = t.GetValueOrDefault(key) + sum;
                }
                return t;
            }
            var tEqv = Totals(dataE, eMat, eRes, eM0);
            foreach (var (key, q11) in Totals(data, cMat, cRes, cM0))
                if (q11 != 0 && tEqv.TryGetValue(key, out var qe) && qe != 0) eqv[key] = qe / q11;
        }
        else res.Warnings.Add($"Sheet '{CpEqvSheet}' tidak ada: Eqv dianggap 1 untuk semua SKU.");

        var estimatedLines = new List<string>();
        foreach (var r in data)
        {
            var up = Cell.Str(r, cUp);
            var mat = Mb51Parser.NormalizeMaterial(Cell.Str(r, cMat));
            if (up.Length == 0 || mat.Length == 0 || up.Contains("Total", StringComparison.OrdinalIgnoreCase)) continue;
            var resource = Cell.Str(r, cRes);
            var fmt = Cell.Str(r, cFmt);

            // Line: resource code kalau berupa line in-house (L...). Untuk Mitrapak/subcon (SC...) di UP1/UP2,
            // line diambil dari Format Code ("Line UP") bila ada.
            var ln = resource;
            if (!resource.StartsWith("L", StringComparison.OrdinalIgnoreCase) && up != "Subcontracting UP"
                && lineByMaterial is not null && lineByMaterial.TryGetValue(mat, out var fcLine) && fcLine.Length > 0)
            {
                ln = fcLine;
                estimatedLines.Add(mat);
            }

            var e = eqv.TryGetValue((mat, resource), out var ev) ? Math.Round(ev, 10) : 1.0;
            res.Rows.Add(new PlanRow(up, resource, ln, mat, Cell.Str(r, cDesc), fmt, e, CatLineFor(ln, fmt),
                Cell.Num(r, cM0), Cell.Num(r, cM0 + 1), Cell.Num(r, cM0 + 2)));
        }

        // Baris ganda untuk SKU + resource yang sama (ada di file CP) digabung, supaya MB51 tidak terhitung dua kali.
        var merged = res.Rows.GroupBy(p => (p.ProductionUnit, p.ResourceCode, p.MaterialCode))
            .Select(g => g.Count() == 1 ? g.First() : g.First() with
            {
                PlanM0 = g.Sum(p => p.PlanM0), PlanM1 = g.Sum(p => p.PlanM1), PlanM2 = g.Sum(p => p.PlanM2)
            }).ToList();
        if (merged.Count < res.Rows.Count)
            res.Warnings.Add($"{res.Rows.Count - merged.Count} baris ganda (SKU + resource sama) digabung.");
        res.Rows.Clear();
        res.Rows.AddRange(merged);

        var unmapped = res.Rows.Count(p => !p.Line.StartsWith("L", StringComparison.OrdinalIgnoreCase) && p.ProductionUnit != "Subcontracting UP");
        if (estimatedLines.Count > 0)
            res.Warnings.Add($"{estimatedLines.Count} SKU Mitrapak/subcon diberi line dari Format Code (Line UP).");
        if (unmapped > 0)
            res.Warnings.Add($"{unmapped} SKU Mitrapak/subcon belum punya line" +
                             (lineByMaterial is null ? " (upload Format Code dulu, lalu upload ulang plan)." : " di Format Code; ditampilkan dengan resource code-nya."));
        return (res, months);
    }
}

public static class CalendarParser
{
    public static ParseResult<CalendarDay> Parse(XlsxReader x, string? sheet = null)
    {
        var res = new ParseResult<CalendarDay>();
        using var rows = x.ReadRows(sheet).GetEnumerator();
        if (!rows.MoveNext()) throw new InvalidDataException("File kalender kosong.");
        var h = new HeaderMap(rows.Current);
        var cDate = h.Require("WorkDays", "Date", "Tanggal");
        var cStatus = h.Require("Status");
        while (rows.MoveNext())
        {
            var d = Cell.Date(rows.Current, cDate);
            if (d is null) continue;
            res.Rows.Add(new CalendarDay(DateOnly.FromDateTime(d.Value), Cell.Str(rows.Current, cStatus)));
        }
        return res;
    }
}
