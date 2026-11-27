using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PPI.IM.Application.Services;
using PPI.IM.Domain.Entities;
using PPI.IM.Infrastructure.Repositories;
using PPI.IM.WebApi.Services;

namespace PPI.IM.WebApi.Pages.Divisions
{
    [Authorize]
    public class POLEModel : PageModel
    {
        private const string CurrentDivision = "POLE";
        private const string CommentDivision = "POLE_COMMENT";
        private const int MaxDecodedImageBytes = 8 * 1024 * 1024;
        private static readonly JsonSerializerOptions CamelCaseJsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
        private static readonly Regex DataUriRegex = new(
            @"^data:image/(png|jpeg|jpg|webp|gif|bmp);base64,([A-Za-z0-9+/=\r\n]+)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly ImRepository _imRepo;
        private readonly IUpLockService _lockService;

        public POLEModel(ImRepository imRepo, IUpLockService lockService)
        {
            _imRepo = imRepo;
            _lockService = lockService;
        }

        public string CurrentUsername { get; set; } = string.Empty;
        public string CurrentFullName { get; set; } = string.Empty;
        public bool IsAdmin { get; set; }

        public List<PoleDocumentItem> PendingDocs { get; set; } = new();
        public List<PoleDocumentItem> CompletedDocs { get; set; } = new();
        public List<PoleDocumentItem> AllDocs { get; set; } = new();

        public async Task<IActionResult> OnGetAsync()
        {
            if (!HasPoleAccess())
            {
                return Forbid();
            }

            CurrentUsername = User.FindFirst(ClaimTypes.Name)?.Value ?? "USER";
            CurrentFullName = User.FindFirst(ClaimTypes.GivenName)?.Value ?? CurrentUsername;
            IsAdmin = IsUserAdmin();

            ViewData["Title"] = "POLE — Daftar Instruksi Mutu";
            ViewData["ActiveMenu"] = CurrentDivision;
            ViewData["PendingCounts"] = await _imRepo.GetDivisionPendingCountsAsync();

            var docs = (await _imRepo.GetAllActiveDocumentsAsync())
                .Where(d => string.Equals(d.Status, "Launched", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => d.CreatedAt)
                .ToList();
            if (!docs.Any())
            {
                return Page();
            }

            var docIds = docs.Select(d => d.Id).ToList();
            var allDivData = (await _imRepo.GetAllDivisionDataAsync(docIds)).ToList();

            var poleMap = allDivData
                .Where(d => string.Equals(d.Division, CurrentDivision, StringComparison.OrdinalIgnoreCase))
                .GroupBy(d => d.ImId)
                .ToDictionary(g => g.Key, g => g.First());

            var commentMap = allDivData
                .Where(d => string.Equals(d.Division, CommentDivision, StringComparison.OrdinalIgnoreCase))
                .GroupBy(d => d.ImId)
                .ToDictionary(g => g.Key, g => g.First());

            var headLabMap = allDivData
                .Where(d => string.Equals(d.Division, "HEAD LAB", StringComparison.OrdinalIgnoreCase))
                .GroupBy(d => d.ImId)
                .ToDictionary(g => g.Key, g => g.First());

            foreach (var doc in docs)
            {
                if (headLabMap.TryGetValue(doc.Id, out var hlDiv) &&
                    ImRepository.CheckIsSigned(doc.Id, "HEAD LAB", hlDiv.DataJson))
                {
                    continue;
                }

                string? poleJson = poleMap.TryGetValue(doc.Id, out var poleDiv) ? poleDiv.DataJson : null;
                bool isFilled = ImRepository.CheckIsPoleFilled(doc.Id, poleJson);

                string commentText = string.Empty;
                if (commentMap.TryGetValue(doc.Id, out var cDiv) && !string.IsNullOrWhiteSpace(cDiv.DataJson))
                {
                    commentText = ParseCommentText(cDiv.DataJson);
                }
                if (string.IsNullOrWhiteSpace(commentText))
                {
                    var docDivs = allDivData.Where(d => d.ImId == doc.Id);
                    commentText = DivisionSheetSupport.ExtractDivisionComment(docDivs, "pole", CurrentDivision, CommentDivision);
                }

                var item = new PoleDocumentItem
                {
                    Id = doc.Id,
                    ImCode = doc.ImCode ?? string.Empty,
                    Description = doc.Description ?? string.Empty,
                    KodeSf = doc.KodeSf ?? "-",
                    NoFla = doc.NoFla ?? "-",
                    TglIssue = doc.TglIssue ?? "-",
                    AlasanRevisi = doc.AlasanRevisi ?? "-",
                    JenisLine = doc.JenisLine ?? "TUBE LINE",
                    Status = doc.Status ?? "Draft",
                    IsFilled = isFilled,
                    Comment = commentText
                };

                AllDocs.Add(item);
                if (isFilled) CompletedDocs.Add(item);
                else PendingDocs.Add(item);
            }

            return Page();
        }

        public async Task<IActionResult> OnGetDocumentDetailsAsync(int id)
        {
            if (!HasPoleAccess())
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

            var divisions = (await _imRepo.GetDivisionDataForImAsync(id)).ToList();
            var matchedSpec = await _imRepo.GetSpecCodeByFgAsync(doc.ImCode ?? string.Empty);

            var divDtos = divisions.Select(d => new
            {
                division = d.Division,
                dataJson = d.DataJson,
                imageData = d.ImageData != null && d.ImageData.Length > 0 ? ToDataUri(d.ImageData) : null
            }).ToList();

            return new JsonResult(new
            {
                success = true,
                document = new
                {
                    id = doc.Id,
                    imCode = doc.ImCode ?? string.Empty,
                    description = doc.Description ?? string.Empty,
                    kodeSf = doc.KodeSf ?? string.Empty,
                    noFla = doc.NoFla ?? string.Empty,
                    tglIssue = doc.TglIssue ?? string.Empty,
                    alasanRevisi = doc.AlasanRevisi ?? string.Empty,
                    jenisLine = doc.JenisLine ?? "TUBE LINE",
                    status = doc.Status ?? "Draft"
                },
                divisions = divDtos,
                matchedSpec = matchedSpec == null ? null : new
                {
                    specCode = matchedSpec.SpecCode,
                    specName = matchedSpec.SpecName,
                    a6DataJson = matchedSpec.A6DataJson,
                    a7DataJson = matchedSpec.A7DataJson
                }
            });
        }

        public async Task<IActionResult> OnPostSavePoleDataAsync([FromBody] SavePoleRequest req)
        {
            if (!HasPoleAccess())
            {
                return StatusCode(403, new { success = false, message = "Akses ditolak." });
            }
            if (req == null || req.ImId <= 0)
            {
                return BadRequest(new { success = false, message = "Payload tidak valid." });
            }

            var doc = await _imRepo.GetByIdAsync(req.ImId);
            if (doc == null)
            {
                return NotFound(new { success = false, message = "Dokumen tidak ditemukan." });
            }

            string username = User.FindFirst(ClaimTypes.Name)?.Value ?? "USER";
            string fullName = User.FindFirst(ClaimTypes.GivenName)?.Value ?? username;
            int? userId = int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : null;

            // Enforce Multi-FLA UP prerequisite server-side
            var upDiv = await _imRepo.GetDivisionDataAsync(req.ImId, "UP");
            if (GetFlaCount(doc.NoFla) > 1 && !HasUpLineData(upDiv?.DataJson))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Dokumen memiliki lebih dari 1 No. FLA. Divisi UP harus mengisi data terlebih dahulu."
                });
            }

