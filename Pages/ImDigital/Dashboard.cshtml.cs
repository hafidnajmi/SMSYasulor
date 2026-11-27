using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PPI.IM.Domain.Entities;
using PPI.IM.Infrastructure.Repositories;
using System.Text.Json;
using PPI.IM.WebApi.Services;

namespace PPI.IM.WebApi.Pages
{
    [Authorize]
    [ValidateAntiForgeryToken]
    public class DashboardModel : PageModel
    {
        private readonly ImRepository _imRepo;
        private readonly IWebHostEnvironment _webHostEnv;

        public DashboardModel(ImRepository imRepo, IWebHostEnvironment webHostEnv)
        {
            _imRepo = imRepo;
            _webHostEnv = webHostEnv;
        }

        public List<ImDocument> LaunchedDocs { get; set; } = new();
        public List<ImDocument> DraftDocs { get; set; } = new();

        public int LaunchedCount => LaunchedDocs.Count;
        public int DraftCount => DraftDocs.Count;

        [BindProperty]
        public InputDocModel InputDoc { get; set; } = new();

        public class InputDocModel
        {
            public int Id { get; set; }
            public string Description { get; set; } = string.Empty;
            public string ImCode { get; set; } = string.Empty;
            public string? KodeSf { get; set; }
            public string? NoFla { get; set; }
            public List<string>? FlaList { get; set; }
            public string? TglIssue { get; set; }
            public string? AlasanRevisi { get; set; }
            public string Status { get; set; } = "Draft";
        }

