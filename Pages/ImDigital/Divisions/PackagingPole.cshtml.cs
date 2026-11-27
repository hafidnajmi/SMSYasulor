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
using PPI.IM.Infrastructure.Data;
using PPI.IM.Infrastructure.Repositories;
using PPI.IM.WebApi.Services;

namespace PPI.IM.WebApi.Pages.Divisions
{
    [Authorize]
    [ValidateAntiForgeryToken]
    public class PackagingPoleModel : PageModel
    {
        private readonly ImRepository _imRepo;
        private readonly UserRepository _userRepo;

        public PackagingPoleModel(ImRepository imRepo, UserRepository userRepo)
        {
            _imRepo = imRepo;
            _userRepo = userRepo;
        }

        public class DocumentItemViewModel
        {
            public int Id { get; set; }
            public string? ImCode { get; set; }
            public string? Description { get; set; }
            public string? KodeSf { get; set; }
            public string? NoFla { get; set; }
            public string? TglIssue { get; set; }
            public string? Status { get; set; }
            public bool IsSigned { get; set; }
            public bool HasPoleData { get; set; }
            public string? SignerName { get; set; }
            public string? SignedBy { get; set; }
            public string? SignedAt { get; set; }
        }

        public List<DocumentItemViewModel> PendingDocs { get; set; } = new();
        public List<DocumentItemViewModel> CompletedDocs { get; set; } = new();
        public List<DocumentItemViewModel> AllDocs { get; set; } = new();
        public List<User> AuthorizedSigners { get; set; } = new();

        public int PendingCount => PendingDocs.Count;
        public int CompletedCount => CompletedDocs.Count;
        public int AllCount => AllDocs.Count;

        public bool IsAdmin { get; set; }
        public string CurrentUsername { get; set; } = "USER";
        public string CurrentFullName { get; set; } = "User";

