using System.Globalization;
using System.IO.Compression;
using System.Xml;

namespace Stp.Core.Xlsx;

/// <summary>
/// Pembaca .xlsx minimal (hanya nilai sel, tanpa format/rumus) supaya tidak bergantung library luar.
/// Cukup untuk file export SAP (MB51, PPDS, Stock, BOM) dan file kerja STP.
/// Nilai rumus diambil dari cache hasil hitung terakhir Excel.
/// </summary>
public sealed class XlsxReader : IDisposable
{
    private const string MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PkgRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";

    private readonly ZipArchive _zip;
    private readonly List<string> _sharedStrings = new();
    private readonly HashSet<int> _dateStyleIndexes = new();
    private readonly Dictionary<string, string> _sheetPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _sheetOrder = new();

    public XlsxReader(Stream stream)
    {
        _zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        LoadSharedStrings();
        LoadStyles();
        LoadWorkbook();
    }

    public static XlsxReader Open(string path) => new(File.OpenRead(path));

    public IReadOnlyList<string> SheetNames => _sheetOrder;

    /// <summary>Baris-baris sheet. Setiap baris = array nilai (string/double/DateTime/bool/null), index 0 = kolom A.</summary>
    public IEnumerable<object?[]> ReadRows(string? sheetName = null)
    {
        var name = sheetName ?? _sheetOrder.FirstOrDefault()
            ?? throw new InvalidDataException("Workbook tidak punya sheet.");
        if (!_sheetPaths.TryGetValue(name, out var path))
            throw new InvalidDataException($"Sheet '{name}' tidak ditemukan. Sheet yang ada: {string.Join(", ", _sheetOrder)}");

        var entry = _zip.GetEntry(path) ?? throw new InvalidDataException($"Bagian {path} tidak ada di file.");
        using var s = entry.Open();
        using var xr = XmlReader.Create(s, new XmlReaderSettings { IgnoreWhitespace = false });

        var nextRow = 1;
        while (xr.ReadToFollowing("row", MainNs))
        {
            var rowNum = int.TryParse(xr.GetAttribute("r"), out var rn) ? rn : nextRow;
            // baris kosong yang dilewati Excel tetap dikembalikan supaya index baris konsisten
            while (nextRow < rowNum) { yield return Array.Empty<object?>(); nextRow++; }
            nextRow = rowNum + 1;

            var cells = new List<object?>();
            if (xr.IsEmptyElement) { yield return cells.ToArray(); continue; }

            using var rowReader = xr.ReadSubtree();
            var col = 0;
            while (rowReader.ReadToFollowing("c", MainNs))
            {
                var r = rowReader.GetAttribute("r");
                if (r is not null) col = ColumnIndex(r);
                var t = rowReader.GetAttribute("t");
                var styleIdx = int.TryParse(rowReader.GetAttribute("s"), out var si) ? si : -1;
                string? raw = null, inline = null;

                if (!rowReader.IsEmptyElement)
                {
                    using var cr = rowReader.ReadSubtree();
                    while (cr.Read())
                    {
                        if (cr.NodeType != XmlNodeType.Element) continue;
                        if (cr.LocalName == "v") raw = cr.ReadElementContentAsString();
                        else if (cr.LocalName == "is") inline = ReadRichText(cr.ReadSubtree());
                    }
                }

                while (cells.Count < col) cells.Add(null);
                cells.Add(Convert(t, raw, inline, styleIdx));
                col++;
            }
            yield return cells.ToArray();
        }
    }

    private object? Convert(string? type, string? raw, string? inline, int styleIdx)
    {
        switch (type)
        {
            case "s":
                return int.TryParse(raw, out var i) && i >= 0 && i < _sharedStrings.Count ? _sharedStrings[i] : null;
            case "inlineStr":
                return inline;
            case "str":
                return raw;
            case "b":
                return raw == "1";
            case "e":
                return null; // #N/A, #REF! dll diperlakukan kosong
        }
        if (raw is null) return null;
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return raw;
        if (styleIdx >= 0 && _dateStyleIndexes.Contains(styleIdx) && d > 0 && d < 2958466)
            return DateTime.FromOADate(d);
        return d;
    }

