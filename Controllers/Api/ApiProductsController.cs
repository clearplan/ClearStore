using ClearStore.Data;
using ClearStore.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Drawing;
using System.Threading.Tasks;

namespace ClearStore.Controllers.Api
{
    [Route("api/[controller]")]
    [ApiController]
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = ClearStore.Security.Policies.Catalog)]
    public class ApiProductsController : ControllerBase
    {
        private readonly StoreContext _context;

        public ApiProductsController(StoreContext context)
        {
            _context = context;
        }

        [HttpGet("products")]
        public async Task<IActionResult> GetProducts()
        {
            var products = await _context.Products.ToListAsync();
            return Ok(products);
        }

        [HttpGet("product/{id}")]
        public async Task<IActionResult> GetProductById(int id)
        {
            var product = await _context.Products
                .Where(d => d.Id == id)
                .Include(d => d.ProductGender)
                .Include(d => d.ProductColorCategory)
                .Include(d => d.ProductImages)
                .FirstOrDefaultAsync();

            if (product == null)
            {
                return NotFound();
            }

            return Ok(product);
        }

        [HttpGet("product/{productId}/inventory")]
        public async Task<IActionResult> GetInventoryAsync(int productId, [FromQuery] int? colorId, [FromQuery] int? sizeId)
        {
            var query = _context.ProductInventory
                .Where(pi => pi.ProductId == productId && !pi.IsDiscontinued);

            if (colorId.HasValue)
            {
                query = query.Where(pi => pi.ProductColorId == colorId.Value);
            }

            if (sizeId.HasValue)
            {
                query = query.Where(pi => pi.ProductSizeId == sizeId.Value);
            }

            var results = await query.Select(pi => new
            {
                inventoryId = pi.Id,
                productId = pi.ProductId,
                colorId = pi.ProductColorId,
                sizeId = pi.ProductSizeId,
                quantity = pi.Quantity ?? 0
            }).ToListAsync();

            return Ok(results);
        }



        [HttpGet("inventory/item/update/{id}")]
        public async Task<IActionResult> UpdateInventoryAsync(int id, [FromQuery] int quantity)
        {
            var inventory = await _context.ProductInventory.FindAsync(id);

            if (inventory == null)
            {
                return NotFound();
            }

            inventory.Quantity = quantity;

            _context.ProductInventory.Update(inventory);
            await _context.SaveChangesAsync();

            return Ok(inventory);
        }



        [HttpPut("product/update-visibility/{id}")]
        public async Task<IActionResult> UpdateProductVisibility(int id, [FromBody]bool isVisible)
        {
            var product = await _context.Products.FindAsync(id);

            if (product == null)
            {
                return NotFound();
            }

            // update the Visibility column
            product.IsVisible = isVisible;

            _context.Entry(product).Property(p => p.IsVisible).IsModified = true;

            _context.Products.Update(product);
            await _context.SaveChangesAsync();

            return Ok(new
            {
                success = true
            });
        }



        [HttpDelete("product/delete/{id}")]
        public async Task<IActionResult> DeleteProduct(int id)
        {
            var product = await _context.Products.FindAsync(id);

            if (product == null)
            {
                return NotFound();
            }

            _context.Products.Remove(product);
            await _context.SaveChangesAsync();

            return Ok(new
            {
                success = true
            });
        }


        public record ImageColorRequest(int? ColorId);

        [HttpPut("image/{id}/color")]
        public async Task<IActionResult> SetImageColor(int id, [FromBody] ImageColorRequest request)
        {
            if (request.ColorId != null && !await _context.ProductColors.AnyAsync(c => c.Id == request.ColorId))
                return BadRequest(new { error = "Unknown color." });

            var n = await _context.ProductImages.Where(i => i.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.ProductColorId, request.ColorId));
            return n == 0 ? NotFound() : Ok(new { success = true });
        }

        [HttpDelete("image/delete/{id}")]
        public async Task<IActionResult> DeleteImage(int id)
        {
            var productImage = await _context.ProductImages.FindAsync(id);

            if (productImage == null)
            {
                return NotFound();
            }

            _context.ProductImages.Remove(productImage);
            await _context.SaveChangesAsync();

            return Ok(new
            {
                success = true
            });
        }



        [HttpDelete("inventory/delete/{id}")]
        public async Task<IActionResult> DeleteInventory(int id)
        {
            var inventory = await _context.ProductInventory.FindAsync(id);

            if (inventory == null)
            {
                return NotFound();
            }

            _context.ProductInventory.Remove(inventory);
            await _context.SaveChangesAsync();

            return Ok(new
            {
                success = true
            });
        }
    }
}
