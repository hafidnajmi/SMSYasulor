using Stp.Core.Models;

namespace Stp.Core.Calendar;

/// <summary>
/// Hari kerja berdasarkan Calendar.xlsx (hanya status "Working" = 1 hari).
/// Aturan akhir bulan: kalau tanggal terakhir bulan adalah hari Working, Shift 3-nya (00–07) jatuh
/// di bulan berikutnya, jadi hari itu dihitung 0.7 dan 0.3 sisanya ditambahkan ke bulan berikutnya
/// (dikreditkan pada tanggal 1).
/// </summary>
public sealed class WorkingCalendar
{
    private readonly Dictionary<DateOnly, CalendarDay> _days;

    public WorkingCalendar(IEnumerable<CalendarDay> days)
    {
        _days = days.GroupBy(d => d.Date).ToDictionary(g => g.Key, g => g.Last());
    }

    public bool Covers(DateOnly date) => _days.ContainsKey(date);

    public bool IsWorking(DateOnly date) => _days.TryGetValue(date, out var d) && d.IsWorking;

    public string StatusOf(DateOnly date) => _days.TryGetValue(date, out var d) ? d.Status : "Unknown";

    /// <summary>Bobot hari kerja satu tanggal (0, 0.3, 0.7, 1, 1.3 ...).</summary>
    public double WeightOf(DateOnly date)
    {
        var w = 0.0;
        if (IsWorking(date))
            w += IsLastDayOfMonth(date) ? ShiftRules.LastDayFraction : 1.0;
        if (date.Day == 1)
        {
            var prev = date.AddDays(-1);
            if (IsWorking(prev)) w += 1.0 - ShiftRules.LastDayFraction;
        }
        return Math.Round(w, 6);
    }

    public double TotalWorkingDays(int year, int month)
    {
        var first = new DateOnly(year, month, 1);
        EnsureCovered(first, first.AddMonths(1).AddDays(-1));
        return Sum(first, first.AddMonths(1).AddDays(-1));
    }

    /// <summary>Hari kerja yang sudah lewat dari tanggal 1 sampai <paramref name="cutoff"/> (inklusif).</summary>
    public double PassedWorkingDays(DateOnly cutoff)
    {
        var first = new DateOnly(cutoff.Year, cutoff.Month, 1);
        EnsureCovered(first, cutoff);
        return Sum(first, cutoff);
    }

    private double Sum(DateOnly from, DateOnly to)
    {
        var total = 0.0;
        for (var d = from; d <= to; d = d.AddDays(1)) total += WeightOf(d);
        return Math.Round(total, 6);
    }

    private void EnsureCovered(DateOnly from, DateOnly to)
    {
        if (!Covers(from) || !Covers(to))
            throw new InvalidOperationException(
                $"Kalender kerja belum mencakup {from:yyyy-MM-dd} s.d. {to:yyyy-MM-dd}. Upload Calendar.xlsx terbaru.");
    }

    private static bool IsLastDayOfMonth(DateOnly d) => d.AddDays(1).Month != d.Month;
}
