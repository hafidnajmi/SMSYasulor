using System.Security.Claims;
using System.Text.Json;
using Stp.Core.Collaboration;
using Stp.Core.Feasibility;
using Stp.Core.Storage;
using Stp.Core.Xlsx;

namespace Stp.Web.Services;

public sealed record CurrentUser(string Username, string DisplayName, string Role)
{
    public static CurrentUser From(ClaimsPrincipal p)
    {
        var rawRole = p.FindFirst(ClaimTypes.Role)?.Value ?? Roles.Viewer;
        var role = IsAdminRole(rawRole) ? Roles.Stp : rawRole;
        var displayName = p.FindFirst("display_name")?.Value 
            ?? p.FindFirst(ClaimTypes.GivenName)?.Value 
            ?? p.Identity?.Name 
            ?? "";
        return new(p.Identity?.Name ?? "", displayName, role);
    }

    private static bool IsAdminRole(string? role) =>
        !string.IsNullOrEmpty(role) && (
            role.Equals("Admin", StringComparison.OrdinalIgnoreCase) ||
            role.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase) ||
            role.Equals("DEVELOPER", StringComparison.OrdinalIgnoreCase));

    public bool CanGiveFeedback => Role != Roles.Viewer;
    public bool IsStp => Role == Roles.Stp;
}

public sealed class FeedbackForm
{
    public string Type { get; set; } = FeedbackTypes.Comment;
    public string? Reason { get; set; }
    public string? OrderNumber { get; set; }
    public string? Material { get; set; }
    public string? Line { get; set; }
    public string? Message { get; set; }
    public DateOnly? EtaDate { get; set; }
    public double? EtaQty { get; set; }
    public DateOnly? DownDate { get; set; }
    public int? DownShifts { get; set; }
}

/// <summary>Feedback (Modul D) + notifikasi in-app + jadwal PM dari SMS.</summary>
public sealed class CollaborationService(IStpStore store)
{
    private static readonly JsonSerializerOptions Json = new();

    public async Task<(bool Ok, string Message)> CreateAsync(CurrentUser u, FeedbackForm f, CancellationToken ct)
    {
        if (!u.CanGiveFeedback) return (false, "Role Viewer tidak bisa memberi feedback.");
        if (!FeedbackTypes.All.Contains(f.Type)) return (false, "Jenis feedback tidak dikenal.");
        if (string.IsNullOrWhiteSpace(f.Message)) return (false, "Isi pesan feedback.");
        if (f.Type == FeedbackTypes.MaterialEta && (string.IsNullOrWhiteSpace(f.Material) || f.EtaDate is null))
            return (false, "Kedatangan material wajib diisi kode material dan tanggal ETA.");
        if (f.Type == FeedbackTypes.Machine && (string.IsNullOrWhiteSpace(f.Line) || f.DownDate is null))
            return (false, "Perbaikan mesin wajib diisi line dan tanggal.");
        if (f.DownShifts is < 1 or > 21) return (false, "Jumlah shift harus 1–21.");

        var item = new FeedbackItem
        {
            CreatedAtUtc = DateTime.UtcNow, Author = u.Username, AuthorName = u.DisplayName, AuthorRole = u.Role,
            Type = f.Type, Reason = (f.Reason ?? "").Trim(), Message = f.Message!.Trim(),
            OrderNumber = Clean(f.OrderNumber)?.TrimStart('0'), Material = Clean(f.Material)?.ToUpperInvariant(),
            Line = Clean(f.Line)?.ToUpperInvariant(),
            EtaDate = f.EtaDate, EtaQty = f.EtaQty, DownDate = f.DownDate, DownShifts = f.DownShifts
        };
        var id = await store.SaveFeedbackAsync(item, ct);
        if (!u.IsStp)
            await store.AddNotificationAsync(new Notification
            {
                CreatedAtUtc = DateTime.UtcNow, Recipient = Notification.ForRole(Roles.Stp),
                Title = $"Feedback baru: {FeedbackTypes.Label(item.Type)}",
                Body = $"{u.DisplayName} ({Roles.Label(u.Role)}): {Target(item)} — {Shorten(item.Message, 120)}",
                Link = $"/stp/Feedback#fb{id}"
            }, ct);
        return (true, $"Feedback #{id} terkirim ke Short Term Planner.");
    }

