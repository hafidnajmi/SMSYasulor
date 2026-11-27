using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PPI.IM.Application.Services;
using PPI.IM.Domain.Entities;
using PPI.IM.Infrastructure.Data;
using PPI.IM.Infrastructure.Repositories;
using PPI.IM.WebApi.Services;
using System.Security.Claims;
using System.Text.Json;

namespace PPI.IM.WebApi.Pages.Divisions
{
    [Authorize]
    [ValidateAntiForgeryToken]
    public class UpFillingManagerModel : PageModel
    {
        private readonly ImRepository _imRepo;
        private readonly UserRepository _userRepo;
        private readonly AuthService _authService;

        public UpFillingManagerModel(ImRepository imRepo, UserRepository userRepo, AuthService authService)
        {
            _imRepo = imRepo;
            _userRepo = userRepo;
            _authService = authService;
        }

        public class DocumentItemViewModel
        {
            public int Id { get; set; }
            public string ImCode { get; set; } = string.Empty;
            public string Description { get; set; } = string.Empty;
            public string? KodeSf { get; set; }
            public string? NoFla { get; set; }
            public string? TglIssue { get; set; }
            public string Status { get; set; } = "Launched";
            public bool IsSigned { get; set; }
            public bool HasUpSpvData { get; set; }
            public string? SignerName { get; set; }
            public string? SignedBy { get; set; }
            public string? SignedAt { get; set; }
        }

        public List<DocumentItemViewModel> AllDocs { get; set; } = new();
        public List<DocumentItemViewModel> PendingDocs { get; set; } = new();
        public List<DocumentItemViewModel> CompletedDocs { get; set; } = new();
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

            bool hasAccess = IsAdmin || allowedDivisions.Any(d => d.Trim().Equals("UP FILLING MANAGER", StringComparison.OrdinalIgnoreCase));
            if (!hasAccess)
            {
                return Redirect("/im-digital/dashboard");
            }

            CurrentUsername = User.Identity?.Name ?? "USER";
            CurrentFullName = User.FindFirst(ClaimTypes.GivenName)?.Value ?? CurrentUsername;
            ViewData["ActiveMenu"] = "UP FILLING MANAGER";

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

