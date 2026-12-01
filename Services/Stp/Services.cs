using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Stp.Core.Calendar;
using Stp.Core.Models;
using Stp.Core.Parsing;
using Stp.Core.Realization;
using Stp.Core.Storage;
using Stp.Core.Xlsx;

namespace Stp.Web.Services;

public sealed record UploadOutcome(bool Ok, string Message, IReadOnlyList<string> Warnings, string? Period = null);

/// <summary>Membaca file upload, memvalidasi, lalu menyimpan sebagai snapshot.</summary>
public sealed class DatasetService(IStpStore store, ReportService reports, FeasibilityService feasibility, CollaborationService collab, PlanService plans, MitrapakService mitrapak)
{
    public const int RetentionMonths = 12;
    private static readonly JsonSerializerOptions Json = new();

    public async Task<UploadOutcome> UploadAsync(string kind, Stream file, string fileName, string user, string? period, CancellationToken ct,
        bool replace = false)
    {
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        ms.Position = 0;

        XlsxReader x;
        try { x = new XlsxReader(ms); }
        catch (Exception) { return new(false, "File tidak bisa dibaca. Pastikan formatnya .xlsx (bukan .xls/.csv).", Array.Empty<string>()); }

        using (x)
        {
            try
            {
                if (kind == DatasetKinds.FormatCode)
                    return await plans.UploadFormatCodeAsync(x, fileName, user, ct);
                if (kind == DatasetKinds.PoMitrapak)
                {
                    var o = await mitrapak.UploadPoAsync(x, fileName, user, ct);
                    reports.Invalidate();
                    return o;
                }
                if (kind == DatasetKinds.VupProd)
                {
                    var res = VupProdParser.Parse(x);
                    if (res.Rows.Count == 0) return new(false, "Tidak ada order yang terbaca di V_UP_PROD_REALIZATION.", res.Warnings);
                    await SaveAsync(kind, DatasetKinds.CurrentPeriod, fileName, user, res.Rows, ct);
                    reports.Invalidate();
                    return new(true, $"V_UP_PROD_REALIZATION: {res.Rows.Count:N0} order dengan line aktual ({res.Rows.Select(r => r.Line).Distinct().Count():N0} line).", res.Warnings);
                }
                if (kind == DatasetKinds.PmSchedule)
                    return await collab.UploadPmScheduleAsync(x, fileName, user, ct);
                if (FeasibilityService.Handles(kind))
                {
                    var o = await feasibility.UploadAsync(kind, x, fileName, user, ct);
                    reports.Invalidate();   // BOM/PPDS/Feasitool/Stock dipakai juga untuk SF Mitrapak
                    return o;
                }
                switch (kind)
                {
                    case DatasetKinds.Mb51:
                        return await UploadMb51Async(x, fileName, user, period, replace, ct);
                    case DatasetKinds.Plan:
                    {
                        var (res, months) = PlanParser.Parse(x, null, await plans.LineByMaterialAsync(ct), period);
                        if (res.Rows.Count == 0) return new(false, "Tidak ada baris plan yang terbaca.", res.Warnings);
                        var p = period ?? ParseMonthLabel(months.FirstOrDefault())
                            ?? throw new InvalidDataException($"Bulan plan tidak terbaca dari header '{months.FirstOrDefault()}'. Pilih periode secara manual.");
                        await SaveAsync(kind, p, fileName, user, res.Rows, ct);
                        return new(true, $"Plan {p}: {res.Rows.Count:N0} SKU tersimpan (kolom bulan: {string.Join(", ", months)}).", res.Warnings, p);
                    }
                    case DatasetKinds.Calendar:
                    {
                        var res = CalendarParser.Parse(x);
                        if (res.Rows.Count == 0) return new(false, "Tidak ada tanggal yang terbaca.", res.Warnings);
                        await SaveAsync(kind, "all", fileName, user, res.Rows, ct);
                        return new(true, $"Kalender tersimpan: {res.Rows.Min(r => r.Date):dd MMM yyyy} s.d. {res.Rows.Max(r => r.Date):dd MMM yyyy}, {res.Rows.Count(r => r.IsWorking):N0} hari Working.", res.Warnings);
                    }
                    default:
                        return new(false, $"Jenis data '{kind}' tidak dikenal.", Array.Empty<string>());
                }
            }
            catch (InvalidDataException e)
            {
                return new(false, e.Message, Array.Empty<string>());
            }
            catch (System.Xml.XmlException)
            {
                return new(false, "Struktur XML di dalam file .xlsx rusak atau tidak valid. Coba buka dan Save As ulang sebagai .xlsx di Excel.", Array.Empty<string>());
            }
            catch (FormatException e)
            {
                return new(false, $"Format data tidak valid saat membaca file: {e.Message}", Array.Empty<string>());
            }
        }
    }

