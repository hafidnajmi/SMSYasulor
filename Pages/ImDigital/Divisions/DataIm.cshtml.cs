using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PPI.IM.Domain.Entities;
using PPI.IM.Infrastructure.Repositories;
using PPI.IM.WebApi.Services;

namespace PPI.IM.WebApi.Pages.Divisions
{
    [Authorize]
    public class DataImModel : PageModel
    {
        private readonly ImRepository _imRepo;
        private readonly UserRepository _userRepo;

        public DataImModel(ImRepository imRepo, UserRepository userRepo)
        {
            _imRepo = imRepo;
            _userRepo = userRepo;
        }

        public class CompletedDocItem
        {
            public int Id { get; set; }
            public string ImCode { get; set; } = string.Empty;
            public string Description { get; set; } = string.Empty;
            public string? KodeSf { get; set; }
            public string? NoFla { get; set; }
            public string? TglIssue { get; set; }
            public string Status { get; set; } = "Launched";
            public string StatusText { get; set; } = "Launched (Fully Signed)";
        }

        public List<CompletedDocItem> Documents { get; set; } = new();
        public int TotalCount => Documents.Count;
        public bool IsAdmin { get; set; }
        public string CurrentUsername { get; set; } = "USER";

        public async Task<IActionResult> OnGetAsync()
        {
            var role = User.FindFirst(ClaimTypes.Role)?.Value ?? "USER";
            var allowedDivisions = User.FindFirst("AllowedDivisions")?.Value?.Split(',') ?? Array.Empty<string>();
            IsAdmin = role.Equals("ADMIN", StringComparison.OrdinalIgnoreCase);

            bool hasAccess = IsAdmin || allowedDivisions.Any(d =>
                d.Trim().Equals("LIHAT IM", StringComparison.OrdinalIgnoreCase) ||
                d.Trim().Equals("DATA IM", StringComparison.OrdinalIgnoreCase));

            // Jika user tidak punya akses ke LIHAT IM / DATA IM, arahkan ke rute default hak aksesnya
            if (!hasAccess)
            {
                return Redirect("/im-digital/dashboard");
            }

            CurrentUsername = User.Identity?.Name ?? "USER";
            ViewData["ActiveMenu"] = "DATA IM";

            // Load pending counts for sidebar badges
            var pendingCounts = await _imRepo.GetDivisionPendingCountsAsync();
            ViewData["PendingCounts"] = pendingCounts;

            // Load all launched documents that are fully signed (has HEAD LAB signature)
            var rawDocs = (await _imRepo.GetAllActiveDocumentsAsync())
                .Where(d => string.Equals(d.Status, "Launched", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => d.CreatedAt)
                .ToList();

            if (!rawDocs.Any())
            {
                return Page();
            }

            var docIds = rawDocs.Select(d => d.Id).ToList();
            var allDivisionData = (await _imRepo.GetAllDivisionDataAsync(docIds)).ToList();

            foreach (var doc in rawDocs)
            {
                var docDivs = allDivisionData.Where(x => x.ImId == doc.Id).ToList();
                bool hasHeadLab = docDivs.Any(x =>
                    x.Division.Equals("HEAD LAB", StringComparison.OrdinalIgnoreCase) &&
                    ImRepository.CheckIsSigned(doc.Id, "HEAD LAB", x.DataJson));

                if (hasHeadLab)
                {
                    Documents.Add(new CompletedDocItem
                    {
                        Id = doc.Id,
                        ImCode = doc.ImCode,
                        Description = doc.Description,
                        KodeSf = string.IsNullOrWhiteSpace(doc.KodeSf) ? "-" : doc.KodeSf,
                        NoFla = string.IsNullOrWhiteSpace(doc.NoFla) ? "-" : doc.NoFla,
                        TglIssue = doc.TglIssue ?? "-",
                        Status = doc.Status,
                        StatusText = "Launched (Fully Signed)"
                    });
                }
            }

            return Page();
        }

        public async Task<IActionResult> OnGetDocumentDetailsAsync(int id)
        {
            if (id <= 0)
            {
                return BadRequest(new { success = false, message = "ID dokumen tidak valid." });
            }

            try
            {
                var doc = await _imRepo.GetByIdAsync(id);
                if (doc == null)
                {
                    return NotFound(new { success = false, message = "Dokumen tidak ditemukan." });
                }

                var divisions = await _imRepo.GetDivisionDataForImAsync(id);
                var matchedSpec = await _imRepo.GetSpecCodeByFgAsync(doc.ImCode ?? string.Empty);

                return new JsonResult(
                    DivisionSheetSupport.BuildDocumentDetailsPayload(doc, divisions, matchedSpec),
                    DivisionSheetSupport.CamelCaseJsonOptions
                );
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DataIm Error] Failed to get document details for id {id}: {ex.Message}");
                return StatusCode(500, new { success = false, message = "Gagal memuat data dokumen dari server: " + ex.Message });
            }
        }

        public class RestoreRequestDto
        {
            public int Id { get; set; }
            public bool RestoreAll { get; set; } = true;
            public List<string>? Divisions { get; set; }
            public string? Reason { get; set; }
        }

        public async Task<IActionResult> OnPostRestoreAsync([FromBody] RestoreRequestDto req)
        {
            var role = User.FindFirst(ClaimTypes.Role)?.Value ?? "USER";
            if (!role.Equals("ADMIN", StringComparison.OrdinalIgnoreCase))
            {
                return StatusCode(403, new { success = false, message = "Akses ditolak: Hanya ADMIN yang berhak memulihkan dokumen." });
            }

            if (req == null || req.Id <= 0)
            {
                return BadRequest(new { success = false, message = "Parameter id dokumen tidak valid." });
            }

            var username = User.Identity?.Name ?? "admin";
            var fullName = User.FindFirst(ClaimTypes.GivenName)?.Value ?? username;
            bool restoreAll = req.RestoreAll || req.Divisions == null || !req.Divisions.Any();
            await _imRepo.RestoreDocumentAsync(req.Id, restoreAll, req.Divisions, req.Reason, username, fullName);

            // Log security audit
            var modeDesc = restoreAll ? "Revisi Total (Semua Divisi)" : $"Revisi Parsial ({string.Join(", ", req.Divisions ?? new())})";
            var auditReason = !string.IsNullOrWhiteSpace(req.Reason) ? $"{modeDesc} | Alasan: {req.Reason}" : modeDesc;
            await _userRepo.LogSecurityAuditAsync("DATA_IM_RESTORE", username, $"IM #{req.Id}", Environment.MachineName, auditReason);

            return new JsonResult(new { success = true, message = "Dokumen IM berhasil dipulihkan untuk revisi." });
        }

        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            var role = User.FindFirst(ClaimTypes.Role)?.Value ?? "USER";
            if (!role.Equals("ADMIN", StringComparison.OrdinalIgnoreCase))
            {
                return StatusCode(403, new { success = false, message = "Akses ditolak: Hanya ADMIN yang berhak menghapus dokumen." });
            }

            if (id <= 0)
            {
                return BadRequest(new { success = false, message = "Parameter id dokumen tidak valid." });
            }

            bool success = await _imRepo.SoftDeleteDocumentAsync(id);
            if (!success)
            {
                return BadRequest(new { success = false, message = "Gagal menghapus dokumen IM." });
            }

            var username = User.Identity?.Name ?? "admin";
            await _userRepo.LogSecurityAuditAsync("DATA_IM_DELETE", username, $"IM #{id}", Environment.MachineName, "Menghapus dokumen IM");

            return new JsonResult(new { success = true, message = "Dokumen IM berhasil dihapus." });
        }
    }
}
