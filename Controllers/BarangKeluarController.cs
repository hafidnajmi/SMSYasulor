using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UPMS.Web.Data;
using UPMS.Web.Models.Entities;
using UPMS.Web.Services;

namespace UPMS.Web.Controllers
{
    [Authorize]
    public class BarangKeluarController : Controller
    {
        private readonly IInventoryService _inventoryService;
        private readonly ISparepartService _sparepartService;
        private readonly IAuthService _authService;
        private readonly UpmsDbContext _db;

        public BarangKeluarController(IInventoryService inventoryService, ISparepartService sparepartService, IAuthService authService, UpmsDbContext db)
        {
            _inventoryService = inventoryService;
            _sparepartService = sparepartService;
            _authService = authService;
            _db = db;
        }

        public async Task<IActionResult> Index(int? year, DateTime? startDate = null, DateTime? endDate = null, string? search = null, int page = 1, string? dept = null)
        {
            if (!await UPMS.Web.Helpers.RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanBarangKeluar))
            {
                TempData["Error"] = "Akses Ditolak: Anda tidak memiliki wewenang untuk membuka Barang Keluar.";
                return RedirectToAction("Index", "Dashboard");
            }
            if (!string.IsNullOrWhiteSpace(dept))
            {
                Response.Cookies.Append("SMS_ACTIVE_DEPT", dept.Trim(), new CookieOptions
                {
                    HttpOnly = true,
                    Secure = Request.IsHttps,
                    SameSite = SameSiteMode.Lax,
                    Expires = DateTimeOffset.UtcNow.AddDays(7)
                });
            }

            string activeDept = !string.IsNullOrWhiteSpace(dept)
                ? dept.Trim()
                : (Request.Cookies["SMS_ACTIVE_DEPT"] ?? "Filling");

            ViewBag.ActiveDept = activeDept;

            var history = await _inventoryService.GetBarangKeluarHistoryAsync(year, startDate, endDate, search, page, 50);
            ViewBag.Year = year;
            ViewBag.StartDate = startDate?.ToString("yyyy-MM-dd");
            ViewBag.EndDate = endDate?.ToString("yyyy-MM-dd");
            ViewBag.Search = search;

            ViewBag.Pics = await UPMS.Web.Helpers.PicHelper.GetPicsBarangKeluarAsync(_db);

            var rawLines = await _db.MasterDatas
                .Where(m => !m.IsDeleted && !string.IsNullOrEmpty(m.Line))
                .Select(m => m.Line)
                .ToListAsync();

            var lineSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var r in rawLines)
            {
                if (string.IsNullOrWhiteSpace(r)) continue;
                var parts = r.Split(new[] { ',', ';', '/', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var part in parts)
                {
                    var trimmed = part.Trim();
                    if (!string.IsNullOrEmpty(trimmed))
                    {
                        lineSet.Add(trimmed);
                    }
                }
            }

            var machineLines = await _db.MachineMasters
                .Where(m => !string.IsNullOrEmpty(m.Line))
                .Select(m => m.Line)
                .ToListAsync();

            foreach (var ml in machineLines)
            {
                if (string.IsNullOrWhiteSpace(ml)) continue;
                var parts = ml.Split(new[] { ',', ';', '/', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var part in parts)
                {
                    var trimmed = part.Trim();
                    if (!string.IsNullOrEmpty(trimmed))
                    {
                        lineSet.Add(trimmed);
                    }
                }
            }

            var lines = lineSet.OrderBy(l => l).ToList();

            if (!lines.Any())
            {
                lines = new List<string> { "B01", "B02", "B03", "B04", "B05", "B06", "B24", "B25", "PACKING", "UTILITY" };
            }
            ViewBag.Lines = lines;

            ViewBag.MaintenanceTypes = new List<string> { "PM", "Overhoul", "Breakdown", "Improvement", "Trial", "Stock Correction", "Others" };

            return View(history);
        }

        [HttpGet]
        public async Task<IActionResult> GetMachinesByLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return Json(new List<object>());
            string term = line.Trim();
            var machines = await _db.MachineMasters
                .Where(m => m.Line == term || m.Line.Contains(term))
                .OrderBy(m => m.MachineCode)
                .Select(m => new { id = m.Id, code = m.MachineCode, name = m.MachineName })
                .ToListAsync();
            return Json(machines);
        }

        [HttpGet]
        public async Task<IActionResult> SearchMasterData(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return Json(new List<object>());
            string term = query.Trim().ToLower();

            var results = await _db.MasterDatas
                .Where(m => !m.IsDeleted && (
                    m.Id.ToLower().Contains(term) ||
                    m.Item.ToLower().Contains(term) ||
                    (m.Bin != null && m.Bin.ToLower().Contains(term))
                ))
                .Take(15)
                .Select(m => new {
                    id = m.Id,
                    item = m.Item,
                    bin = m.Bin ?? "-",
                    brand = m.Brand ?? "-",
                    stock = m.CurrentStock ?? 0,
                    line = m.Line ?? ""
                })
                .ToListAsync();

            return Json(results);
        }

