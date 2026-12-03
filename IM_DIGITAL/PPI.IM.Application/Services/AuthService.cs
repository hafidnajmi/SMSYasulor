using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using PPI.IM.Domain.Entities;
using PPI.IM.Domain.Models;
using PPI.IM.Infrastructure.Data;
using PPI.IM.Infrastructure.Repositories;

namespace PPI.IM.Application.Services
{
    public class AuthService
    {
        private readonly UserRepository _userRepo;

        public AuthService(UserRepository userRepo)
        {
            _userRepo = userRepo;
        }

        public async Task<(bool Success, string Message, UserSession? Session)> LoginAsync(string username, string password)
        {
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
                return (false, "Username dan password wajib diisi.", null);

            var user = await _userRepo.GetByUsernameIncludingInactiveAsync(username.Trim());
            if (user == null)
            {
                return (false, "Username atau password salah.", null);
            }

            if (user.IsActive == 0)
            {
                return (false, "Akun Anda sudah dinonaktifkan. Silakan hubungi Admin.", null);
            }

            if (user.IsLocked == 1 && user.LockedUntil.HasValue && user.LockedUntil.Value > DateTime.Now)
            {
                var remaining = (user.LockedUntil.Value - DateTime.Now).Minutes + 1;
                return (false, $"Akun terkunci karena percobaan gagal. Coba lagi dalam {remaining} menit.", null);
            }

            bool isPasswordValid = PasswordSecurityHelper.VerifyHashedPassword(user.Password, password, out bool needsRehash);
            if (!isPasswordValid)
            {
                await _userRepo.RecordLoginFailureAsync(username);
                return (false, "Username atau password salah.", null);
            }

            // Automatic Transparent Migration: Upgrade legacy SHA-256 to PBKDF2 with salt seamlessly
            if (needsRehash)
            {
                string upgradedHash = PasswordSecurityHelper.HashPassword(password);
                await _userRepo.UpdatePasswordAsync(user.Id, upgradedHash, "system_auto_rehash");
            }

            await _userRepo.RecordLoginSuccessAsync(user.Id);

            var allowedDivisions = new List<string>();
            if (user.LaunchCo == 1) allowedDivisions.Add("LAUNCH CO");
            if (user.Up == 1) allowedDivisions.Add("UP");
            if (user.Pole == 1) allowedDivisions.Add("POLE");
            if (user.MscAdm == 1) allowedDivisions.Add("MSC ADM");
            if (user.Iq == 1) allowedDivisions.Add("IQ");
            if (user.UpFillingSpv == 1) allowedDivisions.Add("UP FILLING SPV");
            if (user.UpFillingManager == 1) allowedDivisions.Add("UP FILLING MANAGER");
            if (user.PackagingPole == 1) allowedDivisions.Add("PACKAGING & POLE");
            if (user.QaLab == 1) allowedDivisions.Add("HEAD LAB");
            if (user.LihatIm == 1) allowedDivisions.Add("LIHAT IM");
            if (user.HistoriPengisian == 1) allowedDivisions.Add("HISTORI PENGISIAN");
            if (user.Settings == 1) allowedDivisions.Add("SETTINGS");
            if (user.InputSpecCode == 1) allowedDivisions.Add("INPUT SPEC CODE");
            if (user.SpecCodePdf == 1) allowedDivisions.Add("SPEC CODE & PDF");

            var session = new UserSession
            {
                Id = user.Id,
                Username = user.Username,
                FullName = user.FullName,
                Role = user.Role,
                AllowedDivisions = allowedDivisions
            };

            return (true, "Login berhasil.", session);
        }

        public async Task<(bool Success, string Message, bool UserFound)> VerifyUserPasswordAsync(string username, string password)
        {
            if (string.IsNullOrWhiteSpace(username))
                return (false, "Sesi akun tidak valid.", false);

            if (string.IsNullOrWhiteSpace(password))
                return (false, "Masukkan password akun yang sedang login.", true);

            var user = await _userRepo.GetByUsernameIncludingInactiveAsync(username.Trim());
            if (user == null)
                return (false, "Akun tidak ditemukan.", false);

            if (user.IsActive == 0)
                return (false, "Akun Anda sudah dinonaktifkan.", true);

            bool isPasswordValid = PasswordSecurityHelper.VerifyHashedPassword(user.Password, password, out _);
            if (!isPasswordValid)
            {
                string legacyHash = DbInitializer.HashPassword(password);
                isPasswordValid = (user.Password == legacyHash || user.Password == password);
            }

            return isPasswordValid
                ? (true, "Password terverifikasi.", true)
                : (false, "Password salah. Gunakan password akun yang sedang login.", true);
        }
    }
}
