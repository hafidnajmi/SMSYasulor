using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using PPI.IM.Domain.Entities;
using PPI.IM.Infrastructure.Repositories;

namespace PPI.IM.WebApi.Services
{
    /// <summary>
    /// Shared security, serialization, image validation, and comment/detail helpers
    /// for IM Division Razor Pages (POLE, MSC ADM, etc.).
    /// </summary>
    public static class DivisionSheetSupport
    {
        public const int MaxDecodedImageBytes = 8 * 1024 * 1024;
        public const int MaxCommentLength = 1000;

        public static readonly JsonSerializerOptions CamelCaseJsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private static readonly Regex DataUriRegex = new(
            @"^data:image/(png|jpeg|jpg|webp|gif|bmp);base64,([A-Za-z0-9+/=\r\n]+)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool IsUserAdmin(ClaimsPrincipal user)
        {
            string? role = user.FindFirst(ClaimTypes.Role)?.Value;
            return user.IsInRole("ADMIN") || string.Equals(role, "ADMIN", StringComparison.OrdinalIgnoreCase);
        }

        public static bool HasDivisionAccess(ClaimsPrincipal user, string divisionName)
        {
            if (IsUserAdmin(user)) return true;
            string? raw = user.FindFirst("AllowedDivisions")?.Value;
            if (string.IsNullOrWhiteSpace(raw)) return false;

            return raw.Split(',', StringSplitOptions.RemoveEmptyEntries)
                      .Any(d => string.Equals(d.Trim(), divisionName, StringComparison.OrdinalIgnoreCase));
        }

        public static string ToDataUri(byte[] bytes)
        {
            bool isPng = bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;
            string mime = isPng ? "image/png" : "image/jpeg";
            return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
        }

        public static int GetFlaCount(string? noFla)
        {
            if (string.IsNullOrWhiteSpace(noFla)) return 0;
            return noFla.Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries)
                        .Count(s => !string.IsNullOrWhiteSpace(s));
        }

        public static bool HasUpLineData(string? upDataJson)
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

        /// <summary>
        /// Enforces the cross-division Multi-FLA rule: when a document has more than 1 No. FLA,
        /// UP must fill line data before any downstream division (POLE, MSC ADM, etc.) can fill/save.
        /// </summary>
        public static bool RequiresUpBeforeDivisionFill(string? noFla, string? upDataJson, out string? errorMessage)
        {
            if (GetFlaCount(noFla) > 1 && !HasUpLineData(upDataJson))
            {
                errorMessage = "Dokumen memiliki lebih dari 1 No. FLA. Divisi UP harus mengisi data terlebih dahulu.";
                return true;
            }
            errorMessage = null;
            return false;
        }

        public static bool HasPoleA7(string? poleDataJson, string? matchedSpecA7Json = null)
        {
            if (!string.IsNullOrWhiteSpace(poleDataJson))
            {
                try
                {
                    using var doc = JsonDocument.Parse(poleDataJson);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("a7List", out var a7) && a7.ValueKind == JsonValueKind.Array && a7.GetArrayLength() > 0)
                        return true;
                    if (root.TryGetProperty("JacomexList", out var jx) && jx.ValueKind == JsonValueKind.Array && jx.GetArrayLength() > 0)
                        return true;
                    if (root.TryGetProperty("a7Data", out var a7d) && !string.IsNullOrWhiteSpace(a7d.GetString()))
                        return true;
                    if (root.TryGetProperty("A7Data", out var a7dCap) && !string.IsNullOrWhiteSpace(a7dCap.GetString()))
                        return true;
                }
                catch { }
            }

            if (!string.IsNullOrWhiteSpace(matchedSpecA7Json))
            {
                try
                {
                    using var doc = JsonDocument.Parse(matchedSpecA7Json);
                    var root = doc.RootElement;
                    if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0) return true;
                    if (root.TryGetProperty("data", out var dArr) && dArr.ValueKind == JsonValueKind.Array && dArr.GetArrayLength() > 0) return true;
                }
                catch { }
            }

