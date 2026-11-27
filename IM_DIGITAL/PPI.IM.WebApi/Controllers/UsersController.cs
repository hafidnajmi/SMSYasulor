using System;
using System.Linq;
using System.Security.Claims;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PPI.IM.Domain.Entities;
using PPI.IM.Infrastructure.Data;
using PPI.IM.Infrastructure.Repositories;

namespace PPI.IM.WebApi.Controllers
{
    /// <summary>
    /// High-Security User Management API Controller
    /// Standards Compliance:
    /// - OWASP Top 10 (A01: Broken Access Control, A02: Cryptographic Failures, A07: Identification and Auth)
    /// - NIST SP 800-63B (Identity Guidelines & Password Storage via PBKDF2)
    /// - ISO/IEC 27001 (A.9 Access Control & A.12.4 Audit Logging)
    /// </summary>
    [Authorize(Roles = "ADMIN,admin")]
    [ApiController]
    [Route("api/[controller]")]
    public class UsersController : ControllerBase
    {
        private readonly UserRepository _userRepo;

        public UsersController(UserRepository userRepo)
        {
            _userRepo = userRepo;
        }

        private string GetCurrentAdminUsername()
        {
            return User.Identity?.Name ?? 
                   User.FindFirst(ClaimTypes.Name)?.Value ?? 
                   User.FindFirst(ClaimTypes.GivenName)?.Value ?? 
                   "admin";
        }

        private string GetClientIpOrHost()
        {
            var forwarded = HttpContext.Request.Headers["X-Forwarded-For"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(forwarded))
            {
                var ip = forwarded.Split(',')[0].Trim();
                if (!string.IsNullOrEmpty(ip)) return ip;
            }
            return HttpContext.Connection.RemoteIpAddress?.ToString() ?? Environment.MachineName;
        }

