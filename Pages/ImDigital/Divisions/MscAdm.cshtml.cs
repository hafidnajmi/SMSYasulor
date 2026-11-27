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
    public class MscAdmModel : PageModel
    {
        private const string DivisionName = "MSC ADM";
        private const string SigCommentKey = "msc_adm";
        private const string LegacyCommentDivision = "MSC ADM_COMMENT";
        private const string NormalSectionDiv = "A.3. Appearance Packing (MSC)";
        private const string LipEyeSectionDiv = "A.2. Appearance Assembly";

        private readonly ImRepository _imRepo;
        private readonly LockRepository _lockRepo;

        public MscAdmModel(ImRepository imRepo, LockRepository lockRepo)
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
                    // Completed documents signed by HEAD LAB belong in DATA IM, matching UP/POLE and sidebar pending counts.
                    continue;
                }

                var mscDiv = docDivs.FirstOrDefault(x => string.Equals(x.Division, DivisionName, StringComparison.OrdinalIgnoreCase));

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
                    IsFilled = ImRepository.CheckIsMscFilled(doc.Id, mscDiv?.DataJson),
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
                return StatusCode(403, new { success = false, message = "Akses divisi MSC ADM ditolak." });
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

        public async Task<IActionResult> OnPostSaveMscDataAsync([FromBody] SaveMscDataRequest? req)
        {
            if (!DivisionSheetSupport.HasDivisionAccess(User, DivisionName))
            {
                return StatusCode(403, new { success = false, message = "Akses divisi MSC ADM ditolak." });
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
            if (DivisionSheetSupport.RequiresUpBeforeDivisionFill(doc.NoFla, upDiv?.DataJson, out var upPrereqErr))
            {
                return BadRequest(new { success = false, message = upPrereqErr });
            }

            var existingMscDiv = existingDivs.FirstOrDefault(x => string.Equals(x.Division, DivisionName, StringComparison.OrdinalIgnoreCase));

            // Server derives whether the template is LipEye from authoritative UP data
            bool isLipEye = DivisionSheetSupport.IsUpLipEyeTemplate(upDiv?.DataJson);
            string allowedKey = isLipEye ? "A.2" : "A.3_MSC";
            string targetSecDiv = isLipEye ? LipEyeSectionDiv : NormalSectionDiv;

            Services.PoleSectionInput? secVal = null;
            req.PoleData?.TryGetValue(allowedKey, out secVal);

            if (!DivisionSheetSupport.ValidateSectionImages(secVal, out byte[]? imgBytes, out string imgErr))
            {
                return BadRequest(new { success = false, message = imgErr });
            }

            int? userId = int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : null;
            string username = User.Identity?.Name ?? "unknown";
            string nowIso = DateTime.UtcNow.ToString("O");

            string? existingFilledBy = null;
            string? existingFilledAt = null;
            if (existingMscDiv != null && !string.IsNullOrWhiteSpace(existingMscDiv.DataJson))
            {
                try
                {
                    using var jDoc = JsonDocument.Parse(existingMscDiv.DataJson);
                    if (jDoc.RootElement.TryGetProperty("filledBy", out var fb)) existingFilledBy = fb.GetString();
                    if (jDoc.RootElement.TryGetProperty("filledAt", out var fa)) existingFilledAt = fa.GetString();
                }
                catch { }
            }

            bool hasContent = secVal != null && (
                !string.IsNullOrWhiteSpace(secVal.ImageDataUrl) ||
                !string.IsNullOrWhiteSpace(secVal.Note) ||
                (secVal.SceneState?.Images?.Count > 0) ||
                (secVal.SceneState?.Annotations?.Count > 0));

            var scopedSections = new Dictionary<string, Services.PoleSectionInput>();
            if (hasContent && secVal != null)
            {
                scopedSections[allowedKey] = secVal;
            }

            var normalizedPole = DivisionSheetSupport.BuildNormalizedPoleData(scopedSections);
            string? activeImgUrl = hasContent
                ? DivisionSheetSupport.GetImageUrlOrNull(scopedSections, allowedKey)
                : null;

            var mscPayload = new Dictionary<string, object?>
            {
                ["poleData"] = normalizedPole,
                ["A3MscImageData"] = isLipEye ? null : activeImgUrl,
                ["A2ImageData"] = isLipEye ? activeImgUrl : null,
                ["is_filled"] = hasContent,
                ["status"] = hasContent ? "Filled" : "Not Filled",
                ["filledBy"] = hasContent ? (existingFilledBy ?? username) : null,
                ["filledAt"] = hasContent ? (existingFilledAt ?? nowIso) : null,
                ["updatedBy"] = username,
                ["updatedAt"] = nowIso
            };

            string mscJson = JsonSerializer.Serialize(mscPayload, DivisionSheetSupport.CamelCaseJsonOptions);
            await _imRepo.SaveDivisionDataAsync(req.ImId, DivisionName, mscJson, imgBytes ?? Array.Empty<byte>(), userId);

            if (hasContent && secVal != null)
            {
                string secJson = JsonSerializer.Serialize(new
                {
                    images = secVal.SceneState?.Images ?? new List<Services.PoleCanvasImage>(),
                    imageSrc = secVal.SceneState?.ImageSrc ?? string.Empty,
                    rotation = secVal.SceneState?.Rotation ?? 0,
                    annotations = secVal.SceneState?.Annotations ?? new List<System.Text.Json.Nodes.JsonNode>(),
                    note = secVal.Note ?? string.Empty,
                    outerBox = secVal.OuterBox ?? string.Empty,
                    layers = secVal.Layers ?? string.Empty,
                    fg = secVal.Fg ?? string.Empty
                }, DivisionSheetSupport.CamelCaseJsonOptions);

                await _imRepo.SaveDivisionDataAsync(req.ImId, targetSecDiv, secJson, imgBytes, userId);
            }
            else
            {
                await _imRepo.DeleteDivisionDataAsync(req.ImId, targetSecDiv);
            }

            var pendingCounts = await _imRepo.GetDivisionPendingCountsAsync();
            return new JsonResult(new
            {
                success = true,
                isFilled = hasContent,
                message = "Data MSC ADM berhasil disimpan.",
                pendingCounts
            });
        }

        public async Task<IActionResult> OnPostSaveCommentAsync([FromBody] DivisionCommentRequest? req)
        {
            if (!DivisionSheetSupport.HasDivisionAccess(User, DivisionName))
            {
                return StatusCode(403, new { success = false, message = "Akses divisi MSC ADM ditolak." });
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
                return StatusCode(403, new { canEdit = false, message = "Akses divisi MSC ADM ditolak." });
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
                    : "Dokumen sedang diedit oleh user lain pada divisi MSC ADM."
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
                return BadRequest(new { success = false });
            }

            await _lockRepo.ReleaseLockAsync(req.DocumentCode.Trim(), DivisionName, "admin");
            return new JsonResult(new { success = true, message = "Lock berhasil dibuka paksa." });
        }
    }

    public class SaveMscDataRequest
    {
        public int ImId { get; set; }
        public Dictionary<string, Services.PoleSectionInput>? PoleData { get; set; }
    }
}
