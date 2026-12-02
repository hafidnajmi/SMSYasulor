using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UPMS.Web.Models.Entities;
using UPMS.Web.Services;

using System.Linq;
using Microsoft.EntityFrameworkCore;
using UPMS.Web.Data;

namespace UPMS.Web.Controllers
{
    [Authorize]
    public class BarangMasukController : Controller
    {
        private readonly IInventoryService _inventoryService;
        private readonly ISparepartService _sparepartService;
        private readonly IBudgetService _budgetService;
        private readonly UpmsDbContext _db;

        public BarangMasukController(
            IInventoryService inventoryService,
            ISparepartService sparepartService,
            IBudgetService budgetService,
            UpmsDbContext db)
        {
            _inventoryService = inventoryService;
            _sparepartService = sparepartService;
            _budgetService = budgetService;
            _db = db;
        }

        public async Task<IActionResult> Index(int? year, DateTime? startDate = null, DateTime? endDate = null, string? search = null, int page = 1)
        {
            if (!await UPMS.Web.Helpers.RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanBarangMasuk))
            {
                TempData["Error"] = "Akses Ditolak: Anda tidak memiliki wewenang untuk membuka Barang Masuk.";
                return RedirectToAction("Index", "Dashboard");
            }
            var history = await _inventoryService.GetBarangMasukHistoryAsync(year, startDate, endDate, search, page, 50);
            ViewBag.Year = year;
            ViewBag.StartDate = startDate?.ToString("yyyy-MM-dd");
            ViewBag.EndDate = endDate?.ToString("yyyy-MM-dd");
            ViewBag.Search = search;

            ViewBag.Pics = await UPMS.Web.Helpers.PicHelper.GetPicsBarangMasukAsync(_db);
            ViewBag.Suppliers = await _db.Suppliers.AsNoTracking().OrderBy(s => s.Name).Select(s => s.Name).ToListAsync();

            return View(history);
        }

        [HttpGet]
        public async Task<IActionResult> LookupBin(string query)
        {
            string q = SparepartService.CleanScanTerm(query);
            if (q.Length == 0) return Json(null);

            var item = await _sparepartService.GetByBinAsync(q)
                    ?? await _sparepartService.GetByIdAsync(q);
            if (item != null)
            {
                return Json(new { Bin = item.Bin ?? "", ItemName = item.Item, PartNumber = item.Id, item.CurrentStock, item.CurrentUnitPrice, BudgetCode = item.BudgetCode ?? "" });
            }

            return Json(null);
        }

        [HttpGet]
        public async Task<IActionResult> SearchMasterData(string query)
        {
            string q = SparepartService.CleanScanTerm(query);
            if (q.Length < 2) return Json(new List<object>());

            var matches = await UPMS.Web.Helpers.SearchHelper
                .ApplyMasterDataSearch(_db.MasterDatas.AsNoTracking().Where(m => !m.IsDeleted), q)
                .OrderBy(m => m.Item)
                .Take(10)
                .Select(x => new
                {
                    x.Id,
                    x.Item,
                    Bin = x.Bin ?? "-",
                    Brand = x.Brand ?? "-",
                    UnitPrice = x.CurrentUnitPrice ?? 0m,
                    BudgetCode = x.BudgetCode ?? ""
                })
                .ToListAsync();

            return Json(matches);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SubmitDirect(BarangMasuk model)
        {
            if (!await UPMS.Web.Helpers.RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanBarangMasuk))
            {
                return Forbid();
            }

            var poNum = !string.IsNullOrWhiteSpace(model.PuNumber) ? model.PuNumber.Trim() : model.PoNumber?.Trim();
            if (!ModelState.IsValid || model.Qty <= 0)
            {
                TempData["Error"] = "Please enter valid item details and quantity greater than 0.";
                return RedirectToAction("Index");
            }
            if (string.IsNullOrWhiteSpace(poNum))
            {
                TempData["Error"] = "PU / PO Number wajib diisi.";
                return RedirectToAction("Index");
            }
            if (!model.UnitPrice.HasValue || model.UnitPrice.Value <= 0)
            {
                TempData["Error"] = "Harga Beli Satuan (Unit Price) wajib diisi dan lebih dari 0.";
                return RedirectToAction("Index");
            }
            if (string.IsNullOrWhiteSpace(model.BudgetCode))
            {
                TempData["Error"] = "Budget Code wajib diisi.";
                return RedirectToAction("Index");
            }
            model.PuNumber = poNum;
            model.PoNumber = poNum;
            model.BudgetCode = model.BudgetCode.Trim().ToUpperInvariant();
            model.BudgetCategory = BudgetService.ResolveStockInCategory(model.BudgetCategory, model.BudgetCode);

            try
            {
                if (model.Tanggal == default)
                {
                    model.Tanggal = UPMS.Web.Helpers.TimeHelper.Now;
                }
                else if (model.Tanggal.TimeOfDay == TimeSpan.Zero)
                {
                    model.Tanggal = model.Tanggal.Date.Add(UPMS.Web.Helpers.TimeHelper.Now.TimeOfDay);
                }

                int userId = 0;
                int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);
                if (userId > 0)
                {
                    model.UserId = userId;
                }

                int newId = await _inventoryService.CreateBarangMasukAsync(model, User.Identity?.Name ?? "system");
                string msg = $"Incoming goods recorded successfully with ID #{newId}";
                try
                {
                    var alertRes = await _budgetService.CheckAndSendBudgetAlertAsync(
                        model.Tanggal.Year,
                        $"Stock In #{newId} (PO: {poNum}, Budget: {model.BudgetCategory}/{model.BudgetCode})");
                    if (alertRes.Sent)
                    {
                        msg += " Email pengingat budget limit telah dikirim.";
                    }
                }
                catch { }
                TempData["Success"] = msg;
            }
            catch (Exception ex)
            {
                TempData["Error"] = $"Error saving transaction: {ex.Message}";
            }

