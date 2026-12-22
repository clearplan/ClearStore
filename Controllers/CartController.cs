using ClearStore.Data;
using ClearStore.Models;
using ClearStore.Models.Dto;
using ClearStore.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Graph;
using Microsoft.Identity.Web;
using System.Security.Claims;
using System.Threading.Tasks;

namespace ClearStore.Controllers
{
    [AuthorizeForScopes(ScopeKeySection = "MicrosoftGraph:Scopes")]
    public class CartController : Controller
    {
        private readonly StoreContext _context;
        private readonly GraphServiceClient _client;

        public CartController(StoreContext context, GraphServiceClient client)
        {
            _context = context;
            _client = client;
        }

        private string? CurrentUserId => ((ClaimsPrincipal)User).FindFirst("uid")?.Value;

        private async Task<(ProductItem? item, int max)> FindOwnOpenItemAsync(int id)
        {
            var item = await _context.ProductItems
                .Include(i => i.ProductCart)
                .FirstOrDefaultAsync(i => i.ProductItemId == id
                                          && i.ProductCart != null
                                          && i.ProductCart.Status == 1
                                          && i.ProductCart.UserId == CurrentUserId);
            if (item == null) return (null, 0);

            var row = await _context.ProductInventory.Include(i => i.ProductOffice)
                .AsNoTracking().FirstOrDefaultAsync(i => i.Id == item.ProductInventoryId);
            return (item, row == null ? 0 : StockService.Orderable(row));
        }

        /// <summary>Remove a line from the user's own open cart (stock is not reserved by carts, so nothing to give back).</summary>
        [HttpDelete("cart/item/{id}")]
        public async Task<IActionResult> RemoveItem(int id)
        {
            var (item, _) = await FindOwnOpenItemAsync(id);
            if (item == null) return NotFound();

            var cartId = item.ProductCartId;
            _context.ProductItems.Remove(item);
            await _context.SaveChangesAsync();

            var remaining = await _context.ProductItems.CountAsync(i => i.ProductCartId == cartId);
            return Ok(new { success = true, totalCartItems = remaining });
        }

        /// <summary>Change the quantity of a line in the user's own open cart (limited by available stock).</summary>
        [HttpPut("cart/item/{id}")]
        public async Task<IActionResult> UpdateItem(int id, [FromQuery] int quantity)
        {
            var (item, max) = await FindOwnOpenItemAsync(id);
            if (item == null) return NotFound();

            if (quantity < 1)
                return BadRequest(new { success = false, message = "Quantity must be at least 1.", max });
            if (quantity > max)
                return BadRequest(new { success = false, message = max > 0 ? $"Only {max} available." : "That item is out of stock.", max });

            item.Quantity = quantity;
            await _context.SaveChangesAsync();
            return Ok(new { success = true, quantity, max });
        }


        public async Task<IActionResult> Index()
        {
            var user = (ClaimsPrincipal)User;
            var userId = user.FindFirst("uid")?.Value;

            var userCart = await _context.ProductCarts
                .Where(d => d.UserId == userId && d.Status == 1)
                .FirstOrDefaultAsync();

            List<ProductDetailDto> cart = new();

            if (userCart != null)
            {
                cart = await _context.ProductItems
                    .Where(pi => pi.ProductCartId == userCart.ProductCartId)
                    .Select(pi => new ProductDetailDto
                    {
                        ProductCartId = pi.ProductCartId,
                        ProductItemId = pi.ProductItemId,
                        ProductId = pi.ProductId,
                        ProductName = pi.Product != null ? pi.Product.Name : null,
                        ProductSizeId = pi.ProductSizeId,
                        SizeName = pi.ProductSize != null ? pi.ProductSize.Name : null,
                        ProductColorId = pi.ProductColorId,
                        ColorName = pi.ProductColor != null ? pi.ProductColor.Name : null,
                        ProductGenderId = pi.ProductGenderId,
                        GenderName = pi.Product != null && pi.Product.ProductGender != null ? pi.Product.ProductGender.Name : null,
                        Quantity = pi.Quantity,
                        ProductInventoryId = pi.ProductInventoryId,
                        Image = _context.ProductImages
                            .Where(d => d.ProductId == pi.ProductId).OrderByDescending(d => d.ProductColorId == pi.ProductColorId).ThenBy(d => d.Id)
                            .Select(i => i.ImageData)
                            .FirstOrDefault(),
                        ImageDetail = _context.ProductImages
                            .Where(d => d.ProductId == pi.ProductId).OrderByDescending(d => d.ProductColorId == pi.ProductColorId).ThenBy(d => d.Id)
                            .Select(i => new ImageDetail
                            {
                                ImageId = i.Id,
                                ImageData = i.ImageData,
                                ImageName = i.ImageName ?? string.Empty
                            })
                            .FirstOrDefault()
                    })
                    .ToListAsync();

                // how many of each line can currently be ordered (stock is not reserved by the cart)
                var rowIds = cart.Where(c => c.ProductInventoryId != null).Select(c => c.ProductInventoryId!.Value).Distinct().ToList();
                var rows = await _context.ProductInventory.Include(i => i.ProductOffice)
                    .AsNoTracking().Where(i => rowIds.Contains(i.Id)).ToListAsync();
                foreach (var line in cart)
                {
                    var row = rows.FirstOrDefault(r => r.Id == line.ProductInventoryId);
                    line.MaxAvailable = row == null ? 0 : StockService.Orderable(row);
                }

                ViewBag.CartId = userCart.ProductCartId;
            }

            return View(cart);
        }
    }
}
