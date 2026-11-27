using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PPI.IM.Application.Services;

namespace PPI.IM.WebApi.Pages
{
    [ValidateAntiForgeryToken]
    public class LoginModel : PageModel
    {
        private readonly AuthService _authService;

        public LoginModel(AuthService authService)
        {
            _authService = authService;
        }

        [BindProperty]
        public string Username { get; set; } = string.Empty;

        [BindProperty]
        public string Password { get; set; } = string.Empty;

        public string? ErrorMessage { get; set; }

        public IActionResult OnGet(string? returnUrl = null)
        {
            // If already authenticated, redirect to dashboard
            if (User.Identity?.IsAuthenticated == true)
            {
                return Redirect(GetTargetUrl(User));
            }

            return Page();
        }

        public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
        {
            if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrWhiteSpace(Password))
            {
                ErrorMessage = "Username dan password wajib diisi.";
                return Page();
            }

            var (success, message, session) = await _authService.LoginAsync(Username.Trim(), Password);

            if (!success || session == null)
            {
                ErrorMessage = message;
                return Page();
            }

            // Create Claims for International Standard Secure Cookie Authentication
            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, session.Id.ToString()),
                new Claim(ClaimTypes.Name, session.Username),
                new Claim(ClaimTypes.GivenName, session.FullName ?? session.Username),
                new Claim(ClaimTypes.Role, session.Role ?? "USER"),
                new Claim("AllowedDivisions", string.Join(",", session.AllowedDivisions))
            };

            var claimsIdentity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            var authProperties = new AuthenticationProperties
            {
                IsPersistent = true,
                ExpiresUtc = DateTimeOffset.UtcNow.AddHours(8)
            };

            await HttpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(claimsIdentity),
                authProperties);

            // Set simple client cookie for unified frontend compatibility
            Response.Cookies.Append("im_user_name", session.FullName ?? session.Username, new CookieOptions
            {
                HttpOnly = false,
                SameSite = SameSiteMode.Lax,
                Expires = DateTimeOffset.UtcNow.AddHours(8)
            });

            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
            {
                return Redirect(returnUrl);
            }

            return Redirect(DetermineDefaultRoute(session.AllowedDivisions, session.Role));
        }

        private string DetermineDefaultRoute(List<string> allowed, string? role)
        {
            if (string.Equals(role, "ADMIN", StringComparison.OrdinalIgnoreCase) || allowed.Contains("LAUNCH CO"))
            {
                return "/im-digital/dashboard";
            }

            if (allowed.Contains("LIHAT IM") || allowed.Contains("DATA IM"))
            {
                return "/im-digital/dashboard/divisions/DATA IM";
            }

            if (allowed.Contains("HISTORI PENGISIAN"))
            {
                return "/im-digital/dashboard/filling-history";
            }
            if (allowed.Contains("UP"))
            {
                return "/im-digital/dashboard/divisions/UP";
            }
            if (allowed.Contains("POLE"))
            {
                return "/im-digital/dashboard/divisions/POLE";
            }
            if (allowed.Contains("MSC ADM"))
            {
                return "/im-digital/dashboard/divisions/MSC ADM";
            }
            if (allowed.Contains("IQ"))
            {
                return "/im-digital/dashboard/divisions/IQ";
            }
            if (allowed.Contains("INPUT SPEC CODE"))
            {
                return "/im-digital/dashboard/spec-code";
            }
            if (allowed.Contains("SPEC CODE & PDF"))
            {
                return "/im-digital/dashboard/spec-code-pdf";
            }
            if (allowed.Contains("UP FILLING SPV"))
            {
                return "/im-digital/dashboard/divisions/UP FILLING SPV";
            }
            if (allowed.Contains("UP FILLING MANAGER"))
            {
                return "/im-digital/dashboard/divisions/UP FILLING MANAGER";
            }
            if (allowed.Contains("PACKAGING & POLE"))
            {
                return "/im-digital/dashboard/divisions/PACKAGING & POLE";
            }
            if (allowed.Contains("HEAD LAB"))
            {
                return "/im-digital/dashboard/divisions/HEAD LAB";
            }
            if (allowed.Contains("SETTINGS"))
            {
                return "/im-digital/dashboard/admin/users";
            }

            return "/im-digital/dashboard";
        }

        private string GetTargetUrl(ClaimsPrincipal principal)
        {
            var role = principal.FindFirst(ClaimTypes.Role)?.Value;
            var allowed = principal.FindFirst("AllowedDivisions")?.Value?.Split(',') ?? Array.Empty<string>();
            return DetermineDefaultRoute(allowed.ToList(), role);
        }
    }
}

