using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UPMS.Web.Services;

namespace UPMS.Web.Controllers
{
    [Authorize]
    public class DashboardController : Controller
    {
        private readonly IDashboardService _dashboardService;
        private readonly IBudgetService _budgetService;

        public DashboardController(IDashboardService dashboardService, IBudgetService budgetService)
        {
            _dashboardService = dashboardService;
            _budgetService = budgetService;
        }

        public async Task<IActionResult> Index(int? year = null, int? month = null)
        {
            ViewBag.SelectedYear = year;
            ViewBag.SelectedMonth = month;

            int budgetYear = (year.HasValue && year.Value > 0) ? year.Value : UPMS.Web.Helpers.TimeHelper.Now.Year;

            var kpi = await _dashboardService.GetKpiSummaryAsync(year, month);
            var stockDist = await _dashboardService.GetStockStatusDistributionAsync();
            var costPerLine = await _dashboardService.GetCostPerLineAsync(year, month);
            var topLowStock = await _dashboardService.GetTopLowStockAsync(5);
            var recentLogs = await _dashboardService.GetRecentActivitiesAsync(5);
            var costInsights = await _dashboardService.GetCostInsightsAsync(year, month);
            var budgetSummary = await _budgetService.GetYearSummaryAsync(budgetYear, includeTransactions: false);

            ViewBag.Kpi = kpi;
            ViewBag.StockDist = stockDist;
            ViewBag.CostPerLine = costPerLine;
            ViewBag.TopLowStock = topLowStock;
            ViewBag.RecentLogs = recentLogs;
            ViewBag.CostInsights = costInsights;
            ViewBag.BudgetSummary = budgetSummary;

            return View();
        }

        [HttpGet]
        public async Task<IActionResult> GetCostPerLineChartData(int? year, int? month)
        {
            var data = await _dashboardService.GetCostPerLineAsync(year, month);
            return Json(data);
        }
    }
}