        /// <summary>
        /// Sanitized user DTO projection - passwords and sensitive hashes are NEVER transmitted over the wire.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetUsers()
        {
            var users = await _userRepo.GetAllUsersAsync();
            var sanitized = users.Select(u => new
            {
                id = u.Id,
                username = u.Username,
                fullName = u.FullName,
                nik = u.Nik,
                role = u.Role,
                isActive = u.IsActive,
                createdAt = u.CreatedAt,
                launchCo = u.LaunchCo,
                up = u.Up,
                pole = u.Pole,
                mscAdm = u.MscAdm,
                iq = u.Iq,
                upFillingSpv = u.UpFillingSpv,
                upFillingManager = u.UpFillingManager,
                packagingPole = u.PackagingPole,
                qaLab = u.QaLab,
                lihatIm = u.LihatIm,
                historiPengisian = u.HistoriPengisian,
                settings = u.Settings,
                inputSpecCode = u.InputSpecCode,
                specCodePdf = u.SpecCodePdf,
                isLocked = u.IsLocked,
                failedLoginCount = u.FailedLoginCount,
                lockedUntil = u.LockedUntil,
                lastFailedLogin = u.LastFailedLogin,
                lastLogin = u.LastLogin,
                forcePasswordChange = u.ForcePasswordChange,
                lastModifiedBy = u.LastModifiedBy,
                lastModifiedDate = u.LastModifiedDate,
                email = u.Email,
                createdBy = u.CreatedBy,
                departmentText = u.DepartmentText
            });

            return Ok(sanitized);
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetUserById(int id)
        {
            var u = await _userRepo.GetByIdAsync(id);
            if (u == null) return NotFound(new { message = "Pengguna tidak ditemukan." });

            return Ok(new
            {
                id = u.Id,
                username = u.Username,
                fullName = u.FullName,
                nik = u.Nik,
                role = u.Role,
                isActive = u.IsActive,
                createdAt = u.CreatedAt,
                launchCo = u.LaunchCo,
                up = u.Up,
                pole = u.Pole,
                mscAdm = u.MscAdm,
                iq = u.Iq,
                upFillingSpv = u.UpFillingSpv,
                upFillingManager = u.UpFillingManager,
                packagingPole = u.PackagingPole,
                qaLab = u.QaLab,
                lihatIm = u.LihatIm,
                historiPengisian = u.HistoriPengisian,
                settings = u.Settings,
                inputSpecCode = u.InputSpecCode,
                specCodePdf = u.SpecCodePdf,
                isLocked = u.IsLocked,
                failedLoginCount = u.FailedLoginCount,
                lockedUntil = u.LockedUntil,
                lastFailedLogin = u.LastFailedLogin,
                lastLogin = u.LastLogin,
                forcePasswordChange = u.ForcePasswordChange,
                lastModifiedBy = u.LastModifiedBy,
                lastModifiedDate = u.LastModifiedDate,
                email = u.Email,
                createdBy = u.CreatedBy,
                departmentText = u.DepartmentText
            });
        }

        [HttpGet("audit-logs")]
        public async Task<IActionResult> GetSecurityAuditLogs([FromQuery] int limit = 50)
        {
            var logs = await _userRepo.GetSecurityAuditLogsAsync(Math.Clamp(limit, 10, 200));
            return Ok(logs);
        }

        [HttpPost]
        public async Task<IActionResult> CreateUser([FromBody] User user)
        {
            if (string.IsNullOrWhiteSpace(user.Username))
            {
                return BadRequest(new { message = "Username wajib diisi." });
            }

            user.Username = user.Username.Trim();

            // NIST / OWASP Username Validation: alphanumeric, dots, underscores, hyphens (3-50 chars)
            if (!Regex.IsMatch(user.Username, @"^[a-zA-Z0-9._-]{3,50}$"))
            {
                return BadRequest(new { message = "Username tidak valid. Gunakan 3-50 karakter (huruf, angka, titik, underscore, atau hyphen)." });
            }

            var existing = await _userRepo.GetByUsernameIncludingInactiveAsync(user.Username);
            if (existing != null)
            {
                return BadRequest(new { message = $"Username '{user.Username}' sudah digunakan oleh akun lain." });
            }

            // Enterprise Password Policy Enforcement (NIST SP 800-63B)
            var (isPasswordValid, passwordError) = PasswordSecurityHelper.ValidatePasswordPolicy(user.Password, user.Username);
            if (!isPasswordValid)
            {
                return BadRequest(new { message = passwordError });
            }

            // High-Security Salted Hash (PBKDF2-HMAC-SHA256, 100,000 iterations)
            user.Password = PasswordSecurityHelper.HashPassword(user.Password);
            user.CreatedBy = GetCurrentAdminUsername();

            var newId = await _userRepo.InsertUserAsync(user);
            user.Id = newId;

            // Security Audit Trail
            await _userRepo.LogSecurityAuditAsync(
                "Create User",
                GetCurrentAdminUsername(),
                user.Username,
                GetClientIpOrHost(),
                $"Pendaftaran pengguna baru: {user.FullName} (Role: {user.Role}, Divisi: {user.DepartmentText})"
            );

            // Sanitized Response
            return Ok(new
            {
                id = user.Id,
                username = user.Username,
                fullName = user.FullName,
                nik = user.Nik,
                role = user.Role,
                isActive = user.IsActive,
                message = "Pengguna baru berhasil didaftarkan dengan enkripsi PBKDF2 berstandar internasional."
            });
        }

        [HttpPut("{id}")]
        public async Task<IActionResult> UpdateUser(int id, [FromBody] User user)
        {
            var targetUser = await _userRepo.GetByIdAsync(id);
            if (targetUser == null) return NotFound(new { message = "Pengguna tidak ditemukan." });

            var currentAdmin = GetCurrentAdminUsername();

            // Self-Role Demotion Protection: Prevent the active logged-in admin from removing their own admin role
            if (targetUser.Username.Equals(currentAdmin, StringComparison.OrdinalIgnoreCase) && 
                !string.Equals(user.Role, "ADMIN", StringComparison.OrdinalIgnoreCase))
            {
                return BadRequest(new { message = "Anda tidak dapat mencabut hak akses ADMIN dari akun Anda sendiri saat sedang login." });
            }

            user.Id = id;
            user.Username = targetUser.Username; // Username is immutable
            user.LastModifiedBy = currentAdmin;

            var success = await _userRepo.UpdateUserAsync(user);
            if (!success) return NotFound(new { message = "Pengguna tidak ditemukan atau gagal diperbarui." });

            // Security Audit Trail
            await _userRepo.LogSecurityAuditAsync(
                "Update User",
                currentAdmin,
                targetUser.Username,
                GetClientIpOrHost(),
                $"Perubahan data pengguna & hak akses: {user.DepartmentText} (Role: {user.Role})"
            );

            return Ok(new
            {
                id = user.Id,
                username = user.Username,
                fullName = user.FullName,
                role = user.Role,
                departmentText = user.DepartmentText,
                message = "Data pengguna berhasil diperbarui."
            });
        }

        [HttpPut("{id}/password")]
        public async Task<IActionResult> ChangePassword(int id, [FromBody] PasswordRequest req)
        {
            var targetUser = await _userRepo.GetByIdAsync(id);
            if (targetUser == null) return NotFound(new { message = "Pengguna tidak ditemukan." });

            if (string.IsNullOrWhiteSpace(req.NewPassword))
            {
                return BadRequest(new { message = "Kata sandi baru wajib diisi." });
            }

            // Enterprise Password Policy Enforcement (NIST SP 800-63B)
            var (isPasswordValid, passwordError) = PasswordSecurityHelper.ValidatePasswordPolicy(req.NewPassword, targetUser.Username);
            if (!isPasswordValid)
            {
                return BadRequest(new { message = passwordError });
            }

            // Salted PBKDF2 Hashing
            string saltedHash = PasswordSecurityHelper.HashPassword(req.NewPassword);
            var admin = GetCurrentAdminUsername();

            var success = await _userRepo.UpdatePasswordAsync(id, saltedHash, admin);
            if (!success) return NotFound(new { message = "Gagal memperbarui kata sandi." });

            // Security Audit Trail
            await _userRepo.LogSecurityAuditAsync(
                "Change Password",
                admin,
                targetUser.Username,
                GetClientIpOrHost(),
                "Penggantian kata sandi berstandar PBKDF2 oleh administrator"
            );

            return Ok(new { success = true, message = "Kata sandi berhasil diperbarui dengan proteksi enkripsi tinggi." });
        }

        [HttpPost("{id}/status")]
        public async Task<IActionResult> SetStatus(int id, [FromBody] StatusRequest req)
        {
            var targetUser = await _userRepo.GetByIdAsync(id);
            if (targetUser == null) return NotFound(new { message = "Pengguna tidak ditemukan." });

            var admin = GetCurrentAdminUsername();

            // Self-Lockout & Self-Deactivation Prevention (OWASP A01)
            if (targetUser.Username.Equals(admin, StringComparison.OrdinalIgnoreCase) && req.IsActive == 0)
            {
                return BadRequest(new { message = "Demi keamanan, Anda tidak dapat menonaktifkan akun Anda sendiri yang sedang aktif." });
            }

            if (targetUser.Username.Equals("admin", StringComparison.OrdinalIgnoreCase) && req.IsActive == 0)
            {
                return BadRequest(new { message = "Akun sistem 'admin' tidak dapat dinonaktifkan." });
            }

            var success = await _userRepo.SetUserStatusAsync(id, req.IsActive, admin);
            if (!success) return StatusCode(500, new { message = "Gagal mengubah status pengguna." });

            string actionName = req.IsActive == 1 ? "Activate User" : "Deactivate User";
            await _userRepo.LogSecurityAuditAsync(
                actionName,
                admin,
                targetUser.Username,
                GetClientIpOrHost(),
                req.Reason ?? (req.IsActive == 1 ? "Aktivasi akun pengguna oleh administrator" : "Deaktivasi akun pengguna oleh administrator")
            );

            return Ok(new { success = true, message = $"Status akun berhasil diubah menjadi {(req.IsActive == 1 ? "ACTIVE" : "INACTIVE")}." });
        }

        [HttpPost("{id}/unlock")]
        public async Task<IActionResult> UnlockUser(int id, [FromBody] UnlockRequest? req)
        {
            var targetUser = await _userRepo.GetByIdAsync(id);
            if (targetUser == null) return NotFound(new { message = "Pengguna tidak ditemukan." });

            var admin = GetCurrentAdminUsername();
            var success = await _userRepo.UnlockUserAsync(id);
            if (!success) return StatusCode(500, new { message = "Gagal membuka kunci pengguna." });

            await _userRepo.LogSecurityAuditAsync(
                "Unlock User",
                admin,
                targetUser.Username,
                GetClientIpOrHost(),
                req?.Reason ?? "Pembukaan kunci akun (unlock) setelah percobaan gagal"
            );

            return Ok(new { success = true, message = "Kunci akun berhasil dibuka." });
        }

        [HttpDelete("{id}")]
        public async Task<IActionResult> DeleteUser(int id, [FromQuery] string? reason = null)
        {
            var targetUser = await _userRepo.GetByIdAsync(id);
            if (targetUser == null) return NotFound(new { message = "Pengguna tidak ditemukan." });

            var admin = GetCurrentAdminUsername();

            // Self-Deletion Prevention
            if (targetUser.Username.Equals(admin, StringComparison.OrdinalIgnoreCase))
            {
                return BadRequest(new { message = "Demi keamanan, Anda tidak dapat menghapus akun Anda sendiri yang sedang aktif." });
            }

            if (targetUser.Username.Equals("admin", StringComparison.OrdinalIgnoreCase))
            {
                return BadRequest(new { message = "Akun sistem 'admin' tidak dapat dihapus demi integritas sistem." });
            }

            var (success, message) = await _userRepo.DeleteUserAsync(id);
            if (!success)
            {
                return BadRequest(new { message });
            }

            // Security Audit Trail
            await _userRepo.LogSecurityAuditAsync(
                "Delete User",
                admin,
                targetUser.Username,
                GetClientIpOrHost(),
                reason ?? "Penghapusan akun pengguna dari sistem oleh administrator"
            );

            return Ok(new { success = true, message });
        }

        public class PasswordRequest 
        {
            public string NewPassword { get; set; } = string.Empty;
            public string? ModifiedBy { get; set; }
        }

        public class StatusRequest
        {
            public int IsActive { get; set; }
            public string? Reason { get; set; }
        }

        public class UnlockRequest
        {
            public string? Reason { get; set; }
        }
    }
}