        public async Task<IActionResult> OnGetAsync()
        {
            var role = User.FindFirst(ClaimTypes.Role)?.Value ?? "USER";
            var allowedDivisions = User.FindFirst("AllowedDivisions")?.Value?.Split(',') ?? Array.Empty<string>();
            IsAdmin = role.Equals("ADMIN", StringComparison.OrdinalIgnoreCase);

            bool hasAccess = IsAdmin || allowedDivisions.Any(d => d.Trim().Equals("PACKAGING & POLE", StringComparison.OrdinalIgnoreCase));
            if (!hasAccess)
            {
                return Redirect("/im-digital/dashboard");
            }

            CurrentUsername = User.Identity?.Name ?? "USER";
            CurrentFullName = User.FindFirst(ClaimTypes.GivenName)?.Value ?? CurrentUsername;
            ViewData["ActiveMenu"] = "PACKAGING & POLE";

            // Load pending counts for sidebar
            var pendingCounts = await _imRepo.GetDivisionPendingCountsAsync();
            ViewData["PendingCounts"] = pendingCounts;

            // Load all launched documents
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

            // Load authorized signers for PACKAGING & POLE (Packaging & Pole access, Daniel, or ADMIN)
            var allUsers = await _userRepo.GetAllUsersAsync();
            AuthorizedSigners = allUsers
                .Where(u => u.IsActive == 1 && (
                    string.Equals(u.Role, "ADMIN", StringComparison.OrdinalIgnoreCase) ||
                    u.PackagingPole == 1 ||
                    string.Equals(u.Username, "daniel", StringComparison.OrdinalIgnoreCase) ||
                    (u.FullName != null && u.FullName.IndexOf("Daniel", StringComparison.OrdinalIgnoreCase) >= 0)
                ))
                .OrderBy(u => (u.FullName ?? u.Username).IndexOf("Daniel", StringComparison.OrdinalIgnoreCase) >= 0 ? 0 : 1)
                .ThenBy(u => u.FullName ?? u.Username)
                .ToList();

            if (!AuthorizedSigners.Any())
            {
                var curUser = await _userRepo.GetByUsernameAsync(CurrentUsername);
                if (curUser != null)
                {
                    AuthorizedSigners.Add(curUser);
                }
            }

            foreach (var doc in rawDocs)
            {
                var docDivs = allDivisionData.Where(x => x.ImId == doc.Id).ToList();
                bool hasHeadLab = docDivs.Any(x =>
                    x.Division.Equals("HEAD LAB", StringComparison.OrdinalIgnoreCase) &&
                    ImRepository.CheckIsSigned(doc.Id, "HEAD LAB", x.DataJson));
                if (hasHeadLab)
                {
                    // Fully signed documents belong in DATA IM
                    continue;
                }

                // Prerequisite Rule: Dokumen HANYA masuk ke PACKAGING & POLE jika POLE sudah mengisi data
                var poleData = docDivs.FirstOrDefault(x => x.Division.Equals("POLE", StringComparison.OrdinalIgnoreCase));
                bool hasPole = poleData != null && ImRepository.CheckIsPoleFilled(doc.Id, poleData.DataJson);

                if (!hasPole)
                {
                    continue;
                }

                var pkgPoleData = docDivs.FirstOrDefault(x => x.Division.Equals("PACKAGING & POLE", StringComparison.OrdinalIgnoreCase));
                bool isSigned = pkgPoleData != null && ImRepository.CheckIsSigned(doc.Id, "PACKAGING & POLE", pkgPoleData.DataJson);

                string? signerName = null;
                string? signedBy = null;
                string? signedAt = null;

                if (pkgPoleData != null && !string.IsNullOrWhiteSpace(pkgPoleData.DataJson))
                {
                    try
                    {
                        using var jsonDoc = JsonDocument.Parse(pkgPoleData.DataJson);
                        var root = jsonDoc.RootElement;
                        if (root.TryGetProperty("signerName", out var sn)) signerName = sn.GetString();
                        if (root.TryGetProperty("signedBy", out var sb)) signedBy = sb.GetString();
                        if (root.TryGetProperty("signedAt", out var sa)) signedAt = sa.GetString();
                    }
                    catch { }
                }

                var vm = new DocumentItemViewModel
                {
                    Id = doc.Id,
                    ImCode = doc.ImCode,
                    Description = doc.Description,
                    KodeSf = doc.KodeSf,
                    NoFla = doc.NoFla,
                    TglIssue = doc.TglIssue,
                    Status = doc.Status,
                    IsSigned = isSigned,
                    HasPoleData = hasPole,
                    SignerName = signerName,
                    SignedBy = signedBy,
                    SignedAt = signedAt
                };

                AllDocs.Add(vm);

                if (isSigned)
                {
                    CompletedDocs.Add(vm);
                }
                else
                {
                    PendingDocs.Add(vm);
                }
            }

            return Page();
        }