    private static string ReadRichText(XmlReader r)
    {
        var sb = new System.Text.StringBuilder();
        while (r.Read())
            if (r.NodeType == XmlNodeType.Element && r.LocalName == "t") sb.Append(r.ReadElementContentAsString());
        return sb.ToString();
    }

    /// <summary>"AB12" -> 27 (0-based).</summary>
    public static int ColumnIndex(string cellRef)
    {
        var n = 0;
        foreach (var ch in cellRef)
        {
            if (ch is >= 'A' and <= 'Z') n = n * 26 + (ch - 'A' + 1);
            else if (ch is >= 'a' and <= 'z') n = n * 26 + (ch - 'a' + 1);
            else break;
        }
        return n - 1;
    }

    private void LoadSharedStrings()
    {
        var e = _zip.GetEntry("xl/sharedStrings.xml");
        if (e is null) return;
        using var s = e.Open();
        using var xr = XmlReader.Create(s);
        while (xr.ReadToFollowing("si", MainNs))
            _sharedStrings.Add(ReadRichText(xr.ReadSubtree()));
    }

    private void LoadStyles()
    {
        var e = _zip.GetEntry("xl/styles.xml");
        if (e is null) return;
        var doc = new XmlDocument();
        using (var s = e.Open()) doc.Load(s);
        var ns = new XmlNamespaceManager(doc.NameTable);
        ns.AddNamespace("m", MainNs);

        var customDateFormats = new HashSet<int>();
        foreach (XmlElement nf in doc.SelectNodes("//m:numFmts/m:numFmt", ns)!)
        {
            var code = nf.GetAttribute("formatCode").ToLowerInvariant();
            var stripped = System.Text.RegularExpressions.Regex.Replace(code, "\"[^\"]*\"|\\[[^\\]]*\\]", "");
            if (stripped.IndexOfAny(new[] { 'd', 'y' }) >= 0 || (stripped.Contains('m') && stripped.Contains('h')))
                customDateFormats.Add(int.Parse(nf.GetAttribute("numFmtId"), CultureInfo.InvariantCulture));
        }

        var idx = 0;
        foreach (XmlElement xf in doc.SelectNodes("//m:cellXfs/m:xf", ns)!)
        {
            var id = int.TryParse(xf.GetAttribute("numFmtId"), out var v) ? v : 0;
            if (id is >= 14 and <= 22 or >= 45 and <= 47 || customDateFormats.Contains(id)) _dateStyleIndexes.Add(idx);
            idx++;
        }
    }

    private void LoadWorkbook()
    {
        var rels = new Dictionary<string, string>();
        var relEntry = _zip.GetEntry("xl/_rels/workbook.xml.rels");
        if (relEntry is not null)
        {
            var rd = new XmlDocument();
            using (var s = relEntry.Open()) rd.Load(s);
            foreach (XmlElement rel in rd.GetElementsByTagName("Relationship", PkgRelNs))
            {
                var target = rel.GetAttribute("Target").TrimStart('/');
                if (!target.StartsWith("xl/", StringComparison.OrdinalIgnoreCase)) target = "xl/" + target;
                rels[rel.GetAttribute("Id")] = target;
            }
        }

        var wd = new XmlDocument();
        using (var s = (_zip.GetEntry("xl/workbook.xml") ?? throw new InvalidDataException("Bukan file .xlsx yang valid.")).Open())
            wd.Load(s);
        foreach (XmlElement sh in wd.GetElementsByTagName("sheet", MainNs))
        {
            var name = sh.GetAttribute("name");
            var rid = sh.GetAttribute("id", RelNs);
            if (rels.TryGetValue(rid, out var path))
            {
                _sheetPaths[name] = path;
                _sheetOrder.Add(name);
            }
        }
    }

    public void Dispose() => _zip.Dispose();
}
