using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using global::Stp.Core.Storage;
using global::Stp.Core.Collaboration;
using global::Stp.Core.Feasibility;
using global::Stp.Core.CallOff;
using global::Stp.Core.Models;
using global::Stp.Web.Services;

namespace UPMS.Web.Areas.Stp.Controllers;

[Area("Stp")]
public class AccountController(UserService users, UPMS.Web.Services.IAuthService authService) : Controller
{
    [AllowAnonymous, HttpGet]
    public IActionResult Login(string? returnUrl)
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToAction("Index", "Realization", new { area = "Stp" });
        }
        return View(model: returnUrl);
    }

    [AllowAnonymous, HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(string username, string password, string? returnUrl, CancellationToken ct)
    {
        // 1. Check STP native user accounts
        var u = await users.ValidateAsync(username ?? "", password ?? "", ct);
        if (u is not null)
        {
            var identity = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.Name, u.Username),
                new Claim("display_name", u.DisplayName),
                new Claim(ClaimTypes.Role, u.Role)
            }, CookieAuthenticationDefaults.AuthenticationScheme);
            await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
            return Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToAction("Index", "Realization", new { area = "Stp" });
        }

        // 2. Also allow UPMS / SMS users (e.g. admin, superadmin, developer) to login seamlessly!
        var upmsUser = await authService.ValidateUserAsync(username ?? "", password ?? "");
        if (upmsUser != null && upmsUser.IsActive)
        {
            var principal = authService.CreateClaimsPrincipal(upmsUser);
            await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
            await authService.UpdateLastLoginAsync(upmsUser.Id);
            return Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToAction("Index", "Realization", new { area = "Stp" });
        }

        ViewBag.Error = "Username atau password salah, atau akun nonaktif.";
        return View(model: returnUrl);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction(nameof(Login), new { area = "Stp" });
    }

    [AllowAnonymous]
    public IActionResult Denied() => View();
}

[Area("Stp")]
[Authorize]
public class RealizationController(ReportService reports, OvertimeService overtime) : Controller
{
    public async Task<IActionResult> Index(string? period, CancellationToken ct) =>
        View(await reports.GetAsync(period, ct));

    [Authorize(Policy = "StpOnly"), HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AddOvertime(string? period, DateOnly date, string line, int shifts, CancellationToken ct)
    {
        var err = await overtime.AddAsync(date, line, shifts, User.Identity!.Name!, ct);
        if (err is null) { reports.Invalidate(); TempData["Ok"] = $"Lembur {line.Trim().ToUpperInvariant()} {date:dd MMM yyyy} ({Math.Clamp(shifts, 1, 3)} shift) tersimpan."; }
        else TempData["Error"] = err;
        return RedirectToAction(nameof(Index), new { area = "Stp", period });
    }

    [Authorize(Policy = "StpOnly"), HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RemoveOvertime(string? period, DateOnly date, string line, CancellationToken ct)
    {
        await overtime.RemoveAsync(date, line, User.Identity!.Name!, ct);
        reports.Invalidate();
        TempData["Ok"] = $"Lembur {line} {date:dd MMM yyyy} dihapus.";
        return RedirectToAction(nameof(Index), new { area = "Stp", period });
    }
}

[Area("Stp")]
[Authorize]
public class FeasibilityController(FeasibilityService feasibility, CollaborationService collab, PlanService plans) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var view = await feasibility.GetAsync(ct);
        ViewBag.OpenFeedback = await collab.OpenByOrderAsync(ct);
        ViewBag.Etas = await collab.LatestEtaByMaterialAsync(ct);
        if (view.Report is { } r)
        {
            ViewBag.PmSchedule = await collab.PmScheduleAsync(r.AsOf, r.Orders.Count == 0 ? r.AsOf : DateOnly.FromDateTime(r.Orders.Max(o => o.Order.End)), ct);
            try { ViewBag.Summary = await BuildSummaryAsync(r, ct); }
            catch { ViewBag.Summary = null; }
        }
        return View(view);
    }

    /// <summary>Ringkasan per UP & line: UP dari plan (per material, cadangan per line), B50 & saturation dari Plan & Kapasitas bulan berjalan.</summary>
    private async Task<global::Stp.Core.Feasibility.FeasibilitySummaryReport> BuildSummaryAsync(global::Stp.Core.Feasibility.FeasibilityReport r, CancellationToken ct)
    {
        var pv = await plans.GetAsync(r.AsOf.ToString("yyyy-MM"), ct);
        if (pv.Report is null) pv = await plans.GetAsync(null, ct);
        var unitByMat = await plans.UnitByMaterialAsync(r.AsOf.ToString("yyyy-MM"), ct);
        var unitByLine = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var cap = new Dictionary<string, global::Stp.Core.Feasibility.LineCapacityInfo>(StringComparer.OrdinalIgnoreCase);
        if (pv.Report is { } c)
            foreach (var l in c.Lines)
            {
                unitByLine.TryAdd(l.Line, l.ProductionUnit);
                var m = l.Months[0];
                cap[l.Line] = new(m.RequiredShifts > 0 ? m.PlanQty / m.RequiredShifts * global::Stp.Core.Models.ShiftRules.ShiftsPerDay : null, m.Saturation);
            }
        string Group(string line) => line.EndsWith("SF", StringComparison.OrdinalIgnoreCase) && line.Length > 2 ? line[..^2] : line;
        return global::Stp.Core.Feasibility.FeasibilitySummary.Build(r,
            m => unitByMat.GetValueOrDefault(m.Material) ?? unitByLine.GetValueOrDefault(Group(m.Line)) ?? "(tanpa UP)", cap,
            unit => unit is "UP1" or "UP2");
    }