        public async Task<IActionResult> OnGetAsync()
        {
            ViewData["ActiveMenu"] = "LAUNCH CO";

            // Load pending counts for sidebar badges
            var pendingCounts = await _imRepo.GetDivisionPendingCountsAsync();
            ViewData["PendingCounts"] = pendingCounts;

            // Load all active documents
            var allDocs = (await _imRepo.GetAllActiveDocumentsAsync()).ToList();

            LaunchedDocs = allDocs
                .Where(d => string.Equals(d.Status, "Launched", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => d.CreatedAt)
                .ToList();

            DraftDocs = allDocs
                .Where(d => !string.Equals(d.Status, "Launched", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => d.CreatedAt)
                .ToList();

            return Page();
        }

        public async Task<IActionResult> OnGetDocumentPreviewAsync(int id)
        {
            if (id <= 0)
            {
                return BadRequest(new { success = false, message = "ID dokumen tidak valid." });
            }

            try
            {
                var doc = await _imRepo.GetByIdAsync(id);
                if (doc == null)
                {
                    return new JsonResult(new { success = false, message = "Dokumen tidak ditemukan." });
                }

                var divisionList = await _imRepo.GetDivisionDataForImAsync(id);
                var matchedSpec = await _imRepo.GetSpecCodeByFgAsync(doc.ImCode ?? string.Empty);

                var payload = DivisionSheetSupport.BuildDocumentDetailsPayload(doc, divisionList, matchedSpec);

                return new JsonResult(payload, DivisionSheetSupport.CamelCaseJsonOptions);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Dashboard Error] Failed to get document preview for id {id}: {ex.Message}");
                return StatusCode(500, new { success = false, message = "Gagal memuat preview dokumen: " + ex.Message });
            }
        }

        public async Task<IActionResult> OnPostCreateAsync()
        {
            bool isAjax = Request.Headers["X-Requested-With"] == "XMLHttpRequest"
                          || Request.Headers["Accept"].ToString().Contains("application/json")
                          || Request.Headers.ContainsKey("X-Fetch-Request");

            if (string.IsNullOrWhiteSpace(InputDoc.Description) || string.IsNullOrWhiteSpace(InputDoc.ImCode))
            {
                string msg = "Nama Produk dan Kode FG wajib diisi.";
                if (isAjax) return new JsonResult(new { success = false, message = msg });
                TempData["Error"] = msg;
                return RedirectToPage();
            }

            var trimmedCode = InputDoc.ImCode.Trim().ToUpper();

            // Duplicate check against active IM documents
            var duplicate = await _imRepo.GetByImCodeAsync(trimmedCode);
            if (duplicate != null)
            {
                string msg = $"Kode FG '{trimmedCode}' sudah terdaftar dalam sistem!";
                if (isAjax) return new JsonResult(new { success = false, message = msg });
                TempData["Error"] = msg;
                return RedirectToPage();
            }

            // Combine multi-FLA if provided
            string? finalFla = InputDoc.NoFla;
            if (InputDoc.FlaList != null && InputDoc.FlaList.Any())
            {
                var cleaned = InputDoc.FlaList
                    .Where(f => !string.IsNullOrWhiteSpace(f))
                    .Select(f => f.Trim().ToUpper())
                    .ToList();
                if (cleaned.Any())
                {
                    finalFla = string.Join(", ", cleaned);
                }
            }

            if (string.IsNullOrWhiteSpace(finalFla))
            {
                string msg = "Nomor FLA wajib diisi!";
                if (isAjax) return new JsonResult(new { success = false, message = msg });
                TempData["Error"] = msg;
                return RedirectToPage();
            }

            var doc = new ImDocument
            {
                Description = InputDoc.Description.Trim().ToUpper(),
                ImCode = trimmedCode,
                KodeSf = InputDoc.KodeSf?.Trim().ToUpper(),
                NoFla = finalFla,
                TglIssue = !string.IsNullOrWhiteSpace(InputDoc.TglIssue) ? InputDoc.TglIssue.Trim() : DateTime.Now.ToString("dd-MM-yyyy"),
                AlasanRevisi = !string.IsNullOrWhiteSpace(InputDoc.AlasanRevisi) ? InputDoc.AlasanRevisi.Trim() : "-",
                Status = "Draft",
                CreatedBy = User.Identity?.Name ?? "admin",
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            };

            try
            {
                await _imRepo.CreateDocumentAsync(doc);
                TempData["Success"] = $"Dokumen {doc.ImCode} berhasil dibuat dalam status Draft.";
                if (isAjax) return new JsonResult(new { success = true });
                return RedirectToPage();
            }
            catch (Exception ex)
            {
                string msg = (ex.Message.Contains("UNIQUE") || ex.Message.Contains("duplicate"))
                    ? $"Kode FG '{trimmedCode}' sudah terdaftar dalam sistem!"
                    : $"Gagal menyimpan dokumen: {ex.Message}";

                if (isAjax) return new JsonResult(new { success = false, message = msg });
                TempData["Error"] = msg;
                return RedirectToPage();
            }
        }

        public async Task<IActionResult> OnPostEditAsync()
        {
            bool isAjax = Request.Headers["X-Requested-With"] == "XMLHttpRequest"
                          || Request.Headers["Accept"].ToString().Contains("application/json")
                          || Request.Headers.ContainsKey("X-Fetch-Request");

            if (InputDoc.Id <= 0)
            {
                string msg = "Dokumen tidak ditemukan.";
                if (isAjax) return new JsonResult(new { success = false, message = msg });
                TempData["Error"] = msg;
                return RedirectToPage();
            }

            var existing = await _imRepo.GetByIdAsync(InputDoc.Id);
            if (existing == null)
            {
                string msg = "Dokumen tidak ditemukan.";
                if (isAjax) return new JsonResult(new { success = false, message = msg });
                TempData["Error"] = msg;
                return RedirectToPage();
            }

            if (string.IsNullOrWhiteSpace(InputDoc.Description) || string.IsNullOrWhiteSpace(InputDoc.ImCode))
            {
                string msg = "Nama Produk dan Kode FG wajib diisi.";
                if (isAjax) return new JsonResult(new { success = false, message = msg });
                TempData["Error"] = msg;
                return RedirectToPage();
            }

            var trimmedCode = InputDoc.ImCode.Trim().ToUpper();
            var duplicate = await _imRepo.GetByImCodeAsync(trimmedCode);
            if (duplicate != null && duplicate.Id != existing.Id)
            {
                string msg = $"Kode FG '{trimmedCode}' sudah terdaftar dalam sistem!";
                if (isAjax) return new JsonResult(new { success = false, message = msg });
                TempData["Error"] = msg;
                return RedirectToPage();
            }

            // Combine multi-FLA if provided
            string? finalFla = InputDoc.NoFla;
            if (InputDoc.FlaList != null && InputDoc.FlaList.Any())
            {
                var cleaned = InputDoc.FlaList
                    .Where(f => !string.IsNullOrWhiteSpace(f))
                    .Select(f => f.Trim().ToUpper())
                    .ToList();
                if (cleaned.Any())
                {
                    finalFla = string.Join(", ", cleaned);
                }
            }

            if (string.IsNullOrWhiteSpace(finalFla))
            {
                string msg = "Nomor FLA wajib diisi!";
                if (isAjax) return new JsonResult(new { success = false, message = msg });
                TempData["Error"] = msg;
                return RedirectToPage();
            }

            existing.Description = InputDoc.Description.Trim().ToUpper();
            existing.ImCode = trimmedCode;
            existing.KodeSf = InputDoc.KodeSf?.Trim().ToUpper();
            existing.NoFla = finalFla;
            existing.TglIssue = !string.IsNullOrWhiteSpace(InputDoc.TglIssue) ? InputDoc.TglIssue.Trim() : existing.TglIssue;
            existing.AlasanRevisi = InputDoc.AlasanRevisi?.Trim();
            existing.UpdatedAt = DateTime.Now;

            try
            {
                await _imRepo.UpdateDocumentHeaderAsync(existing);
                TempData["Success"] = $"Dokumen {existing.ImCode} berhasil diperbarui.";
                if (isAjax) return new JsonResult(new { success = true });
                return RedirectToPage();
            }
            catch (Exception ex)
            {
                string msg = (ex.Message.Contains("UNIQUE") || ex.Message.Contains("duplicate"))
                    ? $"Kode FG '{trimmedCode}' sudah terdaftar dalam sistem!"
                    : $"Gagal memperbarui dokumen: {ex.Message}";

                if (isAjax) return new JsonResult(new { success = false, message = msg });
                TempData["Error"] = msg;
                return RedirectToPage();
            }
        }

        public async Task<IActionResult> OnPostLaunchAsync(int id)
        {
            var existing = await _imRepo.GetByIdAsync(id);
            if (existing != null)
            {
                await _imRepo.UpdateStatusAsync(id, "Launched");
                TempData["Success"] = $"Dokumen {existing.ImCode} berhasil dipublikasikan (Launched).";
            }
            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            await _imRepo.SoftDeleteDocumentAsync(id);
            TempData["Success"] = "Dokumen berhasil dihapus.";
            return RedirectToPage();
        }

        public IActionResult OnGetDownloadTemplate()
        {
            var candidates = new[]
            {
                Path.Combine(_webHostEnv.WebRootPath ?? string.Empty, "templates", "Template_Import_IM_PPI.xlsx"),
                Path.Combine(AppContext.BaseDirectory, "wwwroot", "templates", "Template_Import_IM_PPI.xlsx"),
                Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "templates", "Template_Import_IM_PPI.xlsx"),
                Path.Combine(Directory.GetCurrentDirectory(), "IM_DIGITAL_FULL_PLUG_AND_PLAY", "dotnet", "PPI.IM.WebApi", "wwwroot", "templates", "Template_Import_IM_PPI.xlsx")
            };

            foreach (var path in candidates)
            {
                if (!string.IsNullOrEmpty(path) && System.IO.File.Exists(path))
                {
                    var bytes = System.IO.File.ReadAllBytes(path);
                    return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Template_Import_IM_PPI.xlsx");
                }
            }

            // ClosedXML generation fallback
            using var workbook = new ClosedXML.Excel.XLWorkbook();
            var ws = workbook.Worksheets.Add("Template IM");
            ws.SheetView.FreezeRows(3);

            // Row 1 Title
            ws.Range("A1:F1").Merge();
            var a1 = ws.Cell("A1");
            a1.Value = "TEMPLATE IMPORT MASSAL DRAFT IM | PPI IM Digital System";
            a1.Style.Font.FontName = "Segoe UI";
            a1.Style.Font.FontSize = 13;
            a1.Style.Font.Bold = true;
            a1.Style.Font.FontColor = ClosedXML.Excel.XLColor.White;
            a1.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#1F3864");
            a1.Style.Alignment.Horizontal = ClosedXML.Excel.XLAlignmentHorizontalValues.Center;
            a1.Style.Alignment.Vertical = ClosedXML.Excel.XLAlignmentVerticalValues.Center;
            ws.Row(1).Height = 32;

            // Row 2 Subtitle / Instruction
            ws.Range("A2:F2").Merge();
            var a2 = ws.Cell("A2");
            a2.Value = "⚠  Kolom wajib: NAMA PRODUK, KODE FG, NO. FLA, TANGGAL ISSUE, ALASAN REVISI  |  Format tanggal: dd-MM-yyyy  |  Hapus baris contoh sebelum upload";
            a2.Style.Font.FontName = "Segoe UI";
            a2.Style.Font.FontSize = 9;
            a2.Style.Font.Italic = true;
            a2.Style.Font.FontColor = ClosedXML.Excel.XLColor.FromHtml("#7F6000");
            a2.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#FFF2CC");
            a2.Style.Alignment.Horizontal = ClosedXML.Excel.XLAlignmentHorizontalValues.Left;
            a2.Style.Alignment.Vertical = ClosedXML.Excel.XLAlignmentVerticalValues.Center;
            ws.Row(2).Height = 20;

            // Row 3 Column headers
            var headers = new[] { "NAMA PRODUK", "KODE FG", "KODE SF", "NO. FLA", "TANGGAL ISSUE", "ALASAN REVISI" };
            for (int i = 0; i < headers.Length; i++)
            {
                var cell = ws.Cell(3, i + 1);
                cell.Value = headers[i];
                cell.Style.Font.FontName = "Segoe UI";
                cell.Style.Font.FontSize = 10;
                cell.Style.Font.Bold = true;
                cell.Style.Font.FontColor = ClosedXML.Excel.XLColor.White;
                cell.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#2E4C7E");
                cell.Style.Alignment.Horizontal = ClosedXML.Excel.XLAlignmentHorizontalValues.Center;
                cell.Style.Alignment.Vertical = ClosedXML.Excel.XLAlignmentVerticalValues.Center;
                cell.Style.Border.TopBorder = ClosedXML.Excel.XLBorderStyleValues.Medium;
                cell.Style.Border.TopBorderColor = ClosedXML.Excel.XLColor.FromHtml("#1F3864");
                cell.Style.Border.BottomBorder = ClosedXML.Excel.XLBorderStyleValues.Medium;
                cell.Style.Border.BottomBorderColor = ClosedXML.Excel.XLColor.FromHtml("#1F3864");
                cell.Style.Border.LeftBorder = ClosedXML.Excel.XLBorderStyleValues.Thin;
                cell.Style.Border.LeftBorderColor = ClosedXML.Excel.XLColor.FromHtml("#4472C4");
                cell.Style.Border.RightBorder = ClosedXML.Excel.XLBorderStyleValues.Thin;
                cell.Style.Border.RightBorderColor = ClosedXML.Excel.XLColor.FromHtml("#4472C4");
            }
            ws.Row(3).Height = 26;
            ws.Column(1).Width = 40;
            ws.Column(2).Width = 18;
            ws.Column(3).Width = 16;
            ws.Column(4).Width = 22;
            ws.Column(5).Width = 20;
            ws.Column(6).Width = 36;

            // Sample data rows
            var samples = new[]
            {
                new[] { "OAP DEX MAKEUP REMOVER 125ML ENG", "G0900002", "SF-MR-001", "FLA-2025-001", "01-01-2025", "New launch (revisi formulasi)" },
                new[] { "EXAMPLE PRODUCT 250ML", "G0900003", "", "FLA-2025-002", "15-03-2025", "Perubahan packaging" },
                new[] { "SAMPLE ITEM 50G", "G0900004", "SF-EX-002", "FLA-2025-003", "01-06-2025", "" }
            };

            var borderColor = ClosedXML.Excel.XLColor.FromHtml("#D9E1F2");
            var bgEven = ClosedXML.Excel.XLColor.FromHtml("#F2F7FF");
            var bgOdd = ClosedXML.Excel.XLColor.White;

            for (int r = 0; r < samples.Length; r++)
            {
                var rowNum = 4 + r;
                var bg = (r % 2 == 0) ? bgEven : bgOdd;
                ws.Row(rowNum).Height = 20;
                for (int c = 0; c < 6; c++)
                {
                    var cell = ws.Cell(rowNum, c + 1);
                    cell.Value = samples[r][c];
                    cell.Style.Font.FontName = "Segoe UI";
                    cell.Style.Font.FontSize = 10;
                    cell.Style.Font.Italic = (c == 0);
                    cell.Style.Font.FontColor = (c == 0) ? ClosedXML.Excel.XLColor.FromHtml("#6B7EB8") : ClosedXML.Excel.XLColor.FromHtml("#333333");
                    cell.Style.Fill.BackgroundColor = bg;
                    cell.Style.Alignment.Horizontal = (c <= 1) ? ClosedXML.Excel.XLAlignmentHorizontalValues.Left : ClosedXML.Excel.XLAlignmentHorizontalValues.Center;
                    cell.Style.Alignment.Vertical = ClosedXML.Excel.XLAlignmentVerticalValues.Center;
                    cell.Style.Border.OutsideBorder = ClosedXML.Excel.XLBorderStyleValues.Thin;
                    cell.Style.Border.OutsideBorderColor = borderColor;
                }
            }

            for (int r = 0; r < 15; r++)
            {
                var rowNum = 7 + r;
                var bg = (r % 2 == 0) ? bgEven : bgOdd;
                ws.Row(rowNum).Height = 20;
                for (int c = 1; c <= 6; c++)
                {
                    var cell = ws.Cell(rowNum, c);
                    cell.Style.Fill.BackgroundColor = bg;
                    cell.Style.Border.OutsideBorder = ClosedXML.Excel.XLBorderStyleValues.Thin;
                    cell.Style.Border.OutsideBorderColor = borderColor;
                }
            }

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Template_Import_IM_PPI.xlsx");
        }