    /// <summary>
    /// MB51 dipecah per bulan tanggal produksi lalu digabung dengan data bulan itu yang sudah ada (tanpa dobel, kunci
    /// material document + item). Jadi file yang ditarik tgl 3/4 dan mencakup akhir bulan lalu + awal bulan ini tetap masuk
    /// ke bulannya masing-masing. Bulan yang lebih tua dari bulan mayoritas hanya digabung bila datanya sudah ada
    /// (mis. Shift 3 tgl terakhir bulan lalu tidak membuat periode baru). Pilihan bulan = hanya baris bulan itu.
    /// </summary>
    private async Task<UploadOutcome> UploadMb51Async(XlsxReader x, string fileName, string user, string? period, bool replace, CancellationToken ct)
    {
        var res = Mb51Parser.Parse(x);
        if (res.Rows.Count == 0) return new(false, "Tidak ada baris MB51 yang terbaca.", res.Warnings);
        var byMonth = res.Rows.GroupBy(r => r.ProductionDate.ToString("yyyy-MM", CultureInfo.InvariantCulture))
            .ToDictionary(g => g.Key, g => g.ToList());
        var major = byMonth.OrderByDescending(g => g.Value.Count).First().Key;
        var warnings = new List<string>(res.Warnings);
        List<string> targets;
        if (period is not null)
        {
            if (!byMonth.ContainsKey(period))
                return new(false, $"File ini tidak berisi tanggal produksi di {period} (isi file: {string.Join(", ", byMonth.Keys.OrderBy(k => k))}).", warnings);
            targets = new() { period };
        }
        else
        {
            targets = new();
            foreach (var m in byMonth.Keys.OrderBy(k => k))
            {
                if (string.CompareOrdinal(m, major) >= 0 || await store.GetLatestAsync(DatasetKinds.Mb51, m, ct) is not null) targets.Add(m);
                else warnings.Add($"{byMonth[m].Count:N0} baris bertanggal produksi {m} diabaikan (data MB51 bulan itu belum ada; pilih bulannya bila memang perlu dimasukkan).");
            }
        }

        var parts = new List<string>();
        foreach (var m in targets)
        {
            var rows = byMonth[m];
            var existing = replace ? null : await store.GetLatestAsync(DatasetKinds.Mb51, m, ct);
            var merged = new List<Mb51Row>();
            var keys = new HashSet<string>();
            string Key(Mb51Row r) => r.MaterialDocument.Length > 0 ? r.MaterialDocument + "|" + r.MaterialDocItem
                : string.Join("|", r.Material, r.Quantity, r.PostingDate.Ticks, r.TimeOfEntry, r.Order);
            var before = 0;
            if (existing is not null)
                foreach (var r in JsonSerializer.Deserialize<List<Mb51Row>>(await store.GetPayloadAsync(existing.Id, ct) ?? "[]") ?? new())
                    if (keys.Add(Key(r))) { merged.Add(r); before++; }
            var added = rows.Count(r => keys.Add(Key(r)) && Add(merged, r));
            await SaveAsync(DatasetKinds.Mb51, m, fileName, user, merged, ct);
            var last = merged.Max(r => r.ProductionDate);
            parts.Add(existing is null
                ? $"{m}: {merged.Count:N0} baris (produksi s.d. {last:dd MMM yyyy})"
                : $"{m}: +{added:N0} baris baru, total {merged.Count:N0} (produksi s.d. {last:dd MMM yyyy})");
        }
        return new(true, "MB51 tersimpan " + (replace ? "(mengganti data bulan itu) " : "") + "— " + string.Join("; ", parts) + ".", warnings, targets.Last());

        static bool Add(List<Mb51Row> list, Mb51Row r) { list.Add(r); return true; }
    }

