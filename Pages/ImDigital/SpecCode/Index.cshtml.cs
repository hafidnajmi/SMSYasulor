using Dapper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PPI.IM.Infrastructure.Data;
using PPI.IM.Infrastructure.Repositories;
using PPI.IM.WebApi.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

namespace PPI.IM.WebApi.Pages.SpecCode
{
    public class IndexModel : PageModel
    {
        private readonly DbConnectionFactory _dbFactory;
        private readonly ImRepository _imRepo;

        public IndexModel(DbConnectionFactory dbFactory, ImRepository imRepo)
        {
            _dbFactory = dbFactory;
            _imRepo = imRepo;
        }

        public class SpecCodeItemViewModel
        {
            public int Id { get; set; }
            public string SpecCode { get; set; } = string.Empty;
            public string? SpecName { get; set; }
            public string? FgCodes { get; set; }
            public string? A6DataJson { get; set; }
            public string? A7DataJson { get; set; }
            public string? PalletPdfName { get; set; }
            public string? PalletPdfPath { get; set; }
            public long? PalletPdfSize { get; set; }
            public string? FgSpecPdfName { get; set; }
            public string? FgSpecPdfPath { get; set; }
            public long? FgSpecPdfSize { get; set; }
            public string? CreatedBy { get; set; }
            public DateTime? UpdatedAt { get; set; }

            public List<string> FgList => string.IsNullOrWhiteSpace(FgCodes)
                ? new List<string>()
                : FgCodes.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                         .Select(x => x.Trim().ToUpper())
                         .Where(x => !string.IsNullOrEmpty(x))
                         .Distinct()
                         .ToList();

            public bool HasA6 => !string.IsNullOrWhiteSpace(A6DataJson) && A6DataJson.Trim() != "{}" && A6DataJson.Trim() != "[]";
            
            public int A7Count
            {
                get
                {
                    if (string.IsNullOrWhiteSpace(A7DataJson)) return 0;
                    try
                    {
                        var arr = System.Text.Json.JsonDocument.Parse(A7DataJson).RootElement;
                        if (arr.ValueKind == System.Text.Json.JsonValueKind.Array) return arr.GetArrayLength();
                        return 1;
                    }
                    catch { return 0; }
                }
            }

            public bool HasPalletPdf => !string.IsNullOrWhiteSpace(PalletPdfName) || !string.IsNullOrWhiteSpace(PalletPdfPath);
            public bool HasFgSpecPdf => !string.IsNullOrWhiteSpace(FgSpecPdfName) || !string.IsNullOrWhiteSpace(FgSpecPdfPath);
        }

        public List<SpecCodeItemViewModel> SpecMasters { get; set; } = new();
        public bool IsAdmin { get; set; }
        public string CurrentUsername { get; set; } = "USER";

        public async Task<IActionResult> OnGetAsync()
        {
            if (!User.Identity?.IsAuthenticated ?? true)
            {
                return Redirect("/im-digital/login");
            }

            IsAdmin = DivisionSheetSupport.IsUserAdmin(User);
            CurrentUsername = User.Identity?.Name ?? "USER";

            ViewData["ActiveMenu"] = "INPUT SPEC CODE";
            ViewData["Title"] = "Master Database Spec Code (POLE)";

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
                           fg_codes AS FgCodes, a6_data_json AS A6DataJson, 
                           a7_data_json AS A7DataJson,
                           pallet_pdf_name AS PalletPdfName,
                           pallet_pdf_path AS PalletPdfPath,
                           pallet_pdf_size AS PalletPdfSize,
                           fg_spec_pdf_name AS FgSpecPdfName,
                           fg_spec_pdf_path AS FgSpecPdfPath,
                           fg_spec_pdf_size AS FgSpecPdfSize,
                           created_by AS CreatedBy, 
                           updated_at AS UpdatedAt
                    FROM ppi_spec_code_masters
                    ORDER BY updated_at DESC;";

                SpecMasters = (await conn.QueryAsync<SpecCodeItemViewModel>(sql)).ToList();
            }
            catch (Exception ex)
            {
                SpecMasters = new List<SpecCodeItemViewModel>();
            }

            return Page();
        }
    }
}
