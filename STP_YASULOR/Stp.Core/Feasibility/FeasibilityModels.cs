namespace Stp.Core.Feasibility;

/// <summary>Satu minggu horizon feasitool, mis. "48" mulai 2026-11-23.</summary>
public sealed record FeasWeek(string Label, DateOnly Start);

/// <summary>Kelompok di Zfeasitoolorig: satu FG/SF + line + production version, dengan plan per minggu.</summary>
public sealed record FeasGroup(string Material, string Description, string Line, string ProductionVersion,
    double[] Plan, List<FeasComponent> Components);

public sealed record FeasComponent(string Code, string Description, string Vendor, string SapStatusIcon, double[] SapProjection);

/// <summary>Baris "projected stock A + B" & "Requirements" dari Procockpit, per material.</summary>
public sealed record ProcockpitItem(string Material, string Description, string Vendor, string MrpGroup,
    double StockOk, double SupplierStock, double LeadTimeDays,
    Dictionary<string, double> Projected, Dictionary<string, double> Requirements,
    double RoundingValue = 0, double MinOrderQty = 0, Dictionary<string, double>? ScheduledLines = null);

public sealed record StockItem(string Material, string Description, string MaterialType,
    double Unrestricted, double QualityInspection, double Blocked, double Restricted)
{
    /// <summary>Stock OK = Unrestricted + Quality Inspection (sama seperti FeasitoolRPM).</summary>
    public double StockOk => Unrestricted + QualityInspection;
}

public sealed record BomLine(string Header, string HeaderDescription, string Alternative, double BaseQty,
    string Item, string ItemDescription, double Qty, string Unit, string ItemType, double LossPct);

/// <summary>Order PPDS (export SAP mentah, sheet ORIG).</summary>
public sealed record PpdsOrder(string Resource, DateTime Start, DateTime End, string OrderNumber,
    string Product, string Description, double Quantity, string Unit, bool Released, bool Fixed)
{
    /// <summary>"WLB5_800_001" -> "LB5", "WMVP32_800_001" -> "MVP32".</summary>
    public string Line => Resource.Length > 1 && Resource[0] == 'W' ? Resource[1..].Split('_')[0] : Resource.Split('_')[0];
    public bool IsBulkOrder => Product.StartsWith("ZZ", StringComparison.OrdinalIgnoreCase);
    /// <summary>Order 300000 (FG/SF) dan 400000 (bulk) = sudah dikonvert STP; selain itu planned order CP.</summary>
    public bool IsConverted => OrderNumber.StartsWith("3000") || OrderNumber.StartsWith("4000");
}

public enum Status { NA, OK, KO }

public sealed record MaterialWeekStatus(string Material, string Line, double[] Plan, Status[] WithBox, Status[] WithoutBox);

public sealed record ComponentShortage(string Component, string Description, string Vendor, string Kind,
    double Unrestricted, double QualityInspection, double[] Projection, bool IsException,
    IReadOnlyList<string> AffectedMaterials, string? FirstKoWeek);

public sealed record BulkCheck(string Bulk, string BulkDescription, double NeedKg, double AvailableBeforeKg, Status Status);

public sealed record OrderFeasibility(PpdsOrder Order, string Week, Status PmWithBox, Status PmWithoutBox,
    IReadOnlyList<string> PmKoComponents, IReadOnlyList<BulkCheck> Bulks, Status BulkStatus,
    Status RmStatus, IReadOnlyList<string> RmKoMaterials)
{
    /// <summary>
    /// Status order = PM tanpa box (keputusan STP 28 Nov 2026: bulk & RM hanya informasi, bukan kriteria KO,
    /// karena jadwal bulk di PPDS belum akurat — tim processing mengatur ulang di jadwal manual).
    /// </summary>
    public Status Overall => PmWithoutBox;
    public bool HasMaterialWarning => BulkStatus == Status.KO || RmStatus == Status.KO;
}

public sealed record BulkCover(string Bulk, string Description, double StockOkKg, double PlannedProductionKg,
    double NeedKg, double? CoverDays, DateOnly? FirstShortDate, int Orders);

public sealed record RmShortage(string Material, string Description, string Vendor, double StockOk,
    IReadOnlyDictionary<string, double> Projected, string? FirstKoWeek, IReadOnlyList<string> AffectedBulks);

public sealed class FeasibilityReport
{
    public required DateOnly AsOf { get; init; }
    public required IReadOnlyList<FeasWeek> Weeks { get; init; }
    public required IReadOnlyList<MaterialWeekStatus> Materials { get; init; }
    public required IReadOnlyList<ComponentShortage> ComponentShortages { get; init; }
    public required IReadOnlyList<OrderFeasibility> Orders { get; init; }
    public required IReadOnlyList<BulkCover> BulkCovers { get; init; }
    public required IReadOnlyList<RmShortage> RmShortages { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }

    /// <summary>% material OK per minggu (yang ada plan), seperti "Availability" di FeasitoolRPM.</summary>
    public double? Availability(int weekIndex, bool withoutBox)
    {
        var st = Materials.Select(m => (withoutBox ? m.WithoutBox : m.WithBox)[weekIndex]).Where(s => s != Status.NA).ToList();
        return st.Count == 0 ? null : st.Count(s => s == Status.OK) / (double)st.Count;
    }
}
