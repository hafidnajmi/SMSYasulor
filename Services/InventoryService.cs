using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using UPMS.Web.Data;
using UPMS.Web.Helpers;
using UPMS.Web.Models.Entities;

namespace UPMS.Web.Services
{
    public class InventoryService : IInventoryService
    {
        private readonly UpmsDbContext _db;

        public InventoryService(UpmsDbContext db)
        {
            _db = db;
        }

        public async Task<int> CreateBarangMasukAsync(BarangMasuk item, string username)
        {
            var strategy = _db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await _db.Database.BeginTransactionAsync();
                try
                {
                    if (string.IsNullOrWhiteSpace(item.PoNumber) && !string.IsNullOrWhiteSpace(item.PuNumber))
                    {
                        item.PoNumber = item.PuNumber;
                    }
                    else if (string.IsNullOrWhiteSpace(item.PuNumber) && !string.IsNullOrWhiteSpace(item.PoNumber))
                    {
                        item.PuNumber = item.PoNumber;
                    }

                    item.CreatedAt = DateTime.Now;
                    _db.BarangMasuks.Add(item);
                    await _db.SaveChangesAsync();

                    await ProcessBarangMasukProcurementSyncAsync(item, username);

                    var audit = new AuditLog
                    {
                        TableName = "Barang_Masuk",
                        RecordId = item.Id.ToString(),
                        Action = "INSERT",
                        NewData = JsonSerializer.Serialize(item),
                        ChangedBy = username,
                        ChangedAt = DateTime.Now
                    };
                    _db.AuditLogs.Add(audit);

                    await _db.SaveChangesAsync();
                    await transaction.CommitAsync();
                    return item.Id;
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }

        public async Task<int> CreateBarangMasukBatchAsync(List<BarangMasuk> items, string username)
        {
            if (items == null || !items.Any()) return 0;

            var strategy = _db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await _db.Database.BeginTransactionAsync();
                try
                {
                    int count = 0;
                    foreach (var item in items)
                    {
                        if (string.IsNullOrWhiteSpace(item.PoNumber) && !string.IsNullOrWhiteSpace(item.PuNumber))
                        {
                            item.PoNumber = item.PuNumber;
                        }
                        else if (string.IsNullOrWhiteSpace(item.PuNumber) && !string.IsNullOrWhiteSpace(item.PoNumber))
                        {
                            item.PuNumber = item.PoNumber;
                        }

                        item.CreatedAt = DateTime.Now;
                        _db.BarangMasuks.Add(item);
                        await _db.SaveChangesAsync();

                        await ProcessBarangMasukProcurementSyncAsync(item, username);

                        var audit = new AuditLog
                        {
                            TableName = "Barang_Masuk",
                            RecordId = item.Id.ToString(),
                            Action = "INSERT_BATCH",
                            NewData = JsonSerializer.Serialize(item),
                            ChangedBy = username,
                            ChangedAt = DateTime.Now
                        };
                        _db.AuditLogs.Add(audit);

                        count++;
                    }

                    await _db.SaveChangesAsync();
                    await transaction.CommitAsync();
                    return count;
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }

        private async Task ProcessBarangMasukProcurementSyncAsync(BarangMasuk item, string username)
        {
            MasterData? masterItem = await SparepartService.FindByIdAsync(_db, item.PartNumber)
                ?? await SparepartService.FindByBinAsync(_db, item.Bin);
            if (masterItem == null && !string.IsNullOrWhiteSpace(item.ItemName))
            {
                var itemLower = item.ItemName.Trim().ToLowerInvariant();
                masterItem = await _db.MasterDatas.FirstOrDefaultAsync(m => m.Item.Trim().ToLower() == itemLower && !m.IsDeleted);
            }

            if (masterItem == null) return;

            if (!string.IsNullOrWhiteSpace(masterItem.Bin))
            {
                item.Bin = masterItem.Bin;
            }
            if (string.IsNullOrWhiteSpace(item.PartNumber))
            {
                item.PartNumber = masterItem.Id;
            }

            masterItem.CurrentStock = (masterItem.CurrentStock ?? 0) + item.Qty;
            masterItem.LastUpdatedBy = string.IsNullOrWhiteSpace(username) ? "system" : username;
            if (!string.IsNullOrWhiteSpace(item.BudgetCode))
            {
                masterItem.BudgetCode = item.BudgetCode.Trim().ToUpperInvariant();
            }

            decimal unitPrice = item.UnitPrice ?? 0m;
            decimal oldPrice = masterItem.CurrentUnitPrice ?? 0m;

            string? supplierName = item.Supplier?.Trim();
            if (!string.IsNullOrWhiteSpace(supplierName))
            {
                bool supExists = await _db.Suppliers.AnyAsync(s => s.Name.ToLower() == supplierName.ToLower());
                if (!supExists)
                {
                    _db.Suppliers.Add(new Supplier { Name = supplierName });
                }

                var existingOffer = await _db.SupplierOffers.FirstOrDefaultAsync(so => 
                    so.MasterDataId == masterItem.Id && 
                    so.SupplierName != null && 
                    so.SupplierName.ToLower() == supplierName.ToLower());

                if (existingOffer != null)
                {
                    if (unitPrice > 0) existingOffer.Price = unitPrice;
                    existingOffer.UpdatedAt = item.Tanggal;
                    existingOffer.UpdatedBy = username;
                }
                else
                {
                    _db.SupplierOffers.Add(new SupplierOffer
                    {
                        MasterDataId = masterItem.Id,
                        Bin = masterItem.Bin,
                        SupplierName = supplierName,
                        Price = unitPrice > 0 ? unitPrice : oldPrice,
                        IsSelected = false,
                        UpdatedAt = item.Tanggal,
                        UpdatedBy = username
                    });
                }
            }

            await _db.SaveChangesAsync();

            // Recalculate MasterData CurrentUnitPrice using PriceHelper rule (pinned default offer first, otherwise cheapest offer)
            await PriceHelper.RecalculateMasterDataPriceAsync(_db, masterItem);

            // Fallback: If no supplier offers existed and unitPrice > 0 was provided, set unitPrice
            if ((masterItem.CurrentUnitPrice ?? 0m) <= 0m && unitPrice > 0)
            {
                masterItem.CurrentUnitPrice = unitPrice;
            }

            if (unitPrice > 0 || !string.IsNullOrWhiteSpace(supplierName))
            {
                masterItem.LastPriceUpdate = item.Tanggal;

                _db.SparepartPriceHistories.Add(new SparepartPriceHistory
                {
                    MasterDataId = masterItem.Id,
                    SupplierName = supplierName,
                    OldPrice = oldPrice,
                    NewPrice = unitPrice > 0 ? unitPrice : (masterItem.CurrentUnitPrice ?? oldPrice),
                    Currency = "IDR",
                    Reason = $"Barang Masuk (PO: {item.PoNumber ?? "-"})",
                    EffectiveDate = item.Tanggal,
                    UpdatedBy = username,
                    UpdatedAt = DateTime.Now
                });
            }
        }

        public async Task<bool> DeleteBarangMasukAsync(int id, string username)
        {
            var strategy = _db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await _db.Database.BeginTransactionAsync();
                try
                {
                    var entry = await _db.BarangMasuks.FirstOrDefaultAsync(b => b.Id == id);
                    if (entry == null) return false;

                    var masterItem = await SparepartService.FindByIdAsync(_db, entry.PartNumber)
                        ?? await SparepartService.FindByBinAsync(_db, entry.Bin);
                    if (masterItem != null)
                    {
                        masterItem.CurrentStock = Math.Max(0, (masterItem.CurrentStock ?? 0) - entry.Qty);
                    }

                    _db.BarangMasuks.Remove(entry);

                    var audit = new AuditLog
                    {
                        TableName = "Barang_Masuk",
                        RecordId = id.ToString(),
                        Action = "DELETE",
                        OldData = JsonSerializer.Serialize(entry),
                        ChangedBy = username,
                        ChangedAt = DateTime.Now
                    };
                    _db.AuditLogs.Add(audit);

                    await _db.SaveChangesAsync();
                    await transaction.CommitAsync();
                    return true;
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }

        public async Task<bool> ReturnBarangMasukAsync(int id, string username, string reason = "")
        {
            var strategy = _db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await _db.Database.BeginTransactionAsync();
                try
                {
                    var entry = await _db.BarangMasuks.FirstOrDefaultAsync(b => b.Id == id);
                    if (entry == null) return false;

                    // Cannot return if already returned or rejected
                    if (string.Equals(entry.ApprovalStatus, "Returned", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(entry.ApprovalStatus, "Rejected", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    bool wasAdded = string.Equals(entry.ApprovalStatus, "Approved", StringComparison.OrdinalIgnoreCase) ||
                                    string.IsNullOrEmpty(entry.ApprovalStatus);

                    entry.ApprovalStatus = "Returned";
                    entry.ApprovedBy = username;
                    entry.ApprovedAt = UPMS.Web.Helpers.TimeHelper.Now;

                    if (!string.IsNullOrWhiteSpace(reason))
                    {
                        entry.ActionNote = string.IsNullOrWhiteSpace(entry.ActionNote)
                            ? $"[RETURN: {reason.Trim()}]"
                            : $"{entry.ActionNote} [RETURN: {reason.Trim()}]";
                    }

                    // 1. Deduct stock from MasterData if quantity was previously added
                    if (wasAdded)
                    {
                        MasterData? masterItem = null;
                        if (!string.IsNullOrWhiteSpace(entry.PartNumber))
                        {
                            masterItem = await _db.MasterDatas.FirstOrDefaultAsync(m => m.Id == entry.PartNumber && !m.IsDeleted);
                        }
                        if (masterItem == null && !string.IsNullOrWhiteSpace(entry.Bin))
                        {
                            masterItem = await _db.MasterDatas.FirstOrDefaultAsync(m => m.Bin == entry.Bin && !m.IsDeleted);
                        }
                        if (masterItem == null && !string.IsNullOrWhiteSpace(entry.ItemName))
                        {
                            masterItem = await _db.MasterDatas.FirstOrDefaultAsync(m => m.Item.ToLower() == entry.ItemName.Trim().ToLower() && !m.IsDeleted);
                        }

                        if (masterItem != null)
                        {
                            masterItem.CurrentStock = Math.Max(0, (masterItem.CurrentStock ?? 0) - entry.Qty);
                            masterItem.LastUpdatedBy = string.IsNullOrWhiteSpace(username) ? "system" : username;
                        }
                    }

                    // 2. Audit log
                    var audit = new AuditLog
                    {
                        TableName = "Barang_Masuk",
                        RecordId = id.ToString(),
                        Action = "RETURN",
                        NewData = JsonSerializer.Serialize(entry),
                        ChangedBy = username,
                        ChangedAt = UPMS.Web.Helpers.TimeHelper.Now
                    };
                    _db.AuditLogs.Add(audit);

                    await _db.SaveChangesAsync();
                    await transaction.CommitAsync();
                    return true;
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }

        public async Task<PagedResult<BarangMasuk>> GetBarangMasukHistoryAsync(int? year, DateTime? startDate = null, DateTime? endDate = null, string? search = null, int page = 1, int pageSize = 50)
        {
            var query = _db.BarangMasuks.AsNoTracking();

            if (year.HasValue && year.Value > 0)
            {
                query = query.Where(b => b.Tanggal.Year == year.Value);
            }

            if (startDate.HasValue)
            {
                var start = startDate.Value.Date;
                query = query.Where(b => b.Tanggal >= start);
            }

            if (endDate.HasValue)
            {
                var end = endDate.Value.Date.AddDays(1).AddTicks(-1);
                query = query.Where(b => b.Tanggal <= end);
            }

            foreach (var term in SearchHelper.SplitTerms(search))
            {
                var t = term;
                var tc = SearchHelper.CompactToken(term);
                query = query.Where(b =>
                    b.ItemName.ToLower().Contains(t) ||
                    (b.Bin != null && b.Bin.ToLower().Contains(t)) ||
                    (b.PartNumber != null && b.PartNumber.ToLower().Contains(t)) ||
                    (b.PuNumber != null && b.PuNumber.ToLower().Contains(t)) ||
                    (b.PoNumber != null && b.PoNumber.ToLower().Contains(t)) ||
                    (b.BudgetCode != null && b.BudgetCode.ToLower().Contains(t)) ||
                    (b.Pic != null && b.Pic.ToLower().Contains(t)) ||
                    (b.Supplier != null && b.Supplier.ToLower().Contains(t)) ||
                    (b.Remarks != null && b.Remarks.ToLower().Contains(t)) ||
                    (b.ApprovalStatus != null && b.ApprovalStatus.ToLower().Contains(t)) ||
                    (b.ApprovedBy != null && b.ApprovedBy.ToLower().Contains(t)) ||
                    (b.ActionNote != null && b.ActionNote.ToLower().Contains(t)) ||
                    b.Qty.ToString().Contains(t) ||
                    (b.UnitPrice != null && b.UnitPrice.Value.ToString().Contains(t)) ||
                    (tc.Length >= 2 && (
                        (b.Bin != null && b.Bin.Replace("-", "").Replace(" ", "").Replace("_", "").Replace("/", "").Replace(".", "").ToLower().Contains(tc)) ||
                        (b.PartNumber != null && b.PartNumber.Replace("-", "").Replace(" ", "").Replace("_", "").Replace("/", "").Replace(".", "").ToLower().Contains(tc)) ||
                        (b.PuNumber != null && b.PuNumber.Replace("-", "").Replace(" ", "").Replace("_", "").Replace("/", "").Replace(".", "").ToLower().Contains(tc)) ||
                        (b.BudgetCode != null && b.BudgetCode.Replace("-", "").Replace(" ", "").Replace("_", "").Replace("/", "").Replace(".", "").ToLower().Contains(tc))
                    ))
                );
            }

            int totalCount = await query.CountAsync();
            var items = await query
                .OrderByDescending(b => b.Tanggal)
                .ThenByDescending(b => b.CreatedAt)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            return new PagedResult<BarangMasuk>
            {
                Items = items,
                TotalCount = totalCount,
                PageNumber = page,
                PageSize = pageSize
            };
        }

        public async Task<int> CreateBarangKeluarAsync(BarangKeluar item, User user)
        {
            var strategy = _db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await _db.Database.BeginTransactionAsync();
                try
                {
                    item.UserId = user.Id;
                    item.CreatedAt = UPMS.Web.Helpers.TimeHelper.Now;
                    if (item.Tanggal == default || item.Tanggal == DateTime.MinValue)
                    {
                        item.Tanggal = UPMS.Web.Helpers.TimeHelper.Now;
                    }

                    MasterData? masterItem = null;
                    if (!string.IsNullOrWhiteSpace(item.MasterDataId))
                    {
                        masterItem = await _db.MasterDatas.FirstOrDefaultAsync(m => m.Id == item.MasterDataId && !m.IsDeleted);
                    }
                    else if (!string.IsNullOrWhiteSpace(item.PartNumber))
                    {
                        masterItem = await _db.MasterDatas.FirstOrDefaultAsync(m => m.Id == item.PartNumber && !m.IsDeleted);
                    }
                    else if (!string.IsNullOrWhiteSpace(item.Bin))
                    {
                        masterItem = await _db.MasterDatas.FirstOrDefaultAsync(m => m.Bin == item.Bin && !m.IsDeleted);
                    }

                    if (masterItem != null)
                    {
                        item.MasterDataId = masterItem.Id;
                        if (string.IsNullOrWhiteSpace(item.PartNumber))
                        {
                            item.PartNumber = masterItem.Id;
                        }
                        item.UnitPrice = masterItem.CurrentUnitPrice ?? 0m;
                        item.TotalCost = item.Qty * (item.UnitPrice ?? 0m);

                        await UpdateMasterDataMachineAndLineAsync(masterItem, item.Line, item.MachineId, user.Username);
                    }

                    bool requiresApproval = user.RequireApprovalKeluar && (user.Role != "admin");

                    if (requiresApproval)
                    {
                        item.ApprovalStatus = "Pending";
                    }
                    else
                    {
                        item.ApprovalStatus = "Approved";
                        item.ApprovedBy = user.Username;
                        item.ApprovedAt = UPMS.Web.Helpers.TimeHelper.Now;

                        if (masterItem != null)
                        {
                            masterItem.CurrentStock = Math.Max(0, (masterItem.CurrentStock ?? 0) - item.Qty);
                        }
                    }

                    _db.BarangKeluars.Add(item);
                    await _db.SaveChangesAsync();

                    if (!string.IsNullOrWhiteSpace(item.MasterDataId))
                    {
                        bool exists = await _db.SparepartLineMappings.AnyAsync(m => m.SparepartId == item.MasterDataId);
                        if (!exists)
                        {
                            _db.SparepartLineMappings.Add(new SparepartLineMapping
                            {
                                SparepartId = item.MasterDataId,
                                CreatedAt = UPMS.Web.Helpers.TimeHelper.Now
                            });
                        }
                    }

                    var audit = new AuditLog
                    {
                        TableName = "Barang_Keluar",
                        RecordId = item.Id.ToString(),
                        Action = "INSERT",
                        NewData = JsonSerializer.Serialize(item),
                        ChangedBy = user.Username,
                        ChangedAt = UPMS.Web.Helpers.TimeHelper.Now
                    };
                    _db.AuditLogs.Add(audit);

                    await _db.SaveChangesAsync();
                    await transaction.CommitAsync();
                    return item.Id;
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }

        public async Task<bool> ApproveBarangKeluarAsync(int id, string adminUsername)
        {
            var strategy = _db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await _db.Database.BeginTransactionAsync();
                try
                {
                    var entry = await _db.BarangKeluars.FirstOrDefaultAsync(b => b.Id == id && b.ApprovalStatus == "Pending");
                    if (entry == null) return false;

                    entry.ApprovalStatus = "Approved";
                    entry.ApprovedBy = adminUsername;
                    entry.ApprovedAt = UPMS.Web.Helpers.TimeHelper.Now;

                    if (!string.IsNullOrWhiteSpace(entry.MasterDataId))
                    {
                        var masterItem = await _db.MasterDatas.FirstOrDefaultAsync(m => m.Id == entry.MasterDataId && !m.IsDeleted);
                        if (masterItem != null)
                        {
                            masterItem.CurrentStock = Math.Max(0, (masterItem.CurrentStock ?? 0) - entry.Qty);
                            await UpdateMasterDataMachineAndLineAsync(masterItem, entry.Line, entry.MachineId, adminUsername);
                        }
                    }

                    var audit = new AuditLog
                    {
                        TableName = "Barang_Keluar",
                        RecordId = id.ToString(),
                        Action = "APPROVE",
                        NewData = JsonSerializer.Serialize(entry),
                        ChangedBy = adminUsername,
                        ChangedAt = UPMS.Web.Helpers.TimeHelper.Now
                    };
                    _db.AuditLogs.Add(audit);

                    await _db.SaveChangesAsync();
                    await transaction.CommitAsync();
                    return true;
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }

        public async Task<bool> RejectBarangKeluarAsync(int id, string adminUsername)
        {
            var entry = await _db.BarangKeluars.FirstOrDefaultAsync(b => b.Id == id && b.ApprovalStatus == "Pending");
            if (entry == null) return false;

            entry.ApprovalStatus = "Rejected";
            entry.ApprovedBy = adminUsername;
            entry.ApprovedAt = UPMS.Web.Helpers.TimeHelper.Now;

            var audit = new AuditLog
            {
                TableName = "Barang_Keluar",
                RecordId = id.ToString(),
                Action = "REJECT",
                NewData = JsonSerializer.Serialize(entry),
                ChangedBy = adminUsername,
                ChangedAt = UPMS.Web.Helpers.TimeHelper.Now
            };
            _db.AuditLogs.Add(audit);

            await _db.SaveChangesAsync();
            return true;
        }

        public async Task<bool> ReturnBarangKeluarAsync(int id, string username, string reason = "")
        {
            var strategy = _db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await _db.Database.BeginTransactionAsync();
                try
                {
                    var entry = await _db.BarangKeluars.FirstOrDefaultAsync(b => b.Id == id);
                    if (entry == null) return false;

                    // Cannot return if already returned or rejected
                    if (string.Equals(entry.ApprovalStatus, "Returned", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(entry.ApprovalStatus, "Rejected", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    bool wasDeducted = string.Equals(entry.ApprovalStatus, "Approved", StringComparison.OrdinalIgnoreCase) ||
                                       string.IsNullOrEmpty(entry.ApprovalStatus);

                    entry.ApprovalStatus = "Returned";
                    entry.ApprovedBy = username;
                    entry.ApprovedAt = UPMS.Web.Helpers.TimeHelper.Now;

                    if (!string.IsNullOrWhiteSpace(reason))
                    {
                        entry.ActionNote = string.IsNullOrWhiteSpace(entry.ActionNote)
                            ? $"[RETURN: {reason.Trim()}]"
                            : $"{entry.ActionNote} [RETURN: {reason.Trim()}]";
                    }

                    // 1. Restore stock in MasterData if quantity was previously deducted
                    if (wasDeducted)
                    {
                        MasterData? masterItem = null;
                        if (!string.IsNullOrWhiteSpace(entry.MasterDataId))
                        {
                            masterItem = await _db.MasterDatas.FirstOrDefaultAsync(m => m.Id == entry.MasterDataId && !m.IsDeleted);
                        }
                        if (masterItem == null && !string.IsNullOrWhiteSpace(entry.PartNumber))
                        {
                            masterItem = await _db.MasterDatas.FirstOrDefaultAsync(m => m.Id == entry.PartNumber && !m.IsDeleted);
                        }

                        if (masterItem != null)
                        {
                            // Restore stock back to MasterData
                            masterItem.CurrentStock = (masterItem.CurrentStock ?? 0) + entry.Qty;
                        }
                    }

                    // 2. Audit log
                    var audit = new AuditLog
                    {
                        TableName = "Barang_Keluar",
                        RecordId = id.ToString(),
                        Action = "RETURN",
                        NewData = JsonSerializer.Serialize(entry),
                        ChangedBy = username,
                        ChangedAt = UPMS.Web.Helpers.TimeHelper.Now
                    };
                    _db.AuditLogs.Add(audit);

                    await _db.SaveChangesAsync();
                    await transaction.CommitAsync();
                    return true;
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }

        public async Task<List<BarangKeluar>> GetPendingApprovalsAsync()
        {
            return await _db.BarangKeluars
                .Where(b => b.ApprovalStatus == "Pending")
                .OrderByDescending(b => b.CreatedAt)
                .AsNoTracking()
                .ToListAsync();
        }

        public async Task<PagedResult<BarangKeluar>> GetBarangKeluarHistoryAsync(int? year, DateTime? startDate = null, DateTime? endDate = null, string? search = null, int page = 1, int pageSize = 50, string? line = null)
        {
            var query = _db.BarangKeluars
                .Where(b => b.ApprovalStatus == null || b.ApprovalStatus == "Approved")
                .AsNoTracking();

            if (year.HasValue && year.Value > 0)
            {
                query = query.Where(b => b.Tanggal.Year == year.Value);
            }

            if (startDate.HasValue)
            {
                var start = startDate.Value.Date;
                query = query.Where(b => b.Tanggal >= start);
            }

            if (endDate.HasValue)
            {
                var end = endDate.Value.Date.AddDays(1).AddTicks(-1);
                query = query.Where(b => b.Tanggal <= end);
            }

            if (!string.IsNullOrWhiteSpace(line))
            {
                string lineTerm = line.Trim().ToLower();
                query = query.Where(b => b.Line != null && (
                    b.Line.ToLower() == lineTerm ||
                    b.Line.ToLower().Trim() == lineTerm ||
                    b.Line.ToLower().StartsWith(lineTerm + ",") ||
                    b.Line.ToLower().EndsWith("," + lineTerm) ||
                    b.Line.ToLower().Contains("," + lineTerm + ",") ||
                    b.Line.ToLower().Contains("," + lineTerm + " ") ||
                    b.Line.ToLower().Contains(", " + lineTerm + ",") ||
                    b.Line.ToLower().Contains(", " + lineTerm) ||
                    b.Line.ToLower().StartsWith(lineTerm + "/") ||
                    b.Line.ToLower().EndsWith("/" + lineTerm) ||
                    b.Line.ToLower().Contains("/" + lineTerm + "/") ||
                    b.Line.ToLower().StartsWith(lineTerm + ";") ||
                    b.Line.ToLower().EndsWith(";" + lineTerm) ||
                    b.Line.ToLower().Contains(";" + lineTerm + ";") ||
                    b.Line.ToLower().Contains(";" + lineTerm + " ") ||
                    b.Line.ToLower().Contains("; " + lineTerm)
                ));
            }

            foreach (var term in SearchHelper.SplitTerms(search))
            {
                var t = term;
                var tc = SearchHelper.CompactToken(term);
                var matchingMachineIds = await _db.MachineMasters
                    .AsNoTracking()
                    .Where(m =>
                        m.MachineCode.ToLower().Contains(t) ||
                        m.MachineName.ToLower().Contains(t) ||
                        (m.Line != null && m.Line.ToLower().Contains(t)) ||
                        (m.Area != null && m.Area.ToLower().Contains(t)))
                    .Select(m => m.Id)
                    .ToListAsync();

                query = query.Where(b =>
                    b.ItemName.ToLower().Contains(t) ||
                    (b.Bin != null && b.Bin.ToLower().Contains(t)) ||
                    (b.PartNumber != null && b.PartNumber.ToLower().Contains(t)) ||
                    (b.MasterDataId != null && b.MasterDataId.ToLower().Contains(t)) ||
                    (b.Pic != null && b.Pic.ToLower().Contains(t)) ||
                    (b.Line != null && b.Line.ToLower().Contains(t)) ||
                    (b.MaintenanceType != null && b.MaintenanceType.ToLower().Contains(t)) ||
                    (b.ApprovalStatus != null && b.ApprovalStatus.ToLower().Contains(t)) ||
                    (b.ApprovedBy != null && b.ApprovedBy.ToLower().Contains(t)) ||
                    (b.ActionNote != null && b.ActionNote.ToLower().Contains(t)) ||
                    b.Qty.ToString().Contains(t) ||
                    (b.UnitPrice != null && b.UnitPrice.Value.ToString().Contains(t)) ||
                    (b.TotalCost != null && b.TotalCost.Value.ToString().Contains(t)) ||
                    (b.MachineId.HasValue && matchingMachineIds.Contains(b.MachineId.Value)) ||
                    (tc.Length >= 2 && (
                        (b.Bin != null && b.Bin.Replace("-", "").Replace(" ", "").Replace("_", "").Replace("/", "").Replace(".", "").ToLower().Contains(tc)) ||
                        (b.PartNumber != null && b.PartNumber.Replace("-", "").Replace(" ", "").Replace("_", "").Replace("/", "").Replace(".", "").ToLower().Contains(tc)) ||
                        (b.MasterDataId != null && b.MasterDataId.Replace("-", "").Replace(" ", "").Replace("_", "").Replace("/", "").Replace(".", "").ToLower().Contains(tc))
                    ))
                );
            }

            int totalCount = await query.CountAsync();
            var items = await query
                .OrderByDescending(b => b.Tanggal)
                .ThenByDescending(b => b.CreatedAt)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            return new PagedResult<BarangKeluar>
            {
                Items = items,
                TotalCount = totalCount,
                PageNumber = page,
                PageSize = pageSize
            };
        }

        private async Task UpdateMasterDataMachineAndLineAsync(MasterData masterItem, string? line, int? machineId, string username)
        {
            if (masterItem == null) return;

            bool updated = false;

            if (!string.IsNullOrWhiteSpace(line))
            {
                string newCleanLine = line.Trim();
                if (string.IsNullOrWhiteSpace(masterItem.Line) || masterItem.Line == "-" || masterItem.Line.Equals("GENERAL", StringComparison.OrdinalIgnoreCase))
                {
                    masterItem.Line = newCleanLine;
                    updated = true;
                }
                else
                {
                    var existingParts = masterItem.Line.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList();
                    if (!existingParts.Contains(newCleanLine, StringComparer.OrdinalIgnoreCase))
                    {
                        masterItem.Line = $"{masterItem.Line}, {newCleanLine}";
                        updated = true;
                    }
                }
            }

            if (machineId.HasValue && machineId.Value > 0)
            {
                var machine = await _db.MachineMasters.FirstOrDefaultAsync(m => m.Id == machineId.Value);
                if (machine != null && !string.IsNullOrWhiteSpace(machine.MachineName))
                {
                    string newMachineName = machine.MachineName.Trim();
                    if (string.IsNullOrWhiteSpace(masterItem.Machine) || masterItem.Machine == "-" || masterItem.Machine.Equals("GENERAL", StringComparison.OrdinalIgnoreCase) || !masterItem.Machine.Equals(newMachineName, StringComparison.OrdinalIgnoreCase))
                    {
                        masterItem.Machine = newMachineName;
                        updated = true;
                    }
                }
            }

            if (updated)
            {
                masterItem.LastUpdatedBy = string.IsNullOrWhiteSpace(username) ? "system" : username;
            }
        }
    }
}
