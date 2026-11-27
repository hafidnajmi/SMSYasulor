using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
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
    public class IQModel : PageModel
    {
        private const string DivisionName = "IQ";
        private const string SigCommentKey = "iq";
        private const string LegacyCommentDivision = "IQ_COMMENT";
        private const string BatchFormatDivision = "Batch Format";
        private const string SurveillanceDivision = "Surveillance";

        private readonly ImRepository _imRepo;
        private readonly LockRepository _lockRepo;

        public IQModel(ImRepository imRepo, LockRepository lockRepo)
        {
            _imRepo = imRepo;
            _lockRepo = lockRepo;
        }

        public List<DivisionDocumentItem> Documents { get; set; } = new();
        public int PendingCount => Documents.Count(d => !d.IsFilled);
        public int CompletedCount => Documents.Count(d => d.IsFilled);
        public int TotalCount => Documents.Count;
        public Dictionary<string, int> PendingCounts { get; set; } = new();
        public bool IsAdmin { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!DivisionSheetSupport.HasDivisionAccess(User, DivisionName))
            {
                return Forbid();
            }

            IsAdmin = DivisionSheetSupport.IsUserAdmin(User);

            var docs = (await _imRepo.GetAllActiveDocumentsAsync())
                .Where(d => string.Equals(d.Status, "Launched", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var docIds = docs.Select(d => d.Id).ToList();
            var allDivisions = docIds.Count > 0
                ? (await _imRepo.GetAllDivisionDataAsync(docIds)).ToList()
                : new List<ImDivisionData>();

            var divsByDoc = allDivisions.GroupBy(x => x.ImId).ToDictionary(g => g.Key, g => g.ToList());

            foreach (var doc in docs)
            {
                var docDivs = divsByDoc.TryGetValue(doc.Id, out var list) ? list : new List<ImDivisionData>();
                bool hasHeadLab = docDivs.Any(x =>
                    x.Division.Equals("HEAD LAB", StringComparison.OrdinalIgnoreCase) &&
                    ImRepository.CheckIsSigned(doc.Id, "HEAD LAB", x.DataJson));
                if (hasHeadLab)
                {
                    // Completed documents signed by HEAD LAB belong in DATA IM, matching UP/POLE/MSC ADM and sidebar pending counts.
                    continue;
                }

                var iqDiv = docDivs.FirstOrDefault(x => string.Equals(x.Division, DivisionName, StringComparison.OrdinalIgnoreCase));

                Documents.Add(new DivisionDocumentItem
                {
                    Id = doc.Id,
                    ImCode = doc.ImCode ?? string.Empty,
                    Description = doc.Description ?? string.Empty,
                    KodeSf = string.IsNullOrWhiteSpace(doc.KodeSf) ? "-" : doc.KodeSf,
                    NoFla = string.IsNullOrWhiteSpace(doc.NoFla) ? "-" : doc.NoFla,
                    TglIssue = string.IsNullOrWhiteSpace(doc.TglIssue) ? "-" : doc.TglIssue,
                    AlasanRevisi = string.IsNullOrWhiteSpace(doc.AlasanRevisi) ? "-" : doc.AlasanRevisi,
                    JenisLine = doc.JenisLine ?? "TUBE LINE",
                    Status = doc.Status ?? "Draft",
                    IsFilled = ImRepository.CheckIsIqFilled(doc.Id, iqDiv?.DataJson),
                    Comment = DivisionSheetSupport.ExtractDivisionComment(docDivs, SigCommentKey, DivisionName, LegacyCommentDivision)
                });
            }

            PendingCounts = await _imRepo.GetDivisionPendingCountsAsync();
            return Page();
        }

        public async Task<IActionResult> OnGetDocumentDetailsAsync(int id)
        {
            if (!DivisionSheetSupport.HasDivisionAccess(User, DivisionName))
            {
                return StatusCode(403, new { success = false, message = "Akses divisi IQ ditolak." });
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

        public async Task<IActionResult> OnPostSaveIqDataAsync([FromBody] SaveIqDataRequest? req)
        {
            if (!DivisionSheetSupport.HasDivisionAccess(User, DivisionName))
            {
                return StatusCode(403, new { success = false, message = "Akses divisi IQ ditolak." });
            }

            if (req == null || req.ImId <= 0)
            {
                return BadRequest(new { success = false, message = "Data tidak valid." });
            }

            var doc = await _imRepo.GetByIdAsync(req.ImId);
            if (doc == null)
            {
                return NotFound(new { success = false, message = "Dokumen tidak ditemukan." });
            }

            var existingDivs = (await _imRepo.GetDivisionDataForImAsync(req.ImId)).ToList();
            var upDiv = existingDivs.FirstOrDefault(x => string.Equals(x.Division, "UP", StringComparison.OrdinalIgnoreCase));
            var poleDiv = existingDivs.FirstOrDefault(x => string.Equals(x.Division, "POLE", StringComparison.OrdinalIgnoreCase));
            var matchedSpec = await _imRepo.GetSpecCodeByFgAsync(doc.ImCode ?? string.Empty);

            // 1. Enforce Multi-FLA UP prerequisite
            if (DivisionSheetSupport.RequiresUpBeforeDivisionFill(doc.NoFla, upDiv?.DataJson, out var upPrereqErr))
            {
                return BadRequest(new { success = false, message = upPrereqErr });
            }

            // 2. Enforce Quality Surveillance prerequisites when saving or enabling QS
            if (req.HasQsData == true && !req.DeleteQs)
            {
                if (!DivisionSheetSupport.HasUpLineData(upDiv?.DataJson))
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "Mohon tunggu UP mengisi data Line/Nozzle terlebih dahulu sebelum mengisi Quality Surveillance."
                    });
                }

                if (!DivisionSheetSupport.HasPoleA7(poleDiv?.DataJson, matchedSpec?.A7DataJson))
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "Mohon tunggu POLE mengisi parameter A.7 (Vaccum/Jacomex/Torsi) terlebih dahulu sebelum mengisi Quality Surveillance."
                    });
                }
            }

            var existingIqDiv = existingDivs.FirstOrDefault(x => string.Equals(x.Division, DivisionName, StringComparison.OrdinalIgnoreCase));
            var dataObj = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

            if (existingIqDiv != null && !string.IsNullOrWhiteSpace(existingIqDiv.DataJson))
            {
                try
                {
                    var parsed = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(existingIqDiv.DataJson);
                    if (parsed != null)
                    {
                        foreach (var kvp in parsed)
                        {
                            dataObj[kvp.Key] = JsonSerializer.Deserialize<object>(kvp.Value.GetRawText());
                        }
                    }
                }
                catch { }
            }

            int? userId = int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : null;
            string username = User.Identity?.Name ?? "unknown";
            string nowIso = DateTime.UtcNow.ToString("O");

            // Handle Batch Format update / deletion
            if (req.DeleteBatch)
            {
                dataObj.Remove("iqBatchText");
                // Clear compatibility Batch Format division
                await _imRepo.SaveDivisionDataAsync(req.ImId, BatchFormatDivision, JsonSerializer.Serialize(new { text = "" }), null, userId);
            }
            else if (req.IqBatchText != null)
            {
                string cleanBatch = req.IqBatchText.Trim();
                dataObj["iqBatchText"] = cleanBatch;
                // Save compatibility Batch Format division
                await _imRepo.SaveDivisionDataAsync(req.ImId, BatchFormatDivision, JsonSerializer.Serialize(new { text = cleanBatch }), null, userId);
            }

            // Handle Quality Surveillance update / deletion
            if (req.DeleteQs)
            {
                dataObj["hasQsData"] = false;
                dataObj.Remove("qsAwalRows");
                dataObj.Remove("qsPeriodikRows");
                dataObj.Remove("qsTaraType");
                dataObj.Remove("qsAwalSpecs");
                dataObj.Remove("qsPeriodikSpecs");
                // Clear compatibility Surveillance division
                await _imRepo.SaveDivisionDataAsync(req.ImId, SurveillanceDivision, JsonSerializer.Serialize(new { text = "" }), null, userId);
            }
            else if (req.HasQsData == true)
            {
                dataObj["hasQsData"] = true;
                var defAwal = GetDefaultAwalRows();
                var defPeriodik = GetDefaultPeriodikRows();

                var awalList = (req.QsAwalRows != null && req.QsAwalRows.Count > 0)
                    ? req.QsAwalRows
                    : defAwal;
                var periodikList = (req.QsPeriodikRows != null && req.QsPeriodikRows.Count > 0)
                    ? req.QsPeriodikRows
                    : defPeriodik;

                // Healing: If any row was saved blank/corrupted from previous bug, recover from standard defaults
                for (int i = 0; i < awalList.Count; i++)
                {
                    if (string.IsNullOrWhiteSpace(awalList[i].Pemeriksaan) &&
                        string.IsNullOrWhiteSpace(awalList[i].Deskripsi) &&
                        string.IsNullOrWhiteSpace(awalList[i].Spesifikasi) &&
                        i < defAwal.Count)
                    {
                        awalList[i] = defAwal[i];
                    }
                }

                for (int i = 0; i < periodikList.Count; i++)
                {
                    if (string.IsNullOrWhiteSpace(periodikList[i].Pemeriksaan) &&
                        string.IsNullOrWhiteSpace(periodikList[i].Deskripsi) &&
                        string.IsNullOrWhiteSpace(periodikList[i].Spesifikasi) &&
                        i < defPeriodik.Count)
                    {
                        periodikList[i] = defPeriodik[i];
                    }
                }

                dataObj["qsAwalRows"] = awalList;
                dataObj["qsPeriodikRows"] = periodikList;
                if (!string.IsNullOrWhiteSpace(req.QsTaraType)) dataObj["qsTaraType"] = req.QsTaraType;
                if (req.QsAwalSpecs != null) dataObj["qsAwalSpecs"] = req.QsAwalSpecs;
                if (req.QsPeriodikSpecs != null) dataObj["qsPeriodikSpecs"] = req.QsPeriodikSpecs;

                // Save compatibility Surveillance division
                var survDataObj = new
                {
                    awal = awalList.Select((r, i) => new
                    {
                        No = r.No ?? String.Format("{0}", i + 1),
                        Pemeriksaan = r.Pemeriksaan ?? "",
                        Deskripsi = r.Deskripsi ?? "",
                        Spesifikasi = r.Spesifikasi ?? "",
                        Frekuensi = r.Frekuensi ?? ""
                    }),
                    periodik = periodikList.Select((r, i) => new
                    {
                        No = r.No ?? String.Format("{0}", i + 1),
                        Pemeriksaan = r.Pemeriksaan ?? "",
                        Deskripsi = r.Deskripsi ?? "",
                        Spesifikasi = r.Spesifikasi ?? "",
                        Frekuensi = r.Frekuensi ?? ""
                    })
                };
                string survJson = JsonSerializer.Serialize(new { text = JsonSerializer.Serialize(survDataObj) });
                await _imRepo.SaveDivisionDataAsync(req.ImId, SurveillanceDivision, survJson, null, userId);
            }

            // Calculate overall IQ filled state
            bool hasBatch = dataObj.TryGetValue("iqBatchText", out var btVal) && btVal != null && !string.IsNullOrWhiteSpace(btVal.ToString());
            bool hasQs = dataObj.TryGetValue("hasQsData", out var qsVal) && qsVal is bool b && b;
            bool isFilled = hasBatch && hasQs;

            dataObj["is_filled"] = isFilled;
            dataObj["status"] = isFilled ? "Filled" : "Not Filled";
            dataObj["updatedBy"] = username;
            dataObj["updatedAt"] = nowIso;
            if (isFilled && !dataObj.ContainsKey("filledBy"))
            {
                dataObj["filledBy"] = username;
                dataObj["filledAt"] = nowIso;
            }

            var serializerOptions = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = false
            };
            string updatedIqJson = JsonSerializer.Serialize(dataObj, serializerOptions);
            await _imRepo.SaveDivisionDataAsync(req.ImId, DivisionName, updatedIqJson, null, userId);

            var pendingCounts = await _imRepo.GetDivisionPendingCountsAsync();
            return new JsonResult(new
            {
                success = true,
                isFilled,
                hasBatch,
                hasQs,
                message = "Data IQ berhasil disimpan.",
                pendingCounts
            });
        }

        public async Task<IActionResult> OnPostSaveCommentAsync([FromBody] DivisionCommentRequest? req)
        {
            if (!DivisionSheetSupport.HasDivisionAccess(User, DivisionName))
            {
                return StatusCode(403, new { success = false, message = "Akses divisi IQ ditolak." });
            }

            if (req == null || req.ImId <= 0)
            {
                return BadRequest(new { success = false, message = "Data tidak valid." });
            }

            var doc = await _imRepo.GetByIdAsync(req.ImId);
            if (doc == null)
            {
                return NotFound(new { success = false, message = "Dokumen tidak ditemukan." });
            }

            int? userId = int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : null;
            await DivisionSheetSupport.SaveSignatureCommentAsync(_imRepo, req.ImId, SigCommentKey, req.Comment ?? string.Empty, userId);

            return new JsonResult(new { success = true, message = "Komentar berhasil disimpan." });
        }

        public async Task<IActionResult> OnPostAcquireLockAsync([FromBody] DivisionLockRequest? req)
        {
            if (!DivisionSheetSupport.HasDivisionAccess(User, DivisionName))
            {
                return StatusCode(403, new { canEdit = false, message = "Akses divisi IQ ditolak." });
            }

            if (req == null || string.IsNullOrWhiteSpace(req.DocumentCode))
            {
                return BadRequest(new { canEdit = false, message = "Kode dokumen tidak valid." });
            }

            string username = User.Identity?.Name ?? "unknown";
            bool acquired = await _lockRepo.AcquireLockAsync(req.DocumentCode.Trim(), DivisionName, username);

            return new JsonResult(new
            {
                canEdit = acquired,
                message = acquired
                    ? "Lock berhasil diperoleh."
                    : "Dokumen sedang diedit oleh user lain pada divisi IQ."
            });
        }

        public async Task<IActionResult> OnPostReleaseLockAsync([FromBody] DivisionLockRequest? req)
        {
            if (!DivisionSheetSupport.HasDivisionAccess(User, DivisionName))
            {
                return StatusCode(403, new { success = false });
            }

            if (req == null || string.IsNullOrWhiteSpace(req.DocumentCode))
            {
                return BadRequest(new { success = false });
            }

            string username = User.Identity?.Name ?? "unknown";
            await _lockRepo.ReleaseLockAsync(req.DocumentCode.Trim(), DivisionName, username);
            return new JsonResult(new { success = true });
        }

        public async Task<IActionResult> OnPostForceUnlockAsync([FromBody] DivisionLockRequest? req)
        {
            if (!DivisionSheetSupport.IsUserAdmin(User))
            {
                return StatusCode(403, new { success = false, message = "Hanya Admin yang dapat melakukan Force Unlock." });
            }

            if (req == null || string.IsNullOrWhiteSpace(req.DocumentCode))
            {
                return BadRequest(new { success = false, message = "Kode dokumen tidak valid." });
            }

            await _lockRepo.ReleaseLockAsync(req.DocumentCode.Trim(), DivisionName, "admin");
            return new JsonResult(new
            {
                success = true,
                message = "Lock berhasil dibuka paksa."
            });
        }

        private static List<QsRowInput> GetDefaultAwalRows()
        {
            return new List<QsRowInput>
            {
                new() { No = "1", Pemeriksaan = "Berat Tara Kemasan", Deskripsi = "Individual Tara", Spesifikasi = "Individual Tara", Frekuensi = "Awal Produksi" },
                new() { No = "2", Pemeriksaan = "Daftar Material (BOM)", Deskripsi = "Pastikan bulk dan item sesuai OC", Spesifikasi = "Lihat OC", Frekuensi = "Setiap Supply baru tangki bulk" },
                new() { No = "3", Pemeriksaan = "Posisi Label FG", Deskripsi = "Ukur dengan Caliper/Penggaris", Spesifikasi = "Lihat A.1", Frekuensi = "Awal dan setiap setelah breakdown stop" },
                new() { No = "4", Pemeriksaan = "Dimensi Produk", Deskripsi = "Ukur dengan Caliper/Penggaris", Spesifikasi = "Lihat A.1", Frekuensi = "Awal dan setiap setelah breakdown stop" }
            };
        }

        private static List<QsRowInput> GetDefaultPeriodikRows()
        {
            return new List<QsRowInput>
            {
                new() { No = "1", Pemeriksaan = "Berat", Deskripsi = "Timbang dengan Timbangan", Spesifikasi = "Lihat A.4", Frekuensi = "5 pcs/30 mnt" },
                new() { No = "2", Pemeriksaan = "Tampilan Fisik (Appearance)", Deskripsi = "Pemeriksaan Visual", Spesifikasi = "Lihat A.1-A.3", Frekuensi = "5 pcs/30 mnt" },
                new() { No = "3", Pemeriksaan = "Tes Kebocoran FG", Deskripsi = "Lihat A.7", Spesifikasi = "Tidak Bocor", Frekuensi = "5 pcs/30 mnt" },
                new() { No = "4", Pemeriksaan = "Isi Label Shipper", Deskripsi = "Cek kode FG, lot bulk, dan lot FG", Spesifikasi = "Kode FG, Lot Bulk, dan Lot FG di label Shipper", Frekuensi = "5 pcs/30 mnt" },
                new() { No = "5", Pemeriksaan = "Barcode Label Shipper", Deskripsi = "Verifikasi barcode dengan verifikator barcode", Spesifikasi = "Minimal grade C", Frekuensi = "Setiap awal shift 3 pcs" },
                new() { No = "6", Pemeriksaan = "Barcode FG", Deskripsi = "Pemeriksaan Visual", Spesifikasi = "Barcode label belakang = barcode label shipper", Frekuensi = "Setiap awal OC" }
            };
        }
    }

    public class SaveIqDataRequest
    {
        [JsonPropertyName("imId")]
        public int ImId { get; set; }

        [JsonPropertyName("iqBatchText")]
        public string? IqBatchText { get; set; }

        [JsonPropertyName("hasQsData")]
        public bool? HasQsData { get; set; }

        [JsonPropertyName("qsAwalRows")]
        public List<QsRowInput>? QsAwalRows { get; set; }

        [JsonPropertyName("qsPeriodikRows")]
        public List<QsRowInput>? QsPeriodikRows { get; set; }

        [JsonPropertyName("qsTaraType")]
        public string? QsTaraType { get; set; }

        [JsonPropertyName("qsAwalSpecs")]
        public Dictionary<string, string>? QsAwalSpecs { get; set; }

        [JsonPropertyName("qsPeriodikSpecs")]
        public Dictionary<string, string>? QsPeriodikSpecs { get; set; }

        [JsonPropertyName("deleteBatch")]
        public bool DeleteBatch { get; set; }

        [JsonPropertyName("deleteQs")]
        public bool DeleteQs { get; set; }
    }

    public class QsRowInput
    {
        [JsonPropertyName("no")]
        public string? No { get; set; }

        [JsonPropertyName("pemeriksaan")]
        public string? Pemeriksaan { get; set; }

        [JsonPropertyName("deskripsi")]
        public string? Deskripsi { get; set; }

        [JsonPropertyName("spesifikasi")]
        public string? Spesifikasi { get; set; }

        [JsonPropertyName("frekuensi")]
        public string? Frekuensi { get; set; }
    }
}

