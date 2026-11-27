using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UPMS.Web.Models.Entities;
using UPMS.Web.Services;

using UPMS.Web.Data;
using UPMS.Web.Helpers;

namespace UPMS.Web.Controllers
{
    [Authorize]
    public class MasterDataController : Controller
    {
        private readonly ISparepartService _sparepartService;
        private readonly IExcelExportService _excelService;
        private readonly UpmsDbContext _db;

        public MasterDataController(ISparepartService sparepartService, IExcelExportService excelService, UpmsDbContext db)
        {
            _sparepartService = sparepartService;
            _excelService = excelService;
            _db = db;
        }

        public async Task<IActionResult> Index(string? search, string? upArea, string? category, string? frequency, string? line, string? stockStatus, int page = 1)
        {
            if (!await RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanMasterData))
            {
                TempData["Error"] = "Akses Ditolak: Anda tidak memiliki wewenang untuk membuka Catalog Sparepart.";
                return RedirectToAction("Index", "Dashboard");
            }
            var pagedResult = await _sparepartService.GetPagedAsync(search, upArea, category, frequency, line, null, stockStatus, page, 50);

            ViewBag.Categories = await _sparepartService.GetCategoriesAsync();
            ViewBag.Lines = await _sparepartService.GetLinesAsync();
            ViewBag.UpAreas = await _sparepartService.GetUpAreasAsync();
            ViewBag.Kpis = await _sparepartService.GetKpiSummaryAsync();

            ViewBag.Search = search;
            ViewBag.UpArea = upArea;
            ViewBag.Category = category;
            ViewBag.Frequency = frequency;
            ViewBag.Line = line;
            ViewBag.StockStatus = stockStatus;
            // BUG-07 FIX: Perform role & permission query asynchronously here in controller
            // instead of doing a blocking synchronous DbContext query inside the Razor View.
            var curUser = User.Identity?.Name;
            var userEntity = !string.IsNullOrEmpty(curUser)
                ? await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Username.ToLower() == curUser.ToLower())
                : null;

            bool isUserAdmin = (userEntity?.Role?.ToLower() == "admin") || string.Equals(curUser, "admin", StringComparison.OrdinalIgnoreCase);
            bool isTechnician = (userEntity?.Role?.ToLower() == "technician") || string.Equals(curUser, "technician", StringComparison.OrdinalIgnoreCase);
            bool hideActionsAndAlerts = isTechnician || !isUserAdmin;

            ViewBag.IsUserAdmin = isUserAdmin;
            ViewBag.IsTechnician = isTechnician;
            ViewBag.HideActionsAndAlerts = hideActionsAndAlerts;