    public async Task<IActionResult> Gantt(CancellationToken ct)
    {
        ViewBag.Calendar = await feasibility.CalendarAsync(ct);
        return View(await feasibility.GetGanttAsync(ct));
    }
}

[Area("Stp")]
[Authorize]
public class PlanController(PlanService plans) : Controller
{
    public async Task<IActionResult> Index(string? period, CancellationToken ct) => View(await plans.GetAsync(period, ct));
}

[Area("Stp")]
[Authorize]
public class FeedbackController(CollaborationService collab) : Controller
{
    public async Task<IActionResult> Index(string? type, string? order, string? material, string? line, string? status, CancellationToken ct)
    {
        ViewBag.Prefill = new FeedbackForm
        {
            Type = global::Stp.Core.Collaboration.FeedbackTypes.All.Contains(type ?? "") ? type!
                : User.IsInRole(Roles.Procurement) ? global::Stp.Core.Collaboration.FeedbackTypes.MaterialEta : global::Stp.Core.Collaboration.FeedbackTypes.Comment,
            OrderNumber = order, Material = material, Line = line
        };
        ViewBag.StatusFilter = status;
        var items = await collab.ListAsync(ct);
        if (!string.IsNullOrEmpty(status)) items = items.Where(i => status == "open" ? global::Stp.Core.Collaboration.FeedbackStatus.IsOpen(i.Status) : i.Status == status).ToList();
        return View(items);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(FeedbackForm form, CancellationToken ct)
    {
        var (ok, msg) = await collab.CreateAsync(CurrentUser.From(User), form, ct);
        TempData[ok ? "Ok" : "Error"] = msg;
        return RedirectToAction(nameof(Index), new { area = "Stp" });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Policy = "StpOnly")]
    public async Task<IActionResult> Respond(long id, string status, string? response, CancellationToken ct)
    {
        var (ok, msg) = await collab.RespondAsync(CurrentUser.From(User), id, status, response, ct);
        TempData[ok ? "Ok" : "Error"] = msg;
        return Redirect(Url.Action(nameof(Index), new { area = "Stp" }) + $"#fb{id}");
    }
}

[Area("Stp")]
[Authorize]
public class NotificationsController(CollaborationService collab, AlertService alerts) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var u = CurrentUser.From(User);
        ViewBag.Alerts = await alerts.SystemAlertsAsync(u, ct);
        var list = await collab.NotificationsAsync(u, ct);
        ViewBag.User = u.Username;
        var model = list.Select(n => (n, unread: !n.IsReadBy(u.Username))).ToList();
        await collab.MarkReadAsync(u, ct);   // dibuka = dibaca
        return View(model);
    }
}

