using ClearStore.Data;
using ClearStore.Models;
using ClearStore.Security;
using ClearStore.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ClearStore.Controllers
{
    /// <summary>Admin &gt; Notifications: who receives which store email.</summary>
    [Authorize(Policy = Policies.Settings)]
    [Route("admin/notifications")]
    public class NotificationsController : Controller
    {
        private readonly StoreContext _context;
        private readonly AuditService _audit;

        public NotificationsController(StoreContext context, AuditService audit)
        {
            _context = context;
            _audit = audit;
        }

        [HttpGet("")]
        public async Task<IActionResult> Index()
        {
            ViewBag.Notice = TempData["Notice"];
            ViewBag.Error = TempData["Error"];
            var routes = await _context.NotificationRoutes.AsNoTracking().OrderBy(r => r.RecipientType).ThenBy(r => r.Label ?? r.Recipient).ToListAsync();
            return View(routes);
        }

        [HttpPost("add")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Add(string eventType, string recipientType, string recipient, string? label)
        {
            recipient = (recipient ?? "").Trim();
            if (!NotificationEvents.All.Any(e => e.Key == eventType) || (recipientType != "Address" && recipientType != "Group") || recipient.Length == 0)
            {
                TempData["Error"] = "Choose an event, a recipient type and enter the recipient.";
                return RedirectToAction(nameof(Index));
            }
            if (recipientType == "Address" && !recipient.Contains('@'))
            {
                TempData["Error"] = "Enter a valid email address.";
                return RedirectToAction(nameof(Index));
            }
            if (recipientType == "Group" && !Guid.TryParse(recipient, out _))
            {
                TempData["Error"] = "For an Entra group, enter its Object ID (a GUID).";
                return RedirectToAction(nameof(Index));
            }
            if (await _context.NotificationRoutes.AnyAsync(r => r.EventType == eventType && r.RecipientType == recipientType && r.Recipient == recipient))
            {
                TempData["Error"] = "That recipient is already on this event.";
                return RedirectToAction(nameof(Index));
            }

            _context.NotificationRoutes.Add(new NotificationRoute
            {
                EventType = eventType,
                RecipientType = recipientType,
                Recipient = recipient,
                Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim(),
                AddedBy = _audit.CurrentUser
            });
            _audit.Add("NotificationRoute", eventType, "Added", $"{recipientType}: {recipient}");
            await _context.SaveChangesAsync();
            TempData["Notice"] = "Recipient added.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost("toggle/{id:int}")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Toggle(int id)
        {
            var route = await _context.NotificationRoutes.FindAsync(id);
            if (route == null) return NotFound();
            route.IsActive = !route.IsActive;
            _audit.Add("NotificationRoute", route.EventType, route.IsActive ? "Enabled" : "Disabled", $"{route.RecipientType}: {route.Recipient}");
            await _context.SaveChangesAsync();
            return RedirectToAction(nameof(Index));
        }

        [HttpPost("remove/{id:int}")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Remove(int id)
        {
            var route = await _context.NotificationRoutes.FindAsync(id);
            if (route == null) return NotFound();
            _context.NotificationRoutes.Remove(route);
            _audit.Add("NotificationRoute", route.EventType, "Removed", $"{route.RecipientType}: {route.Recipient}");
            await _context.SaveChangesAsync();
            TempData["Notice"] = "Recipient removed.";
            return RedirectToAction(nameof(Index));
        }
    }
}
