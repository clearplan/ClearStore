using ClearStore.Data;
using ClearStore.Models;
using ClearStore.Security;
using ClearStore.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ClearStore.Controllers.Api
{
    /// <summary>
    /// Stock editing for the catalog screens. Narrow, validated operations (no whole-row updates):
    /// set a count (compare-and-set so a count made while an order came in is never silently overwritten),
    /// add a variant, discontinue/restore, set a low-stock threshold, set vendor availability, remove an unused variant.
    /// </summary>
    [Route("api/stock")]
    [ApiController]
    [Authorize(Policy = Policies.Catalog)]
    public class ApiStockController : ControllerBase
    {
        public record SetQuantity(int Id, int Quantity, int? Expected);
        public record AddVariant(int ProductId, int? SizeId, int? ColorId, int OfficeId, int? Quantity);
        public record SetFlag(int Id, bool Value);
        public record SetThreshold(int Id, int? Value);

        private readonly StoreContext _context;
        private readonly AuditService _audit;
        private readonly SettingsService _settings;

        public ApiStockController(StoreContext context, AuditService audit, SettingsService settings)
        {
            _context = context; _audit = audit; _settings = settings;
        }

        private async Task<object> ResultAsync(int id)
        {
            var row = await _context.ProductInventory.AsNoTracking().Include(r => r.ProductOffice).FirstAsync(r => r.Id == id);
            var productThreshold = await _context.Products.AsNoTracking().Where(p => p.Id == row.ProductId).Select(p => p.LowStockThreshold).FirstOrDefaultAsync();
            var global = await _settings.GetIntAsync(SettingsService.Keys.LowStockThreshold);
            var vendor = row.ProductOffice?.IsVendor == true;
            var (code, label) = StockService.StatusOf(row, vendor, productThreshold, global);
            return new { id = row.Id, quantity = row.Quantity, threshold = row.Threshold, isDiscontinued = row.IsDiscontinued, isAvailable = row.IsAvailable, vendor, status = code, label };
        }

        private async Task<string> DescribeAsync(int id)
        {
            var d = await _context.ProductInventory.AsNoTracking().Where(r => r.Id == id)
                .Select(r => new { Product = r.Product != null ? r.Product.Name : "?", Size = r.ProductSize != null ? r.ProductSize.Name : null, Color = r.ProductColor != null ? r.ProductColor.Name : null, Office = r.ProductOffice != null ? r.ProductOffice.Location : null })
                .FirstOrDefaultAsync();
            return d == null ? $"#{id}" : $"{d.Product} / {d.Size?.Trim() ?? "–"} / {d.Color?.Trim() ?? "–"} / {d.Office?.Trim()}";
        }

        public record NewColor(string? Name);

        /// <summary>Add a color to the catalog (or return the existing one with that name).</summary>
        [HttpPost("color")]
        public async Task<IActionResult> AddColor([FromBody] NewColor req)
        {
            var name = (req.Name ?? "").Trim();
            if (name.Length == 0 || name.Length > 20) return BadRequest(new { error = "Enter a color name of up to 20 characters." });

            var existing = (await _context.ProductColors.AsNoTracking().ToListAsync())
                .FirstOrDefault(c => string.Equals(c.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase));
            if (existing != null) return Ok(new { id = existing.Id, name = existing.Name?.Trim(), added = false });

            var color = new ProductColor { Name = name };
            _context.ProductColors.Add(color);
            await _context.SaveChangesAsync();
            _audit.Add("Stock", color.Id.ToString(), "Color added", name);
            await _context.SaveChangesAsync();
            return Ok(new { id = color.Id, name, added = true });
        }

        [HttpPost("set")]
        public async Task<IActionResult> Set([FromBody] SetQuantity req)
        {
            if (req.Quantity < 0 || req.Quantity > 100000) return BadRequest(new { error = "Enter a quantity between 0 and 100,000." });

            var row = await _context.ProductInventory.AsNoTracking().Include(r => r.ProductOffice).FirstOrDefaultAsync(r => r.Id == req.Id);
            if (row == null) return NotFound();
            if (row.ProductOffice?.IsVendor == true) return BadRequest(new { error = "Vendor items aren't counted. Use Available instead." });

            var old = row.Quantity;
            var expected = req.Expected ?? old;
            var n = await _context.ProductInventory.Where(r => r.Id == req.Id && r.Quantity == expected)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Quantity, req.Quantity));
            if (n == 0)
            {
                var now = (await _context.ProductInventory.AsNoTracking().FirstAsync(r => r.Id == req.Id)).Quantity;
                return Conflict(new { error = $"The count changed while you were editing (now {now}). Check it and enter the number again.", quantity = now });
            }

            _audit.Add("Stock", req.Id.ToString(), "Count set", $"{await DescribeAsync(req.Id)}: {old} -> {req.Quantity}");
            await _context.SaveChangesAsync();
            return Ok(await ResultAsync(req.Id));
        }

        [HttpPost("add")]
        public async Task<IActionResult> Add([FromBody] AddVariant req)
        {
            if (!await _context.Products.AnyAsync(p => p.Id == req.ProductId)) return NotFound(new { error = "Unknown product." });
            var office = await _context.ProductOffices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == req.OfficeId);
            if (office == null) return BadRequest(new { error = "Unknown office." });
            if (req.SizeId != null && !await _context.ProductSizes.AnyAsync(s => s.Id == req.SizeId)) return BadRequest(new { error = "Unknown size." });
            if (req.ColorId != null && !await _context.ProductColors.AnyAsync(c => c.Id == req.ColorId)) return BadRequest(new { error = "Unknown color." });

            var exists = await _context.ProductInventory.AnyAsync(r => r.ProductId == req.ProductId && r.ProductSizeId == req.SizeId && r.ProductColorId == req.ColorId && r.ProductOfficeId == req.OfficeId);
            if (exists) return Conflict(new { error = "That size / color / office already exists for this product." });

            int? qty = null;
            if (!office.IsVendor)
            {
                qty = req.Quantity ?? 0;
                if (qty < 0 || qty > 100000) return BadRequest(new { error = "Enter a quantity between 0 and 100,000." });
            }

            var row = new ProductInventory
            {
                ProductId = req.ProductId, ProductSizeId = req.SizeId, ProductColorId = req.ColorId, ProductOfficeId = req.OfficeId,
                Quantity = qty, IsAvailable = true, IsDiscontinued = false, IsVisible = true   // IsVisible kept in step for the previous build
            };
            _context.ProductInventory.Add(row);
            await _context.SaveChangesAsync();
            _audit.Add("Stock", row.Id.ToString(), "Variant added", $"{await DescribeAsync(row.Id)}: {(office.IsVendor ? "available" : qty.ToString())}");
            await _context.SaveChangesAsync();
            return Ok(await ResultAsync(row.Id));
        }

        [HttpPost("discontinued")]
        public async Task<IActionResult> Discontinued([FromBody] SetFlag req)
        {
            var n = await _context.ProductInventory.Where(r => r.Id == req.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.IsDiscontinued, req.Value).SetProperty(r => r.IsVisible, !req.Value));
            if (n == 0) return NotFound();
            _audit.Add("Stock", req.Id.ToString(), req.Value ? "Discontinued" : "Restored", await DescribeAsync(req.Id));
            await _context.SaveChangesAsync();
            return Ok(await ResultAsync(req.Id));
        }

        [HttpPost("available")]
        public async Task<IActionResult> Available([FromBody] SetFlag req)
        {
            var row = await _context.ProductInventory.AsNoTracking().Include(r => r.ProductOffice).FirstOrDefaultAsync(r => r.Id == req.Id);
            if (row == null) return NotFound();
            if (row.ProductOffice?.IsVendor != true) return BadRequest(new { error = "Only vendor items use Available. Set a count instead." });
            await _context.ProductInventory.Where(r => r.Id == req.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.IsAvailable, req.Value));
            _audit.Add("Stock", req.Id.ToString(), req.Value ? "Marked available" : "Marked unavailable", await DescribeAsync(req.Id));
            await _context.SaveChangesAsync();
            return Ok(await ResultAsync(req.Id));
        }

        [HttpPost("threshold")]
        public async Task<IActionResult> Threshold([FromBody] SetThreshold req)
        {
            if (req.Value is < 0 or > 100000) return BadRequest(new { error = "Enter a threshold of 0 or more (or leave it blank to use the default)." });
            var n = await _context.ProductInventory.Where(r => r.Id == req.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Threshold, req.Value));
            if (n == 0) return NotFound();
            _audit.Add("Stock", req.Id.ToString(), "Low-stock threshold", $"{await DescribeAsync(req.Id)}: {(req.Value?.ToString() ?? "default")}");
            await _context.SaveChangesAsync();
            return Ok(await ResultAsync(req.Id));
        }

        /// <summary>Remove a variant that was never ordered. Anything used by a cart/order must be discontinued instead (history).</summary>
        [HttpDelete("{id:int}")]
        public async Task<IActionResult> Remove(int id)
        {
            if (!await _context.ProductInventory.AnyAsync(r => r.Id == id)) return NotFound();
            if (await _context.ProductItems.AnyAsync(i => i.ProductInventoryId == id))
                return Conflict(new { error = "This variant is on carts or orders, so it can't be deleted. Mark it Discontinued instead." });

            var desc = await DescribeAsync(id);
            await _context.ProductInventory.Where(r => r.Id == id).ExecuteDeleteAsync();
            _audit.Add("Stock", id.ToString(), "Variant removed", desc);
            await _context.SaveChangesAsync();
            return NoContent();
        }
    }
}