        public async Task<IActionResult> OnPostImportBatchAsync([FromBody] List<InputDocModel> docs)
        {
            if (docs == null || !docs.Any())
            {
                return new JsonResult(new { success = false, message = "Tidak ada baris data dokumen untuk diimport." });
            }

            var validDocs = docs.Where(d => !string.IsNullOrWhiteSpace(d.ImCode) && !string.IsNullOrWhiteSpace(d.Description)).ToList();
            if (!validDocs.Any())
            {
                return new JsonResult(new { success = false, message = "Data import tidak memiliki NAMA PRODUK atau KODE FG yang valid." });
            }

            // Check for duplicate ImCode against DB
            var existingCodes = new List<string>();
            foreach (var item in validDocs)
            {
                var existing = await _imRepo.GetByImCodeAsync(item.ImCode.Trim().ToUpper());
                if (existing != null)
                {
                    existingCodes.Add(item.ImCode.Trim().ToUpper());
                }
            }

            if (existingCodes.Any())
            {
                var duplicatesStr = string.Join(", ", existingCodes.Distinct());
                return new JsonResult(new { 
                    success = false, 
                    message = $"Gagal import: Kode FG '{duplicatesStr}' sudah terdaftar dalam sistem!" 
                });
            }

            int count = 0;
            var username = User.Identity?.Name ?? "admin";

            foreach (var item in validDocs)
            {
                var doc = new ImDocument
                {
                    Description = item.Description.Trim().ToUpper(),
                    ImCode = item.ImCode.Trim().ToUpper(),
                    KodeSf = item.KodeSf?.Trim().ToUpper(),
                    NoFla = item.NoFla?.Trim().ToUpper(),
                    TglIssue = !string.IsNullOrWhiteSpace(item.TglIssue) ? item.TglIssue.Trim() : DateTime.Now.ToString("dd-MM-yyyy"),
                    AlasanRevisi = !string.IsNullOrWhiteSpace(item.AlasanRevisi) ? item.AlasanRevisi.Trim() : "-",
                    Status = "Draft",
                    CreatedBy = username,
                    CreatedAt = DateTime.Now,
                    UpdatedAt = DateTime.Now
                };

                await _imRepo.CreateDocumentAsync(doc);
                count++;
            }

            TempData["Success"] = $"Berhasil mengimport {count} dokumen baru ke Draft.";
            return new JsonResult(new { success = true, count = count });
        }
    }
}