            // Validate images & decode binary buffers for sub-divisions
            var poleSections = req.PoleData ?? new Dictionary<string, PoleSectionInput>(StringComparer.OrdinalIgnoreCase);
            var decodedBuffers = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

            foreach (var kvp in poleSections)
            {
                if (!ValidateSectionImages(kvp.Value, out var mainBytes, out var validationError))
                {
                    return BadRequest(new { success = false, message = $"Seksi {kvp.Key}: {validationError}" });
                }
                if (mainBytes != null)
                {
                    decodedBuffers[kvp.Key] = mainBytes;
                }
            }

            var a7Items = NormalizeA7List(req.A7List);
            bool isLipEye = IsUpLipEyeTemplate(upDiv?.DataJson);

            bool hasA1 = HasSectionImage(poleSections, "A.1");
            bool hasA2 = isLipEye || HasSectionImage(poleSections, "A.2");
            bool hasA3 = HasSectionImage(poleSections, "A.3");
            bool hasA6 = HasSectionImage(poleSections, "A.6") ||
                         (poleSections.TryGetValue("A.6", out var a6Sec) && a6Sec != null &&
                          (!string.IsNullOrWhiteSpace(a6Sec.OuterBox) ||
                           !string.IsNullOrWhiteSpace(a6Sec.Layers) ||
                           !string.IsNullOrWhiteSpace(a6Sec.Fg)));
            bool hasA7 = a7Items.Count > 0;

