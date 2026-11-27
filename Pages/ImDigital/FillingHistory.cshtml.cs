using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PPI.IM.Infrastructure.Repositories;

namespace PPI.IM.WebApi.Pages
{
    [Authorize]
    public class FillingHistoryModel : PageModel
    {
        private readonly ImRepository _imRepo;

        public FillingHistoryModel(ImRepository imRepo)
        {
            _imRepo = imRepo;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            var role = User.FindFirst(ClaimTypes.Role)?.Value ?? "USER";
            var allowedDivisions = User.FindFirst("AllowedDivisions")?.Value?
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                ?? Array.Empty<string>();

            bool isAdmin = role.Equals("ADMIN", StringComparison.OrdinalIgnoreCase);
            bool hasAccess = isAdmin || allowedDivisions.Any(d =>
                d.Equals("HISTORI PENGISIAN", StringComparison.OrdinalIgnoreCase) ||
                d.Equals("FILLING HISTORY", StringComparison.OrdinalIgnoreCase));

            if (!hasAccess)
            {
                return Redirect("/im-digital/dashboard");
            }

            ViewData["ActiveMenu"] = "FILLING HISTORY";

            // Load pending counts for sidebar
            var pendingCounts = await _imRepo.GetDivisionPendingCountsAsync();
            ViewData["PendingCounts"] = pendingCounts;

            return Page();
        }
    }
}