            // Load authorized signers (Manager, SPV, or ADMIN)
            var allUsers = await _userRepo.GetAllUsersAsync();
            AuthorizedSigners = allUsers
                .Where(u => u.IsActive == 1 && (
                    string.Equals(u.Role, "ADMIN", StringComparison.OrdinalIgnoreCase) ||
                    u.UpFillingManager == 1 ||
                    u.UpFillingSpv == 1 ||
                    string.Equals(u.Username, "ari", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(u.Username, "dedy", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(u.Username, "sigit", StringComparison.OrdinalIgnoreCase)
                ))
                .OrderBy(u => string.Equals(u.Username, "ari", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(u => u.FullName ?? u.Username)
                .ToList();

            // Fallback: If no authorized signers found, add current user or admin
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
                    // Completed documents signed by HEAD LAB belong in DATA IM
                    continue;
                }

                // Prerequisite Rule: Dokumen HANYA masuk ke UP FILLING MANAGER jika sudah ditandatangani oleh UP FILLING SPV
                var spvData = docDivs.FirstOrDefault(x => x.Division.Equals("UP FILLING SPV", StringComparison.OrdinalIgnoreCase));
                bool hasUpSpv = spvData != null && ImRepository.CheckIsSigned(doc.Id, "UP FILLING SPV", spvData.DataJson);

                if (!hasUpSpv)
                {
                    continue;
                }

                var mgrData = docDivs.FirstOrDefault(x => x.Division.Equals("UP FILLING MANAGER", StringComparison.OrdinalIgnoreCase));
                bool isSigned = mgrData != null && ImRepository.CheckIsSigned(doc.Id, "UP FILLING MANAGER", mgrData.DataJson);

                string? signerName = null;
                string? signedBy = null;
                string? signedAt = null;

                if (mgrData != null && !string.IsNullOrWhiteSpace(mgrData.DataJson))
                {
                    try
                    {
                        using var jsonDoc = JsonDocument.Parse(mgrData.DataJson);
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
                    HasUpSpvData = hasUpSpv,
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
                             allowedDivisions.Any(d => d.Trim().Equals("UP FILLING MANAGER", StringComparison.OrdinalIgnoreCase));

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

            // Validasi prasyarat: UP FILLING SPV harus sudah menandatangani sebelum Manager
            var docDivs = (await _imRepo.GetDivisionDataForImAsync(request.ImId)).ToList();
            var spvData = docDivs.FirstOrDefault(x => x.Division.Equals("UP FILLING SPV", StringComparison.OrdinalIgnoreCase));
            bool hasUpSpv = spvData != null && ImRepository.CheckIsSigned(request.ImId, "UP FILLING SPV", spvData.DataJson);
            if (!hasUpSpv)
            {
                return new JsonResult(new { success = false, message = "Dokumen belum ditandatangani oleh UP FILLING SPV. UP FILLING MANAGER hanya dapat menandatangani dokumen yang sudah diverifikasi oleh SPV." });
            }

            // Standard Security Check: Ensure user has Manager, SPV, or ADMIN privileges
            bool isPrivileged = signerUser.UpFillingManager == 1 ||
                                signerUser.UpFillingSpv == 1 ||
                                string.Equals(signerUser.Role, "ADMIN", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(signerUser.Username, "ari", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(signerUser.Username, "dedy", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(signerUser.Username, "sigit", StringComparison.OrdinalIgnoreCase);
            if (!isPrivileged)
            {
                return new JsonResult(new { success = false, message = "User tidak memiliki otoritas untuk tanda tangan UP FILLING MANAGER." });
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
                d.Equals("UP FILLING MANAGER", StringComparison.OrdinalIgnoreCase));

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

            bool isPrivileged = signerUser.UpFillingManager == 1 ||
                                signerUser.UpFillingSpv == 1 ||
                                string.Equals(signerUser.Role, "ADMIN", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(signerUser.Username, "ari", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(signerUser.Username, "dedy", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(signerUser.Username, "sigit", StringComparison.OrdinalIgnoreCase);
            if (!isPrivileged)
            {
                return new JsonResult(new { success = false, message = "User tidak memiliki otoritas untuk tanda tangan UP FILLING MANAGER." });
            }

            // Validasi ulang prasyarat UP FILLING SPV di server
            var docDivs = (await _imRepo.GetDivisionDataForImAsync(request.ImId)).ToList();
            var spvData = docDivs.FirstOrDefault(x => x.Division.Equals("UP FILLING SPV", StringComparison.OrdinalIgnoreCase));
            bool hasUpSpv = spvData != null && ImRepository.CheckIsSigned(request.ImId, "UP FILLING SPV", spvData.DataJson);
            if (!hasUpSpv)
            {
                return new JsonResult(new { success = false, message = "Dokumen belum ditandatangani oleh UP FILLING SPV. UP FILLING MANAGER hanya dapat menyimpan tanda tangan pada dokumen yang sudah diverifikasi oleh SPV." });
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
                division = "UP FILLING MANAGER"
            };

            string json = JsonSerializer.Serialize(sigPayload);

            // Simpan ke database saat klik Save & Close
            await _imRepo.SaveDivisionDataAsync(request.ImId, "UP FILLING MANAGER", json, null, signerUser.Id);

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
                division = "UP FILLING MANAGER"
            };

            string json = JsonSerializer.Serialize(sigPayload);
            await _imRepo.SaveDivisionDataAsync(request.ImId, "UP FILLING MANAGER", json, null, null);

            var updatedCounts = await _imRepo.GetDivisionPendingCountsAsync();

            return new JsonResult(new { success = true, pendingCounts = updatedCounts });
        }
    }
}