            bool isFilled = hasA1 && hasA2 && hasA3 && hasA6 && hasA7;

            poleSections.TryGetValue("A.6", out var secA6);
            string outerBox = secA6?.OuterBox?.Trim() ?? string.Empty;
            string layers = secA6?.Layers?.Trim() ?? string.Empty;
            string fg = secA6?.Fg?.Trim() ?? string.Empty;

            var polePayload = new Dictionary<string, object?>
            {
                ["poleData"] = BuildNormalizedPoleData(poleSections),
                ["a7List"] = a7Items,
                ["A1ImageData"] = GetImageUrlOrNull(poleSections, "A.1"),
                ["A2ImageData"] = GetImageUrlOrNull(poleSections, "A.2"),
                ["A3PoleImageData"] = GetImageUrlOrNull(poleSections, "A.3"),
                ["PaletloadImageData"] = GetImageUrlOrNull(poleSections, "A.6"),
                ["PaletloadOuterBox"] = outerBox,
                ["PaletloadLayers"] = layers,
                ["PaletloadFg"] = fg,
                ["HasA1Data"] = hasA1,
                ["HasA2Data"] = hasA2,
                ["HasA3PoleData"] = hasA3,
                ["HasPaletloadData"] = hasA6,
                ["HasA7Data"] = hasA7,
                ["is_filled"] = isFilled,
                ["status"] = isFilled ? "Filled" : "Not Filled",
                ["updatedBy"] = username,
                ["updatedAt"] = DateTime.UtcNow.ToString("O")
            };

            string poleJsonStr = JsonSerializer.Serialize(polePayload, CamelCaseJsonOptions);
            await _imRepo.SaveDivisionDataAsync(req.ImId, CurrentDivision, poleJsonStr, null, userId);

            // Always sync sub-divisions for this specific IM so custom edits are preserved
            var subDivisionMap = new (string Key, string DivisionName)[]
            {
                ("A.1", "A.1. Appearance Filling"),
                ("A.2", "A.2. Appearance Assembly"),
                ("A.3", "A.3. Appearance Packing (POLE)"),
                ("A.6", "A.6. Paletisasi")
            };

