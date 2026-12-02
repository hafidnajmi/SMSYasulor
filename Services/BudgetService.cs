using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using UPMS.Web.Data;
using UPMS.Web.Helpers;
using UPMS.Web.Models.Entities;

namespace UPMS.Web.Services
{
    public class BudgetCategorySummary
    {
        public string Category { get; set; } = string.Empty;
        public bool HasConfig { get; set; }
        public int TransactionCount { get; set; }
        public int LatestTransactionId { get; set; }
        public decimal AllocatedAmount { get; set; }
        public decimal AlertLimit { get; set; }
        public decimal UsedAmount { get; set; }
        public decimal RemainingAmount => AllocatedAmount - UsedAmount;
        public decimal UsedPercent => AllocatedAmount > 0m ? Math.Round(UsedAmount / AllocatedAmount * 100m, 1) : 0m;
        public bool IsOverBudget => HasConfig && RemainingAmount < 0m;
        public bool IsUnderLimit => HasConfig && AllocatedAmount > 0m && ((AlertLimit > 0m && RemainingAmount <= AlertLimit) || RemainingAmount < 0m);
        public decimal VarianceToLimit => RemainingAmount - AlertLimit;
        public string? UpdatedBy { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }

    public class BudgetTransactionAuditDto
    {
        public int Id { get; set; }
        public DateTime Tanggal { get; set; }
        public string? PartNumber { get; set; }
        public string ItemName { get; set; } = string.Empty;
        public string? PuNumber { get; set; }
        public string BudgetCode { get; set; } = string.Empty;
        public string Category { get; set; } = "CapEx";
        public int Qty { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal TotalAmount => Qty * UnitPrice;
    }

    public class BudgetDashboardSummary
    {
        public int Year { get; set; }
        public BudgetCategorySummary CapEx { get; set; } = new() { Category = "CapEx" };
        public BudgetCategorySummary S37 { get; set; } = new() { Category = "S37" };
        public List<BudgetTransactionAuditDto> Transactions { get; set; } = new();
    }