    private async Task SaveAsync<T>(string kind, string period, string fileName, string user, List<T> rows, CancellationToken ct)
    {
        var info = new DatasetInfo
        {
            Kind = kind, Period = period, FileName = Path.GetFileName(fileName), UploadedBy = user,
            UploadedAtUtc = DateTime.UtcNow, RowCount = rows.Count
        };
        await store.SaveDatasetAsync(info, JsonSerializer.Serialize(rows, Json), ct);
        await store.DeleteDatasetsOlderThanAsync(DateTime.UtcNow.AddMonths(-RetentionMonths), ct);
        reports.Invalidate();
    }

    /// <summary>"November, 2026" atau tanggal Excel -> "2026-11".</summary>
    public static string? ParseMonthLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        var s = label.Replace("_Eqv", "").Trim();
        foreach (var fmt in new[] { "MMMM, yyyy", "MMMM yyyy", "MMM yyyy", "yyyy-MM-dd", "yyyy-MM" })
            if (DateTime.TryParseExact(s, fmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                return d.ToString("yyyy-MM");
        return null;
    }
}

public sealed class ReportView
{
    public string Period { get; init; } = "";
    public RealizationReport? Report { get; init; }
    public string? Error { get; init; }
    public DatasetInfo? Plan { get; init; }
    public DatasetInfo? Mb51 { get; init; }
    public DatasetInfo? Calendar { get; init; }
    public IReadOnlyList<string> Periods { get; init; } = Array.Empty<string>();
    public MitrapakContext? Mitrapak { get; init; }
    public DatasetInfo? VupProd { get; init; }
    public IReadOnlyList<OvertimeDay> Overtime { get; init; } = Array.Empty<OvertimeDay>();
}

/// <summary>Menghitung laporan realisasi dari snapshot terbaru (dengan cache sampai ada upload baru).</summary>
public sealed class ReportService(IStpStore store, MitrapakService mitrapak, OvertimeService overtime)
{
    private readonly ConcurrentDictionary<string, RealizationReport> _cache = new();

    public void Invalidate() => _cache.Clear();

    public async Task<ReportView> GetAsync(string? period, CancellationToken ct)
    {
        var periods = (await store.ListPeriodsAsync(DatasetKinds.Mb51, ct))
            .Union(await store.ListPeriodsAsync(DatasetKinds.Plan, ct)).OrderByDescending(p => p).ToList();
        var p = period ?? periods.FirstOrDefault() ?? DateTime.Today.ToString("yyyy-MM");

        var plan = await store.GetLatestAsync(DatasetKinds.Plan, p, ct);
        var mb51 = await store.GetLatestAsync(DatasetKinds.Mb51, p, ct);
        var cal = await store.GetLatestAsync(DatasetKinds.Calendar, "all", ct);

        string? missing = (plan, mb51, cal) switch
        {
            (null, _, _) => $"Plan untuk {p} belum diupload.",
            (_, null, _) => $"MB51 untuk {p} belum diupload.",
            (_, _, null) => "Kalender kerja belum diupload.",
            _ => null
        };
        if (missing is not null)
            return new ReportView { Period = p, Error = missing, Plan = plan, Mb51 = mb51, Calendar = cal, Periods = periods };

        try
        {
            var planRows = await LoadAsync<PlanRow>(plan!.Id, ct);
            var mctx = await mitrapak.GetAsync(planRows, ct);
            // baris bulan ini yang ada di file bulan berikutnya (mis. Shift 3 tanggal terakhir di file tgl 2)
            var nextPeriod = DateTime.ParseExact(p + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture).AddMonths(1).ToString("yyyy-MM");
            var mbNext = await store.GetLatestAsync(DatasetKinds.Mb51, nextPeriod, ct);
            var vup = await store.GetLatestAsync(DatasetKinds.VupProd, DatasetKinds.CurrentPeriod, ct);
            var ots = await overtime.ListAsync(ct);
            var key = $"{p}|{plan.Id}|{mb51!.Id}|{mbNext?.Id}|{cal!.Id}|{mctx.Key}|{vup?.Id}|{string.Join(";", ots.Select(o => $"{o.Date:yyyyMMdd}{o.Line}{o.Shifts}"))}";
            if (!_cache.TryGetValue(key, out var rep))
            {
                var mbRows = await LoadAsync<Mb51Row>(mb51.Id, ct);
                if (mbNext is not null)
                {
                    var seen = mbRows.Select(r => (r.MaterialDocument, r.MaterialDocItem)).ToHashSet();
                    var ym = p;
                    mbRows.AddRange((await LoadAsync<Mb51Row>(mbNext.Id, ct))
                        .Where(r => r.ProductionDate.ToString("yyyy-MM") == ym && seen.Add((r.MaterialDocument, r.MaterialDocItem))));
                }
                var calRows = await LoadAsync<CalendarDay>(cal.Id, ct);
                var (y, m) = (int.Parse(p[..4]), int.Parse(p[5..7]));
                Dictionary<string, string>? orderLines = null;
                if (vup is not null)
                {
                    orderLines = new(StringComparer.Ordinal);
                    foreach (var v in await LoadAsync<VupProdRow>(vup.Id, ct)) orderLines.TryAdd(v.Order, v.Line);
                }
                var extras = new RealizationExtras
                {
                    OrderLines = orderLines,
                    SfToFg = await mitrapak.SfToFgAsync(planRows, ct),
                    Overtime = ots
                };
                rep = RealizationCalculator.Calculate(y, m, MitrapakLinker.ApplyLines(planRows, mctx.Input.Links), mbRows,
                    new WorkingCalendar(calRows), mitrapak: mctx.Input, extras: extras);
                _cache[key] = rep;
            }
            return new ReportView { Period = p, Report = rep, Plan = plan, Mb51 = mb51, Calendar = cal, Periods = periods, Mitrapak = mctx, VupProd = vup, Overtime = ots };
        }
        catch (InvalidOperationException e)
        {
            return new ReportView { Period = p, Error = e.Message, Plan = plan, Mb51 = mb51, Calendar = cal, Periods = periods };
        }
    }

