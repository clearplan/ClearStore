using ClearStore.Data;
using ClearStore.Models;
using ClearStore.Services;
using ClearStore.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace ClearStore.Controllers
{
    /// <summary>The signed-in user's own order history.</summary>
    [Authorize]
    [Route("my-orders")]
    public class MyOrdersController : Controller
    {
        private readonly StoreContext _context;

        public MyOrdersController(StoreContext context)
        {
            _context = context;
        }

        [HttpPost("cancel/{id:int}")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel(int id, [FromServices] OrderWorkflowService workflow)
        {
            var userId = ((ClaimsPrincipal)User).FindFirst("uid")?.Value;
            var result = await workflow.CancelAsync(id, userId);
            TempData[result.Success ? "Notice" : "Error"] = result.Message;
            return RedirectToAction(nameof(Index));
        }

        public async Task<IActionResult> Index()
        {
            ViewBag.Notice = TempData["Notice"];
            ViewBag.Error = TempData["Error"];
            var userId = ((ClaimsPrincipal)User).FindFirst("uid")?.Value;
            var email = ((ClaimsPrincipal)User).FindFirst("preferred_username")?.Value;

            // an order belongs to the user who owned its cart (fall back to the order email for older rows)
            var orders = await _context.ProductOrders
                .AsNoTracking()
                .Where(o => _context.ProductCarts.Any(c => c.ProductCartId == o.ProductCartId && c.UserId == userId)
                            || (email != null && o.Email == email))
                .OrderByDescending(o => o.ProductOrderId)
                .Select(o => new
                {
                    o.ProductOrderId,
                    o.CreatedDate,
                    o.StatusId,
                    o.RejectionNote,
                    o.Recipient,
                    o.Address,
                    o.City,
                    o.State,
                    o.ZipCode,
                    o.ProductCartId
                })
                .ToListAsync();

            var cartIds = orders.Select(o => o.ProductCartId).ToList();
            var items = await _context.ProductItems
                .AsNoTracking()
                .Where(i => cartIds.Contains(i.ProductCartId))
                .Select(i => new
                {
                    i.ProductCartId,
                    Name = i.Product != null ? i.Product.Name : "(removed product)",
                    Size = i.ProductSize != null ? i.ProductSize.Name : null,
                    Color = i.ProductColor != null ? i.ProductColor.Name : null,
                    Qty = i.Quantity ?? 0
                })
                .ToListAsync();

            var rows = orders.Select(o => new MyOrderRow(
                o.ProductOrderId,
                o.CreatedDate,
                OrderStatus.Name(o.StatusId),
                o.Recipient,
                $"{o.Address}, {o.City}, {o.State?.Trim()} {o.ZipCode}",
                items.Where(i => i.ProductCartId == o.ProductCartId)
                     .Select(i => new MyOrderLine(i.Name ?? "", i.Size?.Trim(), i.Color?.Trim(), i.Qty))
                     .ToList(),
                o.StatusId == OrderStatus.Submitted,
                o.RejectionNote)).ToList();

            return View(rows);
        }
    }
}