[Area("Stp")]
[Authorize]
public class CallOffController(CallOffService calloff) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct) => View(await calloff.GetAsync(ct));

    [Authorize(Policy = "CallOffEdit"), HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(string material, DateOnly requestDate, DateOnly arrivalDate, double qty, string? reference, string? note, CancellationToken ct)
    {
        var err = await calloff.AddAsync(material, requestDate, arrivalDate, qty, reference, note, User.Identity!.Name!, ct);
        if (err is not null) TempData["Error"] = err;
        else
        {
            var lead = arrivalDate.DayNumber - requestDate.DayNumber;
            var lim = (await calloff.SettingsAsync(ct)).LeadDays;
            TempData["Ok"] = $"Call off {material.Trim().ToUpperInvariant()} {qty:N0} kg, datang {arrivalDate:dd MMM yyyy} tercatat.";
            if (lead < lim) TempData["Warnings"] = $"Request hanya {lead} hari sebelum kedatangan (minimal {lim} hari kalender). Pastikan supplier sudah konfirmasi.";
        }
        return RedirectToAction(nameof(Index), new { area = "Stp" });
    }

    [Authorize(Policy = "CallOffEdit"), HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Status(string id, global::Stp.Core.CallOff.CallOffStatus status, CancellationToken ct)
    {
        await calloff.SetStatusAsync(id, status, User.Identity!.Name!, ct);
        return RedirectToAction(nameof(Index), new { area = "Stp" });
    }

    [Authorize(Policy = "StpOnly"), HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Settings(string materials, int leadDays, int bufferDays, bool extendWithPpds, bool keepTankFull,
        Dictionary<string, double>? safety, Dictionary<string, double>? rounding, Dictionary<string, double>? tank, CancellationToken ct)
    {
        var s = new global::Stp.Core.CallOff.CallOffSettings
        {
            Materials = materials.Split(new[] { ',', ';', ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(m => m.ToUpperInvariant()).Distinct().ToList(),
            LeadDays = Math.Clamp(leadDays, 0, 60),
            BufferDays = Math.Clamp(bufferDays, 0, 14),
            ExtendWithPpds = extendWithPpds,
            KeepTankFull = keepTankFull,
            TankKg = (tank ?? new()).Where(kv => kv.Value > 0).ToDictionary(kv => kv.Key.ToUpperInvariant(), kv => kv.Value),
            SafetyKg = (safety ?? new()).Where(kv => kv.Value > 0).ToDictionary(kv => kv.Key.ToUpperInvariant(), kv => kv.Value),
            RoundingKg = (rounding ?? new()).Where(kv => kv.Value > 0).ToDictionary(kv => kv.Key.ToUpperInvariant(), kv => kv.Value)
        };
        if (s.Materials.Count == 0) { TempData["Error"] = "Daftar RM tidak boleh kosong."; return RedirectToAction(nameof(Index), new { area = "Stp" }); }
        await calloff.SaveSettingsAsync(s, User.Identity!.Name!, ct);
        TempData["Ok"] = "Pengaturan RM Call Off tersimpan.";
        return RedirectToAction(nameof(Index), new { area = "Stp" });
    }
}

[Area("Stp")]
[Authorize(Policy = "StpOnly")]
public class UploadController(DatasetService datasets, IStpStore store, ILogger<UploadController> logger) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        try
        {
            return View(await store.ListDatasetsAsync(30, ct));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Gagal memuat riwayat upload STP dari database.");
            TempData["Error"] = $"Koneksi database STP bermasalah: {ex.Message}";
            return View(Array.Empty<DatasetInfo>());
        }
    }

    [HttpPost, ValidateAntiForgeryToken, RequestSizeLimit(64 * 1024 * 1024)]
    public async Task<IActionResult> Index(string kind, IFormFile? file, string? period, bool replace, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
        {
            TempData["Error"] = "Pilih file terlebih dahulu.";
            return RedirectToAction(nameof(Index), new { area = "Stp" });
        }
        if (!string.IsNullOrWhiteSpace(period) && !System.Text.RegularExpressions.Regex.IsMatch(period, @"^\d{4}-\d{2}$"))
        {
            TempData["Error"] = "Format periode harus YYYY-MM.";
            return RedirectToAction(nameof(Index), new { area = "Stp" });
        }

        try
        {
            var uploadedBy = User.Identity?.Name ?? User.FindFirst("display_name")?.Value ?? "system";
            await using var s = file.OpenReadStream();
            var res = await datasets.UploadAsync(kind, s, file.FileName, uploadedBy, string.IsNullOrWhiteSpace(period) ? null : period, ct, replace);
            TempData[res.Ok ? "Ok" : "Error"] = res.Message;
            if (res.Warnings.Count > 0)
            {
                var warnText = string.Join("\n", res.Warnings.Take(10)) + (res.Warnings.Count > 10 ? $"\n… dan {res.Warnings.Count - 10} lainnya" : "");
                if (warnText.Length > 900) warnText = warnText[..900] + "\n… (warning dipotong)";
                TempData["Warnings"] = warnText;
            }
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Upload STP dibatalkan atau timeout untuk kind={Kind}, file={File}", kind, file.FileName);
            TempData["Error"] = "Proses upload melebihi batas waktu atau koneksi terputus. Coba ulangi upload.";
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Upload STP gagal untuk kind={Kind}, file={File}", kind, file.FileName);
            var msg = $"Upload gagal ({ex.GetType().Name}): {ex.Message}";
            if (msg.Length > 400) msg = msg[..400] + "…";
            TempData["Error"] = msg;
        }

        return RedirectToAction(nameof(Index), new { area = "Stp" });
    }
}

[Area("Stp")]
[Authorize(Policy = "StpOnly")]
public class UsersController(IStpStore store, UserService users) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct) => View(await store.ListUsersAsync(ct));

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(string username, string displayName, string role, string? password, bool active, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(username))
            TempData["Error"] = "Username wajib diisi.";
        else if (username.Equals(User.Identity!.Name, StringComparison.OrdinalIgnoreCase) && (!active || role != Roles.Stp))
            TempData["Error"] = "Tidak bisa menonaktifkan atau menurunkan role akun sendiri.";
        else
        {
            try
            {
                await users.SetAsync(username, displayName, role, string.IsNullOrEmpty(password) ? null : password, active, ct);
                TempData["Ok"] = $"User {username} tersimpan.";
            }
            catch (ArgumentException e) { TempData["Error"] = e.Message; }
        }
        return RedirectToAction(nameof(Index), new { area = "Stp" });
    }
}

[Area("Stp")]
public class HomeController : Controller
{
    [AllowAnonymous]
    public IActionResult Error() => View();
}
