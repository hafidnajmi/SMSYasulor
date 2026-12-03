using Dapper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PPI.IM.Infrastructure.Data;
using PPI.IM.Infrastructure.Repositories;
using PPI.IM.WebApi.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace PPI.IM.WebApi.Pages.SpecCode
{
    public class PdfListModel : PageModel
    {
        private readonly DbConnectionFactory _dbFactory;
        private readonly ImRepository _imRepo;

        public PdfListModel(DbConnectionFactory dbFactory, ImRepository imRepo)
        {
            _dbFactory = dbFactory;
            _imRepo = imRepo;
        }

        public class SpecPdfItemViewModel
        {
            public int Id { get; set; }
            public string SpecCode { get; set; } = string.Empty;
            public string? SpecName { get; set; }
            public string? FgCodes { get; set; }
            public string? PalletPdfName { get; set; }
            public string? PalletPdfPath { get; set; }
            public long? PalletPdfSize { get; set; }
            public string? FgSpecPdfName { get; set; }
            public string? FgSpecPdfPath { get; set; }
            public long? FgSpecPdfSize { get; set; }
            public DateTime? UpdatedAt { get; set; }

            public List<string> FgList => string.IsNullOrWhiteSpace(FgCodes)
                ? new List<string>()
                : FgCodes.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                         .Select(x => x.Trim().ToUpper())
                         .Where(x => !string.IsNullOrEmpty(x))
                         .Distinct()
                         .ToList();

            public bool HasPalletPdf => !string.IsNullOrWhiteSpace(PalletPdfName) || !string.IsNullOrWhiteSpace(PalletPdfPath);
            public bool HasFgSpecPdf => !string.IsNullOrWhiteSpace(FgSpecPdfName) || !string.IsNullOrWhiteSpace(FgSpecPdfPath);

            public int PdfCount => (HasPalletPdf ? 1 : 0) + (HasFgSpecPdf ? 1 : 0);

            public static string FormatSize(long? bytes)
            {
                if (!bytes.HasValue || bytes.Value <= 0) return string.Empty;
                if (bytes.Value < 1024) return $"{bytes.Value} B";
                if (bytes.Value < 1024 * 1024) return $"{bytes.Value / 1024.0:0.#} KB";
                return $"{bytes.Value / (1024.0 * 1024.0):0.##} MB";
            }
        }

        public List<SpecPdfItemViewModel> SpecMasters { get; set; } = new();
        public bool IsAdmin { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!User.Identity?.IsAuthenticated ?? true)
            {
                return Redirect("/im-digital/login");
            }

            IsAdmin = DivisionSheetSupport.IsUserAdmin(User);
            ViewData["ActiveMenu"] = "SPEC CODE & PDF";
            ViewData["Title"] = "Daftar Spec Code & Dokumen PDF";

            // Load sidebar counts
            try
            {
                var pendingCounts = await _imRepo.GetDivisionPendingCountsAsync();
                ViewData["PendingCounts"] = pendingCounts;
            }
            catch {}

            // Load Spec Code Masters
            try
            {
                using var conn = await _dbFactory.OpenConnectionWithRetryAsync();
                const string sql = @"
                    SELECT id, spec_code AS SpecCode, spec_name AS SpecName,
                           fg_codes AS FgCodes,
                           pallet_pdf_name AS PalletPdfName, pallet_pdf_path AS PalletPdfPath, pallet_pdf_size AS PalletPdfSize,
                           fg_spec_pdf_name AS FgSpecPdfName, fg_spec_pdf_path AS FgSpecPdfPath, fg_spec_pdf_size AS FgSpecPdfSize,
                           updated_at AS UpdatedAt
                    FROM ppi_spec_code_masters
                    ORDER BY updated_at DESC;";

                SpecMasters = (await conn.QueryAsync<SpecPdfItemViewModel>(sql)).ToList();
            }
            catch
            {
                SpecMasters = new List<SpecPdfItemViewModel>();
            }

            return Page();
        }
    }
}