            return View(pagedResult);
        }

        [HttpGet]
        public async Task<IActionResult> Details(string id)
        {
            var item = await _sparepartService.GetByIdAsync(id);
            if (item == null) return NotFound();
            return PartialView("_DetailsModal", item);
        }

        [HttpGet]
        public async Task<IActionResult> DetailsJson(string id)
        {
            var item = await _sparepartService.GetByIdAsync(id);
            if (item == null) return NotFound();
            return Json(item);
        }

        [HttpGet]
        // BUG-01 FIX: Removed [AllowAnonymous] — endpoint now requires authentication
        // (inherits [Authorize] from class-level attribute). Previously, any unauthenticated
        // request could call this endpoint to discover internal ID patterns (e.g., UPF-XXXXX).
        public async Task<IActionResult> GetNextId()
        {
            string nextId = await _sparepartService.GetNextUpfIdAsync();
            return Json(new { nextId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        // BUG-03 FIX: Added [ValidateAntiForgeryToken] to protect against CSRF attacks.
        public async Task<IActionResult> ToggleAlert(string id)
        {
            if (string.IsNullOrEmpty(id)) return Json(new { success = false, message = "Invalid ID" });

            var item = await _sparepartService.GetByIdAsync(id);
            if (item == null) return Json(new { success = false, message = "Item not found" });

            item.AlertSelected = !item.AlertSelected;
            bool success = await _sparepartService.UpdateAsync(item, User.Identity?.Name ?? "system");
            return Json(new { success = true, alertSelected = item.AlertSelected });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(MasterData model, IFormFile? imageFile, decimal? ltMonths, string? search, string? upAreaFilter, string? categoryFilter, string? frequencyFilter, string? lineFilter, string? stockStatusFilter, int page = 1)
        {
            if (!await UPMS.Web.Helpers.RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanMasterData))
            {
                return Forbid();
            }

            if (string.IsNullOrWhiteSpace(model.Id))
            {
                ModelState.Remove("Id");
                model.Id = null;
            }

            if (!ModelState.IsValid)
            {
                var errors = string.Join(" | ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).Where(e => !string.IsNullOrEmpty(e)));
                TempData["Error"] = string.IsNullOrEmpty(errors) ? "Invalid master data submission." : $"Validation Error: {errors}";
                return RedirectToAction("Index", new { search, upArea = upAreaFilter, category = categoryFilter, frequency = frequencyFilter, line = lineFilter, stockStatus = stockStatusFilter, page });
            }

            decimal ltCreate = ltMonths ?? (model.LtPerMonth.HasValue ? (decimal)model.LtPerMonth.Value : 0m);
            if (!model.SafetyStock.HasValue || model.SafetyStock.Value == 0)
            {
                if (ltCreate > 0 && model.QtyNeedYear.HasValue && !string.IsNullOrEmpty(model.Frequency))
                {
                    model.SafetyStock = _sparepartService.CalculateSafetyStock(model.QtyNeedYear.Value, ltCreate, model.Frequency);
                }
            }

            if (!string.IsNullOrWhiteSpace(model.UpArea))
            {
                model.UpArea = model.UpArea.Trim().ToUpper().Contains("UP2") ? "UP2" : "UP1";
            }
            else
            {
                model.UpArea = "UP1";
            }

            if (imageFile != null && imageFile.Length > 0)
            {
                model.Image = await SaveUploadedImageAsync(imageFile);
            }

            try
            {
                string newId = await _sparepartService.CreateAsync(model, User.Identity?.Name ?? "system");
                TempData["Success"] = $"Sparepart created successfully with ID: {newId}";
            }
            catch (Exception ex)
            {
                TempData["Error"] = ex.Message;
            }

            return RedirectToAction("Index", new { search, upArea = upAreaFilter, category = categoryFilter, frequency = frequencyFilter, line = lineFilter, stockStatus = stockStatusFilter, page });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(MasterData model, string? originalId, IFormFile? imageFile, decimal? ltMonths, string? search, string? upAreaFilter, string? categoryFilter, string? frequencyFilter, string? lineFilter, string? stockStatusFilter, int page = 1)
        {
            if (!await UPMS.Web.Helpers.RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanMasterData))
            {
                return Forbid();
            }

            decimal ltEdit = ltMonths ?? (model.LtPerMonth.HasValue ? (decimal)model.LtPerMonth.Value : 0m);
            if (!model.SafetyStock.HasValue || model.SafetyStock.Value == 0)
            {
                if (ltEdit > 0 && model.QtyNeedYear.HasValue && !string.IsNullOrEmpty(model.Frequency))
                {
                    model.SafetyStock = _sparepartService.CalculateSafetyStock(model.QtyNeedYear.Value, ltEdit, model.Frequency);
                }
            }

            if (imageFile != null && imageFile.Length > 0)
            {
                model.Image = await SaveUploadedImageAsync(imageFile);
            }

            if (!string.IsNullOrWhiteSpace(model.UpArea))
            {
                model.UpArea = model.UpArea.Trim().ToUpper().Contains("UP2") ? "UP2" : "UP1";
            }
            else
            {
                model.UpArea = "UP1";
            }

            try
            {
                bool success = await _sparepartService.UpdateAsync(model, User.Identity?.Name ?? "system", originalId);
                if (success)
                {
                    TempData["Success"] = $"Sparepart {model.Id} ({model.Item}) berhasil diperbarui (Area: {model.UpArea}).";
                }
                else
                {
                    TempData["Error"] = $"Gagal memperbarui sparepart {model.Id}. Data tidak ditemukan.";
                }
            }
            catch (Exception ex)
            {
                TempData["Error"] = ex.Message;
            }

            // Target UP Area to display: if user changed UP Area, redirect to that area and search by ID so user sees the change immediately
            string targetUpArea = (!string.IsNullOrWhiteSpace(upAreaFilter) && model.UpArea != null && !model.UpArea.Equals(upAreaFilter, StringComparison.OrdinalIgnoreCase))
                ? model.UpArea
                : (upAreaFilter ?? "");

            return RedirectToAction("Index", new { search = model.Id, upArea = targetUpArea, category = categoryFilter, frequency = frequencyFilter, line = lineFilter, stockStatus = stockStatusFilter, page = 1 });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(string id, string? search, string? upAreaFilter, string? categoryFilter, string? frequencyFilter, string? lineFilter, string? stockStatusFilter, int page = 1)
        {
            if (!await UPMS.Web.Helpers.RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanMasterData))
            {
                return Forbid();
            }

            bool success = await _sparepartService.SoftDeleteAsync(id, User.Identity?.Name ?? "system");
            if (success)
            {
                TempData["Success"] = $"Sparepart {id} deleted successfully.";
            }
            else
            {
                TempData["Error"] = $"Failed to delete sparepart {id}.";
            }

            return RedirectToAction("Index", new { search, upArea = upAreaFilter, category = categoryFilter, frequency = frequencyFilter, line = lineFilter, stockStatus = stockStatusFilter, page });
        }

        [HttpGet]
        public async Task<IActionResult> ExportExcel(string? search, string? upArea, string? category, string? frequency, string? line, string? stockStatus)
        {
            if (!await RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanMasterData))
            {
                TempData["Error"] = "Akses Ditolak: Anda tidak memiliki wewenang untuk mengekspor Catalog Sparepart.";
                return RedirectToAction("Index", "MasterData");
            }

            var pagedResult = await _sparepartService.GetPagedAsync(search, upArea, category, frequency, line, null, stockStatus, 1, 100000);
            byte[] fileBytes = _excelService.ExportMasterDataToExcel(pagedResult.Items);
            string fileName = $"Spareparts_Catalog_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
            return File(fileBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }

        private static List<string> ParseCsvLine(string line)
        {
            var result = new List<string>();
            bool inQuotes = false;
            var current = new System.Text.StringBuilder();

            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    inQuotes = !inQuotes;
                }
                else if (c == ',' && !inQuotes)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
                else
                {
                    current.Append(c);
                }
            }
            result.Add(current.ToString());
            return result;
        }

        private static int? ParseInt(string val)
        {
            if (string.IsNullOrWhiteSpace(val)) return null;
            string s = val.Replace(",", "").Replace("#REF!", "").Trim();
            if (double.TryParse(s, out double d)) return (int)Math.Round(d);
            return null;
        }

        private static decimal? ParseDecimal(string val)
        {
            if (string.IsNullOrWhiteSpace(val)) return null;
            string s = val.Replace(",", "").Replace("#REF!", "").Replace("\"", "").Replace(" ", "").Replace("-", "").Trim();
            if (decimal.TryParse(s, out decimal d)) return d;
            return null;
        }

        private static readonly string[] AllowedImageExtensions = { ".jpg", ".jpeg", ".png", ".gif", ".webp" };
        private const long MaxImageFileSizeBytes = 5 * 1024 * 1024; // 5 MB

        // BUG-06 FIX: Validates file existence, size, extension, MIME type, and generates
        // a pure GUID filename to prevent path traversal and arbitrary file upload vulnerabilities.
        private async Task<string> SaveUploadedImageAsync(IFormFile file)
        {
            if (file == null || file.Length == 0)
            {
                throw new InvalidOperationException("File gambar tidak valid atau kosong.");
            }

            if (file.Length > MaxImageFileSizeBytes)
            {
                throw new InvalidOperationException("Ukuran gambar melebihi batas maksimum 5MB.");
            }

            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (string.IsNullOrEmpty(extension) || !AllowedImageExtensions.Contains(extension))
            {
                throw new InvalidOperationException($"Format gambar '{extension}' tidak didukung. Format yang diizinkan: JPG, JPEG, PNG, GIF, WEBP.");
            }

            if (!file.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Tipe konten file bukan merupakan gambar yang valid.");
            }

            string uploadsFolder = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", "spareparts");
            if (!Directory.Exists(uploadsFolder))
            {
                Directory.CreateDirectory(uploadsFolder);
            }

            // Gunakan purely generated GUID filename tanpa nama asli untuk mencegah Path Traversal
            string safeFileName = $"{Guid.NewGuid():N}{extension}";
            string filePath = Path.Combine(uploadsFolder, safeFileName);
            using (var stream = new FileStream(filePath, FileMode.Create))
            {
                await file.CopyToAsync(stream);
            }
            return $"/uploads/spareparts/{safeFileName}";
        }
    }
}