            return RedirectToAction("Index");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SubmitBatch([FromBody] List<BarangMasuk> items)
        {
            if (!await UPMS.Web.Helpers.RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanBarangMasuk))
            {
                return Json(new { success = false, message = "Akses ditolak: Izin CanBarangMasuk diperlukan." });
            }

            if (items == null || items.Count == 0)
            {
                return Json(new { success = false, message = "No pending items to save." });
            }

            foreach (var item in items)
            {
                var poNum = !string.IsNullOrWhiteSpace(item.PuNumber) ? item.PuNumber.Trim() : item.PoNumber?.Trim();
                if (string.IsNullOrWhiteSpace(poNum))
                {
                    return Json(new { success = false, message = $"PU / PO Number wajib diisi untuk item {item.ItemName}." });
                }
                if (!item.UnitPrice.HasValue || item.UnitPrice.Value <= 0)
                {
                    return Json(new { success = false, message = $"Harga Beli Satuan (Unit Price) wajib diisi (> 0) untuk item {item.ItemName}." });
                }
                if (string.IsNullOrWhiteSpace(item.BudgetCode))
                {
                    return Json(new { success = false, message = $"Budget Code wajib diisi untuk item {item.ItemName}." });
                }
                item.PuNumber = poNum;
                item.PoNumber = poNum;
                item.BudgetCode = item.BudgetCode.Trim().ToUpperInvariant();
                item.BudgetCategory = BudgetService.ResolveStockInCategory(item.BudgetCategory, item.BudgetCode);
            }

            try
            {
                int userId = 0;
                int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);
                if (userId > 0)
                {
                    foreach (var item in items)
                    {
                        item.UserId = userId;
                    }
                }

                int count = await _inventoryService.CreateBarangMasukBatchAsync(items, User.Identity?.Name ?? "system");
                string batchMsg = $"{count} items submitted and stock updated successfully.";
                try
                {
                    var affectedYears = items.Select(x => x.Tanggal.Year > 1 ? x.Tanggal.Year : UPMS.Web.Helpers.TimeHelper.Now.Year).Distinct().ToList();
                    bool anySent = false;
                    foreach (var yr in affectedYears)
                    {
                        var alertRes = await _budgetService.CheckAndSendBudgetAlertAsync(yr, $"Batch Stock In ({count} item)");
                        if (alertRes.Sent) anySent = true;
                    }
                    if (anySent)
                    {
                        batchMsg += " Email pengingat budget limit telah dikirim.";
                    }
                }
                catch { }
                return Json(new { success = true, message = batchMsg });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error saving batch: {ex.Message}" });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            if (!await UPMS.Web.Helpers.RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanBarangMasuk))
            {
                return Forbid();
            }

            bool success = await _inventoryService.DeleteBarangMasukAsync(id, User.Identity?.Name ?? "system");
            if (success)
            {
                TempData["Success"] = $"Entry #{id} deleted and stock adjusted.";
            }
            else
            {
                TempData["Error"] = $"Failed to delete entry #{id}.";
            }
            return RedirectToAction("Index");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ReturnItem(int id, string? reason, string? returnUrl)
        {
            if (!await UPMS.Web.Helpers.RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanBarangMasuk))
            {
                return Forbid();
            }

            string username = User.Identity?.Name ?? "system";
            bool success = await _inventoryService.ReturnBarangMasukAsync(id, username, reason ?? "");
            if (success)
            {
                TempData["Success"] = $"Transaksi Barang Masuk #{id} berhasil di-return. Qty stok telah disesuaikan kembali (-Qty) di Master Data.";
            }
            else
            {
                TempData["Error"] = $"Gagal memproses return transaksi Barang Masuk #{id}. Transaksi mungkin sudah di-return sebelumnya.";
            }

            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
            {
                return Redirect(returnUrl);
            }

            return RedirectToAction("Index");
        }

        [HttpPost]
        public async Task<IActionResult> ReturnItemJson([FromBody] ReturnMasukRequestModel model)
        {
            if (!await UPMS.Web.Helpers.RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanBarangMasuk))
            {
                return Json(new { success = false, message = "Akses ditolak: Izin CanBarangMasuk diperlukan." });
            }

            if (model == null || model.Id <= 0)
            {
                return Json(new { success = false, message = "ID transaksi tidak valid." });
            }

            string username = User.Identity?.Name ?? "system";
            bool success = await _inventoryService.ReturnBarangMasukAsync(model.Id, username, model.Reason ?? "");
            if (success)
            {
                return Json(new { success = true, message = $"Transaksi #{model.Id} berhasil di-return. Qty stok telah disesuaikan kembali (-Qty) di Master Data." });
            }
            return Json(new { success = false, message = $"Gagal memproses return transaksi #{model.Id}." });
        }
    }

    public class ReturnMasukRequestModel
    {
        public int Id { get; set; }
        public string? Reason { get; set; }
    }
}