            return false;
        }

        public static bool IsUpLipEyeTemplate(string? upDataJson)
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

        public static bool TryDecodeDataUri(string dataUri, out byte[]? bytes, out string error)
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

        public static bool ValidateSectionImages(PoleSectionInput? sec, out byte[]? mainImageBytes, out string error)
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

        public static bool HasSectionImage(Dictionary<string, PoleSectionInput> map, string key)
        {
            return map.TryGetValue(key, out var val) && val != null && !string.IsNullOrWhiteSpace(val.ImageDataUrl);
        }

        public static string? GetImageUrlOrNull(Dictionary<string, PoleSectionInput> map, string key)
        {
            return map.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val?.ImageDataUrl)
                ? val.ImageDataUrl
                : null;
        }

        public static Dictionary<string, object?> BuildNormalizedPoleData(Dictionary<string, PoleSectionInput> sections)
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

        public static object BuildDocumentDetailsPayload(
            ImDocument doc,
            IEnumerable<ImDivisionData> divisions,
            SpecCodeMaster? matchedSpec)
        {
            var divDtos = divisions.Select(d => new
            {
                division = d.Division,
                dataJson = d.DataJson,
                imageData = d.ImageData != null && d.ImageData.Length > 0 ? ToDataUri(d.ImageData) : null
            }).ToList();

            return new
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
            };
        }

        /// <summary>
        /// Reads division comment consistently across Signatures.comments[sigKey],
        /// main division JSON (comment/Comment), and optional legacy comment division.
        /// </summary>
        public static string ExtractDivisionComment(
            IEnumerable<ImDivisionData> docDivisions,
            string sigKey,
            string mainDivisionName,
            string? legacyCommentDivision = null)
        {
            var sigDiv = docDivisions.FirstOrDefault(x => string.Equals(x.Division, "Signatures", StringComparison.OrdinalIgnoreCase));
            if (sigDiv != null && !string.IsNullOrWhiteSpace(sigDiv.DataJson))
            {
                try
                {
                    using var sDoc = JsonDocument.Parse(sigDiv.DataJson);
                    if (sDoc.RootElement.TryGetProperty("comments", out var cElem) && cElem.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in cElem.EnumerateObject())
                        {
                            if (string.Equals(prop.Name, sigKey, StringComparison.OrdinalIgnoreCase))
                            {
                                string val = prop.Value.GetString() ?? string.Empty;
                                if (!string.IsNullOrWhiteSpace(val)) return val;
                            }
                        }
                    }
                }
                catch { }
            }

            foreach (var divName in new[] { mainDivisionName, legacyCommentDivision })
            {
                if (string.IsNullOrWhiteSpace(divName)) continue;
                var d = docDivisions.FirstOrDefault(x => string.Equals(x.Division, divName, StringComparison.OrdinalIgnoreCase));
                if (d == null || string.IsNullOrWhiteSpace(d.DataJson)) continue;
                try
                {
                    using var jDoc = JsonDocument.Parse(d.DataJson);
                    if (jDoc.RootElement.TryGetProperty("comment", out var cp))
                    {
                        string v = cp.GetString() ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(v)) return v;
                    }
                    if (jDoc.RootElement.TryGetProperty("Comment", out var cpCap))
                    {
                        string v = cpCap.GetString() ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(v)) return v;
                    }
                }
                catch { }
            }

            return string.Empty;
        }

        /// <summary>
        /// Saves comment inside Signatures JSON under comments[sigKey], preserving existing signatures and comments.
        /// </summary>
        public static async Task SaveSignatureCommentAsync(ImRepository repo, int imId, string sigKey, string rawComment, int? userId)
        {
            string comment = (rawComment ?? string.Empty).Trim();
            if (comment.Length > MaxCommentLength) comment = comment[..MaxCommentLength];

            var sigDiv = await repo.GetDivisionDataAsync(imId, "Signatures");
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
                                comments[cProp.Name] = cProp.Value.GetString() ?? string.Empty;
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

            comments[sigKey] = comment;
            rootObj["comments"] = comments;

            string updatedJson = JsonSerializer.Serialize(rootObj);
            await repo.SaveDivisionDataAsync(imId, "Signatures", updatedJson, sigDiv?.ImageData, userId);
        }
    }

    public class DivisionDocumentItem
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

    public class DivisionCommentRequest
    {
        public int ImId { get; set; }
        public string? Comment { get; set; }
    }

    public class DivisionLockRequest
    {
        public string DocumentCode { get; set; } = string.Empty;
    }
}

