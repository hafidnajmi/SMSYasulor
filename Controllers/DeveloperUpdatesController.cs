using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UPMS.Web.Data;
using UPMS.Web.Helpers;
using UPMS.Web.Models.Entities;

namespace UPMS.Web.Controllers
{
    [Authorize]
    public class DeveloperUpdatesController : Controller
    {
        private readonly UpmsDbContext _db;

        public DeveloperUpdatesController(UpmsDbContext db)
        {
            _db = db;
        }

        private async Task<bool> IsAdminOrDeveloperAsync()
        {
            var curUser = User.Identity?.Name;
            var user = await RbacHelper.GetUserAsync(_db, curUser);
            return RbacHelper.IsAdmin(user, curUser);
        }

        private async Task<string> GetSettingAsync(string key, string defaultValue = "")
        {
            var setting = await _db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.SettingKey == key);
            return setting?.SettingValue ?? defaultValue;
        }

        // GET: /DeveloperUpdates
        public async Task<IActionResult> Index(string? type, string? status, string? search, string? filter, string? sort)
        {
            if (!await IsAdminOrDeveloperAsync())
            {
                TempData["Error"] = "Access Denied: Developer Updates is restricted to Administrators & Developers.";
                return RedirectToAction("Index", "Dashboard");
            }

            // Parse unified filter dropdown if provided
            if (!string.IsNullOrWhiteSpace(filter))
            {
                string f = filter.Trim();
                if (f.StartsWith("status:", StringComparison.OrdinalIgnoreCase))
                {
                    status = f.Substring(7);
                    type = "all";
                }
                else if (f.StartsWith("type:", StringComparison.OrdinalIgnoreCase))
                {
                    type = f.Substring(5);
                    status = "all";
                }
                else if (f.Equals("Published", StringComparison.OrdinalIgnoreCase) || f.Equals("Draft", StringComparison.OrdinalIgnoreCase) || f.Equals("Inactive", StringComparison.OrdinalIgnoreCase))
                {
                    status = f;
                    type = "all";
                }
                else if (f.Equals("Bug Fix", StringComparison.OrdinalIgnoreCase) || f.Equals("Improvement", StringComparison.OrdinalIgnoreCase) || f.Equals("New Feature", StringComparison.OrdinalIgnoreCase) || f.Equals("System Alert", StringComparison.OrdinalIgnoreCase))
                {
                    type = f;
                    status = "all";
                }
                else if (f.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    type = "all";
                    status = "all";
                }
            }

            var allList = await _db.SystemUpdates.AsNoTracking().ToListAsync();
            IEnumerable<SystemUpdate> filtered = allList;

            if (!string.IsNullOrWhiteSpace(type) && !string.Equals(type, "all", StringComparison.OrdinalIgnoreCase))
            {
                string targetType = type.Trim();
                filtered = filtered.Where(u => u.UpdateType.Equals(targetType, StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(status) && !string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
            {
                string targetStatus = status.Trim();
                if (targetStatus.Equals("Inactive", StringComparison.OrdinalIgnoreCase))
                {
                    filtered = filtered.Where(u => !u.IsActive);
                }
                else
                {
                    filtered = filtered.Where(u => u.ReleaseStatus.Equals(targetStatus, StringComparison.OrdinalIgnoreCase));
                }
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                string s = search.Trim();
                filtered = filtered.Where(u =>
                    (u.Title?.Contains(s, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (u.Version?.Contains(s, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (u.Description?.Contains(s, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (u.CreatedBy?.Contains(s, StringComparison.OrdinalIgnoreCase) ?? false));
            }

            string sortMode = string.IsNullOrWhiteSpace(sort) ? "latest" : sort.Trim().ToLowerInvariant();
            filtered = sortMode switch
            {
                "version" => filtered.OrderByDescending(u => ParseSemVer(u.Version)).ThenByDescending(u => u.ReleaseDate ?? u.CreatedAt),
                "drafts" => filtered.OrderBy(u => u.ReleaseStatus.Equals("Draft", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                                    .ThenByDescending(u => u.UpdatedAt ?? u.ReleaseDate ?? u.CreatedAt),
                "oldest" => filtered.OrderBy(u => u.ReleaseDate ?? u.CreatedAt).ThenBy(u => u.Id),
                _ => filtered.OrderByDescending(u => u.ReleaseDate ?? u.CreatedAt).ThenByDescending(u => u.Id)
            };

            ViewBag.TotalCount = allList.Count;
            ViewBag.PublishedCount = allList.Count(u => u.ReleaseStatus.Equals("Published", StringComparison.OrdinalIgnoreCase));
            ViewBag.DraftCount = allList.Count(u => u.ReleaseStatus.Equals("Draft", StringComparison.OrdinalIgnoreCase));
            ViewBag.InactiveCount = allList.Count(u => !u.IsActive);
            ViewBag.BugFixCount = allList.Count(u => u.UpdateType.Equals("Bug Fix", StringComparison.OrdinalIgnoreCase));
            ViewBag.ImprovementCount = allList.Count(u => u.UpdateType.Equals("Improvement", StringComparison.OrdinalIgnoreCase));
            ViewBag.NewFeatureCount = allList.Count(u => u.UpdateType.Equals("New Feature", StringComparison.OrdinalIgnoreCase));
            ViewBag.AlertCount = allList.Count(u => u.UpdateType.Equals("System Alert", StringComparison.OrdinalIgnoreCase));
            ViewBag.ActiveAlertCount = allList.Count(u => u.IsActive && u.ReleaseStatus.Equals("Published", StringComparison.OrdinalIgnoreCase) && u.ShowPopupAlert);

            string selectedFilter = "all";
            if (!string.IsNullOrWhiteSpace(status) && !string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
            {
                selectedFilter = "status:" + status;
            }
            else if (!string.IsNullOrWhiteSpace(type) && !string.Equals(type, "all", StringComparison.OrdinalIgnoreCase))
            {
                selectedFilter = "type:" + type;
            }

            ViewBag.SelectedFilter = selectedFilter;
            ViewBag.SelectedSort = sortMode;
            ViewBag.SelectedType = type ?? "all";
            ViewBag.SelectedStatus = status ?? "all";
            ViewBag.SearchQuery = search ?? "";
            ViewBag.SuggestedVersion = SuggestNextVersion(allList);
            ViewBag.DefaultReceiverEmail = await GetSettingAsync("receiver_email", "");
            ViewBag.EmailEnabled = (await GetSettingAsync("email_enabled", "0")) == "1";

            return View(filtered.ToList());
        }

        private static Version ParseSemVer(string? ver)
        {
            if (string.IsNullOrWhiteSpace(ver)) return new Version(0, 0, 0);
            var clean = System.Text.RegularExpressions.Regex.Match(ver.Trim(), @"(\d+)\.(\d+)(?:\.(\d+))?");
            if (!clean.Success) return new Version(0, 0, 0);
            int major = int.TryParse(clean.Groups[1].Value, out var mj) ? mj : 0;
            int minor = int.TryParse(clean.Groups[2].Value, out var mn) ? mn : 0;
            int patch = clean.Groups[3].Success && int.TryParse(clean.Groups[3].Value, out var pt) ? pt : 0;
            return new Version(major, minor, patch);
        }

        private static string SuggestNextVersion(IEnumerable<SystemUpdate> updates)
        {
            var max = updates.Select(u => ParseSemVer(u.Version)).OrderByDescending(v => v).FirstOrDefault();
            if (max == null || (max.Major == 0 && max.Minor == 0 && max.Build == 0)) return "v1.0.0";
            return $"v{max.Major}.{max.Minor}.{max.Build + 1}";
        }

        // POST: /DeveloperUpdates/Create
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(SystemUpdate model, string? customRecipients)
        {
            if (!await IsAdminOrDeveloperAsync())
            {
                return Forbid();
            }

            if (string.IsNullOrWhiteSpace(model.Title) || string.IsNullOrWhiteSpace(model.Description))
            {
                TempData["Error"] = "Title and changelog description are required.";
                return RedirectToAction(nameof(Index));
            }

            var now = TimeHelper.Now;
            model.Version = string.IsNullOrWhiteSpace(model.Version) ? "v1.0.0" : model.Version.Trim();
            model.Title = model.Title.Trim();
            model.UpdateType = string.IsNullOrWhiteSpace(model.UpdateType) ? "Improvement" : model.UpdateType.Trim();
            model.Description = model.Description.Trim();
            model.ActionRequired = string.IsNullOrWhiteSpace(model.ActionRequired) ? null : model.ActionRequired.Trim();
            model.TargetAudience = string.IsNullOrWhiteSpace(model.TargetAudience) ? "All Users" : model.TargetAudience.Trim();
            model.ReleaseStatus = string.IsNullOrWhiteSpace(model.ReleaseStatus) ? "Published" : model.ReleaseStatus.Trim();
            model.PopupDurationDays = model.PopupDurationDays > 0 ? Math.Clamp(model.PopupDurationDays, 1, 365) : 7;
            
            if (model.ReleaseStatus.Equals("Published", StringComparison.OrdinalIgnoreCase))
            {
                model.ReleaseDate = model.ReleaseDate ?? now;
            }
            else
            {
                model.ReleaseDate = null;
                model.SendEmail = false; // Do not send email for drafts
            }

            model.CreatedBy = User.Identity?.Name ?? "Developer";
            model.CreatedAt = now;
            model.UpdatedAt = now;
            model.IsActive = true;

            // Resolve email recipients
            string recipients = !string.IsNullOrWhiteSpace(customRecipients) 
                ? customRecipients.Trim() 
                : await GetSettingAsync("receiver_email", "");
            model.RecipientEmails = recipients;

            _db.SystemUpdates.Add(model);
            await _db.SaveChangesAsync();

            // Handle Email Broadcast if enabled
            if (model.SendEmail && !string.IsNullOrWhiteSpace(recipients) && model.ReleaseStatus.Equals("Published", StringComparison.OrdinalIgnoreCase))
            {
                var (success, count, error) = await SendBroadcastEmailAsync(model, recipients);
                if (success)
                {
                    model.EmailSentCount = count;
                    model.EmailSentAt = TimeHelper.Now;
                    await _db.SaveChangesAsync();
                    TempData["Success"] = $"Update '{model.Title}' ({model.Version}) successfully published & email broadcast sent to {count} recipient(s).";
                }
                else
                {
                    TempData["Warning"] = $"Update '{model.Title}' saved successfully, but email broadcast failed: {error}";
                }
            }
            else
            {
                TempData["Success"] = model.ReleaseStatus == "Draft" 
                    ? $"Draft update '{model.Title}' ({model.Version}) saved successfully."
                    : $"Update '{model.Title}' ({model.Version}) published to the system successfully.";
            }

            return RedirectToAction(nameof(Index));
        }

        // POST: /DeveloperUpdates/Edit
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, string title, string version, string updateType, string description, string? actionRequired, string targetAudience, string? releaseStatus, DateTime? releaseDate, bool showPopupAlert, int popupDurationDays, bool isActive)
        {
            if (!await IsAdminOrDeveloperAsync()) return Forbid();

            var item = await _db.SystemUpdates.FindAsync(id);
            if (item == null)
            {
                TempData["Error"] = "Update record not found.";
                return RedirectToAction(nameof(Index));
            }

            item.Title = title?.Trim() ?? item.Title;
            item.Version = string.IsNullOrWhiteSpace(version) ? item.Version : version.Trim();
            item.UpdateType = string.IsNullOrWhiteSpace(updateType) ? item.UpdateType : updateType.Trim();
            item.Description = description?.Trim() ?? item.Description;
            item.ActionRequired = string.IsNullOrWhiteSpace(actionRequired) ? null : actionRequired.Trim();
            item.TargetAudience = string.IsNullOrWhiteSpace(targetAudience) ? "All Users" : targetAudience.Trim();

            var now = TimeHelper.Now;
            var newStatus = string.IsNullOrWhiteSpace(releaseStatus) ? item.ReleaseStatus : releaseStatus.Trim();
            if (newStatus.Equals("Published", StringComparison.OrdinalIgnoreCase) && item.ReleaseStatus.Equals("Draft", StringComparison.OrdinalIgnoreCase))
            {
                item.ReleaseDate = releaseDate ?? now;
            }
            else if (newStatus.Equals("Draft", StringComparison.OrdinalIgnoreCase))
            {
                item.ReleaseDate = null;
            }
            else
            {
                item.ReleaseDate = releaseDate ?? item.ReleaseDate ?? now;
            }
            item.ReleaseStatus = newStatus;

            item.ShowPopupAlert = showPopupAlert;
            item.PopupDurationDays = popupDurationDays > 0 ? Math.Clamp(popupDurationDays, 1, 365) : 7;
            item.IsActive = isActive;
            item.UpdatedAt = now;

            await _db.SaveChangesAsync();
            TempData["Success"] = $"Update '{item.Title}' updated successfully.";
            return RedirectToAction(nameof(Index));
        }

        // POST: /DeveloperUpdates/PublishDraft
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> PublishDraft(int id)
        {
            if (!await IsAdminOrDeveloperAsync()) return Forbid();

            var item = await _db.SystemUpdates.FindAsync(id);
            if (item == null)
            {
                TempData["Error"] = "Update record not found.";
                return RedirectToAction(nameof(Index));
            }

            var now = TimeHelper.Now;
            item.ReleaseStatus = "Published";
            item.IsActive = true;
            item.ReleaseDate = now;
            item.UpdatedAt = now;
            await _db.SaveChangesAsync();

            TempData["Success"] = $"Draft '{item.Title}' ({item.Version}) published to system and active in notification bell.";
            return RedirectToAction(nameof(Index));
        }

        // POST: /DeveloperUpdates/Delete
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            if (!await IsAdminOrDeveloperAsync()) return Forbid();

            var item = await _db.SystemUpdates.FindAsync(id);
            if (item == null)
            {
                TempData["Error"] = "Update record not found.";
                return RedirectToAction(nameof(Index));
            }

            _db.SystemUpdates.Remove(item);
            await _db.SaveChangesAsync();
            TempData["Success"] = $"Update '{item.Title}' ({item.Version}) deleted successfully.";
            return RedirectToAction(nameof(Index));
        }

        // POST: /DeveloperUpdates/ToggleActive
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleActive(int id)
        {
            if (!await IsAdminOrDeveloperAsync()) return Json(new { success = false, message = "Access denied." });

            var item = await _db.SystemUpdates.FindAsync(id);
            if (item == null) return Json(new { success = false, message = "Update record not found." });

            item.IsActive = !item.IsActive;
            item.UpdatedAt = TimeHelper.Now;
            await _db.SaveChangesAsync();

            return Json(new { success = true, isActive = item.IsActive, message = $"Update '{item.Version}' is now {(item.IsActive ? "Visible (Active)" : "Hidden (Inactive)")}." });
        }

        // POST: /DeveloperUpdates/ResendEmail
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResendEmail(int id, string? customRecipients)
        {
            if (!await IsAdminOrDeveloperAsync()) return Forbid();

            var item = await _db.SystemUpdates.FindAsync(id);
            if (item == null)
            {
                TempData["Error"] = "Update record not found.";
                return RedirectToAction(nameof(Index));
            }

            string recipients = !string.IsNullOrWhiteSpace(customRecipients) 
                ? customRecipients.Trim() 
                : (!string.IsNullOrWhiteSpace(item.RecipientEmails) ? item.RecipientEmails : await GetSettingAsync("receiver_email", ""));

            if (string.IsNullOrWhiteSpace(recipients))
            {
                TempData["Error"] = "Recipient email list cannot be empty.";
                return RedirectToAction(nameof(Index));
            }

            var (success, count, error) = await SendBroadcastEmailAsync(item, recipients);
            if (success)
            {
                item.EmailSentCount += count;
                item.EmailSentAt = TimeHelper.Now;
                item.SendEmail = true;
                item.RecipientEmails = recipients;
                await _db.SaveChangesAsync();
                TempData["Success"] = $"Email broadcast for '{item.Title}' sent to {count} recipient(s).";
            }
            else
            {
                TempData["Error"] = $"Failed to send email broadcast: {error}";
            }

            return RedirectToAction(nameof(Index));
        }

        // POST: /DeveloperUpdates/SendTestEmail
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SendTestEmail(string title, string version, string updateType, string description, string? actionRequired, string testEmail)
        {
            if (!await IsAdminOrDeveloperAsync()) return Json(new { success = false, message = "Access denied." });

            if (string.IsNullOrWhiteSpace(testEmail))
            {
                return Json(new { success = false, message = "Test destination email cannot be empty." });
            }

            var mockUpdate = new SystemUpdate
            {
                Title = string.IsNullOrWhiteSpace(title) ? "SMS System Update Preview" : title.Trim(),
                Version = string.IsNullOrWhiteSpace(version) ? "v2.5.0" : version.Trim(),
                UpdateType = string.IsNullOrWhiteSpace(updateType) ? "Improvement" : updateType.Trim(),
                Description = string.IsNullOrWhiteSpace(description) ? "Sample changelog description and release notes." : description.Trim(),
                ActionRequired = string.IsNullOrWhiteSpace(actionRequired) ? null : actionRequired.Trim(),
                CreatedBy = User.Identity?.Name ?? "Developer",
                CreatedAt = TimeHelper.Now
            };

            var (success, count, error) = await SendBroadcastEmailAsync(mockUpdate, testEmail.Trim(), isTest: true);
            if (success)
            {
                return Json(new { success = true, message = $"Preview/test email successfully sent to '{testEmail}'." });
            }
            return Json(new { success = false, message = $"Failed to send test email: {error}" });
        }

        // GET: /DeveloperUpdates/GetLatestNotifications (Accessible by all logged-in users for Notification Bell & Login Pop-up)
        [HttpGet]
        public async Task<IActionResult> GetLatestNotifications()
        {
            try
            {
                var curUsername = User.Identity?.Name;
                var curUser = await RbacHelper.GetUserAsync(_db, curUsername);
                bool isAdmin = RbacHelper.IsAdmin(curUser, curUsername);
                string role = (curUser?.Role ?? "").Trim().ToLowerInvariant();
                bool isTechnician = role.Contains("technician") || role.Contains("teknisi");

                var rawUpdates = await _db.SystemUpdates
                    .AsNoTracking()
                    .Where(u => u.IsActive && u.ReleaseStatus == "Published")
                    .OrderByDescending(u => u.ReleaseDate ?? u.CreatedAt)
                    .Take(30)
                    .ToListAsync();

                var updates = rawUpdates.Where(u =>
                {
                    var aud = (u.TargetAudience ?? "All Users").Trim();
                    if (aud.Equals("Admin Only", StringComparison.OrdinalIgnoreCase)) return isAdmin;
                    if (aud.Equals("Technician Only", StringComparison.OrdinalIgnoreCase)) return isAdmin || isTechnician;
                    return true;
                }).Take(15);

                var now = TimeHelper.Now;
                var list = updates.Select(u =>
                {
                    var relDate = u.ReleaseDate ?? u.CreatedAt;
                    var durationDays = u.PopupDurationDays > 0 ? u.PopupDurationDays : 7;
                    var expiryDate = relDate.AddDays(durationDays);
                    var isPopupActive = u.ShowPopupAlert && now <= expiryDate;
                    var daysRemaining = isPopupActive ? Math.Max(1, (int)Math.Ceiling((expiryDate - now).TotalDays)) : 0;

                    return new
                    {
                        id = u.Id,
                        title = u.Title,
                        version = u.Version,
                        type = u.UpdateType,
                        status = u.ReleaseStatus,
                        description = u.Description,
                        actionRequired = u.ActionRequired ?? "",
                        createdBy = u.CreatedBy,
                        releaseDate = relDate.ToString("dd MMM yyyy HH:mm"),
                        createdAt = relDate.ToString("dd MMM yyyy HH:mm"),
                        timeAgo = GetRelativeTime(relDate, now),
                        showAlert = u.ShowPopupAlert,
                        popupDurationDays = durationDays,
                        isPopupActive = isPopupActive,
                        daysRemaining = daysRemaining,
                        isRecent = (now - relDate).TotalHours < 72
                    };
                });

                return Json(new { success = true, data = list });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        // SMTP Email Sender Helper
        private async Task<(bool success, int count, string? error)> SendBroadcastEmailAsync(SystemUpdate update, string recipientsString, bool isTest = false)
        {
            try
            {
                string server = await GetSettingAsync("smtp_server", "smtp.office365.com");
                int port = int.TryParse(await GetSettingAsync("smtp_port", "587"), out int p) ? p : 587;
                string senderEmail = await GetSettingAsync("sender_email", "");
                string senderPassword = await GetSettingAsync("sender_password", "");

                bool emailEnabled = (await GetSettingAsync("email_enabled", "0")) == "1";
                if (!emailEnabled && !isTest)
                {
                    return (false, 0, "Email broadcast dinonaktifkan di Pengaturan Email. Aktifkan broadcast di Settings terlebih dahulu.");
                }

                if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(senderEmail))
                {
                    return (false, 0, "SMTP server atau sender email belum dikonfigurasi di Pengaturan Email.");
                }

                var recipientList = recipientsString
                    .Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(e => !string.IsNullOrWhiteSpace(e) && e.Contains("@"))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (!recipientList.Any())
                {
                    return (false, 0, "No valid recipient email address found.");
                }

                string testPrefix = isTest ? "[TEST PREVIEW] " : "";
                string cleanTitle = (update.Title ?? "").Trim();
                cleanTitle = System.Text.RegularExpressions.Regex.Replace(cleanTitle, @"\[SMS NOTIFICATION\]\s*:?\s*", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
                cleanTitle = System.Text.RegularExpressions.Regex.Replace(cleanTitle, @"^(IMPROVEMENT|NEW FEATURE|BUG FIX|SYSTEM ALERT):\s*", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();

                string subject = $"{testPrefix}{cleanTitle}";
                if (!string.IsNullOrWhiteSpace(update.Version) && !cleanTitle.Contains(update.Version, StringComparison.OrdinalIgnoreCase))
                {
                    subject += $" ({update.Version})";
                }
                string portalUrl = Request != null && Request.Host.HasValue
                    ? $"{Request.Scheme}://{Request.Host}"
                    : "https://smsyasulor.com";
                string htmlBody = BuildMonochromeEmailBody(update, isTest, portalUrl);

                using var client = new SmtpClient(server.Trim(), port)
                {
                    Credentials = new NetworkCredential(senderEmail.Trim(), senderPassword.Trim()),
                    EnableSsl = true,
                    Timeout = 15000
                };

                using var message = new MailMessage
                {
                    From = new MailAddress(senderEmail.Trim(), "UPMS - Unified Production Platform"),
                    Subject = subject,
                    Body = htmlBody,
                    IsBodyHtml = true,
                    BodyEncoding = Encoding.UTF8
                };

                foreach (var r in recipientList)
                {
                    message.To.Add(r);
                }

                await client.SendMailAsync(message);
                return (true, recipientList.Count, null);
            }
            catch (Exception ex)
            {
                var baseEx = ex.GetBaseException();
                string detail = baseEx != null && !string.IsNullOrWhiteSpace(baseEx.Message)
                    ? baseEx.Message
                    : (ex.InnerException != null ? $"{ex.Message} ({ex.InnerException.Message})" : ex.Message);
                return (false, 0, detail);
            }
        }

        // Clean professional corporate memo email template (Minimalist, elegant, non-AI corporate memo)
        private static string BuildMonochromeEmailBody(SystemUpdate update, bool isTest = false, string portalUrl = "https://smsyasulor.com")
        {
            string cleanTitle = (update.Title ?? "").Trim();
            cleanTitle = System.Text.RegularExpressions.Regex.Replace(cleanTitle, @"\[SMS NOTIFICATION\]\s*:?\s*", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
            cleanTitle = System.Text.RegularExpressions.Regex.Replace(cleanTitle, @"^(IMPROVEMENT|NEW FEATURE|BUG FIX|SYSTEM ALERT):\s*", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();

            // Format description into clean corporate memo blocks (headings, paragraphs, bullet lists)
            string descHtml = FormatMemoDescription(update.Description ?? "");

            string actionHtml = "";
            if (!string.IsNullOrWhiteSpace(update.ActionRequired))
            {
                actionHtml = $@"
                <div style=""margin: 18px 0; padding: 12px 16px; background-color: #f8fafc; border-left: 3px solid #0f52ba; font-size: 13.5px; color: #334155; line-height: 1.6;"">
                    <strong style=""color: #0f172a;"">Tindakan Pengguna:</strong> {FormatInlineText(update.ActionRequired)}
                </div>";
            }

            var releaseDate = update.ReleaseDate ?? update.CreatedAt;
            string dateStr = releaseDate.ToString("dd MMMM yyyy");

            return $@"
<!DOCTYPE html>
<html>
<head>
    <meta charset=""utf-8"" />
    <title>{System.Net.WebUtility.HtmlEncode(cleanTitle)}</title>
</head>
<body style=""margin: 0; padding: 24px 0; background-color: #f8fafc; font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif; color: #1e293b;"">
    <table align=""center"" border=""0"" cellpadding=""0"" cellspacing=""0"" width=""600"" style=""max-width: 600px; background-color: #ffffff; border: 1px solid #e2e8f0; border-radius: 6px; overflow: hidden;"">
        <!-- Minimal Corporate Header -->
        <tr>
            <td style=""padding: 20px 28px; border-bottom: 1px solid #edf2f7;"">
                <table border=""0"" cellpadding=""0"" cellspacing=""0"" width=""100%"">
                    <tr>
                        <td style=""vertical-align: middle;"">
                            <span style=""font-size: 16px; font-weight: 700; color: #0f172a; letter-spacing: -0.3px;"">UPMS</span>
                            <span style=""font-size: 13px; color: #64748b; margin-left: 8px;"">| &nbsp;Unified Production Platform</span>
                        </td>
                        <td align=""right"" style=""vertical-align: middle; font-size: 12px; color: #64748b;"">
                            {dateStr}
                        </td>
                    </tr>
                </table>
            </td>
        </tr>

        <!-- Content Area -->
        <tr>
            <td style=""padding: 28px 28px 24px 28px;"">
                {(isTest ? @"<div style=""margin-bottom: 18px; padding: 8px 12px; background-color: #f1f5f9; border-left: 3px solid #64748b; font-size: 12px; color: #475569; font-weight: 600;"">[TEST PREVIEW] Email ini merupakan pratinjau pesan pengumuman sistem.</div>" : "")}

                <h2 style=""margin: 0 0 8px 0; font-size: 17px; font-weight: 700; color: #0f172a; line-height: 1.45;"">
                    {System.Net.WebUtility.HtmlEncode(cleanTitle)}
                </h2>

                <div style=""font-size: 12px; color: #64748b; margin-bottom: 22px; padding-bottom: 14px; border-bottom: 1px solid #f1f5f9;"">
                    Versi: <strong style=""color: #334155;"">{System.Net.WebUtility.HtmlEncode(update.Version)}</strong> &nbsp;&bull;&nbsp; Kategori: {System.Net.WebUtility.HtmlEncode(update.UpdateType)}
                </div>

                <!-- Body Text -->
                <div style=""font-size: 13.5px; line-height: 1.65; color: #334155;"">
                    {descHtml}
                </div>

                {actionHtml}

                <!-- Action Button -->
                <div style=""margin-top: 26px; padding-top: 18px; border-top: 1px solid #f1f5f9;"">
                    <a href=""{System.Net.WebUtility.HtmlEncode(portalUrl)}"" target=""_blank"" style=""display: inline-block; background-color: #0f52ba; color: #ffffff; text-decoration: none; font-size: 13px; font-weight: 600; padding: 9px 20px; border-radius: 4px;"">
                        Akses Portal UPMS &rarr;
                    </a>
                </div>
            </td>
        </tr>

        <!-- Simple Footer -->
        <tr>
            <td style=""padding: 16px 28px; background-color: #f8fafc; border-top: 1px solid #edf2f7; font-size: 11.5px; color: #64748b; line-height: 1.6;"">
                <table border=""0"" cellpadding=""0"" cellspacing=""0"" width=""100%"">
                    <tr>
                        <td>
                            Pemberitahuan resmi dari tim operasional UPMS (Unified Production Platform).<br />
                            Pesan ini dikirimkan secara otomatis untuk seluruh pengguna terdaftar.
                        </td>
                        <td align=""right"" style=""vertical-align: top; font-size: 11px; color: #94a3b8;"">
                            Internal Memo
                        </td>
                    </tr>
                </table>
            </td>
        </tr>
    </table>
</body>
</html>";
        }

        private static string FormatMemoDescription(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";

            var lines = raw.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
            var sb = new StringBuilder();
            bool inList = false;

            foreach (var line in lines)
            {
                var trimmed = line.Trim();

                if (string.IsNullOrWhiteSpace(trimmed))
                {
                    if (inList)
                    {
                        sb.Append("</ul>\n");
                        inList = false;
                    }
                    sb.Append("<div style=\"height: 10px;\"></div>\n");
                    continue;
                }

                // Bullet points
                if (trimmed.StartsWith("- ") || trimmed.StartsWith("* ") || trimmed.StartsWith("• "))
                {
                    if (!inList)
                    {
                        sb.Append("<ul style=\"margin: 6px 0 12px 0; padding-left: 20px;\">\n");
                        inList = true;
                    }
                    var bulletText = trimmed.Substring(2).Trim();
                    sb.Append($"<li style=\"margin-bottom: 6px; color: #334155; font-size: 13.5px; line-height: 1.6;\">{FormatInlineText(bulletText)}</li>\n");
                    continue;
                }

                if (inList)
                {
                    sb.Append("</ul>\n");
                    inList = false;
                }

                // Header lines like Kepada: / Perihal:
                if (trimmed.StartsWith("Kepada:", StringComparison.OrdinalIgnoreCase) || 
                    trimmed.StartsWith("Perihal:", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = trimmed.Split(new[] { ':' }, 2);
                    sb.Append($"<div style=\"font-size: 13.5px; color: #334155; margin-bottom: 4px;\"><strong>{System.Net.WebUtility.HtmlEncode(parts[0])}:</strong> {FormatInlineText(parts[1].Trim())}</div>\n");
                    continue;
                }

                // Numbered headings e.g. "1. SMS (...)"
                if (System.Text.RegularExpressions.Regex.IsMatch(trimmed, @"^\d+\.\s+"))
                {
                    sb.Append($"<div style=\"margin-top: 14px; margin-bottom: 4px; font-size: 14px; font-weight: 700; color: #0f172a;\">{FormatInlineText(trimmed)}</div>\n");
                    continue;
                }

                // Header ending with colon e.g. "Panduan Akses Menu:"
                if (trimmed.EndsWith(":") && trimmed.Length < 70)
                {
                    sb.Append($"<div style=\"margin-top: 14px; margin-bottom: 6px; font-size: 13.5px; font-weight: 700; color: #0f172a;\">{FormatInlineText(trimmed)}</div>\n");
                    continue;
                }

                // Standard text paragraph
                sb.Append($"<p style=\"margin: 0 0 8px 0; font-size: 13.5px; line-height: 1.6; color: #334155;\">{FormatInlineText(trimmed)}</p>\n");
            }

            if (inList)
            {
                sb.Append("</ul>\n");
            }

            return sb.ToString();
        }

        private static string FormatInlineText(string text)
        {
            string encoded = System.Net.WebUtility.HtmlEncode(text);
            encoded = System.Text.RegularExpressions.Regex.Replace(encoded, @"\*\*(.+?)\*\*", "<strong>$1</strong>");
            encoded = System.Text.RegularExpressions.Regex.Replace(encoded, @"\*(.+?)\*", "<em>$1</em>");
            return encoded;
        }

        private static string GetRelativeTime(DateTime date, DateTime now)
        {
            var span = now - date;
            if (span.TotalMinutes < 1) return "Just now";
            if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes}m ago";
            if (span.TotalHours < 24) return $"{(int)span.TotalHours}h ago";
            if (span.TotalDays < 7) return $"{(int)span.TotalDays}d ago";
            return date.ToString("dd MMM yyyy");
        }
    }
}

