using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PPI.IM.Domain.Entities;
using PPI.IM.Infrastructure.Repositories;

namespace PPI.IM.WebApi.Pages.Admin
{
    [ValidateAntiForgeryToken]
    public class UsersModel : PageModel
    {
        private readonly UserRepository _userRepo;

        public UsersModel(UserRepository userRepo)
        {
            _userRepo = userRepo;
        }

        public List<User> UsersList { get; set; } = new();
        public int TotalCount => UsersList.Count;
        public int ActiveCount => UsersList.Count(u => u.IsActive == 1);
        public int LockedCount => UsersList.Count(u => u.IsLocked == 1);
        public int DisabledCount => UsersList.Count(u => u.IsActive == 0);

        public async Task<IActionResult> OnGetAsync()
        {
            // RBAC Check: Hanya ADMIN yang berhak mengakses User Management
            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            if (!string.Equals(role, "ADMIN", StringComparison.OrdinalIgnoreCase))
            {
                return Redirect("/im-digital/dashboard");
            }

            var users = await _userRepo.GetAllUsersAsync();
            foreach (var u in users)
            {
                u.Password = string.Empty; // Zero out password hash to eliminate any model exposure
            }
            UsersList = users.ToList();

            return Page();
        }
    }
}
