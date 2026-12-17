using ClearStore.Data;
using ClearStore.Security;
using ClearStore.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ClearStore.Controllers
{
    /// <summary>Admin &gt; FedEx: credentials (secret encrypted), account, ship-from address, service.</summary>
    [Authorize(Policy = Policies.Settings)]
    [Route("admin/fedex")]
    public class FedExSettingsController : Controller
    {
        private readonly FedExService _fedex;
        private readonly StoreContext _context;
        private readonly AuditService _audit;

        public FedExSettingsController(FedExService fedex, StoreContext context, AuditService audit)
        {
            _fedex = fedex; _context = context; _audit = audit;
        }

        [HttpGet("")]
        public async Task<IActionResult> Index()
        {
            ViewBag.Notice = TempData["Notice"];
            ViewBag.Error = TempData["Error"];
            return View(await _fedex.GetConfigAsync());
        }

        [HttpPost("")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Save(FedExConfig model, string? clientSecret)
        {
            await _fedex.SaveConfigAsync(model, clientSecret, _audit.CurrentUser);
            // never log the secret itself
            _audit.Add("FedEx", null, "Settings changed", string.IsNullOrWhiteSpace(clientSecret) ? "secret unchanged" : "secret replaced");
            await _context.SaveChangesAsync();
            TempData["Notice"] = "FedEx settings saved.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost("test")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Test()
        {
            var cfg = await _fedex.GetConfigAsync();
            try
            {
                await _fedex.TestAsync(cfg);
                TempData["Notice"] = $"Connected to FedEx ({cfg.Environment}) – the API key and secret are valid.";
            }
            catch (FedExException ex) { TempData["Error"] = ex.Message; }
            catch (HttpRequestException ex) { TempData["Error"] = "Couldn't reach FedEx: " + ex.Message; }
            return RedirectToAction(nameof(Index));
        }
    }
}
