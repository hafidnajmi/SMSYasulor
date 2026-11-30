namespace Stp.Core.Models;

/// <summary>Satu baris plan per SKU (sheet "Production Plan" yang dikelola STP).</summary>
public sealed record PlanRow(
    string ProductionUnit,   // UP1 / UP2 / Subcontracting UP
    string ResourceCode,     // LJ3, SCMITRA, ...
    string Line,
    string MaterialCode,
    string Description,
    string IndustrialFormat,
    double Eqv,
    string CatLine,
    double PlanM0,           // bulan berjalan (1-1)
    double PlanM1,
    double PlanM2);

/// <summary>Satu baris MB51 (goods receipt hasil produksi).</summary>
public sealed record Mb51Row(
    string Material,
    string Description,
    double Quantity,         // "Qty in unit of entry"; reversal 102 bernilai negatif
    string MovementType,
    DateTime PostingDate,
    TimeSpan? TimeOfEntry,
    string Order,
    string StorageLocation,
    string MaterialDocument,
    string MaterialDocItem,
    DateTime? EntryDate = null)
{
    /// <summary>
    /// Tanggal produksi dihitung dari Entry Date + Time of Entry (posting date kadang di-set ke hari berikutnya).
    /// Hari produksi mulai jam 07:00; entry sebelum 07:00 adalah output Shift 3 dan masuk ke tanggal sebelumnya.
    /// </summary>
    public DateOnly ProductionDate
    {
        get
        {
            var d = DateOnly.FromDateTime(EntryDate ?? PostingDate);
            return TimeOfEntry is { } t && t < ShiftRules.DayStart ? d.AddDays(-1) : d;
        }
    }
}

public sealed record CalendarDay(DateOnly Date, string Status)
{
    public bool IsWorking => Status.Equals("Working", StringComparison.OrdinalIgnoreCase);
}

public static class ShiftRules
{
    public static readonly TimeSpan DayStart = new(7, 0, 0);
    public const int ShiftsPerDay = 3;
    public const double MinutesPerShift = 430;

    /// <summary>Bagian hari kerja terakhir bulan yang masuk bulan itu: 00–07 Shift 3 sudah bulan berikutnya (17/24 ≈ 0.7).</summary>
    public const double LastDayFraction = 0.7;
}
