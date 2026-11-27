using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PPI.IM.Application.Services;
using PPI.IM.Domain.Entities;
using PPI.IM.Infrastructure.Repositories;
using PPI.IM.WebApi.Services;
using System.Security.Claims;
using System.Text.Json;

namespace PPI.IM.WebApi.Pages.Divisions
{
    [Authorize]
    [ValidateAntiForgeryToken]
    public class UPModel : PageModel
    {
        private readonly ImRepository _imRepo;
        private readonly IUpLockService _lockService;

        public UPModel(ImRepository imRepo, IUpLockService lockService)
        {
            _imRepo = imRepo;
            _lockService = lockService;
        }

        public class DocumentItemViewModel
        {
            public int Id { get; set; }
            public string ImCode { get; set; } = string.Empty;
            public string Description { get; set; } = string.Empty;
            public string? KodeSf { get; set; }
            public string? NoFla { get; set; }
            public string? TglIssue { get; set; }
            public string? AlasanRevisi { get; set; }
            public string Status { get; set; } = "Launched";
            public string Line { get; set; } = "-";
            public string LineType { get; set; } = "TUBE LINE";
            public string? Nozzles { get; set; }
            public string? Kategori { get; set; }
            public bool IsFilled { get; set; }
            public string? Comment { get; set; }
            public string? DataJson { get; set; }
        }

        public List<DocumentItemViewModel> AllDocs { get; set; } = new();
        public List<DocumentItemViewModel> PendingDocs { get; set; } = new();
        public List<DocumentItemViewModel> CompletedDocs { get; set; } = new();

        public int PendingCount => PendingDocs.Count;
        public int CompletedCount => CompletedDocs.Count;
        public int AllCount => AllDocs.Count;

        public bool IsAdmin { get; set; }
        public string CurrentUsername { get; set; } = "USER";

