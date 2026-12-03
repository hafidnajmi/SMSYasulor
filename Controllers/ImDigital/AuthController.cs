using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using PPI.IM.Application.Services;
using PPI.IM.Domain.Models;

namespace PPI.IM.WebApi.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class AuthController : ControllerBase
    {
        private readonly AuthService _authService;

        public AuthController(AuthService authService)
        {
            _authService = authService;
        }

        public class LoginRequest
        {
            public string Username { get; set; } = string.Empty;
            public string Password { get; set; } = string.Empty;
        }

        [HttpPost("login")]
        public async Task<IActionResult> Login([FromBody] LoginRequest request)
        {
            var (success, message, session) = await _authService.LoginAsync(request.Username, request.Password);

            if (!success)
            {
                return BadRequest(new { Message = message });
            }

            // In a real production app, generate JWT token here.
            // For now, we return the session object as proof of concept.
            return Ok(new
            {
                Message = "Login berhasil",
                User = new
                {
                    Id = session?.Id,
                    Username = session?.Username,
                    FullName = session?.FullName,
                    Role = session?.Role,
                    AllowedDivisions = session?.AllowedDivisions
                }
            });
        }

        public class VerifyPasswordRequest
        {
            public string Password { get; set; } = string.Empty;
        }

        [Authorize]
        [HttpPost("verify-password")]
        public async Task<IActionResult> VerifyCurrentPassword([FromBody] VerifyPasswordRequest? request)
        {
            var username = User.Identity?.Name?.Trim();
            if (string.IsNullOrWhiteSpace(username))
            {
                return Unauthorized(new { success = false, message = "Sesi login tidak valid." });
            }

            var password = request?.Password ?? string.Empty;
            if (string.IsNullOrWhiteSpace(password))
            {
                return Ok(new { success = false, message = "Masukkan password akun yang sedang login." });
            }

            var (success, message, userFound) = await _authService.VerifyUserPasswordAsync(username, password);
            if (success)
            {
                return Ok(new { success = true });
            }

            // Fallback for UPMS SSO accounts authenticated via UpmsDbContext
            if (!userFound)
            {
                var upmsAuth = HttpContext.RequestServices.GetService<UPMS.Web.Services.IAuthService>();
                if (upmsAuth != null)
                {
                    var validUser = await upmsAuth.ValidateUserAsync(username, password);
                    if (validUser != null)
                    {
                        return Ok(new { success = true });
                    }
                }
            }

            return Ok(new { success = false, message });
        }
    }
}