            foreach (var (secKey, secDivName) in subDivisionMap)
            {
                if (secKey == "A.2" && isLipEye) continue;

                if (poleSections.TryGetValue(secKey, out var secVal) &&
                    secVal != null &&
                    (!string.IsNullOrWhiteSpace(secVal.ImageDataUrl) ||
                     (secKey == "A.6" && (!string.IsNullOrWhiteSpace(outerBox) || !string.IsNullOrWhiteSpace(layers) || !string.IsNullOrWhiteSpace(fg)))))
                {
                    var secJson = new Dictionary<string, object?>
                    {
                        ["images"] = secVal.SceneState?.Images,
                        ["annotations"] = secVal.SceneState?.Annotations,
                        ["note"] = secVal.Note ?? string.Empty,
                        ["filledBy"] = username,
                        ["filledByName"] = fullName
                    };
                    if (secKey == "A.6")
                    {
                        secJson["outerBox"] = outerBox;
                        secJson["layers"] = layers;
                        secJson["fg"] = fg;
                    }

                    decodedBuffers.TryGetValue(secKey, out var imgBytes);
                    await _imRepo.SaveDivisionDataAsync(
                        req.ImId,
                        secDivName,
                        JsonSerializer.Serialize(secJson, CamelCaseJsonOptions),
                        imgBytes,
                        userId);
                }
                else
                {
                    await _imRepo.DeleteDivisionDataAsync(req.ImId, secDivName);
                }
            }

            if (a7Items.Count > 0)
            {
                var a7DbPayload = new
                {
                    data = a7Items.Select(x => new
                    {
                        type = x.Type,
                        pressure = x.Pressure,
                        duration = x.Duration,
                        min_cond = x.MinCondition,
                        max_cond = x.MaxCondition,
                        min_dur = x.MinDuration,
                        max_dur = x.MaxDuration,
                        min_torsi = x.MinTorsi,
                        max_torsi = x.MaxTorsi,
                        description = x.Description
                    }).ToList(),
                    filledBy = username,
                    filledByName = fullName
                };
                await _imRepo.SaveDivisionDataAsync(
                    req.ImId,
                    "A.7. VACCUM / JACOMEX",
                    JsonSerializer.Serialize(a7DbPayload, CamelCaseJsonOptions),
                    null,
                    userId);
            }
            else
            {
                await _imRepo.DeleteDivisionDataAsync(req.ImId, "A.7. VACCUM / JACOMEX");
            }

            if (!string.IsNullOrWhiteSpace(doc.ImCode))
            {
                await _lockService.UnlockSectionAsync(doc.ImCode, CurrentDivision, username);
            }

            var updatedCounts = await _imRepo.GetDivisionPendingCountsAsync();
            return new JsonResult(new
            {
                success = true,
                isFilled,
                status = isFilled ? "Filled" : "Not Filled",
                pendingCounts = updatedCounts
            });
        }

        public async Task<IActionResult> OnPostSaveCommentAsync([FromBody] SavePoleCommentRequest req)
        {
            if (!HasPoleAccess())
            {
                return StatusCode(403, new { success = false, message = "Akses ditolak." });
            }
            if (req == null || req.ImId <= 0)
            {
                return BadRequest(new { success = false, message = "Data tidak valid." });
            }

            string comment = (req.Comment ?? string.Empty).Trim();
            if (comment.Length > 1000) comment = comment[..1000];

            string username = User.FindFirst(ClaimTypes.Name)?.Value ?? "USER";
            int? userId = int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : null;

            string json = JsonSerializer.Serialize(new
            {
                comment,
                updatedBy = username,
                updatedAt = DateTime.UtcNow.ToString("O")
            });

            await _imRepo.SaveDivisionDataAsync(req.ImId, CommentDivision, json, null, userId);
            await DivisionSheetSupport.SaveSignatureCommentAsync(_imRepo, req.ImId, "pole", comment, userId);
            return new JsonResult(new { success = true });
        }

        public async Task<IActionResult> OnPostAcquireLockAsync([FromBody] PoleLockRequest req)
        {
            if (!HasPoleAccess())
            {
                return StatusCode(403, new { success = false, message = "Akses ditolak." });
            }
            if (req == null || string.IsNullOrWhiteSpace(req.DocumentCode))
            {
                return BadRequest(new { success = false, message = "Kode dokumen tidak valid." });
            }

            string username = User.FindFirst(ClaimTypes.Name)?.Value ?? "USER";
            var (canEdit, message) = await _lockService.LockSectionAsync(req.DocumentCode.Trim(), CurrentDivision, username);
            return new JsonResult(new { canEdit, message });
        }