        public async Task<IActionResult> OnGetAsync()
        {
            // Security RBAC Check
            var role = User.FindFirst(ClaimTypes.Role)?.Value ?? "USER";
            var allowedDivisions = User.FindFirst("AllowedDivisions")?.Value?.Split(',') ?? Array.Empty<string>();
            IsAdmin = role.Equals("ADMIN", StringComparison.OrdinalIgnoreCase);

            bool hasUpAccess = IsAdmin || allowedDivisions.Any(d => d.Trim().Equals("UP", StringComparison.OrdinalIgnoreCase));
            if (!hasUpAccess)
            {
                return Redirect("/im-digital/dashboard");
            }

            CurrentUsername = User.Identity?.Name ?? "USER";
            ViewData["ActiveMenu"] = "UP";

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

            foreach (var doc in rawDocs)
            {
                var docDivs = allDivisionData.Where(x => x.ImId == doc.Id).ToList();
                bool hasHeadLab = docDivs.Any(x =>
                    x.Division.Equals("HEAD LAB", StringComparison.OrdinalIgnoreCase) &&
                    ImRepository.CheckIsSigned(doc.Id, "HEAD LAB", x.DataJson));
                if (hasHeadLab)
                {
                    // Completed documents signed by HEAD LAB belong in DATA IM, matching sidebar pending counts.
                    continue;
                }

                var divData = docDivs.FirstOrDefault(x => x.Division.Equals("UP", StringComparison.OrdinalIgnoreCase));
                bool isFilled = divData != null && ImRepository.CheckIsUpFilled(doc.Id, divData.DataJson);

                string line = "-";
                string lineType = !string.IsNullOrWhiteSpace(doc.JenisLine) ? doc.JenisLine : "TUBE LINE";
                string? nozzles = null;
                string? kategori = null;

                if (divData != null && !string.IsNullOrWhiteSpace(divData.DataJson))
                {
                    try
                    {
                        using var docJson = JsonDocument.Parse(divData.DataJson);
                        var root = docJson.RootElement;
                        if (root.TryGetProperty("savedUpFormData", out var uf))
                        {
                            if (uf.TryGetProperty("lineType", out var lt) && !string.IsNullOrWhiteSpace(lt.GetString()))
                                lineType = lt.GetString()!;
                            if (uf.TryGetProperty("lines", out var lArr) && lArr.ValueKind == JsonValueKind.Array)
                            {
                                var list = new List<string>();
                                foreach (var item in lArr.EnumerateArray()) list.Add(item.GetString() ?? "");
                                if (list.Count > 0) line = string.Join(", ", list);
                            }
                            if (uf.TryGetProperty("nozzles", out var nz)) nozzles = nz.GetString();
                            if (uf.TryGetProperty("kategori", out var kat)) kategori = kat.GetString();
                        }
                        else if (root.TryGetProperty("Line", out var lProp) && !string.IsNullOrWhiteSpace(lProp.GetString()))
                        {
                            line = lProp.GetString()!;
                            if (root.TryGetProperty("JenisLine", out var jl) && !string.IsNullOrWhiteSpace(jl.GetString()))
                                lineType = jl.GetString()!;
                            if (root.TryGetProperty("JumlahNozzel", out var jn)) nozzles = jn.GetString();
                            if (root.TryGetProperty("Kategori", out var kt)) kategori = kt.GetString();
                        }
                    }
                    catch { }
                }

                // Retrieve comment for UP from Signatures or UP division data
                string divComment = "";
                var sigDivDoc = allDivisionData.FirstOrDefault(x => x.ImId == doc.Id && x.Division.Equals("Signatures", StringComparison.OrdinalIgnoreCase));
                if (sigDivDoc != null && !string.IsNullOrWhiteSpace(sigDivDoc.DataJson))
                {
                    try
                    {
                        using var sDoc = JsonDocument.Parse(sigDivDoc.DataJson);
                        if (sDoc.RootElement.TryGetProperty("comments", out var cElem) && cElem.ValueKind == JsonValueKind.Object)
                        {
                            if (cElem.TryGetProperty("up", out var cv))
                                divComment = cv.GetString() ?? "";
                        }
                    }
                    catch { }
                }
                if (string.IsNullOrWhiteSpace(divComment) && divData != null && !string.IsNullOrWhiteSpace(divData.DataJson))
                {
                    try
                    {
                        using var d = JsonDocument.Parse(divData.DataJson);
                        if (d.RootElement.TryGetProperty("comment", out var cp))
                            divComment = cp.GetString() ?? "";
                        else if (d.RootElement.TryGetProperty("Comment", out var cCap))
                            divComment = cCap.GetString() ?? "";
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
                    AlasanRevisi = doc.AlasanRevisi,
                    Status = doc.Status,
                    Line = line,
                    LineType = lineType,
                    Nozzles = nozzles,
                    Kategori = kategori,
                    IsFilled = isFilled,
                    Comment = divComment,
                    DataJson = divData?.DataJson
                };

                AllDocs.Add(vm);
                if (isFilled)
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
            if (!DivisionSheetSupport.HasDivisionAccess(User, "UP"))
            {
                return StatusCode(403, new { success = false, message = "Akses divisi UP ditolak." });
            }

            if (id <= 0)
            {
                return BadRequest(new { success = false, message = "ID dokumen tidak valid." });
            }

            var doc = await _imRepo.GetByIdAsync(id);
            if (doc == null)
            {
                return new JsonResult(new { success = false, message = "Dokumen tidak ditemukan." });
            }

            var allDivData = (await _imRepo.GetDivisionDataForImAsync(id)).ToList();
            var upData = allDivData.FirstOrDefault(x => x.Division.Equals("UP", StringComparison.OrdinalIgnoreCase));
            var matchedSpec = await _imRepo.GetSpecCodeByFgAsync(doc.ImCode ?? string.Empty);

            var divDtos = allDivData.Select(d => new
            {
                division = d.Division,
                dataJson = d.DataJson,
                imageData = d.ImageData != null && d.ImageData.Length > 0 ? DivisionSheetSupport.ToDataUri(d.ImageData) : null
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
                    status = doc.Status ?? "Draft",
                    jenisLine = doc.JenisLine ?? "TUBE LINE"
                },
                upData = upData?.DataJson,
                divisions = divDtos,
                allDivisions = divDtos,
                matchedSpec = matchedSpec == null ? null : new
                {
                    specCode = matchedSpec.SpecCode,
                    specName = matchedSpec.SpecName,
                    a6DataJson = matchedSpec.A6DataJson,
                    a7DataJson = matchedSpec.A7DataJson
                }
            });
        }

        public class SaveUpDataRequest
        {
            public int ImId { get; set; }
            public string DataJson { get; set; } = string.Empty;
            public string? LineType { get; set; }
            public string? Line { get; set; }
            public string? Nozzles { get; set; }
            public string? Kategori { get; set; }
        }

        public async Task<IActionResult> OnPostSaveUpDataAsync([FromBody] SaveUpDataRequest request)
        {
            if (request == null || request.ImId <= 0 || string.IsNullOrWhiteSpace(request.DataJson))
            {
                return new JsonResult(new { success = false, message = "Data yang dikirim tidak valid." });
            }

            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            int? userId = int.TryParse(userIdClaim, out var uid) ? uid : null;

            bool saved = await _imRepo.SaveDivisionDataAsync(request.ImId, "UP", request.DataJson, null, userId);
            if (!saved)
            {
                return new JsonResult(new { success = false, message = "Gagal menyimpan data UP ke basis data." });
            }

            bool isFilled = ImRepository.CheckIsUpFilled(request.ImId, request.DataJson);
            var updatedCounts = await _imRepo.GetDivisionPendingCountsAsync();

            return new JsonResult(new
            {
                success = true,
                message = "Data UP berhasil disimpan!",
                isFilled = isFilled,
                pendingCounts = updatedCounts
            });
        }

        public class SaveCommentRequestModel
        {
            public int Id { get; set; }
            public string Comment { get; set; } = string.Empty;
        }

        public async Task<IActionResult> OnPostSaveCommentAsync([FromBody] SaveCommentRequestModel request)
        {
            if (request == null || request.Id <= 0)
            {
                return new JsonResult(new { success = false, message = "Data tidak valid." });
            }

            try
            {
                var sigDiv = await _imRepo.GetDivisionDataAsync(request.Id, "Signatures");
                var comments = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var rootObj = new Dictionary<string, object>();

                if (sigDiv != null && !string.IsNullOrWhiteSpace(sigDiv.DataJson))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(sigDiv.DataJson);
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            if (prop.Name.Equals("comments", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Object)
                            {
                                foreach (var cProp in prop.Value.EnumerateObject())
                                {
                                    comments[cProp.Name] = cProp.Value.GetString() ?? "";
                                }
                            }
                            else
                            {
                                rootObj[prop.Name] = JsonSerializer.Deserialize<object>(prop.Value.GetRawText())!;
                            }
                        }
                    }
                    catch { }
                }

                comments["up"] = request.Comment ?? "";
                rootObj["comments"] = comments;

                string updatedJson = JsonSerializer.Serialize(rootObj);
                await _imRepo.SaveDivisionDataAsync(request.Id, "Signatures", updatedJson, sigDiv?.ImageData, null);

                return new JsonResult(new { success = true, message = "Komentar berhasil disimpan!" });
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, message = "Terjadi kesalahan: " + ex.Message });
            }
        }

        public class LockRequestModel
        {
            public string DocumentCode { get; set; } = string.Empty;
        }

        public async Task<IActionResult> OnPostAcquireLockAsync([FromBody] LockRequestModel req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.DocumentCode))
            {
                return new JsonResult(new { canEdit = false, message = "Kode dokumen tidak valid." });
            }

            var username = User.Identity?.Name ?? "USER";
            var result = await _lockService.LockSectionAsync(req.DocumentCode, "UP", username);
            return new JsonResult(new { canEdit = result.CanEdit, message = result.Message });
        }

        public async Task<IActionResult> OnPostReleaseLockAsync([FromBody] LockRequestModel req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.DocumentCode))
            {
                return new JsonResult(new { success = false });
            }

            var username = User.Identity?.Name ?? "USER";
            var success = await _lockService.UnlockSectionAsync(req.DocumentCode, "UP", username);
            return new JsonResult(new { success });
        }

        public async Task<IActionResult> OnPostForceUnlockAsync([FromBody] LockRequestModel req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.DocumentCode))
            {
                return new JsonResult(new { success = false });
            }

            var success = await _lockService.ForceUnlockSectionAsync(req.DocumentCode, "UP");
            return new JsonResult(new { success });
        }
    }
}

