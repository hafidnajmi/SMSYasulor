using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;

namespace UPMS.Web.Controllers
{
    [AllowAnonymous]
    public class PortalController : Controller
    {
        private readonly IConfiguration _configuration;

        public PortalController(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        [HttpGet]
        public IActionResult Index()
        {
            ViewData["StpUrl"] = _configuration["StpYasulor:Url"] ?? "/stp";
            return View();
        }
    }
}