    public class BudgetAlertResult
    {
        public bool Triggered { get; set; }
        public bool Sent { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    public interface IBudgetService
    {
        Task<BudgetDashboardSummary> GetYearSummaryAsync(int year, bool includeTransactions = false);
        Task<(bool Ok, string Message)> SaveAnnualBudgetsAsync(
            int year,
            decimal capexAmount,
            decimal capexAlertLimit,
            decimal s37Amount,
            decimal s37AlertLimit,
            string username);
        Task<BudgetAlertResult> CheckAndSendBudgetAlertAsync(int year, string triggerReason, bool forceSend = false);
    }

    public class BudgetService : IBudgetService
    {
        private readonly UpmsDbContext _db;
        private readonly ILogger<BudgetService> _logger;

        public BudgetService(UpmsDbContext db, ILogger<BudgetService> logger)
        {
            _db = db;
            _logger = logger;
        }

        public static string NormalizeCategory(string? raw)
        {
            if (!string.IsNullOrWhiteSpace(raw) && raw.Trim().Equals("S37", StringComparison.OrdinalIgnoreCase))
            {
                return "S37";
            }
            return "CapEx";
        }

        public static string NormalizeCode(string? raw)
            => string.IsNullOrWhiteSpace(raw) ? string.Empty : raw.Trim().ToUpperInvariant();

        /// <summary>
        /// Resolves whether a Stock In transaction belongs to "S37" or "CapEx".
        /// Explicit BudgetCategory takes precedence; otherwise infers "S37" if BudgetCode contains "S37".
        /// </summary>
        public static string ResolveStockInCategory(string? budgetCategory, string? budgetCode)
        {
            if (!string.IsNullOrWhiteSpace(budgetCategory))
            {
                var cat = budgetCategory.Trim();
                if (cat.Equals("S37", StringComparison.OrdinalIgnoreCase)) return "S37";
                if (cat.Equals("CapEx", StringComparison.OrdinalIgnoreCase)) return "CapEx";
            }

            if (!string.IsNullOrWhiteSpace(budgetCode) &&
                budgetCode.Contains("S37", StringComparison.OrdinalIgnoreCase))
            {
                return "S37";
            }

            return "CapEx";
        }

        public async Task<BudgetDashboardSummary> GetYearSummaryAsync(int year, bool includeTransactions = false)
        {
            int targetYear = year > 0 ? year : TimeHelper.Now.Year;

            var allocations = await _db.BudgetAllocations
                .AsNoTracking()
                .Where(b => b.BudgetYear == targetYear)
                .ToListAsync();

            var stockInRows = await _db.BarangMasuks
                .AsNoTracking()
                .Where(b => b.Tanggal.Year == targetYear &&
                            (b.ApprovalStatus == null || b.ApprovalStatus == "Approved") &&
                            b.UnitPrice != null && b.UnitPrice > 0 &&
                            ((b.BudgetCode != null && b.BudgetCode != "") || (b.BudgetCategory != null && b.BudgetCategory != "")))
                .OrderByDescending(b => b.Tanggal)
                .ThenByDescending(b => b.Id)
                .ToListAsync();

            decimal capexSpent = 0m, s37Spent = 0m;
            int capexTx = 0, s37Tx = 0;
            int capexMaxId = 0, s37MaxId = 0;
            var txAudits = includeTransactions ? new List<BudgetTransactionAuditDto>(stockInRows.Count) : new List<BudgetTransactionAuditDto>();

            foreach (var row in stockInRows)
            {
                var cat = ResolveStockInCategory(row.BudgetCategory, row.BudgetCode);
                decimal amount = row.Qty * (row.UnitPrice ?? 0m);

                if (cat == "S37")
                {
                    s37Spent += amount;
                    s37Tx++;
                    if (row.Id > s37MaxId) s37MaxId = row.Id;
                }
                else
                {
                    capexSpent += amount;
                    capexTx++;
                    if (row.Id > capexMaxId) capexMaxId = row.Id;
                }

                if (includeTransactions)
                {
                    txAudits.Add(new BudgetTransactionAuditDto
                    {
                        Id = row.Id,
                        Tanggal = row.Tanggal,
                        PartNumber = row.PartNumber,
                        ItemName = row.ItemName,
                        PuNumber = !string.IsNullOrWhiteSpace(row.PuNumber) ? row.PuNumber : row.PoNumber,
                        BudgetCode = NormalizeCode(row.BudgetCode),
                        Category = cat,
                        Qty = row.Qty,
                        UnitPrice = row.UnitPrice ?? 0m
                    });
                }
            }

            BudgetCategorySummary BuildSummary(string category, decimal spent, int txCount, int maxTxId)
            {
                var rows = allocations
                    .Where(a => NormalizeCategory(a.BudgetCategory).Equals(category, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var latest = rows.OrderByDescending(r => r.UpdatedAt).FirstOrDefault();

                return new BudgetCategorySummary
                {
                    Category = category,
                    HasConfig = rows.Count > 0,
                    TransactionCount = txCount,
                    LatestTransactionId = maxTxId,
                    AllocatedAmount = rows.Sum(r => r.AllocatedAmount),
                    AlertLimit = rows.Sum(r => r.AlertLimit),
                    UsedAmount = spent,
                    UpdatedBy = latest?.UpdatedBy,
                    UpdatedAt = latest?.UpdatedAt
                };
            }

            return new BudgetDashboardSummary
            {
                Year = targetYear,
                CapEx = BuildSummary("CapEx", capexSpent, capexTx, capexMaxId),
                S37 = BuildSummary("S37", s37Spent, s37Tx, s37MaxId),
                Transactions = txAudits
            };
        }

        public async Task<(bool Ok, string Message)> SaveAnnualBudgetsAsync(
            int year,
            decimal capexAmount,
            decimal capexAlertLimit,
            decimal s37Amount,
            decimal s37AlertLimit,
            string username)
        {
            if (year < 2010 || year > 2100)
            {
                return (false, "Tahun budget tidak valid.");
            }
            if (capexAmount < 0 || s37Amount < 0 || capexAlertLimit < 0 || s37AlertLimit < 0)
            {
                return (false, "Total Budget dan Alert Limit tidak boleh bernilai negatif.");
            }

            string actor = string.IsNullOrWhiteSpace(username) ? "admin" : username;
            var now = TimeHelper.Now;

            var existingYearRows = await _db.BudgetAllocations
                .Where(b => b.BudgetYear == year)
                .ToListAsync();

            async Task UpsertAnnualCategoryAsync(string category, string code, decimal amount, decimal alertLimit)
            {
                var matching = existingYearRows
                    .Where(r => NormalizeCategory(r.BudgetCategory).Equals(category, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(r => r.Id)
                    .ToList();

                BudgetAllocation primary;
                string action;
                if (matching.Count > 0)
                {
                    primary = matching[0];
                    if (matching.Count > 1)
                    {
                        _db.BudgetAllocations.RemoveRange(matching.Skip(1));
                    }
                    action = "UPDATE";
                }
                else
                {
                    primary = new BudgetAllocation { CreatedAt = now };
                    _db.BudgetAllocations.Add(primary);
                    action = "INSERT";
                }

                primary.BudgetYear = year;
                primary.BudgetCategory = category;
                primary.BudgetCode = code;
                primary.AllocatedAmount = amount;
                primary.AlertLimit = alertLimit;
                primary.ManualAdjustment = 0m;
                primary.Description = $"Annual Budget {category} ({year})";
                primary.Notes = null;
                primary.UpdatedBy = actor;
                primary.UpdatedAt = now;

                await _db.SaveChangesAsync();

                _db.AuditLogs.Add(new AuditLog
                {
                    TableName = "Budget_Allocation",
                    RecordId = primary.Id.ToString(),
                    Action = action,
                    NewData = JsonSerializer.Serialize(primary),
                    ChangedBy = actor,
                    ChangedAt = now
                });
            }

            await UpsertAnnualCategoryAsync("CapEx", "CAPEX", capexAmount, capexAlertLimit);
            await UpsertAnnualCategoryAsync("S37", "S37", s37Amount, s37AlertLimit);
            await _db.SaveChangesAsync();

            return (true, $"Budget & Alert Limit CapEx & S37 tahun {year} berhasil disimpan.");
        }

        public async Task<BudgetAlertResult> CheckAndSendBudgetAlertAsync(int year, string triggerReason, bool forceSend = false)
        {
            int targetYear = year > 0 ? year : TimeHelper.Now.Year;
            var summary = await GetYearSummaryAsync(targetYear, includeTransactions: true);

            var allCategories = new List<BudgetCategorySummary> { summary.CapEx, summary.S37 };
            var underLimitCategories = allCategories.Where(c => c.IsUnderLimit).ToList();

            // Clear stored alert state for categories that are back above limit
            foreach (var cat in allCategories.Where(c => !c.IsUnderLimit))
            {
                await DeleteSettingIfExistsAsync(StateKey(targetYear, cat.Category));
            }

            var toNotify = new List<BudgetCategorySummary>();
            if (forceSend)
            {
                toNotify = underLimitCategories.Count > 0 ? underLimitCategories : allCategories;
            }
            else
            {
                foreach (var cat in underLimitCategories)
                {
                    string key = StateKey(targetYear, cat.Category);
                    string currentFingerprint = BuildFingerprint(cat);
                    string lastSentFingerprint = await GetSettingAsync(key, "");
                    if (!string.Equals(lastSentFingerprint, currentFingerprint, StringComparison.Ordinal))
                    {
                        toNotify.Add(cat);
                    }
                }
            }

            if (toNotify.Count == 0)
            {
                return new BudgetAlertResult
                {
                    Triggered = underLimitCategories.Count > 0,
                    Sent = false,
                    Message = underLimitCategories.Count > 0
                        ? "Budget masih berada di bawah limit (notifikasi untuk status terbaru sudah dikirim sebelumnya)."
                        : "Semua kategori budget masih berada di atas batas limit."
                };
            }

            string emailEnabled = await GetSettingAsync("email_enabled", "0");
            if (!forceSend && emailEnabled != "1")
            {
                return new BudgetAlertResult
                {
                    Triggered = true,
                    Sent = false,
                    Message = "Fitur Email belum diaktifkan di menu Email Settings."
                };
            }

            string smtpServer = await GetSettingAsync("smtp_server", "");
            int smtpPort = int.TryParse(await GetSettingAsync("smtp_port", "587"), out int parsedPort) ? parsedPort : 587;
            string senderEmail = await GetSettingAsync("sender_email", "");
            string senderPass = await GetSettingAsync("sender_password", "");
            string receiverRaw = await GetSettingAsync("receiver_email", "");

            if (string.IsNullOrWhiteSpace(smtpServer) || string.IsNullOrWhiteSpace(senderEmail) || string.IsNullOrWhiteSpace(receiverRaw))
            {
                return new BudgetAlertResult
                {
                    Triggered = true,
                    Sent = false,
                    Message = "Konfigurasi SMTP atau Email Penerima di Email Settings belum lengkap."
                };
            }

            var recipients = receiverRaw
                .Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .ToArray();

            if (recipients.Length == 0)
            {
                return new BudgetAlertResult
                {
                    Triggered = true,
                    Sent = false,
                    Message = "Tidak ada alamat email penerima yang valid di Email Settings."
                };
            }

            var (subject, htmlBody) = BuildBudgetAlertEmail(summary, toNotify, triggerReason, isTest: forceSend);

            try
            {
                using var smtp = new SmtpClient(smtpServer, smtpPort)
                {
                    Credentials = new NetworkCredential(senderEmail, senderPass),
                    EnableSsl = true,
                    Timeout = 15000
                };

                using var mail = new MailMessage
                {
                    From = new MailAddress(senderEmail, "SMS Inventory System"),
                    Subject = subject,
                    Body = htmlBody,
                    IsBodyHtml = true
                };
                foreach (var r in recipients)
                {
                    mail.To.Add(r);
                }

                await smtp.SendMailAsync(mail);

                if (!forceSend)
                {
                    foreach (var cat in toNotify)
                    {
                        await SetSettingAsync(StateKey(targetYear, cat.Category), BuildFingerprint(cat));
                    }
                }

                _db.AuditLogs.Add(new AuditLog
                {
                    TableName = "Budget_Alert_Email",
                    RecordId = $"{targetYear}-{string.Join(",", toNotify.Select(x => x.Category))}",
                    Action = forceSend ? "EMAIL_TEST" : "EMAIL_ALERT",
                    NewData = $"{subject} -> {string.Join(", ", recipients)} ({triggerReason})",
                    ChangedBy = "system",
                    ChangedAt = TimeHelper.Now
                });
                await _db.SaveChangesAsync();

                _logger.LogInformation("[BudgetAlert] Email sent ({Year}, {Categories}) to {Recipients}.",
                    targetYear, string.Join("/", toNotify.Select(c => c.Category)), string.Join(", ", recipients));

                return new BudgetAlertResult
                {
                    Triggered = true,
                    Sent = true,
                    Message = $"Email pengingat budget terkirim ke: {string.Join(", ", recipients)}."
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[BudgetAlert] Failed sending budget alert email for year {Year}.", targetYear);
                return new BudgetAlertResult
                {
                    Triggered = true,
                    Sent = false,
                    Message = $"Gagal mengirim email pengingat budget: {ex.Message}"
                };
            }
        }

        private static string StateKey(int year, string category)
            => $"budget_alert_state_{year}_{NormalizeCategory(category).ToLowerInvariant()}";

        private static string BuildFingerprint(BudgetCategorySummary cat)
            => $"{cat.LatestTransactionId}|{cat.AllocatedAmount:0.##}|{cat.AlertLimit:0.##}";

        /// <summary>
        /// Builds a plain, clean, formal corporate reminder email with no excessive colors or icons.
        /// </summary>
        public static (string Subject, string HtmlBody) BuildBudgetAlertEmail(
            BudgetDashboardSummary summary,
            List<BudgetCategorySummary> categories,
            string triggerReason,
            bool isTest = false)
        {
            var nowWib = TimeHelper.Now;
            string catLabel = string.Join(" & ", categories.Select(c => c.Category));
            bool anyUnder = categories.Any(c => c.IsUnderLimit);
            string statusTitle = categories.Any(c => c.IsOverBudget)
                ? "Over Budget"
                : anyUnder
                    ? "Under Alert Limit"
                    : "Budget Status Summary";

            string subjectPrefix = isTest ? "[TEST] " : string.Empty;
            string subject = $"{subjectPrefix}Budget Reminder: {catLabel} ({summary.Year}) - {statusTitle}";

            string H(string? s) => WebUtility.HtmlEncode(s ?? "-");

            var recentTx = summary.Transactions
                .Where(t => categories.Any(c => c.Category.Equals(t.Category, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(t => t.Tanggal)
                .ThenByDescending(t => t.Id)
                .Take(5)
                .ToList();

            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html><html><head><meta charset='utf-8'></head>");
            sb.AppendLine("<body style='font-family: Arial, Helvetica, sans-serif; background-color: #ffffff; margin: 0; padding: 24px; color: #1f2937; font-size: 13px; line-height: 1.55;'>");
            sb.AppendLine("<div style='max-width: 720px; margin: 0 auto; border: 1px solid #d1d5db; padding: 24px 28px; background-color: #ffffff;'>");

            // Formal Header
            sb.AppendLine("<div style='border-bottom: 1px solid #d1d5db; padding-bottom: 12px; margin-bottom: 18px;'>");
            sb.AppendLine($"<div style='font-size: 16px; color: #111827;'>Budget Threshold Reminder ({summary.Year})</div>");
            sb.AppendLine($"<div style='font-size: 12px; color: #6b7280; margin-top: 2px;'>Sparepart Management System - PT Yasulor Indonesia | {nowWib:dd MMM yyyy HH:mm} WIB</div>");
            sb.AppendLine("</div>");

            // Opening message
            sb.AppendLine("<p style='margin: 0 0 12px 0; color: #1f2937;'>Dear Team,</p>");
            if (anyUnder)
            {
                sb.AppendLine($"<p style='margin: 0 0 16px 0; color: #1f2937;'>This is an automated reminder that the remaining annual budget for <strong>{H(catLabel)} ({summary.Year})</strong> has reached or fallen below the configured alert limit. Trigger: {H(triggerReason)}.</p>");
            }
            else
            {
                sb.AppendLine($"<p style='margin: 0 0 16px 0; color: #1f2937;'>This is a budget status test notification for <strong>{H(catLabel)} ({summary.Year})</strong>. Trigger: {H(triggerReason)}.</p>");
            }

            // Summary Table
            sb.AppendLine("<table style='width: 100%; border-collapse: collapse; margin-bottom: 18px; font-size: 12px;'>");
            sb.AppendLine("<thead><tr style='background-color: #f9fafb; border-top: 1px solid #d1d5db; border-bottom: 1px solid #d1d5db;'>");
            sb.AppendLine("<th style='padding: 8px 10px; text-align: left; font-weight: normal; color: #4b5563;'>Category</th>");
            sb.AppendLine("<th style='padding: 8px 10px; text-align: right; font-weight: normal; color: #4b5563;'>Total Budget</th>");
            sb.AppendLine("<th style='padding: 8px 10px; text-align: right; font-weight: normal; color: #4b5563;'>Used Budget</th>");
            sb.AppendLine("<th style='padding: 8px 10px; text-align: right; font-weight: normal; color: #4b5563;'>Remaining Budget</th>");
            sb.AppendLine("<th style='padding: 8px 10px; text-align: right; font-weight: normal; color: #4b5563;'>Alert Limit</th>");
            sb.AppendLine("<th style='padding: 8px 10px; text-align: left; font-weight: normal; color: #4b5563;'>Status</th>");
            sb.AppendLine("</tr></thead><tbody>");

            foreach (var c in categories)
            {
                string statusDesc;
                if (!c.HasConfig || c.AllocatedAmount <= 0m)
                {
                    statusDesc = "Budget not configured";
                }
                else if (c.IsOverBudget)
                {
                    statusDesc = $"Over budget by Rp {Math.Abs(c.RemainingAmount):N0}";
                }
                else if (c.IsUnderLimit)
                {
                    decimal diff = Math.Max(0m, c.AlertLimit - c.RemainingAmount);
                    statusDesc = c.AlertLimit > 0m
                        ? $"Under limit (Rp {diff:N0} below threshold)"
                        : "Budget exhausted";
                }
                else
                {
                    statusDesc = $"Above limit (+Rp {c.VarianceToLimit:N0} buffer)";
                }

                sb.AppendLine("<tr style='border-bottom: 1px solid #e5e7eb;'>");
                sb.AppendLine($"<td style='padding: 8px 10px; color: #111827;'>{H(c.Category)} ({summary.Year})</td>");
                sb.AppendLine($"<td style='padding: 8px 10px; text-align: right; font-family: Consolas, monospace;'>Rp {c.AllocatedAmount:N0}</td>");
                sb.AppendLine($"<td style='padding: 8px 10px; text-align: right; font-family: Consolas, monospace;'>Rp {c.UsedAmount:N0} ({c.UsedPercent:F1}%)</td>");
                sb.AppendLine($"<td style='padding: 8px 10px; text-align: right; font-family: Consolas, monospace;'>Rp {c.RemainingAmount:N0}</td>");
                sb.AppendLine($"<td style='padding: 8px 10px; text-align: right; font-family: Consolas, monospace;'>Rp {c.AlertLimit:N0}</td>");
                sb.AppendLine($"<td style='padding: 8px 10px; color: #111827;'>{H(statusDesc)}</td>");
                sb.AppendLine("</tr>");
            }
            sb.AppendLine("</tbody></table>");

            // Insightful Usage Summary per Category
            sb.AppendLine("<div style='border: 1px solid #e5e7eb; background-color: #f9fafb; padding: 12px 14px; margin-bottom: 18px; font-size: 12px; color: #374151;'>");
            sb.AppendLine("<div style='color: #111827; margin-bottom: 6px;'>Summary &amp; Spending Insight</div>");
            foreach (var c in categories)
            {
                decimal avgPerTx = c.TransactionCount > 0 ? Math.Round(c.UsedAmount / c.TransactionCount, 0) : 0m;
                string insightLine;
                if (c.TransactionCount > 0 && avgPerTx > 0m && c.RemainingAmount > 0m)
                {
                    decimal estOrdersLeft = Math.Floor(c.RemainingAmount / avgPerTx);
                    insightLine = $"{H(c.Category)}: {c.TransactionCount} Stock In transaction(s) recorded, average Rp {avgPerTx:N0} per transaction ({c.UsedPercent:F1}% of total budget used). At the current average spend, remaining funds cover approximately {estOrdersLeft:N0} similar Stock In order(s).";
                }
                else if (c.IsOverBudget)
                {
                    insightLine = $"{H(c.Category)}: {c.TransactionCount} Stock In transaction(s) recorded ({c.UsedPercent:F1}% utilization). Total spending exceeds the allocated annual budget by Rp {Math.Abs(c.RemainingAmount):N0}.";
                }
                else
                {
                    insightLine = $"{H(c.Category)}: {c.TransactionCount} Stock In transaction(s) recorded ({c.UsedPercent:F1}% utilization). Remaining budget is Rp {c.RemainingAmount:N0} against an alert limit of Rp {c.AlertLimit:N0}.";
                }
                sb.AppendLine($"<div style='margin-bottom: 4px;'>- {insightLine}</div>");
            }
            sb.AppendLine("</div>");

            // Recent Transactions
            if (recentTx.Count > 0)
            {
                sb.AppendLine($"<div style='color: #111827; font-size: 12px; margin-bottom: 6px;'>Recent Contributing Stock In Transactions (Latest {recentTx.Count})</div>");
                sb.AppendLine("<table style='width: 100%; border-collapse: collapse; margin-bottom: 18px; font-size: 12px;'>");
                sb.AppendLine("<thead><tr style='background-color: #f9fafb; border-top: 1px solid #d1d5db; border-bottom: 1px solid #d1d5db;'>");
                sb.AppendLine("<th style='padding: 6px 8px; text-align: left; font-weight: normal; color: #4b5563;'>Date</th>");
                sb.AppendLine("<th style='padding: 6px 8px; text-align: left; font-weight: normal; color: #4b5563;'>PO / PU No.</th>");
                sb.AppendLine("<th style='padding: 6px 8px; text-align: left; font-weight: normal; color: #4b5563;'>Budget Code</th>");
                sb.AppendLine("<th style='padding: 6px 8px; text-align: left; font-weight: normal; color: #4b5563;'>Item</th>");
                sb.AppendLine("<th style='padding: 6px 8px; text-align: right; font-weight: normal; color: #4b5563;'>Amount</th>");
                sb.AppendLine("</tr></thead><tbody>");

                foreach (var tx in recentTx)
                {
                    sb.AppendLine("<tr style='border-bottom: 1px solid #e5e7eb;'>");
                    sb.AppendLine($"<td style='padding: 6px 8px; font-family: Consolas, monospace; color: #4b5563;'>{tx.Tanggal:yyyy-MM-dd}</td>");
                    sb.AppendLine($"<td style='padding: 6px 8px; font-family: Consolas, monospace;'>{H(tx.PuNumber)}</td>");
                    sb.AppendLine($"<td style='padding: 6px 8px; font-family: Consolas, monospace;'>{H(tx.BudgetCode)} ({H(tx.Category)})</td>");
                    sb.AppendLine($"<td style='padding: 6px 8px;'>{H(tx.ItemName)} ({tx.Qty} x Rp {tx.UnitPrice:N0})</td>");
                    sb.AppendLine($"<td style='padding: 6px 8px; text-align: right; font-family: Consolas, monospace;'>Rp {tx.TotalAmount:N0}</td>");
                    sb.AppendLine("</tr>");
                }
                sb.AppendLine("</tbody></table>");
            }

            // Recommended follow-up
            sb.AppendLine("<div style='font-size: 12px; color: #374151; margin-bottom: 18px;'>");
            sb.AppendLine("<div style='color: #111827; margin-bottom: 4px;'>Recommended Follow-Up</div>");
            sb.AppendLine($"<div>- Review open PR and PO plans charged to {H(catLabel)} ({summary.Year}) before releasing new orders.</div>");
            sb.AppendLine("<div>- Coordinate with Finance and Engineering if budget revision or reallocation is required.</div>");
            sb.AppendLine("</div>");

            // Footer
            sb.AppendLine("<div style='border-top: 1px solid #e5e7eb; padding-top: 10px; font-size: 11px; color: #6b7280;'>");
            sb.AppendLine($"Automated email from SMS Inventory System. Sent on {nowWib:dd/MM/yyyy HH:mm:ss} WIB.");
            sb.AppendLine("</div>");

            sb.AppendLine("</div></body></html>");

            return (subject, sb.ToString());
        }

        private async Task<string> GetSettingAsync(string key, string defaultValue = "")
        {
            try
            {
                var s = await _db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.SettingKey == key);
                return s?.SettingValue ?? defaultValue;
            }
            catch
            {
                return defaultValue;
            }
        }

        private async Task SetSettingAsync(string key, string value)
        {
            try
            {
                var existing = await _db.AppSettings.FirstOrDefaultAsync(x => x.SettingKey == key);
                if (existing == null)
                {
                    _db.AppSettings.Add(new AppSetting { SettingKey = key, SettingValue = value });
                }
                else
                {
                    existing.SettingValue = value;
                }
                await _db.SaveChangesAsync();
            }
            catch { }
        }

        private async Task DeleteSettingIfExistsAsync(string key)
        {
            try
            {
                var existing = await _db.AppSettings.FirstOrDefaultAsync(x => x.SettingKey == key);
                if (existing != null)
                {
                    _db.AppSettings.Remove(existing);
                    await _db.SaveChangesAsync();
                }
            }
            catch { }
        }
    }
}
