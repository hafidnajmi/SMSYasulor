using Stp.Core.Collaboration;

namespace Stp.Core.Storage;

public static class DatasetKinds
{
    public const string Plan = "plan";
    public const string Mb51 = "mb51";
    public const string Calendar = "calendar";
    public const string Feasitool = "feasitool";
    public const string Procockpit = "procockpit";
    public const string Stock = "stock";
    public const string Bom = "bom";
    public const string Ppds = "ppds";
    public const string PmException = "pmexception";
    public const string PmSchedule = "pmschedule";
    public const string FormatCode = "formatcode";
    public const string ProcessPlan = "processplan";
    public const string PoMitrapak = "pomitrapak";
    /// <summary>V_UP_PROD_REALIZATION: nomor order → line aktual (untuk MB51 yang tidak memuat line).</summary>
    public const string VupProd = "vupprod";
    /// <summary>Lembur manual: tanggal libur/weekend + line yang boleh jalan.</summary>
    public const string Overtime = "overtime";
    /// <summary>RM call off yang direquest STP ke supplier (daftar utuh per simpan).</summary>
    public const string CallOff = "calloff";
    public const string CallOffSettings = "calloffsettings";

    /// <summary>Data snapshot (bukan bulanan): disimpan dengan periode tetap "current".</summary>
    public const string CurrentPeriod = "current";
}

public static class Roles
{
    public const string Stp = "STP";
    public const string CountryPlanner = "CP";
    public const string Procurement = "Procurement";
    public const string Up = "UP";
    public const string Viewer = "Viewer";

    public static readonly string[] All = { Stp, CountryPlanner, Procurement, Up, Viewer };

    public static string Label(string role) => role switch
    {
        Stp => "Short Term Planner (admin)",
        CountryPlanner => "Country Planner",
        Procurement => "Procurement",
        Up => "Tim UP",
        _ => "Viewer"
    };
}

public sealed class DatasetInfo
{
    public long Id { get; set; }
    public string Kind { get; set; } = "";
    /// <summary>"2026-11" untuk data bulanan; "all" untuk kalender.</summary>
    public string Period { get; set; } = "";
    public string FileName { get; set; } = "";
    public string UploadedBy { get; set; } = "";
    public DateTime UploadedAtUtc { get; set; }
    public int RowCount { get; set; }
    public string? Note { get; set; }
}

public sealed class UserAccount
{
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Role { get; set; } = Roles.Viewer;
    public string PasswordHash { get; set; } = "";
    public bool Active { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// Penyimpanan app. Dataset disimpan sebagai snapshot utuh (JSON) per upload, sehingga histori
/// bisa ditelusuri dan dihapus otomatis setelah 12 bulan.
/// </summary>
public interface IStpStore
{
    Task InitializeAsync(CancellationToken ct = default);

    Task<long> SaveDatasetAsync(DatasetInfo info, string payloadJson, CancellationToken ct = default);
    Task<DatasetInfo?> GetLatestAsync(string kind, string period, CancellationToken ct = default);
    Task<string?> GetPayloadAsync(long id, CancellationToken ct = default);
    Task<IReadOnlyList<DatasetInfo>> ListDatasetsAsync(int take = 50, CancellationToken ct = default);
    Task<IReadOnlyList<string>> ListPeriodsAsync(string kind, CancellationToken ct = default);
    Task<int> DeleteDatasetsOlderThanAsync(DateTime utc, CancellationToken ct = default);

    Task<UserAccount?> GetUserAsync(string username, CancellationToken ct = default);
    Task<IReadOnlyList<UserAccount>> ListUsersAsync(CancellationToken ct = default);
    Task UpsertUserAsync(UserAccount user, CancellationToken ct = default);
    Task<int> CountUsersAsync(CancellationToken ct = default);

    Task<long> SaveFeedbackAsync(FeedbackItem item, CancellationToken ct = default);   // Id 0 = baru
    Task<FeedbackItem?> GetFeedbackAsync(long id, CancellationToken ct = default);
    Task<IReadOnlyList<FeedbackItem>> ListFeedbackAsync(int take = 300, CancellationToken ct = default);

    Task AddNotificationAsync(Notification n, CancellationToken ct = default);
    Task<IReadOnlyList<Notification>> ListNotificationsAsync(string user, string role, int take = 50, CancellationToken ct = default);
    Task MarkNotificationsReadAsync(string user, string role, CancellationToken ct = default);
}
