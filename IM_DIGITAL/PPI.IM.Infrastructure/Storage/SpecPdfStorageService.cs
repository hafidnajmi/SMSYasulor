using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Serilog;

namespace PPI.IM.Infrastructure.Storage
{
    public sealed record StoredPdfResult(
        string FileName,
        string RelativePath,
        long FileSize,
        string Sha256Hex);

    /// <summary>
    /// Enterprise file-storage handler for IM-Digital Spec Code PDFs.
    /// Stores binary PDF files on persistent disk storage outside wwwroot,
    /// while PostgreSQL holds only lightweight file metadata (name, relative path, size, SHA-256).
    /// </summary>
    public class SpecPdfStorageService
    {
        public const long MaxPdfBytes = 30L * 1024L * 1024L; // 30 MB
        private static readonly byte[] PdfMagicHeader = { 0x25, 0x50, 0x44, 0x46, 0x2D }; // %PDF-

        private readonly string _baseDir;

        public SpecPdfStorageService(IConfiguration? configuration = null)
        {
            string? configured =
                Environment.GetEnvironmentVariable("IM_PDF_STORAGE_PATH")
                ?? configuration?["ImDigital:PdfStoragePath"];

            string candidate = !string.IsNullOrWhiteSpace(configured)
                ? configured.Trim()
                : Path.Combine(Directory.GetCurrentDirectory(), "App_Data", "im-spec-pdfs");

            try
            {
                Directory.CreateDirectory(candidate);
                _baseDir = Path.GetFullPath(candidate);
            }
            catch (Exception ex)
            {
                string fallback = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "upms-im-spec-pdfs"));
                Directory.CreateDirectory(fallback);
                _baseDir = fallback;
                Log.Warning(ex, "[SpecPdfStorage] Could not use '{Candidate}', falling back to '{Fallback}'.", candidate, fallback);
            }
        }

        public string BaseDirectory => _baseDir;

        public async Task<StoredPdfResult> SaveFromStreamAsync(
            Stream inputStream,
            string originalFileName,
            string specCode,
            string pdfType,
            CancellationToken ct = default)
        {
            if (inputStream == null || !inputStream.CanRead)
            {
                throw new ArgumentException("Stream file PDF tidak valid.");
            }

            string safeOriginalName = SanitizeFileName(originalFileName, $"{specCode}_{pdfType}.pdf");

            byte[] headerBuf = new byte[5];
            int headerRead = 0;
            while (headerRead < 5)
            {
                int n = await inputStream.ReadAsync(headerBuf.AsMemory(headerRead, 5 - headerRead), ct);
                if (n == 0) break;
                headerRead += n;
            }

            if (headerRead < 5 ||
                headerBuf[0] != PdfMagicHeader[0] ||
                headerBuf[1] != PdfMagicHeader[1] ||
                headerBuf[2] != PdfMagicHeader[2] ||
                headerBuf[3] != PdfMagicHeader[3] ||
                headerBuf[4] != PdfMagicHeader[4])
            {
                throw new ArgumentException($"File '{safeOriginalName}' bukan dokumen PDF yang valid (%PDF- header tidak ditemukan).");
            }

            DateTime now = DateTime.UtcNow;
            string safeSpec = Regex.Replace((specCode ?? "SPEC").Trim().ToUpperInvariant(), @"[^A-Z0-9_-]+", "_").Trim('_');
            if (string.IsNullOrEmpty(safeSpec)) safeSpec = "SPEC";
            if (safeSpec.Length > 40) safeSpec = safeSpec[..40];

            string safeType = pdfType.Equals("pallet", StringComparison.OrdinalIgnoreCase) ? "pallet" : "fgspec";
            string relDir = Path.Combine(now.ToString("yyyy"), now.ToString("MM"));
            string targetDir = Path.Combine(_baseDir, relDir);
            Directory.CreateDirectory(targetDir);

            string uniqueFile = $"{safeSpec}_{safeType}_{Guid.NewGuid():N}.pdf";
            string relativePath = Path.Combine(relDir, uniqueFile).Replace('\\', '/');
            string fullPath = Path.Combine(targetDir, uniqueFile);
            string tempPath = fullPath + ".tmp";

            long totalBytes = 0;
            string sha256Hex;

            try
            {
                using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    await using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                    {
                        await fs.WriteAsync(headerBuf.AsMemory(0, headerRead), ct);
                        sha.AppendData(headerBuf, 0, headerRead);
                        totalBytes += headerRead;

                        byte[] buffer = new byte[81920];
                        int read;
                        while ((read = await inputStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
                        {
                            totalBytes += read;
                            if (totalBytes > MaxPdfBytes)
                            {
                                throw new ArgumentException($"Ukuran file PDF melebihi batas maksimal 30 MB ({safeOriginalName}).");
                            }
                            await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                            sha.AppendData(buffer, 0, read);
                        }

                        await fs.FlushAsync(ct);
                    }

                    sha256Hex = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                }

                File.Move(tempPath, fullPath, overwrite: false);
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }

            return new StoredPdfResult(safeOriginalName, relativePath, totalBytes, sha256Hex);
        }

        public async Task<StoredPdfResult?> SaveFromDataUriAsync(
            string? dataUriOrBase64,
            string? originalFileName,
            string specCode,
            string pdfType,
            CancellationToken ct = default)
        {
            byte[]? bytes = TryDecodeLegacyDataUri(dataUriOrBase64);
            if (bytes == null || bytes.Length == 0)
            {
                return null;
            }

            using var ms = new MemoryStream(bytes, writable: false);
            return await SaveFromStreamAsync(
                ms,
                string.IsNullOrWhiteSpace(originalFileName) ? $"{specCode}_{pdfType}.pdf" : originalFileName,
                specCode,
                pdfType,
                ct);
        }

        public bool TryResolveFullPath(string? relativePath, out string fullPath)
        {
            fullPath = string.Empty;
            if (string.IsNullOrWhiteSpace(relativePath)) return false;

            try
            {
                string sanitized = relativePath.Trim().TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar);
                string combined = Path.GetFullPath(Path.Combine(_baseDir, sanitized));

                string baseWithSep = _baseDir.EndsWith(Path.DirectorySeparatorChar)
                    ? _baseDir
                    : _baseDir + Path.DirectorySeparatorChar;

                if (!combined.StartsWith(baseWithSep, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (!File.Exists(combined))
                {
                    return false;
                }

                fullPath = combined;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public void DeleteIfExists(string? relativePath)
        {
            if (TryResolveFullPath(relativePath, out var fullPath))
            {
                try
                {
                    File.Delete(fullPath);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "[SpecPdfStorage] Failed deleting file '{Path}'.", relativePath);
                }
            }
        }

        public static string SanitizeFileName(string? rawName, string fallback)
        {
            string name = Path.GetFileName((rawName ?? string.Empty).Trim());
            if (string.IsNullOrWhiteSpace(name))
            {
                name = fallback;
            }
            foreach (char invalid in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(invalid, '_');
            }
            if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                name += ".pdf";
            }
            if (name.Length > 180)
            {
                name = name[..176] + ".pdf";
            }
            return name;
        }

        public static byte[]? TryDecodeLegacyDataUri(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            try
            {
                string s = raw.Trim();
                int commaIdx = s.IndexOf(',');
                string base64 = commaIdx >= 0 ? s[(commaIdx + 1)..] : s;
                return Convert.FromBase64String(base64);
            }
            catch
            {
                return null;
            }
        }
    }
}