        public async Task<IActionResult> OnGetDocumentDetailsAsync(int id)
        {
            var role = User.FindFirst(ClaimTypes.Role)?.Value ?? "USER";
            var allowedDivisions = User.FindFirst("AllowedDivisions")?.Value?.Split(',') ?? Array.Empty<string>();
            bool hasAccess = role.Equals("ADMIN", StringComparison.OrdinalIgnoreCase) ||
                             allowedDivisions.Any(d => d.Trim().Equals("PACKAGING & POLE", StringComparison.OrdinalIgnoreCase));

            if (!hasAccess)
            {
                return StatusCode(403, new { success = false, message = "Akses ditolak." });
            }

            if (id <= 0)
            {
                return BadRequest(new { success = false, message = "ID dokumen tidak valid." });
            }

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

        public class SignRequestModel
        {
            public int ImId { get; set; }
            public string SignerUsername { get; set; } = string.Empty;
            public string Password { get; set; } = string.Empty;
        }

        public async Task<IActionResult> OnPostVerifyAndSignAsync([FromBody] SignRequestModel request)
        {
            if (User.Identity?.IsAuthenticated != true)
            {
                return StatusCode(401, new { success = false, message = "Sesi telah berakhir. Silakan login kembali." });
            }

            if (request == null || request.ImId <= 0 || string.IsNullOrWhiteSpace(request.SignerUsername))
            {
                return new JsonResult(new { success = false, message = "Data penandatangan tidak valid." });
            }

            var loggedInUsername = User.Identity?.Name;
            var userRole = User.FindFirst(ClaimTypes.Role)?.Value ?? "USER";
            bool isAdmin = userRole.Equals("ADMIN", StringComparison.OrdinalIgnoreCase) || User.IsInRole("ADMIN");

            // Non-repudiation & impersonation check: User may only sign using their own authenticated account (unless Admin)
            if (!isAdmin && !string.Equals(loggedInUsername, request.SignerUsername?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return StatusCode(403, new { success = false, message = "Pelanggaran Integritas: Anda hanya dapat menandatangani dokumen menggunakan akun Anda sendiri." });
            }

            if (string.IsNullOrWhiteSpace(request.Password))
            {
                return new JsonResult(new { success = false, message = "Masukkan password terlebih dahulu." });
            }

            var signerUser = await _userRepo.GetByUsernameAsync(request.SignerUsername.Trim());
            if (signerUser == null)
            {
                return new JsonResult(new { success = false, message = "User penandatangan tidak ditemukan." });
            }

            // Verify password using PasswordSecurityHelper (PBKDF2-HMAC-SHA256 with constant-time comparison)
            bool isPasswordValid = PasswordSecurityHelper.VerifyHashedPassword(signerUser.Password, request.Password, out _);
            if (!isPasswordValid)
            {
                string legacyHash = DbInitializer.HashPassword(request.Password);
                isPasswordValid = (signerUser.Password == legacyHash || signerUser.Password == request.Password);
            }

            if (!isPasswordValid)
            {
                return new JsonResult(new { success = false, message = "Password salah. Silakan coba lagi." });
            }

            // Validasi prasyarat: POLE harus sudah mengisi data sebelum PACKAGING & POLE dapat memverifikasi
            var docDivs = (await _imRepo.GetDivisionDataForImAsync(request.ImId)).ToList();
            var poleData = docDivs.FirstOrDefault(x => x.Division.Equals("POLE", StringComparison.OrdinalIgnoreCase));
            bool hasPole = poleData != null && ImRepository.CheckIsPoleFilled(request.ImId, poleData.DataJson);
            if (!hasPole)
            {
                return new JsonResult(new { success = false, message = "Dokumen belum diisi oleh divisi POLE. PACKAGING & POLE hanya dapat memverifikasi dokumen yang sudah diisi oleh POLE." });
            }

            // Standard Security Check: Ensure user has PACKAGING & POLE or ADMIN privileges
            bool isPrivileged = signerUser.PackagingPole == 1 ||
                                string.Equals(signerUser.Role, "ADMIN", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(signerUser.Username, "daniel", StringComparison.OrdinalIgnoreCase) ||
                                (signerUser.FullName != null && signerUser.FullName.IndexOf("Daniel", StringComparison.OrdinalIgnoreCase) >= 0);
            if (!isPrivileged)
            {
                return new JsonResult(new { success = false, message = "User tidak memiliki otoritas untuk tanda tangan PACKAGING & POLE." });
            }

            var now = DateTime.Now;
            string dateStr = $"{now.Year}.{now.Month:D2}.{now.Day:D2}";
            string timeStr = $"{now.Hour:D2}:{now.Minute:D2}:{now.Second:D2} +07'00'";
            string signedAtIso = now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz");

            // Hanya verifikasi kredensial & otoritas (BELUM disimpan ke database sebelum klik Save & Close)
            return new JsonResult(new
            {
                success = true,
                signerName = signerUser.FullName ?? signerUser.Username,
                signedBy = signerUser.Username,
                signedAt = signedAtIso,
                formattedDate = dateStr,
                formattedTime = timeStr
            });
        }

        public class CommitSignRequestModel
        {
            public int ImId { get; set; }
            public string SignerUsername { get; set; } = string.Empty;
            public string? SignedAt { get; set; }
        }

        public async Task<IActionResult> OnPostCommitSignAsync([FromBody] CommitSignRequestModel request)
        {
            if (User.Identity?.IsAuthenticated != true)
            {
                return StatusCode(401, new { success = false, message = "Sesi telah berakhir. Silakan login kembali." });
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value ?? "USER";
            var allowedDivisions = User.FindFirst("AllowedDivisions")?.Value?
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                ?? Array.Empty<string>();
            bool isAdminUser = role.Equals("ADMIN", StringComparison.OrdinalIgnoreCase) || User.IsInRole("ADMIN");
            bool hasAccess = isAdminUser || allowedDivisions.Any(d =>
                d.Equals("PACKAGING & POLE", StringComparison.OrdinalIgnoreCase));

            if (!hasAccess)
            {
                return StatusCode(403, new { success = false, message = "Akses ditolak." });
            }

            if (request == null || request.ImId <= 0 || string.IsNullOrWhiteSpace(request.SignerUsername))
            {
                return new JsonResult(new { success = false, message = "Data penandatangan tidak valid." });
            }

            var loggedInUsername = User.Identity?.Name;
            // Non-repudiation & impersonation check: Signature commitment must match the authenticated caller
            if (!isAdminUser && !string.Equals(loggedInUsername, request.SignerUsername.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return StatusCode(403, new { success = false, message = "Pelanggaran Integritas: Anda hanya dapat menyimpan tanda tangan atas nama akun Anda sendiri." });
            }

            var signerUser = await _userRepo.GetByUsernameAsync(request.SignerUsername.Trim());
            if (signerUser == null)
            {
                return new JsonResult(new { success = false, message = "User penandatangan tidak ditemukan atau non-aktif." });
            }

            bool isPrivileged = signerUser.PackagingPole == 1 ||
                                string.Equals(signerUser.Role, "ADMIN", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(signerUser.Username, "daniel", StringComparison.OrdinalIgnoreCase) ||
                                (signerUser.FullName != null && signerUser.FullName.IndexOf("Daniel", StringComparison.OrdinalIgnoreCase) >= 0);
            if (!isPrivileged)
            {
                return new JsonResult(new { success = false, message = "User tidak memiliki otoritas untuk tanda tangan PACKAGING & POLE." });
            }

            // Validasi ulang prasyarat POLE di server
            var docDivs = (await _imRepo.GetDivisionDataForImAsync(request.ImId)).ToList();
            var poleData = docDivs.FirstOrDefault(x => x.Division.Equals("POLE", StringComparison.OrdinalIgnoreCase));
            bool hasPole = poleData != null && ImRepository.CheckIsPoleFilled(request.ImId, poleData.DataJson);
            if (!hasPole)
            {
                return new JsonResult(new { success = false, message = "Dokumen belum diisi oleh divisi POLE. PACKAGING & POLE hanya dapat menyimpan tanda tangan pada dokumen yang sudah diisi oleh POLE." });
            }

            string signedAtIso = string.IsNullOrWhiteSpace(request.SignedAt)
                ? DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz")
                : request.SignedAt;

            var sigPayload = new
            {
                signed = true,
                signedBy = signerUser.Username,
                signerName = signerUser.FullName ?? signerUser.Username,
                signedAt = signedAtIso,
                division = "PACKAGING & POLE"
            };

            string json = JsonSerializer.Serialize(sigPayload);

            // Simpan ke database saat klik Save & Close
            await _imRepo.SaveDivisionDataAsync(request.ImId, "PACKAGING & POLE", json, null, signerUser.Id);

            var updatedCounts = await _imRepo.GetDivisionPendingCountsAsync();

            return new JsonResult(new
            {
                success = true,
                signerName = signerUser.FullName ?? signerUser.Username,
                signedBy = signerUser.Username,
                signedAt = signedAtIso,
                pendingCounts = updatedCounts
            });
        }

        public class DeleteSignRequestModel
        {
            public int ImId { get; set; }
        }

        public async Task<IActionResult> OnPostDeleteSignAsync([FromBody] DeleteSignRequestModel request)
        {
            var role = User.FindFirst(ClaimTypes.Role)?.Value ?? "USER";
            if (!role.Equals("ADMIN", StringComparison.OrdinalIgnoreCase))
            {
                return new JsonResult(new { success = false, message = "Hanya Administrator yang memiliki akses untuk menghapus tanda tangan." });
            }

            if (request == null || request.ImId <= 0)
            {
                return new JsonResult(new { success = false, message = "ID Dokumen tidak valid." });
            }

            var sigPayload = new
            {
                signed = false,
                division = "PACKAGING & POLE"
            };

            string json = JsonSerializer.Serialize(sigPayload);
            await _imRepo.SaveDivisionDataAsync(request.ImId, "PACKAGING & POLE", json, null, null);

            var updatedCounts = await _imRepo.GetDivisionPendingCountsAsync();

            return new JsonResult(new { success = true, pendingCounts = updatedCounts });
        }
    }
}
