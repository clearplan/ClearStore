using ClearStore.Data;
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

        public async Task<IActionResult> Index()
        {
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
                    Status = o.StatusCategory != null ? o.StatusCategory.Name : "Pending",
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
                o.Status,
                o.Recipient,
                $"{o.Address}, {o.City}, {o.State?.Trim()} {o.ZipCode}",
                items.Where(i => i.ProductCartId == o.ProductCartId)
                     .Select(i => new MyOrderLine(i.Name ?? "", i.Size?.Trim(), i.Color?.Trim(), i.Qty))
                     .ToList())).ToList();

            return View(rows);
        }
    }
}