    public async Task<(bool Ok, string Message)> RespondAsync(CurrentUser u, long id, string status, string? response, CancellationToken ct)
    {
        if (!u.IsStp) return (false, "Hanya STP yang bisa memproses feedback.");
        if (!FeedbackStatus.All.Contains(status)) return (false, "Status tidak dikenal.");
        var item = await store.GetFeedbackAsync(id, ct);
        if (item is null) return (false, $"Feedback #{id} tidak ditemukan.");
        if (status == FeedbackStatus.Rejected && string.IsNullOrWhiteSpace(response))
            return (false, "Isi alasan bila feedback ditolak.");
        item.Status = status;
        item.Response = Clean(response);
        item.RespondedBy = u.DisplayName;
        item.RespondedAtUtc = DateTime.UtcNow;
        await store.SaveFeedbackAsync(item, ct);
        if (!item.Author.Equals(u.Username, StringComparison.OrdinalIgnoreCase))
            await store.AddNotificationAsync(new Notification
            {
                CreatedAtUtc = DateTime.UtcNow, Recipient = item.Author,
                Title = $"Feedback #{id}: {status}",
                Body = $"{u.DisplayName}: {item.Response ?? status} ({Target(item)})",
                Link = $"/stp/Feedback#fb{id}"
            }, ct);
        return (true, $"Feedback #{id} diubah menjadi {status}.");
    }

    public Task<IReadOnlyList<FeedbackItem>> ListAsync(CancellationToken ct) => store.ListFeedbackAsync(500, ct);

    public async Task<ILookup<string, FeedbackItem>> OpenByOrderAsync(CancellationToken ct) =>
        (await store.ListFeedbackAsync(500, ct)).Where(f => FeedbackStatus.IsOpen(f.Status) && f.OrderNumber is not null)
            .ToLookup(f => f.OrderNumber!);

    /// <summary>ETA terbaru per material dari feedback procurement yang belum ditolak.</summary>
    public async Task<Dictionary<string, FeedbackItem>> LatestEtaByMaterialAsync(CancellationToken ct) =>
        (await store.ListFeedbackAsync(500, ct))
            .Where(f => f.Type == FeedbackTypes.MaterialEta && f.Material is not null && f.Status != FeedbackStatus.Rejected)
            .GroupBy(f => f.Material!).ToDictionary(g => g.Key, g => g.OrderByDescending(f => f.CreatedAtUtc).First());

    // ---------- Jadwal PM ----------
    public async Task<UploadOutcome> UploadPmScheduleAsync(XlsxReader x, string fileName, string user, CancellationToken ct)
    {
        var rows = PmScheduleParser.Parse(x);
        if (rows.Count == 0) return new(false, "Tidak ada jadwal PM yang terbaca.", Array.Empty<string>());
        var periods = rows.GroupBy(r => r.Date.ToString("yyyy-MM")).ToList();
        foreach (var g in periods)
            await store.SaveDatasetAsync(new DatasetInfo
            {
                Kind = DatasetKinds.PmSchedule, Period = g.Key, FileName = Path.GetFileName(fileName), UploadedBy = user,
                UploadedAtUtc = DateTime.UtcNow, RowCount = g.Count()
            }, JsonSerializer.Serialize(g.ToList(), Json), ct);
        var overhaul = rows.Where(r => r.IsOverhaul).Select(r => r.Line).Distinct().ToList();
        return new(true, $"Jadwal PM: {rows.Count} jadwal di {rows.Select(r => r.Line).Distinct().Count()} line ({string.Join(", ", periods.Select(p => p.Key))})"
                         + (overhaul.Count > 0 ? $"; overhaul: {string.Join(", ", overhaul)}." : "."), Array.Empty<string>());
    }

    public async Task<List<PmScheduleEntry>> PmScheduleAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var list = new List<PmScheduleEntry>();
        for (var m = new DateOnly(from.Year, from.Month, 1); m <= to; m = m.AddMonths(1))
        {
            var info = await store.GetLatestAsync(DatasetKinds.PmSchedule, m.ToString("yyyy-MM"), ct);
            if (info is null) continue;
            var rows = JsonSerializer.Deserialize<List<PmScheduleEntry>>(await store.GetPayloadAsync(info.Id, ct) ?? "[]", Json) ?? new();
            list.AddRange(rows.Where(r => r.Date >= from && r.Date <= to));
        }
        return list.OrderBy(r => r.Date).ThenBy(r => r.Line).ToList();
    }

    /// <summary>Cocokkan line PPDS dengan line SMS; line SF (LS19SF) ikut jadwal line induknya (LS19) dan sebaliknya.</summary>
    public static bool SameLine(string ppdsLine, string pmLine) =>
        ppdsLine.Equals(pmLine, StringComparison.OrdinalIgnoreCase)
        || ppdsLine.Equals(pmLine + "SF", StringComparison.OrdinalIgnoreCase)
        || (ppdsLine + "SF").Equals(pmLine, StringComparison.OrdinalIgnoreCase);

    // ---------- Notifikasi ----------
    public Task<IReadOnlyList<Notification>> NotificationsAsync(CurrentUser u, CancellationToken ct) =>
        store.ListNotificationsAsync(u.Username, u.Role, 50, ct);

    public Task MarkReadAsync(CurrentUser u, CancellationToken ct) => store.MarkNotificationsReadAsync(u.Username, u.Role, ct);

    public static string Target(FeedbackItem f) =>
        string.Join(" · ", new[] { f.Line, f.OrderNumber is null ? null : "order " + f.OrderNumber, f.Material }.Where(s => !string.IsNullOrEmpty(s)))
        is { Length: > 0 } t ? t : "umum";

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static string Shorten(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}

