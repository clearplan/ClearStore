using ClearStore.Data;
using ClearStore.Models;
using ClearStore.Security;
using ClearStore.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ClearStore.Controllers
{
    /// <summary>JNI (vendor) reconciliation: tag ordered vendor items with the vendor's invoice number.</summary>
    [Authorize(Policy = Policies.Invoices)]
    [Route("vendor-items")]
    public class VendorItemsController : Controller
    {
        private const int PageSize = 200;
        private readonly StoreContext _context;
        private readonly AuditService _audit;
        private readonly SettingsService _settings;

        public VendorItemsController(StoreContext context, AuditService audit, SettingsService settings)
        {
            _settings = settings;
            _context = context;
            _audit = audit;
        }

        private static readonly int[] Billable = { OrderStatus.Approved, OrderStatus.Complete };

        private IQueryable<VendorLine> Lines() =>
            from pi in _context.ProductItems.AsNoTracking()
            where pi.ProductInventory != null && pi.ProductInventory.ProductOffice != null && pi.ProductInventory.ProductOffice.IsVendor
            join o in _context.ProductOrders.AsNoTracking() on pi.ProductCartId equals o.ProductCartId
            where o.StatusId != null && Billable.Contains(o.StatusId.Value)
            select new VendorLine
            {
                ItemId = pi.ProductItemId,
                OrderId = o.ProductOrderId,
                OrderDate = o.CreatedDate,
                Recipient = o.Recipient,
                IsLegacyOrder = o.IsLegacy,
                Product = pi.Product != null ? pi.Product.Name : "(removed product)",
                Size = pi.ProductSize != null ? pi.ProductSize.Name : null,
                Color = pi.ProductColor != null ? pi.ProductColor.Name : null,
                Qty = pi.Quantity ?? 0,
                SentDate = o.VendorSentDate,
                Invoice = pi.VendorInvoice,
                InvoicedBy = pi.VendorInvoicedBy,
                InvoicedDate = pi.VendorInvoicedDate
            };

        [HttpGet("")]
        public async Task<IActionResult> Index(string view = "open", string? q = null, int page = 1)
        {
            var query = Lines();
            // Open queue: new-workflow orders without an invoice. Legacy orders are history-only.
            if (view != "history") query = query.Where(l => l.Invoice == null && !l.IsLegacyOrder);

            if (!string.IsNullOrWhiteSpace(q))
            {
                q = q.Trim();
                query = query.Where(l => (l.Invoice != null && l.Invoice.Contains(q)) || l.Product.Contains(q)
                                         || (l.Recipient != null && l.Recipient.Contains(q))
                                         || l.OrderId.ToString() == q.TrimStart('#'));
            }

            var total = await query.CountAsync();
            if (page < 1) page = 1;
            var rows = await query.OrderBy(l => view == "history" ? 0 : 1).ThenByDescending(l => l.OrderId).ThenBy(l => l.ItemId)
                .Skip((page - 1) * PageSize).Take(PageSize).ToListAsync();

            var openCount = await Lines().CountAsync(l => l.Invoice == null && !l.IsLegacyOrder);
            var agingDays = await _settings.GetIntAsync(SettingsService.Keys.VendorUnInvoicedAgingDays);

            return View(new VendorItemsModel
            {
                Rows = rows, View = view == "history" ? "history" : "open", Query = q, Page = page, PageSize = PageSize,
                Total = total, OpenCount = openCount, AgingDays = agingDays,
                Notice = TempData["Notice"] as string, Error = TempData["Error"] as string
            });
        }

        /// <summary>Tag the selected lines with an invoice number (or the legacy code), or clear the tag.</summary>
        [HttpPost("tag")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Tag(int[] itemIds, string? invoice, string mode, string view = "open", string? q = null, int page = 1)
        {
            var back = RedirectToAction(nameof(Index), new { view, q, page });
            if (itemIds == null || itemIds.Length == 0)
            {
                TempData["Error"] = "Select at least one item.";
                return back;
            }

            string? value;
            if (mode == "clear") value = null;
            else if (mode == "legacy") value = VendorInvoices.Legacy;
            else
            {
                value = invoice?.Trim();
                if (string.IsNullOrEmpty(value) || value.Length > 60)
                {
                    TempData["Error"] = "Enter the JNI invoice number (up to 60 characters).";
                    return back;
                }
                if (string.Equals(value, VendorInvoices.Legacy, StringComparison.OrdinalIgnoreCase)) value = VendorInvoices.Legacy;
            }

            // only ever touch vendor lines on billable orders (ids come from the browser)
            var allowed = await Lines().Where(l => itemIds.Contains(l.ItemId)).Select(l => l.ItemId).ToListAsync();
            var user = _audit.CurrentUser;
            var now = DateTime.UtcNow;
            var n = await _context.ProductItems.Where(i => allowed.Contains(i.ProductItemId))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(i => i.VendorInvoice, value)
                    .SetProperty(i => i.VendorInvoicedBy, value == null ? null : user)
                    .SetProperty(i => i.VendorInvoicedDate, value == null ? (DateTime?)null : now));

            _audit.Add("VendorItems", string.Join(",", allowed.Take(20)), value == null ? $"Cleared invoice on {n} line(s)" : $"Tagged {n} line(s) with invoice {value}");
            await _context.SaveChangesAsync();

            TempData["Notice"] = value == null ? $"Cleared the invoice on {n} item(s)." : $"Tagged {n} item(s) with {(value == VendorInvoices.Legacy ? "the legacy code" : "invoice " + value)}.";
            return back;
        }
    }

    public class VendorLine
    {
        public int ItemId { get; set; }
        public int OrderId { get; set; }
        public DateTime? OrderDate { get; set; }
        public string? Recipient { get; set; }
        public bool IsLegacyOrder { get; set; }
        public string Product { get; set; } = "";
        public string? Size { get; set; }
        public string? Color { get; set; }
        public int Qty { get; set; }
        public DateTime? SentDate { get; set; }
        public string? Invoice { get; set; }
        public string? InvoicedBy { get; set; }
        public DateTime? InvoicedDate { get; set; }
    }

    public class VendorItemsModel
    {
        public List<VendorLine> Rows { get; set; } = new();
        public string View { get; set; } = "open";
        public string? Query { get; set; }
        public int Page { get; set; }
        public int PageSize { get; set; }
        public int Total { get; set; }
        public int OpenCount { get; set; }
        public int AgingDays { get; set; }
        public string? Notice { get; set; }
        public string? Error { get; set; }
    }
}