        public async Task<IActionResult> OnPostReleaseLockAsync([FromBody] PoleLockRequest req)
        {
            if (!HasPoleAccess())
            {
                return StatusCode(403, new { success = false, message = "Akses ditolak." });
            }
            if (req == null || string.IsNullOrWhiteSpace(req.DocumentCode))
            {
                return new JsonResult(new { success = false });
            }

            string username = User.FindFirst(ClaimTypes.Name)?.Value ?? "USER";
            bool released = await _lockService.UnlockSectionAsync(req.DocumentCode.Trim(), CurrentDivision, username);
            return new JsonResult(new { success = released });
        }

        public async Task<IActionResult> OnPostForceUnlockAsync([FromBody] PoleLockRequest req)
        {
            if (!IsUserAdmin())
            {
                return StatusCode(403, new { success = false, message = "Hanya Admin yang dapat melakukan Force Unlock." });
            }
            if (req == null || string.IsNullOrWhiteSpace(req.DocumentCode))
            {
                return BadRequest(new { success = false, message = "Kode dokumen tidak valid." });
            }

            bool unlocked = await _lockService.ForceUnlockSectionAsync(req.DocumentCode.Trim(), CurrentDivision);
            return new JsonResult(new { success = unlocked });
        }

        private bool IsUserAdmin()
        {
            string? role = User.FindFirst(ClaimTypes.Role)?.Value;
            return User.IsInRole("ADMIN") || string.Equals(role, "ADMIN", StringComparison.OrdinalIgnoreCase);
        }

        private bool HasPoleAccess()
        {
            if (IsUserAdmin()) return true;
            string? raw = User.FindFirst("AllowedDivisions")?.Value;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            return raw.Split(',', StringSplitOptions.RemoveEmptyEntries)
                      .Any(d => string.Equals(d.Trim(), CurrentDivision, StringComparison.OrdinalIgnoreCase));
        }

