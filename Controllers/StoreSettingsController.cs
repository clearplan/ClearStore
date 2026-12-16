using ClearStore.Data;
using ClearStore.Security;
using ClearStore.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ClearStore.Controllers
{
    /// <summary>Admin &gt; Settings, plus the activity (audit) log.</summary>
    [Authorize(Policy = Policies.Settings)]
    [Route("admin/settings")]
    public class StoreSettingsController : Controller
    {
        private readonly StoreContext _context;
        private readonly SettingsService _settings;
        private readonly AuditService _audit;

        public StoreSettingsController(StoreContext context, SettingsService settings, AuditService audit)
        {
            _context = context;
            _settings = settings;
            _audit = audit;
        }

        [HttpGet("")]
        public async Task<IActionResult> Index()
        {
            ViewBag.Notice = TempData["Notice"];
            ViewBag.Error = TempData["Error"];
            var values = new Dictionary<string, string>();
            foreach (var d in SettingsService.Definitions) values[d.Key] = await _settings.GetAsync(d.Key);
            ViewBag.Values = values;
            return View(SettingsService.Definitions);
        }

        [HttpPost("")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Save(IFormCollection form)
        {
            var changes = new List<string>();
            foreach (var d in SettingsService.Definitions)
            {
                var value = (form[d.Key].ToString() ?? "").Trim();
                if (d.Type == "number" && !decimal.TryParse(value, out var n))
                {
                    TempData["Error"] = $"{d.Title} must be a number.";
                    return RedirectToAction(nameof(Index));
                }
                if (d.Type == "number" && decimal.Parse(value) < 0)
                {
                    TempData["Error"] = $"{d.Title} can't be negative.";
                    return RedirectToAction(nameof(Index));
                }

                var current = await _settings.GetAsync(d.Key);
                if (current != value)
                {
                    await _settings.SetAsync(d.Key, value, _audit.CurrentUser);
                    changes.Add($"{d.Key}: {current} -> {value}");
                }
            }

            if (changes.Count > 0)
            {
                _audit.Add("StoreSetting", null, "Changed", string.Join("; ", changes));
                await _context.SaveChangesAsync();
            }

            TempData["Notice"] = changes.Count > 0 ? "Settings saved." : "No changes.";
            return RedirectToAction(nameof(Index));
        }

        [HttpGet("activity")]
        public async Task<IActionResult> Activity()
        {
            var rows = await _context.AuditLogs.AsNoTracking().OrderByDescending(a => a.AuditLogId).Take(200).ToListAsync();
            return View(rows);
        }
    }
}
