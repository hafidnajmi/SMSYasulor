using Stp.Core.Parsing;
using Stp.Core.Xlsx;

namespace Stp.Core.Collaboration;

public static class FeedbackTypes
{
    public const string Sequence = "sequence";        // usulan perubahan sequence (kurangi changeover)
    public const string MaterialEta = "material_eta"; // perubahan kedatangan PM/RM (procurement)
    public const string Machine = "machine";          // perbaikan / servis mesin
    public const string Comment = "comment";          // komentar SKU / order

    public static readonly string[] All = { Sequence, MaterialEta, Machine, Comment };

    public static string Label(string t) => t switch
    {
        Sequence => "Usulan sequence",
        MaterialEta => "Kedatangan PM/RM",
        Machine => "Perbaikan mesin",
        _ => "Komentar"
    };
}

public static class FeedbackStatus
{
    public const string New = "Baru";
    public const string InProgress = "Diproses";
    public const string Accepted = "Diterima";
    public const string Rejected = "Ditolak";
    public static readonly string[] All = { New, InProgress, Accepted, Rejected };
    public static bool IsOpen(string s) => s is New or InProgress;
}

public static class ReasonCategories
{
    public static readonly string[] Default =
        { "Quality", "Material PM", "Material RM", "Bulk", "Mesin/Technical", "Changeover", "Manpower", "Plan Change", "Lainnya" };
}

public sealed class FeedbackItem
{
    public long Id { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public string Author { get; set; } = "";
    public string AuthorName { get; set; } = "";
    public string AuthorRole { get; set; } = "";
    public string Type { get; set; } = FeedbackTypes.Comment;
    public string Reason { get; set; } = "";
    /// <summary>Order PPDS, komponen/material, atau line yang dirujuk (boleh kosong).</summary>
    public string? OrderNumber { get; set; }
    public string? Material { get; set; }
    public string? Line { get; set; }
    public string Message { get; set; } = "";
    /// <summary>Kedatangan material: tanggal ETA & qty.</summary>
    public DateOnly? EtaDate { get; set; }
    public double? EtaQty { get; set; }
    /// <summary>Perbaikan mesin: tanggal mulai & jumlah shift.</summary>
    public DateOnly? DownDate { get; set; }
    public int? DownShifts { get; set; }
    public string Status { get; set; } = FeedbackStatus.New;
    public string? Response { get; set; }
    public string? RespondedBy { get; set; }
    public DateTime? RespondedAtUtc { get; set; }
}

public sealed class Notification
{
    public long Id { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Penerima: username tertentu, atau role (diawali "role:").</summary>
    public string Recipient { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string? Link { get; set; }
    /// <summary>Username yang sudah membaca (notifikasi role bisa dibaca banyak orang).</summary>
    public List<string> ReadBy { get; set; } = new();

    public static string ForRole(string role) => "role:" + role;
    public bool IsFor(string user, string role) =>
        Recipient.Equals(user, StringComparison.OrdinalIgnoreCase) || Recipient == ForRole(role);
    public bool IsReadBy(string user) => ReadBy.Contains(user, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Satu jadwal PM dari SMS (export "Jadwal PM").</summary>
public sealed record PmScheduleEntry(DateOnly Date, string Area, string SmsLine, string Line, string Machine,
    string StatusCode, string StatusText, string Technician, string Note)
{
    /// <summary>Keputusan STP: Plan/Execute/Revision = 1 shift, Overhoul = 3 shift (satu hari penuh).</summary>
    public int Shifts => StatusCode.Equals("O", StringComparison.OrdinalIgnoreCase) ? 3 : 1;
    public bool IsOverhaul => StatusCode.Equals("O", StringComparison.OrdinalIgnoreCase);
}

public static class PmScheduleParser
{
    /// <summary>Kode line SMS + "L" = kode line produksi (J4 -> LJ4).</summary>
    public static string ToProductionLine(string smsLine)
    {
        var s = smsLine.Trim().ToUpperInvariant();
        return s.Length == 0 || s.StartsWith('L') ? s : "L" + s;
    }

    public static List<PmScheduleEntry> Parse(XlsxReader x)
    {
        using var rows = x.ReadRows().GetEnumerator();
        if (!rows.MoveNext()) throw new InvalidDataException("File jadwal PM kosong.");
        var h = new HeaderMap(rows.Current);
        var cDate = h.Require("Tanggal PM", "Tanggal");
        var cArea = h.Find("UP Area", "Area");
        var cLine = h.Require("Line PM", "Line");
        var cMach = h.Find("Mesin PM", "Mesin");
        var cCode = h.Find("Kode Status", "Status");
        var cText = h.Find("Keterangan Status");
        var cTech = h.Find("Teknisi / PIC", "Teknisi");
        var cNote = h.Find("Catatan");
        var list = new List<PmScheduleEntry>();
        while (rows.MoveNext())
        {
            var r = rows.Current;
            var d = Cell.Date(r, cDate);
            var line = Cell.Str(r, cLine);
            if (d is null || line.Length == 0) continue;
            string Clean(int? c) { var v = Cell.Str(r, c); return v == "-" ? "" : v; }
            list.Add(new PmScheduleEntry(DateOnly.FromDateTime(d.Value), Clean(cArea), line, ToProductionLine(line),
                Clean(cMach), Clean(cCode).ToUpperInvariant(), Clean(cText), Clean(cTech), Clean(cNote)));
        }
        return list;
    }
}