public sealed record AlertItem(string Level, string Title, string Body, string? Link);

/// <summary>
/// Alert sistem (dihitung saat dibuka, tidak disimpan) + notifikasi tersimpan. Tahap 1: hanya di dalam app.
/// </summary>
public sealed class AlertService(CollaborationService collab, ReportService reports, FeasibilityService feasibility, CallOffService calloff)
{
    public const double TrendThreshold = 0.95;

    public async Task<List<AlertItem>> SystemAlertsAsync(CurrentUser u, CancellationToken ct)
    {
        var list = new List<AlertItem>();
        if (u.Role is Roles.Viewer) return list;

        var rv = await reports.GetAsync(null, ct);
        if (rv.Report is { } r && u.Role is Roles.Stp or Roles.Up)
        {
            var low = r.ByLine.Where(l => l.Kpi.Trend is { } t && t < TrendThreshold && l.ProductionUnit != "Subcontracting UP")
                .OrderBy(l => l.Kpi.Trend).ToList();
            if (low.Count > 0)
                list.Add(new AlertItem("warning", $"{low.Count} line dengan trend < {TrendThreshold:P0}",
                    string.Join(", ", low.Take(8).Select(l => $"{l.Key} {l.Kpi.Trend:P0}")) + (low.Count > 8 ? " …" : ""), "/stp/Realization"));
        }

        var fv = await feasibility.GetAsync(ct);
        if (fv.Report is { } f && u.Role is Roles.Stp or Roles.Up or Roles.Procurement or Roles.CountryPlanner)
        {
            var limit = f.AsOf.AddDays(2);
            var ko = f.Orders.Where(o => !o.Order.IsBulkOrder && o.Overall == Status.KO && DateOnly.FromDateTime(o.Order.Start) <= limit).ToList();
            if (ko.Count > 0)
                list.Add(new AlertItem("danger", $"{ko.Count} order PPDS KO PM s.d. {limit:dd MMM}",
                    string.Join(", ", ko.Take(6).Select(o => $"{o.Order.Line} {o.Order.Product}")) + (ko.Count > 6 ? " …" : ""), "/stp/Feasibility"));
        }

        if (u.Role is Roles.Stp or Roles.Up or Roles.Procurement or Roles.CountryPlanner)
        {
            var gv = await feasibility.GetGanttAsync(ct);
            if (gv.Error is null && gv.Warning is null)
            {
                var today = DateTime.UtcNow.AddHours(7);
                var limit = today.Date.AddDays(3);
                var bad = gv.Orders.Where(o => !o.Complete && o.Order.End >= today && o.Order.Start < limit).OrderBy(o => o.Order.Start).ToList();
                if (bad.Count > 0)
                    list.Add(new AlertItem("danger", $"{bad.Count} order PPDS mulai s.d. {limit.AddDays(-1):dd MMM} PM belum lengkap (stock)",
                        string.Join(", ", bad.Take(6).Select(o => $"{o.Order.Line} {o.Order.Product}")) + (bad.Count > 6 ? " …" : ""), "/stp/Feasibility/Gantt"));
            }
        }

        if (u.Role is Roles.Stp or Roles.Procurement)
        {
            var cv = await calloff.GetAsync(ct);
            if (cv.Report is { } co)
            {
                var due = co.Suggestions.Where(x => x.RequestBy <= co.Today.AddDays(1)).OrderBy(x => x.RequestBy).ToList();
                if (due.Count > 0)
                    list.Add(new AlertItem(due.Any(x => x.RequestBy < co.Today) ? "danger" : "warning",
                        $"{due.Count} RM call off harus direquest s.d. {co.Today.AddDays(1):dd MMM}",
                        string.Join(", ", due.Take(6).Select(x => $"{x.Material} {x.QtyKg:N0} kg datang {x.ArrivalDate:dd/MM}")), "/stp/CallOff"));
            }
        }

        if (u.IsStp)
        {
            var open = (await collab.ListAsync(ct)).Count(x => FeedbackStatus.IsOpen(x.Status));
            if (open > 0) list.Add(new AlertItem("info", $"{open} feedback belum selesai diproses", "Buka halaman Feedback.", "/stp/Feedback"));
        }
        return list;
    }

    public async Task<int> BadgeCountAsync(CurrentUser u, CancellationToken ct)
    {
        try
        {
            var unread = (await collab.NotificationsAsync(u, ct)).Count(n => !n.IsReadBy(u.Username));
            return unread + (await SystemAlertsAsync(u, ct)).Count;
        }
        catch (Exception) { return 0; }   // badge tidak boleh membuat halaman gagal
    }
}
