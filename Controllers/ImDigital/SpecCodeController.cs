using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PPI.IM.Infrastructure.Data;
using PPI.IM.Infrastructure.Storage;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace PPI.IM.WebApi.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class SpecCodeController : ControllerBase
    {
        private readonly DbConnectionFactory _dbFactory;
        private readonly SpecPdfStorageService _pdfStorage;

        public SpecCodeController(DbConnectionFactory dbFactory, SpecPdfStorageService pdfStorage)
        {
            _dbFactory = dbFactory;
            _pdfStorage = pdfStorage;
        }

        public class SpecCodeMasterDto
        {
            public int Id { get; set; }
            public string SpecCode { get; set; } = string.Empty;
            public string? SpecName { get; set; }
            public string? FgCodes { get; set; }
            public string? A6DataJson { get; set; }
            public string? A7DataJson { get; set; }
            public string? PalletPdfName { get; set; }
            public string? PalletPdfPath { get; set; }
            public long? PalletPdfSize { get; set; }
            public string? PalletPdfSha256 { get; set; }
            public string? PalletPdfUrl { get; set; }
            public string? FgSpecPdfName { get; set; }
            public string? FgSpecPdfPath { get; set; }
            public long? FgSpecPdfSize { get; set; }
            public string? FgSpecPdfSha256 { get; set; }
            public string? FgSpecPdfUrl { get; set; }
            public string? CreatedBy { get; set; }
            public DateTime? CreatedAt { get; set; }
            public DateTime? UpdatedAt { get; set; }
        }

        public class SaveSpecCodeRequest
        {
            public int? Id { get; set; }
            public string SpecCode { get; set; } = string.Empty;
            public string? SpecName { get; set; }
            public string? FgCodes { get; set; }
            public string? A6DataJson { get; set; }
            public string? A7DataJson { get; set; }
            public string? PalletPdfName { get; set; }
            public string? PalletPdfData { get; set; }
            public bool RemovePalletPdf { get; set; }
            public string? FgSpecPdfName { get; set; }
            public string? FgSpecPdfData { get; set; }
            public bool RemoveFgSpecPdf { get; set; }
            public string? CreatedBy { get; set; }
        }

        public class SaveSpecCodeMultipartRequest
        {
            public int? Id { get; set; }
            public string SpecCode { get; set; } = string.Empty;
            public string? SpecName { get; set; }
            public string? FgCodes { get; set; }
            public string? A6DataJson { get; set; }
            public string? A7DataJson { get; set; }
            public bool RemovePalletPdf { get; set; }
            public bool RemoveFgSpecPdf { get; set; }
            public IFormFile? PalletPdfFile { get; set; }
            public IFormFile? FgSpecFile { get; set; }
            public string? CreatedBy { get; set; }
        }

        private class ExistingPdfRow
        {
            public int Id { get; set; }
            public string SpecCode { get; set; } = string.Empty;
            public string? PalletPdfName { get; set; }
            public string? PalletPdfPath { get; set; }
            public long? PalletPdfSize { get; set; }
            public string? PalletPdfSha256 { get; set; }
            public string? FgSpecPdfName { get; set; }
            public string? FgSpecPdfPath { get; set; }
            public long? FgSpecPdfSize { get; set; }
            public string? FgSpecPdfSha256 { get; set; }
        }

        private class PdfStreamRow
        {
            public int Id { get; set; }
            public string SpecCode { get; set; } = string.Empty;
            public string? PalletPdfName { get; set; }
            public string? PalletPdfPath { get; set; }
            public string? PalletPdfSha256 { get; set; }
            public string? PalletPdfData { get; set; }
            public string? FgSpecPdfName { get; set; }
            public string? FgSpecPdfPath { get; set; }
            public string? FgSpecPdfSha256 { get; set; }
            public string? FgSpecPdfData { get; set; }
        }

        private static void PopulatePdfUrls(SpecCodeMasterDto dto)
        {
            if (!string.IsNullOrWhiteSpace(dto.PalletPdfName) || !string.IsNullOrWhiteSpace(dto.PalletPdfPath))
            {
                dto.PalletPdfUrl = $"/api/speccode/{dto.Id}/pdf/pallet";
            }
            if (!string.IsNullOrWhiteSpace(dto.FgSpecPdfName) || !string.IsNullOrWhiteSpace(dto.FgSpecPdfPath))
            {
                dto.FgSpecPdfUrl = $"/api/speccode/{dto.Id}/pdf/fgSpec";
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetAll()
        {
            try
            {
                using var conn = await _dbFactory.OpenConnectionWithRetryAsync();
                const string sql = @"
                    SELECT id, spec_code AS SpecCode, spec_name AS SpecName,
                           fg_codes AS FgCodes, a6_data_json AS A6DataJson,
                           a7_data_json AS A7DataJson,
                           pallet_pdf_name AS PalletPdfName, pallet_pdf_path AS PalletPdfPath,
                           pallet_pdf_size AS PalletPdfSize, pallet_pdf_sha256 AS PalletPdfSha256,
                           fg_spec_pdf_name AS FgSpecPdfName, fg_spec_pdf_path AS FgSpecPdfPath,
                           fg_spec_pdf_size AS FgSpecPdfSize, fg_spec_pdf_sha256 AS FgSpecPdfSha256,
                           created_by AS CreatedBy,
                           created_at AS CreatedAt, updated_at AS UpdatedAt
                    FROM ppi_spec_code_masters
                    ORDER BY updated_at DESC;";

                var list = (await conn.QueryAsync<SpecCodeMasterDto>(sql)).ToList();
                foreach (var item in list)
                {
                    PopulatePdfUrls(item);
                }
                return Ok(list);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { Message = "Gagal mengambil data spec code master", Error = ex.Message });
            }
        }

        [HttpGet("{specCode}")]
        public async Task<IActionResult> GetBySpecCode(string specCode)
        {
            try
            {
                using var conn = await _dbFactory.OpenConnectionWithRetryAsync();
                const string sql = @"
                    SELECT id, spec_code AS SpecCode, spec_name AS SpecName,
                           fg_codes AS FgCodes, a6_data_json AS A6DataJson,
                           a7_data_json AS A7DataJson,
                           pallet_pdf_name AS PalletPdfName, pallet_pdf_path AS PalletPdfPath,
                           pallet_pdf_size AS PalletPdfSize, pallet_pdf_sha256 AS PalletPdfSha256,
                           fg_spec_pdf_name AS FgSpecPdfName, fg_spec_pdf_path AS FgSpecPdfPath,
                           fg_spec_pdf_size AS FgSpecPdfSize, fg_spec_pdf_sha256 AS FgSpecPdfSha256,
                           created_by AS CreatedBy,
                           created_at AS CreatedAt, updated_at AS UpdatedAt
                    FROM ppi_spec_code_masters
                    WHERE UPPER(spec_code) = UPPER(@Code) OR CAST(id AS VARCHAR(50)) = @Code
                    LIMIT 1;";

                var item = await conn.QueryFirstOrDefaultAsync<SpecCodeMasterDto>(sql, new { Code = specCode.Trim() });
                if (item == null) return NotFound(new { Message = "Spec code tidak ditemukan" });

                PopulatePdfUrls(item);
                return Ok(item);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { Message = "Gagal mengambil data spec code", Error = ex.Message });
            }
        }

        [HttpGet("by-fg/{fgCode}")]
        public async Task<IActionResult> GetByFgCode(string fgCode)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(fgCode)) return BadRequest(new { Message = "FG Code tidak boleh kosong" });

                var cleanFg = fgCode.Trim().ToUpper();
                using var conn = await _dbFactory.OpenConnectionWithRetryAsync();

                const string sql = @"
                    SELECT id, spec_code AS SpecCode, spec_name AS SpecName,
                           fg_codes AS FgCodes, a6_data_json AS A6DataJson,
                           a7_data_json AS A7DataJson,
                           pallet_pdf_name AS PalletPdfName, pallet_pdf_path AS PalletPdfPath,
                           pallet_pdf_size AS PalletPdfSize, pallet_pdf_sha256 AS PalletPdfSha256,
                           fg_spec_pdf_name AS FgSpecPdfName, fg_spec_pdf_path AS FgSpecPdfPath,
                           fg_spec_pdf_size AS FgSpecPdfSize, fg_spec_pdf_sha256 AS FgSpecPdfSha256,
                           created_by AS CreatedBy,
                           created_at AS CreatedAt, updated_at AS UpdatedAt
                    FROM ppi_spec_code_masters
                    ORDER BY updated_at DESC;";

                var list = (await conn.QueryAsync<SpecCodeMasterDto>(sql)).ToList();

                var match = list.FirstOrDefault(s =>
                {
                    if (string.IsNullOrWhiteSpace(s.FgCodes)) return false;
                    var tokens = s.FgCodes.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                                          .Select(t => t.Trim().ToUpper());
                    return tokens.Contains(cleanFg);
                });

                if (match == null) return NotFound(new { Message = $"Tidak ada Spec Code master untuk FG Code {fgCode}" });

                PopulatePdfUrls(match);
                return Ok(match);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { Message = "Gagal mencari spec code berdasarkan FG", Error = ex.Message });
            }
        }

        [HttpGet("{idOrCode}/pdf/{pdfType}")]
        public async Task<IActionResult> GetPdf(string idOrCode, string pdfType, [FromQuery] bool download = false)
        {
            try
            {
                bool isPallet = pdfType.Equals("pallet", StringComparison.OrdinalIgnoreCase);
                bool isFgSpec = pdfType.Equals("fgSpec", StringComparison.OrdinalIgnoreCase)
                             || pdfType.Equals("fg-spec", StringComparison.OrdinalIgnoreCase)
                             || pdfType.Equals("fgspec", StringComparison.OrdinalIgnoreCase);

                if (!isPallet && !isFgSpec)
                {
                    return BadRequest(new { Message = "Tipe PDF harus 'pallet' atau 'fgSpec'." });
                }

                using var conn = await _dbFactory.OpenConnectionWithRetryAsync();
                const string sql = @"
                    SELECT id, spec_code AS SpecCode,
                           pallet_pdf_name AS PalletPdfName, pallet_pdf_path AS PalletPdfPath,
                           pallet_pdf_sha256 AS PalletPdfSha256, pallet_pdf_data AS PalletPdfData,
                           fg_spec_pdf_name AS FgSpecPdfName, fg_spec_pdf_path AS FgSpecPdfPath,
                           fg_spec_pdf_sha256 AS FgSpecPdfSha256, fg_spec_pdf_data AS FgSpecPdfData
                    FROM ppi_spec_code_masters
                    WHERE UPPER(spec_code) = UPPER(@Code) OR CAST(id AS VARCHAR(50)) = @Code
                    LIMIT 1;";

                var row = await conn.QueryFirstOrDefaultAsync<PdfStreamRow>(sql, new { Code = idOrCode.Trim() });
                if (row == null) return NotFound(new { Message = "Spec code tidak ditemukan." });

                string? fileName = isPallet ? row.PalletPdfName : row.FgSpecPdfName;
                string? relPath = isPallet ? row.PalletPdfPath : row.FgSpecPdfPath;
                string? sha256 = isPallet ? row.PalletPdfSha256 : row.FgSpecPdfSha256;
                string? legacyData = isPallet ? row.PalletPdfData : row.FgSpecPdfData;

                string safeDownloadName = SpecPdfStorageService.SanitizeFileName(
                    fileName,
                    $"{row.SpecCode}_{(isPallet ? "pallet" : "fg_spec")}.pdf");

                Response.Headers["Cache-Control"] = "private, max-age=300";
                if (!string.IsNullOrWhiteSpace(sha256))
                {
                    Response.Headers["ETag"] = $"\"{sha256}\"";
                }
                Response.Headers["Content-Disposition"] =
                    $"{(download ? "attachment" : "inline")}; filename=\"{safeDownloadName.Replace("\"", "_")}\"";

                if (_pdfStorage.TryResolveFullPath(relPath, out var fullPath))
                {
                    var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
                    return File(stream, "application/pdf", enableRangeProcessing: true);
                }

                // Fallback for any unmigrated legacy Base64 rows
                var legacyBytes = SpecPdfStorageService.TryDecodeLegacyDataUri(legacyData);
                if (legacyBytes != null && legacyBytes.Length > 0)
                {
                    return File(legacyBytes, "application/pdf", enableRangeProcessing: true);
                }

                return NotFound(new { Message = "Dokumen PDF tidak tersedia di storage server." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { Message = "Gagal memuat dokumen PDF", Error = ex.Message });
            }
        }

        [HttpPost("save")]
        [Consumes("multipart/form-data")]
        [RequestSizeLimit(64 * 1024 * 1024)]
        public Task<IActionResult> SaveMultipart([FromForm] SaveSpecCodeMultipartRequest req)
        {
            return SaveInternalAsync(
                req.Id, req.SpecCode, req.SpecName, req.FgCodes,
                req.A6DataJson, req.A7DataJson, req.CreatedBy,
                req.PalletPdfFile, null, null, req.RemovePalletPdf,
                req.FgSpecFile, null, null, req.RemoveFgSpecPdf);
        }

        [HttpPost]
        public Task<IActionResult> Upsert([FromBody] SaveSpecCodeRequest req)
        {
            return SaveInternalAsync(
                req.Id, req.SpecCode, req.SpecName, req.FgCodes,
                req.A6DataJson, req.A7DataJson, req.CreatedBy,
                null, req.PalletPdfName, req.PalletPdfData, req.RemovePalletPdf,
                null, req.FgSpecPdfName, req.FgSpecPdfData, req.RemoveFgSpecPdf);
        }

        private async Task<IActionResult> SaveInternalAsync(
            int? id,
            string specCode,
            string? specName,
            string? fgCodes,
            string? a6DataJson,
            string? a7DataJson,
            string? createdBy,
            IFormFile? palletFile,
            string? legacyPalletName,
            string? legacyPalletDataUri,
            bool removePalletPdf,
            IFormFile? fgSpecFile,
            string? legacyFgSpecName,
            string? legacyFgSpecDataUri,
            bool removeFgSpecPdf)
        {
            var newFilesToCleanupOnFailure = new List<string>();
            try
            {
                if (string.IsNullOrWhiteSpace(specCode))
                {
                    return BadRequest(new { Success = false, Message = "Spec Code wajib diisi" });
                }

                var cleanSpec = specCode.Trim().ToUpper();
                using var conn = await _dbFactory.OpenConnectionWithRetryAsync();

                ExistingPdfRow? existing = null;
                if (id.HasValue && id.Value > 0)
                {
                    const string targetSql = @"
                        SELECT id, spec_code AS SpecCode,
                               pallet_pdf_name AS PalletPdfName, pallet_pdf_path AS PalletPdfPath,
                               pallet_pdf_size AS PalletPdfSize, pallet_pdf_sha256 AS PalletPdfSha256,
                               fg_spec_pdf_name AS FgSpecPdfName, fg_spec_pdf_path AS FgSpecPdfPath,
                               fg_spec_pdf_size AS FgSpecPdfSize, fg_spec_pdf_sha256 AS FgSpecPdfSha256
                        FROM ppi_spec_code_masters
                        WHERE id = @Id LIMIT 1;";
                    existing = await conn.QueryFirstOrDefaultAsync<ExistingPdfRow>(targetSql, new { Id = id.Value });
                    if (existing == null)
                    {
                        return NotFound(new { Success = false, Message = "Spec Code tidak ditemukan." });
                    }

                    const string conflictEditSql = "SELECT id FROM ppi_spec_code_masters WHERE UPPER(TRIM(spec_code)) = UPPER(@SpecCode) AND id <> @Id LIMIT 1;";
                    var conflictId = await conn.QueryFirstOrDefaultAsync<int?>(conflictEditSql, new { SpecCode = cleanSpec, Id = id.Value });
                    if (conflictId.HasValue && conflictId.Value > 0)
                    {
                        return Conflict(new
                        {
                            Success = false,
                            Message = $"Spec Code '{cleanSpec}' sudah terdaftar pada data lain dan tidak dapat digunakan."
                        });
                    }
                }
                else
                {
                    const string duplicateCreateSql = "SELECT id FROM ppi_spec_code_masters WHERE UPPER(TRIM(spec_code)) = UPPER(@SpecCode) LIMIT 1;";
                    var existingId = await conn.QueryFirstOrDefaultAsync<int?>(duplicateCreateSql, new { SpecCode = cleanSpec });
                    if (existingId.HasValue && existingId.Value > 0)
                    {
                        return Conflict(new
                        {
                            Success = false,
                            Message = $"Spec Code '{cleanSpec}' sudah terdaftar dan tidak dapat dipakai lagi. Gunakan tombol Edit pada tabel untuk memperbarui data Spec Code ini."
                        });
                    }
                }

                async Task<(string? Name, string? Path, long? Size, string? Sha, string? OldToDelete)> ResolveSlotAsync(
                    IFormFile? uploadedFile,
                    string? dataUri,
                    string? fallbackName,
                    bool removeRequested,
                    string slotType,
                    string? curName,
                    string? curPath,
                    long? curSize,
                    string? curSha)
                {
                    if (uploadedFile != null && uploadedFile.Length > 0)
                    {
                        await using var stream = uploadedFile.OpenReadStream();
                        var stored = await _pdfStorage.SaveFromStreamAsync(stream, uploadedFile.FileName, cleanSpec, slotType);
                        newFilesToCleanupOnFailure.Add(stored.RelativePath);
                        return (stored.FileName, stored.RelativePath, stored.FileSize, stored.Sha256Hex, curPath);
                    }

                    if (!string.IsNullOrWhiteSpace(dataUri))
                    {
                        var stored = await _pdfStorage.SaveFromDataUriAsync(dataUri, fallbackName, cleanSpec, slotType);
                        if (stored != null)
                        {
                            newFilesToCleanupOnFailure.Add(stored.RelativePath);
                            return (stored.FileName, stored.RelativePath, stored.FileSize, stored.Sha256Hex, curPath);
                        }
                    }

                    if (removeRequested)
                    {
                        return (null, null, null, null, curPath);
                    }

                    return (curName, curPath, curSize, curSha, null);
                }

                var palletRes = await ResolveSlotAsync(
                    palletFile, legacyPalletDataUri, legacyPalletName, removePalletPdf, "pallet",
                    existing?.PalletPdfName, existing?.PalletPdfPath, existing?.PalletPdfSize, existing?.PalletPdfSha256);

                var fgSpecRes = await ResolveSlotAsync(
                    fgSpecFile, legacyFgSpecDataUri, legacyFgSpecName, removeFgSpecPdf, "fgSpec",
                    existing?.FgSpecPdfName, existing?.FgSpecPdfPath, existing?.FgSpecPdfSize, existing?.FgSpecPdfSha256);

                if (existing != null)
                {
                    const string updateSql = @"
                        UPDATE ppi_spec_code_masters
                        SET spec_code = @SpecCode,
                            spec_name = @SpecName,
                            fg_codes = @FgCodes,
                            a6_data_json = @A6DataJson,
                            a7_data_json = @A7DataJson,
                            pallet_pdf_name = @PalletPdfName,
                            pallet_pdf_path = @PalletPdfPath,
                            pallet_pdf_size = @PalletPdfSize,
                            pallet_pdf_sha256 = @PalletPdfSha256,
                            pallet_pdf_data = NULL,
                            fg_spec_pdf_name = @FgSpecPdfName,
                            fg_spec_pdf_path = @FgSpecPdfPath,
                            fg_spec_pdf_size = @FgSpecPdfSize,
                            fg_spec_pdf_sha256 = @FgSpecPdfSha256,
                            fg_spec_pdf_data = NULL,
                            created_by = CASE WHEN @CreatedBy IS NOT NULL AND @CreatedBy <> '' THEN @CreatedBy ELSE created_by END,
                            updated_at = GETDATE()
                        WHERE id = @Id;";

                    await conn.ExecuteAsync(updateSql, new
                    {
                        Id = existing.Id,
                        SpecCode = cleanSpec,
                        SpecName = specName?.Trim(),
                        FgCodes = fgCodes?.Trim(),
                        A6DataJson = a6DataJson,
                        A7DataJson = a7DataJson,
                        PalletPdfName = palletRes.Name,
                        PalletPdfPath = palletRes.Path,
                        PalletPdfSize = palletRes.Size,
                        PalletPdfSha256 = palletRes.Sha,
                        FgSpecPdfName = fgSpecRes.Name,
                        FgSpecPdfPath = fgSpecRes.Path,
                        FgSpecPdfSize = fgSpecRes.Size,
                        FgSpecPdfSha256 = fgSpecRes.Sha,
                        CreatedBy = createdBy?.Trim()
                    });

                    _pdfStorage.DeleteIfExists(palletRes.OldToDelete);
                    _pdfStorage.DeleteIfExists(fgSpecRes.OldToDelete);

                    return Ok(new { Success = true, Message = "Spec Code berhasil diperbarui", Id = existing.Id });
                }
                else
                {
                    const string insertSql = @"
                        INSERT INTO ppi_spec_code_masters (
                            spec_code, spec_name, fg_codes, a6_data_json, a7_data_json,
                            pallet_pdf_name, pallet_pdf_path, pallet_pdf_size, pallet_pdf_sha256, pallet_pdf_data,
                            fg_spec_pdf_name, fg_spec_pdf_path, fg_spec_pdf_size, fg_spec_pdf_sha256, fg_spec_pdf_data,
                            created_by, created_at, updated_at
                        ) VALUES (
                            @SpecCode, @SpecName, @FgCodes, @A6DataJson, @A7DataJson,
                            @PalletPdfName, @PalletPdfPath, @PalletPdfSize, @PalletPdfSha256, NULL,
                            @FgSpecPdfName, @FgSpecPdfPath, @FgSpecPdfSize, @FgSpecPdfSha256, NULL,
                            @CreatedBy, GETDATE(), GETDATE()
                        ) RETURNING id;";

                    var newId = await conn.QuerySingleAsync<int>(insertSql, new
                    {
                        SpecCode = cleanSpec,
                        SpecName = specName?.Trim(),
                        FgCodes = fgCodes?.Trim(),
                        A6DataJson = a6DataJson,
                        A7DataJson = a7DataJson,
                        PalletPdfName = palletRes.Name,
                        PalletPdfPath = palletRes.Path,
                        PalletPdfSize = palletRes.Size,
                        PalletPdfSha256 = palletRes.Sha,
                        FgSpecPdfName = fgSpecRes.Name,
                        FgSpecPdfPath = fgSpecRes.Path,
                        FgSpecPdfSize = fgSpecRes.Size,
                        FgSpecPdfSha256 = fgSpecRes.Sha,
                        CreatedBy = createdBy?.Trim() ?? "System"
                    });

                    return Ok(new { Success = true, Message = "Spec Code berhasil disimpan", Id = newId });
                }
            }
            catch (ArgumentException argEx)
            {
                foreach (var orphan in newFilesToCleanupOnFailure) _pdfStorage.DeleteIfExists(orphan);
                return BadRequest(new { Success = false, Message = argEx.Message });
            }
            catch (Npgsql.PostgresException ex) when (ex.SqlState == "23505")
            {
                foreach (var orphan in newFilesToCleanupOnFailure) _pdfStorage.DeleteIfExists(orphan);
                return Conflict(new
                {
                    Success = false,
                    Message = $"Spec Code '{specCode?.Trim().ToUpper()}' sudah terdaftar dan tidak dapat dipakai lagi."
                });
            }
            catch (Exception ex)
            {
                foreach (var orphan in newFilesToCleanupOnFailure) _pdfStorage.DeleteIfExists(orphan);
                return StatusCode(500, new { Success = false, Message = "Gagal menyimpan spec code", Error = ex.Message });
            }
        }

        [HttpDelete("{id}")]
        public async Task<IActionResult> Delete(int id)
        {
            try
            {
                using var conn = await _dbFactory.OpenConnectionWithRetryAsync();
                const string fetchSql = "SELECT pallet_pdf_path AS PalletPdfPath, fg_spec_pdf_path AS FgSpecPdfPath FROM ppi_spec_code_masters WHERE id = @Id LIMIT 1;";
                var existing = await conn.QueryFirstOrDefaultAsync<ExistingPdfRow>(fetchSql, new { Id = id });
                if (existing == null) return NotFound(new { Message = "Spec Code tidak ditemukan" });

                const string sql = "DELETE FROM ppi_spec_code_masters WHERE id = @Id;";
                await conn.ExecuteAsync(sql, new { Id = id });

                _pdfStorage.DeleteIfExists(existing.PalletPdfPath);
                _pdfStorage.DeleteIfExists(existing.FgSpecPdfPath);

                return Ok(new { Success = true, Message = "Spec Code berhasil dihapus" });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { Message = "Gagal menghapus spec code", Error = ex.Message });
            }
        }
    }
}
