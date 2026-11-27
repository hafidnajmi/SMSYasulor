using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PPI.IM.Infrastructure.Data
{
    /// <summary>
    /// International Standard Enterprise Password Security Helper
    /// Implements NIST SP 800-63B and OWASP ASVS v4.0 recommendations:
    /// - PBKDF2-HMAC-SHA256 with 100,000 iterations and 128-bit cryptographic salt
    /// - Constant-time comparison (FixedTimeEquals) to prevent timing side-channel attacks
    /// - Transparent backward-compatible upgrade for legacy SHA-256 hashes
    /// - Enterprise password complexity policy validation
    /// </summary>
    public static class PasswordSecurityHelper
    {
        private const int SaltSize = 16;       // 128-bit cryptographic salt
        private const int SubkeySize = 32;     // 256-bit derived subkey
        private const int Iterations = 100000; // 100,000 rounds per OWASP guidelines

        /// <summary>
        /// Hashes a plaintext password using PBKDF2-HMAC-SHA256 with a unique cryptographic salt.
        /// Format: $pbkdf2-sha256$i={Iterations}${salt_b64}${subkey_b64}
        /// </summary>
        public static string HashPassword(string password)
        {
            if (string.IsNullOrEmpty(password))
                throw new ArgumentNullException(nameof(password));

            byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
            byte[] subkey = Rfc2898DeriveBytes.Pbkdf2(
                password,
                salt,
                Iterations,
                HashAlgorithmName.SHA256,
                SubkeySize);

            return $"$pbkdf2-sha256$i={Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(subkey)}";
        }

        /// <summary>
        /// Verifies a provided password against a stored hash.
        /// Supports PBKDF2-HMAC-SHA256 and legacy SHA-256 (flagging needsRehash = true for automatic upgrade).
        /// Rejects plaintext passwords completely (Zero Plaintext Policy).
        /// </summary>
        public static bool VerifyHashedPassword(string hashedPassword, string providedPassword, out bool needsRehash)
        {
            needsRehash = false;

            if (string.IsNullOrWhiteSpace(hashedPassword) || string.IsNullOrWhiteSpace(providedPassword))
                return false;

            // 1. High-Security Format: PBKDF2-HMAC-SHA256
            if (hashedPassword.StartsWith("$pbkdf2-sha256$"))
            {
                var parts = hashedPassword.Split('$');
                // Expected format: ["", "pbkdf2-sha256", "i=100000", "<salt_b64>", "<subkey_b64>"]
                if (parts.Length == 5)
                {
                    int iterations = Iterations;
                    if (parts[2].StartsWith("i=") && int.TryParse(parts[2].Substring(2), out int parsedIter))
                    {
                        iterations = parsedIter;
                    }

                    try
                    {
                        byte[] salt = Convert.FromBase64String(parts[3]);
                        byte[] expectedSubkey = Convert.FromBase64String(parts[4]);

                        byte[] actualSubkey = Rfc2898DeriveBytes.Pbkdf2(
                            providedPassword,
                            salt,
                            iterations,
                            HashAlgorithmName.SHA256,
                            expectedSubkey.Length);

                        bool matches = CryptographicOperations.FixedTimeEquals(actualSubkey, expectedSubkey);
                        if (matches && iterations < Iterations)
                        {
                            needsRehash = true;
                        }
                        return matches;
                    }
                    catch
                    {
                        return false;
                    }
                }
            }

            // 2. Legacy Support: Plain SHA-256 (64 hex characters)
            if (hashedPassword.Length == 64 && Regex.IsMatch(hashedPassword, "^[0-9a-fA-F]{64}$"))
            {
                using var sha256 = SHA256.Create();
                byte[] hashBytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(providedPassword));
                string hexHash = Convert.ToHexString(hashBytes).ToLowerInvariant();

                bool matches = CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(hexHash),
                    Encoding.UTF8.GetBytes(hashedPassword.ToLowerInvariant()));

                if (matches)
                {
                    needsRehash = true; // Auto-upgrade on successful login
                    return true;
                }
            }

            // Plaintext fallback is strictly disallowed per ISO 27001 & OWASP ASVS
            return false;
        }

        /// <summary>
        /// Validates password complexity against international enterprise standards:
        /// - Minimum 8 characters, maximum 128
        /// - At least 1 uppercase letter (A-Z)
        /// - At least 1 lowercase letter (a-z)
        /// - At least 1 number (0-9)
        /// - At least 1 special character
        /// - Not identical to username
        /// - Not in common weak password blacklist
        /// </summary>
        public static (bool IsValid, string ErrorMessage) ValidatePasswordPolicy(string password, string? username = null)
        {
            if (string.IsNullOrWhiteSpace(password))
                return (false, "Password wajib diisi.");

            if (password.Length < 8)
                return (false, "Password minimal 8 karakter sesuai standar keamanan internasional.");

            if (password.Length > 128)
                return (false, "Password maksimal 128 karakter.");

            bool hasUpper = password.Any(char.IsUpper);
            bool hasLower = password.Any(char.IsLower);
            bool hasDigit = password.Any(char.IsDigit);
            bool hasSpecial = password.Any(ch => !char.IsLetterOrDigit(ch));

            if (!hasUpper || !hasLower || !hasDigit || !hasSpecial)
            {
                return (false, "Password harus mengandung minimal satu huruf besar (A-Z), satu huruf kecil (a-z), satu angka (0-9), dan satu simbol khusus (@$!%*?&#).");
            }

            if (!string.IsNullOrWhiteSpace(username) && password.Equals(username.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return (false, "Password tidak boleh sama dengan username.");
            }

            var blacklist = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "123456", "12345678", "123456789", "password", "password123", "admin123", "adminadmin",
                "qwerty", "qwerty123", "yasulor123", "loreal123", "administrator"
            };

            if (blacklist.Contains(password))
            {
                return (false, "Password terlalu umum dan mudah ditebak. Gunakan kombinasi yang lebih unik.");
            }

            return (true, string.Empty);
        }
    }
}
