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
    public class HeadLabModel : PageModel
    {
        private readonly ImRepository _imRepo;
        private readonly UserRepository _userRepo;

        public HeadLabModel(ImRepository imRepo, UserRepository userRepo)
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

            bool hasAccess = IsAdmin || allowedDivisions.Any(d => d.Trim().Equals("HEAD LAB", StringComparison.OrdinalIgnoreCase));
            if (!hasAccess)
            {
                return Redirect("/im-digital/dashboard");
            }

            CurrentUsername = User.Identity?.Name ?? "USER";
            CurrentFullName = User.FindFirst(ClaimTypes.GivenName)?.Value ?? CurrentUsername;
            ViewData["ActiveMenu"] = "HEAD LAB";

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

            // Load authorized signers for HEAD LAB (QA Lab access, Nia Indriyani, or ADMIN)
            var allUsers = await _userRepo.GetAllUsersAsync();
            AuthorizedSigners = allUsers
                .Where(u => u.IsActive == 1 && (
                    string.Equals(u.Role, "ADMIN", StringComparison.OrdinalIgnoreCase) ||
                    u.QaLab == 1 ||
                    string.Equals(u.Username, "nia", StringComparison.OrdinalIgnoreCase) ||
                    (u.FullName != null && u.FullName.IndexOf("Nia", StringComparison.OrdinalIgnoreCase) >= 0)
                ))
                .OrderBy(u => (u.FullName ?? u.Username).IndexOf("Nia", StringComparison.OrdinalIgnoreCase) >= 0 ? 0 : 1)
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

                // Prerequisite Rule: Dokumen HANYA masuk ke HEAD LAB jika SEMUA 7 divisi/tahap sebelumnya sudah selesai:
                // 1. UP data terisi
                // 2. POLE data terisi
                // 3. MSC ADM terisi
                // 4. IQ terisi
                // 5. UP FILLING SPV sudah tanda tangan
                // 6. UP FILLING MANAGER sudah tanda tangan
                // 7. PACKAGING & POLE sudah tanda tangan
                bool hasUp = docDivs.Any(x => x.Division.Equals("UP", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsUpFilled(doc.Id, x.DataJson));
                bool hasPole = docDivs.Any(x => x.Division.Equals("POLE", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsPoleFilled(doc.Id, x.DataJson));
                var mscDivItem = docDivs.FirstOrDefault(x => x.Division.Equals("MSC ADM", StringComparison.OrdinalIgnoreCase));
                bool hasMscAdm = mscDivItem != null
                    ? ImRepository.CheckIsMscFilled(doc.Id, mscDivItem.DataJson)
                    : docDivs.Any(x => x.Division.Equals("A.3. Appearance Packing (MSC)", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsMscFilled(doc.Id, x.DataJson));
                bool hasIq = docDivs.Any(x => x.Division.Equals("IQ", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsIqFilled(doc.Id, x.DataJson));
                bool hasUpSpv = docDivs.Any(x => x.Division.Equals("UP FILLING SPV", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsSigned(doc.Id, "UP FILLING SPV", x.DataJson));
                bool hasUpMgr = docDivs.Any(x => x.Division.Equals("UP FILLING MANAGER", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsSigned(doc.Id, "UP FILLING MANAGER", x.DataJson));
                bool hasPkgPole = docDivs.Any(x => x.Division.Equals("PACKAGING & POLE", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsSigned(doc.Id, "PACKAGING & POLE", x.DataJson));

                if (!(hasUp && hasPole && hasMscAdm && hasIq && hasUpSpv && hasUpMgr && hasPkgPole))
                {
                    continue;
                }

                var headLabData = docDivs.FirstOrDefault(x =>
                    x.Division.Equals("HEAD LAB", StringComparison.OrdinalIgnoreCase) ||
                    x.Division.Equals("QA LAB", StringComparison.OrdinalIgnoreCase));

                bool isSigned = headLabData != null && ImRepository.CheckIsSigned(doc.Id, "HEAD LAB", headLabData.DataJson);
                if (isSigned)
                {
                    // Fully signed documents belong in DATA IM (matching Next.js division filter)
                    continue;
                }

                string? signerName = null;
                string? signedBy = null;
                string? signedAt = null;

                if (headLabData != null && !string.IsNullOrWhiteSpace(headLabData.DataJson))
                {
                    try
                    {
                        using var jsonDoc = JsonDocument.Parse(headLabData.DataJson);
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
                             allowedDivisions.Any(d => d.Trim().Equals("HEAD LAB", StringComparison.OrdinalIgnoreCase));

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

            // Validasi prasyarat: Semua 7 divisi/tahap sebelumnya harus sudah lengkap
            var docDivs = (await _imRepo.GetDivisionDataForImAsync(request.ImId)).ToList();
            bool hasUp = docDivs.Any(x => x.Division.Equals("UP", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsUpFilled(request.ImId, x.DataJson));
            bool hasPole = docDivs.Any(x => x.Division.Equals("POLE", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsPoleFilled(request.ImId, x.DataJson));
            var mscDivItem1 = docDivs.FirstOrDefault(x => x.Division.Equals("MSC ADM", StringComparison.OrdinalIgnoreCase));
            bool hasMscAdm = mscDivItem1 != null
                ? ImRepository.CheckIsMscFilled(request.ImId, mscDivItem1.DataJson)
                : docDivs.Any(x => x.Division.Equals("A.3. Appearance Packing (MSC)", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsMscFilled(request.ImId, x.DataJson));
            bool hasIq = docDivs.Any(x => x.Division.Equals("IQ", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsIqFilled(request.ImId, x.DataJson));
            bool hasUpSpv = docDivs.Any(x => x.Division.Equals("UP FILLING SPV", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsSigned(request.ImId, "UP FILLING SPV", x.DataJson));
            bool hasUpMgr = docDivs.Any(x => x.Division.Equals("UP FILLING MANAGER", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsSigned(request.ImId, "UP FILLING MANAGER", x.DataJson));
            bool hasPkgPole = docDivs.Any(x => x.Division.Equals("PACKAGING & POLE", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsSigned(request.ImId, "PACKAGING & POLE", x.DataJson));

            if (!(hasUp && hasPole && hasMscAdm && hasIq && hasUpSpv && hasUpMgr && hasPkgPole))
            {
                return new JsonResult(new { success = false, message = "Seluruh divisi sebelumnya (UP, POLE, MSC ADM, IQ, SPV, MANAGER, PACKAGING & POLE) harus telah lengkap sebelum HEAD LAB dapat menandatangani." });
            }

            // Standard Security Check: Ensure user has HEAD LAB (QaLab) or ADMIN privileges
            bool isPrivileged = signerUser.QaLab == 1 ||
                                string.Equals(signerUser.Role, "ADMIN", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(signerUser.Username, "nia", StringComparison.OrdinalIgnoreCase) ||
                                (signerUser.FullName != null && signerUser.FullName.IndexOf("Nia", StringComparison.OrdinalIgnoreCase) >= 0);
            if (!isPrivileged)
            {
                return new JsonResult(new { success = false, message = "User tidak memiliki otoritas untuk tanda tangan HEAD LAB." });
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
                d.Equals("HEAD LAB", StringComparison.OrdinalIgnoreCase) ||
                d.Equals("QA LAB", StringComparison.OrdinalIgnoreCase));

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

            bool isPrivileged = signerUser.QaLab == 1 ||
                                string.Equals(signerUser.Role, "ADMIN", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(signerUser.Username, "nia", StringComparison.OrdinalIgnoreCase) ||
                                (signerUser.FullName != null && signerUser.FullName.IndexOf("Nia", StringComparison.OrdinalIgnoreCase) >= 0);
            if (!isPrivileged)
            {
                return new JsonResult(new { success = false, message = "User tidak memiliki otoritas untuk tanda tangan HEAD LAB." });
            }

            // Validasi ulang prasyarat 7 divisi sebelumnya di server
            var docDivs = (await _imRepo.GetDivisionDataForImAsync(request.ImId)).ToList();
            bool hasUp = docDivs.Any(x => x.Division.Equals("UP", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsUpFilled(request.ImId, x.DataJson));
            bool hasPole = docDivs.Any(x => x.Division.Equals("POLE", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsPoleFilled(request.ImId, x.DataJson));
            var mscDivItem1 = docDivs.FirstOrDefault(x => x.Division.Equals("MSC ADM", StringComparison.OrdinalIgnoreCase));
            bool hasMscAdm = mscDivItem1 != null
                ? ImRepository.CheckIsMscFilled(request.ImId, mscDivItem1.DataJson)
                : docDivs.Any(x => x.Division.Equals("A.3. Appearance Packing (MSC)", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsMscFilled(request.ImId, x.DataJson));
            bool hasIq = docDivs.Any(x => x.Division.Equals("IQ", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsIqFilled(request.ImId, x.DataJson));
            bool hasUpSpv = docDivs.Any(x => x.Division.Equals("UP FILLING SPV", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsSigned(request.ImId, "UP FILLING SPV", x.DataJson));
            bool hasUpMgr = docDivs.Any(x => x.Division.Equals("UP FILLING MANAGER", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsSigned(request.ImId, "UP FILLING MANAGER", x.DataJson));
            bool hasPkgPole = docDivs.Any(x => x.Division.Equals("PACKAGING & POLE", StringComparison.OrdinalIgnoreCase) && ImRepository.CheckIsSigned(request.ImId, "PACKAGING & POLE", x.DataJson));

            if (!(hasUp && hasPole && hasMscAdm && hasIq && hasUpSpv && hasUpMgr && hasPkgPole))
            {
                return new JsonResult(new { success = false, message = "Seluruh divisi sebelumnya harus telah lengkap sebelum HEAD LAB dapat menyimpan tanda tangan." });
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
                division = "HEAD LAB"
            };

            string json = JsonSerializer.Serialize(sigPayload);
            await _imRepo.SaveDivisionDataAsync(request.ImId, "HEAD LAB", json, null, signerUser.Id);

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
                division = "HEAD LAB"
            };

            string json = JsonSerializer.Serialize(sigPayload);
            await _imRepo.SaveDivisionDataAsync(request.ImId, "HEAD LAB", json, null, null);

            var updatedCounts = await _imRepo.GetDivisionPendingCountsAsync();

            return new JsonResult(new { success = true, pendingCounts = updatedCounts });
        }
    }
}