    private async Task<List<T>> LoadAsync<T>(long id, CancellationToken ct) =>
        JsonSerializer.Deserialize<List<T>>(await store.GetPayloadAsync(id, ct) ?? "[]") ?? new();
}

public sealed class UserService(IStpStore store)
{
    private readonly PasswordHasher<UserAccount> _hasher = new();

    public async Task<UserAccount?> ValidateAsync(string username, string password, CancellationToken ct)
    {
        var u = await store.GetUserAsync(username.Trim(), ct);
        if (u is null || !u.Active) return null;
        var r = _hasher.VerifyHashedPassword(u, u.PasswordHash, password);
        if (r == PasswordVerificationResult.Failed) return null;
        if (r == PasswordVerificationResult.SuccessRehashNeeded)
        {
            u.PasswordHash = _hasher.HashPassword(u, password);
            await store.UpsertUserAsync(u, ct);
        }
        return u;
    }

    public async Task SetAsync(string username, string displayName, string role, string? newPassword, bool active, CancellationToken ct)
    {
        if (!Roles.All.Contains(role)) throw new ArgumentException("Role tidak dikenal.");
        var u = await store.GetUserAsync(username, ct) ?? new UserAccount { Username = username.Trim(), CreatedAtUtc = DateTime.UtcNow };
        if (u.PasswordHash.Length == 0 && string.IsNullOrEmpty(newPassword))
            throw new ArgumentException("Password wajib diisi untuk user baru.");
        u.DisplayName = string.IsNullOrWhiteSpace(displayName) ? u.Username : displayName.Trim();
        u.Role = role;
        u.Active = active;
        if (!string.IsNullOrEmpty(newPassword))
        {
            if (newPassword.Length < 8) throw new ArgumentException("Password minimal 8 karakter.");
            u.PasswordHash = _hasher.HashPassword(u, newPassword);
        }
        await store.UpsertUserAsync(u, ct);
    }

    public async Task EnsureFirstAdminAsync(string? user, string? password, ILogger log)
    {
        if (await store.CountUsersAsync() > 0) return;
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(password))
        {
            log.LogWarning("Belum ada user. Set env STP_ADMIN_USER dan STP_ADMIN_PASSWORD lalu restart untuk membuat admin pertama.");
            return;
        }
        await SetAsync(user, user, Roles.Stp, password, true, CancellationToken.None);
        log.LogInformation("Admin pertama '{User}' dibuat.", user);
    }
}