        private static string ParseCommentText(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("comment", out var cProp))
                {
                    return cProp.GetString() ?? string.Empty;
                }
            }
            catch { }
            return string.Empty;
        }

        private static string ToDataUri(byte[] bytes)
        {
            bool isPng = bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;
            string mime = isPng ? "image/png" : "image/jpeg";
            return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
        }

        private static int GetFlaCount(string? noFla)
        {
            if (string.IsNullOrWhiteSpace(noFla)) return 0;
            return noFla.Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries)
                        .Count(s => !string.IsNullOrWhiteSpace(s));
        }

        private static bool HasUpLineData(string? upDataJson)
        {
            if (string.IsNullOrWhiteSpace(upDataJson)) return false;
            try
            {
                using var doc = JsonDocument.Parse(upDataJson);
                var root = doc.RootElement;
                if (root.TryGetProperty("savedUpFormData", out var sf) &&
                    sf.TryGetProperty("lines", out var lines) &&
                    lines.ValueKind == JsonValueKind.Array &&
                    lines.GetArrayLength() > 0)
                {
                    return true;
                }
                if (root.TryGetProperty("Line", out var lineProp) && !string.IsNullOrWhiteSpace(lineProp.GetString()))
                {
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static bool IsUpLipEyeTemplate(string? upDataJson)
        {
            if (string.IsNullOrWhiteSpace(upDataJson)) return false;
            try
            {
                using var doc = JsonDocument.Parse(upDataJson);
                var root = doc.RootElement;
                string? tmpl = null;
                if (root.TryGetProperty("savedQcResult", out var qr) && qr.TryGetProperty("type", out var t1))
                    tmpl = t1.GetString();
                else if (root.TryGetProperty("savedQcFillingData", out var qf) && qf.TryGetProperty("templateIm", out var t2))
                    tmpl = t2.GetString();
                else if (root.TryGetProperty("TemplateIm", out var t3))
                    tmpl = t3.GetString();

                return string.Equals(tmpl, "LipEye", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(tmpl, "LIP EYE MAKE UP REMOVER", StringComparison.OrdinalIgnoreCase);
            }
            catch { }
            return false;
        }

        private static bool ValidateSectionImages(PoleSectionInput? sec, out byte[]? mainImageBytes, out string error)
        {
            mainImageBytes = null;
            error = string.Empty;
            if (sec == null) return true;

            if (!string.IsNullOrWhiteSpace(sec.ImageDataUrl))
            {
                if (!TryDecodeDataUri(sec.ImageDataUrl, out mainImageBytes, out error))
                {
                    return false;
                }
            }

            if (sec.SceneState?.Images != null)
            {
                foreach (var img in sec.SceneState.Images)
                {
                    if (!string.IsNullOrWhiteSpace(img?.Src) &&
                        !TryDecodeDataUri(img.Src, out _, out error))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool TryDecodeDataUri(string dataUri, out byte[]? bytes, out string error)
        {
            bytes = null;
            error = string.Empty;
            var match = DataUriRegex.Match(dataUri.Trim());
            if (!match.Success)
            {
                error = "Format gambar tidak valid atau tidak diizinkan.";
                return false;
            }
            try
            {
                byte[] raw = Convert.FromBase64String(match.Groups[2].Value);
                if (raw.Length > MaxDecodedImageBytes)
                {
                    error = "Ukuran gambar melebihi batas maksimum 8 MB.";
                    return false;
                }
                bytes = raw;
                return true;
            }
            catch
            {
                error = "Encoding base64 gambar tidak valid.";
                return false;
            }
        }

        private static bool HasSectionImage(Dictionary<string, PoleSectionInput> map, string key)
        {
            return map.TryGetValue(key, out var val) && val != null && !string.IsNullOrWhiteSpace(val.ImageDataUrl);
        }

        private static string? GetImageUrlOrNull(Dictionary<string, PoleSectionInput> map, string key)
        {
            return map.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val?.ImageDataUrl)
                ? val.ImageDataUrl
                : null;
        }

        private static Dictionary<string, object?> BuildNormalizedPoleData(Dictionary<string, PoleSectionInput> sections)
        {
            var dict = new Dictionary<string, object?>();
            foreach (var kvp in sections)
            {
                if (kvp.Value == null) continue;
                dict[kvp.Key] = new
                {
                    imageDataUrl = kvp.Value.ImageDataUrl ?? string.Empty,
                    note = kvp.Value.Note ?? string.Empty,
                    outerBox = kvp.Value.OuterBox ?? string.Empty,
                    layers = kvp.Value.Layers ?? string.Empty,
                    fg = kvp.Value.Fg ?? string.Empty,
                    sceneState = kvp.Value.SceneState
                };
            }
            return dict;
        }

        private static List<A7NormalizedItem> NormalizeA7List(List<A7InputItem>? rawList)
        {
            var result = new List<A7NormalizedItem>();
            if (rawList == null) return result;
            var allowedTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "JACOMEX", "VACCUM", "TORSI" };

            foreach (var raw in rawList)
            {
                if (raw == null || string.IsNullOrWhiteSpace(raw.Type)) continue;
                string normType = raw.Type.Trim().ToUpperInvariant();
                if (!allowedTypes.Contains(normType)) continue;

                result.Add(new A7NormalizedItem
                {
                    Type = normType,
                    Pressure = (raw.Pressure ?? string.Empty).Trim(),
                    Duration = (raw.Duration ?? string.Empty).Trim(),
                    MinCondition = (raw.MinCondition ?? raw.MinCond ?? string.Empty).Trim(),
                    MaxCondition = (raw.MaxCondition ?? raw.MaxCond ?? string.Empty).Trim(),
                    MinDuration = (raw.MinDuration ?? raw.MinDur ?? string.Empty).Trim(),
                    MaxDuration = (raw.MaxDuration ?? raw.MaxDur ?? string.Empty).Trim(),
                    MinTorsi = (raw.MinTorsi ?? raw.MinTorsiSnake ?? string.Empty).Trim(),
                    MaxTorsi = (raw.MaxTorsi ?? raw.MaxTorsiSnake ?? string.Empty).Trim(),
                    Description = (raw.Description ?? string.Empty).Trim()
                });
            }
            return result;
        }
    }

    public class PoleDocumentItem
    {
        public int Id { get; set; }
        public string ImCode { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string KodeSf { get; set; } = "-";
        public string NoFla { get; set; } = "-";
        public string TglIssue { get; set; } = "-";
        public string AlasanRevisi { get; set; } = "-";
        public string JenisLine { get; set; } = "TUBE LINE";
        public string Status { get; set; } = "Draft";
        public bool IsFilled { get; set; }
        public string Comment { get; set; } = string.Empty;
    }

    public class SavePoleRequest
    {
        public int ImId { get; set; }
        public Dictionary<string, PoleSectionInput>? PoleData { get; set; }
        public List<A7InputItem>? A7List { get; set; }
    }

    public class PoleSectionInput
    {
        public string? ImageDataUrl { get; set; }
        public string? Note { get; set; }
        public string? OuterBox { get; set; }
        public string? Layers { get; set; }
        public string? Fg { get; set; }
        public PoleSceneState? SceneState { get; set; }
    }

    public class PoleSceneState
    {
        public List<PoleCanvasImage>? Images { get; set; }
        public string? ImageSrc { get; set; }
        public double? Rotation { get; set; }
        public List<JsonNode>? Annotations { get; set; }
        public string? OuterBox { get; set; }
        public string? Layers { get; set; }
        public string? Fg { get; set; }
    }

    public class PoleCanvasImage
    {
        public string? Id { get; set; }
        public string? Src { get; set; }
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double Rotation { get; set; }
        public double CropLeft { get; set; }
        public double CropTop { get; set; }
        public double CropRight { get; set; }
        public double CropBottom { get; set; }
    }

    public class A7InputItem
    {
        public string? Type { get; set; }
        public string? Pressure { get; set; }
        public string? Duration { get; set; }
        public string? MinCondition { get; set; }
        [JsonPropertyName("min_cond")]
        public string? MinCond { get; set; }
        public string? MaxCondition { get; set; }
        [JsonPropertyName("max_cond")]
        public string? MaxCond { get; set; }
        public string? MinDuration { get; set; }
        [JsonPropertyName("min_dur")]
        public string? MinDur { get; set; }
        public string? MaxDuration { get; set; }
        [JsonPropertyName("max_dur")]
        public string? MaxDur { get; set; }
        public string? MinTorsi { get; set; }
        [JsonPropertyName("min_torsi")]
        public string? MinTorsiSnake { get; set; }
        public string? MaxTorsi { get; set; }
        [JsonPropertyName("max_torsi")]
        public string? MaxTorsiSnake { get; set; }
        public string? Description { get; set; }
    }

    public class A7NormalizedItem
    {
        public string Type { get; set; } = string.Empty;
        public string Pressure { get; set; } = string.Empty;
        public string Duration { get; set; } = string.Empty;
        public string MinCondition { get; set; } = string.Empty;
        public string MaxCondition { get; set; } = string.Empty;
        public string MinDuration { get; set; } = string.Empty;
        public string MaxDuration { get; set; } = string.Empty;
        public string MinTorsi { get; set; } = string.Empty;
        public string MaxTorsi { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
    }

    public class SavePoleCommentRequest
    {
        public int ImId { get; set; }
        public string? Comment { get; set; }
    }

    public class PoleLockRequest
    {
        public string DocumentCode { get; set; } = string.Empty;
    }
}