        [HttpGet]
        public async Task<IActionResult> LookupBarcode(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return Json(null);
            string term = query.Trim();
            string termClean = term.Replace(" ", "");

            var itemByBin = await _sparepartService.GetByBinAsync(term)
                         ?? (term != termClean ? await _sparepartService.GetByBinAsync(termClean) : null);
            if (itemByBin != null)
            {
                return Json(new { MasterDataId = itemByBin.Id, itemByBin.Bin, ItemName = itemByBin.Item, itemByBin.CurrentStock, itemByBin.CurrentUnitPrice });
            }

            var itemById = await _sparepartService.GetByIdAsync(term)
                        ?? (term != termClean ? await _sparepartService.GetByIdAsync(termClean) : null);
            if (itemById != null)
            {
                return Json(new { MasterDataId = itemById.Id, Bin = itemById.Bin ?? "", ItemName = itemById.Item, itemById.CurrentStock, itemById.CurrentUnitPrice });
            }

            return Json(null);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Submit(BarangKeluar model)
        {
            if (!await UPMS.Web.Helpers.RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanBarangKeluar))
            {
                return Forbid();
            }

            if (!ModelState.IsValid || model.Qty <= 0)
            {
                TempData["Error"] = "Please enter valid item details and quantity.";
                return RedirectToAction("Index");
            }

            if (model.Tanggal == default)
            {
                model.Tanggal = UPMS.Web.Helpers.TimeHelper.Now;
            }
            else if (model.Tanggal.TimeOfDay == TimeSpan.Zero)
            {
                model.Tanggal = model.Tanggal.Date.Add(UPMS.Web.Helpers.TimeHelper.Now.TimeOfDay);
            }
            model.CreatedAt = UPMS.Web.Helpers.TimeHelper.Now;

            int userId = 0;
            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

            bool reqApproval = false;
            bool.TryParse(User.FindFirstValue("RequireApprovalKeluar"), out reqApproval);

            string role = User.FindFirstValue(ClaimTypes.Role) ?? "user";

            var user = new User
            {
                Id = userId,
                Username = User.Identity?.Name ?? "system",
                Role = role,
                RequireApprovalKeluar = reqApproval
            };

            try
            {
                int newId = await _inventoryService.CreateBarangKeluarAsync(model, user);
                if (model.ApprovalStatus == "Pending")
                {
                    TempData["Success"] = $"Transaction submitted for Admin Approval (ID #{newId}). Stock will update once approved.";
                }
                else
                {
                    TempData["Success"] = $"Outgoing transaction processed successfully (ID #{newId}).";
                }
            }
            catch (Exception ex)
            {
                TempData["Error"] = $"Error recording outgoing transaction: {ex.Message}";
            }

            return RedirectToAction("Index");
        }

        [HttpPost]
        public async Task<IActionResult> SubmitBatch([FromBody] List<BarangKeluar> items)
        {
            if (!await UPMS.Web.Helpers.RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanBarangKeluar))
            {
                return Json(new { success = false, message = "Akses ditolak: Izin CanBarangKeluar diperlukan." });
            }

            if (items == null || !items.Any())
            {
                return Json(new { success = false, message = "Daftar barang keluar kosong." });
            }

            int userId = 0;
            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);
            bool reqApproval = false;
            bool.TryParse(User.FindFirstValue("RequireApprovalKeluar"), out reqApproval);
            string role = User.FindFirstValue(ClaimTypes.Role) ?? "user";

            var user = new User
            {
                Id = userId,
                Username = User.Identity?.Name ?? "system",
                Role = role,
                RequireApprovalKeluar = reqApproval
            };

            int successCount = 0;
            foreach (var item in items)
            {
                if (item.Qty <= 0 || string.IsNullOrWhiteSpace(item.ItemName)) continue;
                if (item.Tanggal == default)
                {
                    item.Tanggal = UPMS.Web.Helpers.TimeHelper.Now;
                }
                else if (item.Tanggal.TimeOfDay == TimeSpan.Zero)
                {
                    item.Tanggal = item.Tanggal.Date.Add(UPMS.Web.Helpers.TimeHelper.Now.TimeOfDay);
                }
                item.CreatedAt = UPMS.Web.Helpers.TimeHelper.Now;

                await _inventoryService.CreateBarangKeluarAsync(item, user);
                successCount++;
            }

            return Json(new { success = true, count = successCount, message = $"{successCount} transaksi barang keluar berhasil diproses." });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ReturnItem(int id, string? reason, string? returnUrl)
        {
            if (!await UPMS.Web.Helpers.RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanBarangKeluar))
            {
                return Forbid();
            }

            string username = User.Identity?.Name ?? "system";
            bool success = await _inventoryService.ReturnBarangKeluarAsync(id, username, reason ?? "");
            if (success)
            {
                TempData["Success"] = $"Transaksi Barang Keluar #{id} berhasil di-return. Qty stok telah dikembalikan & cost per line/machine tidak bertambah (seakan tidak ada yang pernah input).";
            }
            else
            {
                TempData["Error"] = $"Gagal memproses return transaksi Barang Keluar #{id}. Transaksi mungkin sudah di-return/reject sebelumnya.";
            }

            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
            {
                return Redirect(returnUrl);
            }

            return RedirectToAction("Index");
        }

        [HttpPost]
        public async Task<IActionResult> ReturnItemJson([FromBody] ReturnRequestModel model)
        {
            if (!await UPMS.Web.Helpers.RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanBarangKeluar))
            {
                return Json(new { success = false, message = "Akses ditolak: Izin CanBarangKeluar diperlukan." });
            }

            if (model == null || model.Id <= 0)
            {
                return Json(new { success = false, message = "ID transaksi tidak valid." });
            }

            string username = User.Identity?.Name ?? "system";
            bool success = await _inventoryService.ReturnBarangKeluarAsync(model.Id, username, model.Reason ?? "");
            if (success)
            {
                return Json(new { success = true, message = $"Transaksi #{model.Id} berhasil di-return. Qty stok dikembalikan & cost tidak bertambah." });
            }
            return Json(new { success = false, message = $"Gagal memproses return transaksi #{model.Id}." });
        }
    }

    public class ReturnRequestModel
    {
        public int Id { get; set; }
        public string? Reason { get; set; }
    }
}
