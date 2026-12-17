using ClearStore.Data;
using ClearStore.Models;
using Microsoft.EntityFrameworkCore;

namespace ClearStore.Services
{
    /// <summary>
    /// All stock rules in one place.
    ///  - Vendor-office rows (JNI) have no counts: orderable when IsAvailable, up to VendorMaxPerLine per line.
    ///  - Everything else is counted. Stock is checked at add-to-cart and again (atomically) at order submit,
    ///    where it is subtracted. It is restored if an order is rejected/cancelled.
    /// </summary>
    public class StockService
    {
        public const int VendorMaxPerLine = 99;

        private readonly StoreContext _context;

        public StockService(StoreContext context)
        {
            _context = context;
        }

        /// <summary>Status of one variant row for badges and reports. Threshold precedence: variant, then product, then store default.</summary>
        public static (string Code, string Label) StatusOf(ProductInventory row, bool isVendor, int? productThreshold, int defaultThreshold)
        {
            if (row.IsDiscontinued) return ("discontinued", "Discontinued");
            if (isVendor) return row.IsAvailable ? ("ok", "Available") : ("unavailable", "Unavailable");

            var qty = row.Quantity ?? 0;
            if (qty < 0) return ("negative", "Negative stock");
            if (qty == 0) return ("out", "Out of stock");
            var threshold = row.Threshold ?? productThreshold ?? defaultThreshold;
            return qty <= threshold ? ("low", "Low stock") : ("ok", "In stock");
        }

        /// <summary>Quantity that can be ordered from this row (ProductOffice must be loaded).</summary>
        public static int Orderable(ProductInventory row)
        {
            if (row.IsDiscontinued) return 0;
            if (row.ProductOffice?.IsVendor == true)
            {
                return row.IsAvailable ? VendorMaxPerLine : 0;
            }
            return Math.Max(0, row.Quantity ?? 0);
        }

        /// <summary>
        /// Picks the inventory row to fulfil a variant: a counted (Westborough) row that has enough stock,
        /// otherwise an available vendor row. Returns null if nothing can fulfil <paramref name="quantity"/>.
        /// </summary>
        public async Task<ProductInventory?> ResolveAsync(int productId, int? colorId, int? sizeId, int quantity)
        {
            var rows = await _context.ProductInventory
                .Include(i => i.ProductOffice)
                .Where(i => i.ProductId == productId
                            && !i.IsDiscontinued
                            && i.ProductColorId == colorId
                            && i.ProductSizeId == sizeId)
                .ToListAsync();

            return rows.Where(r => r.ProductOffice?.IsVendor != true && Orderable(r) >= quantity)
                       .OrderByDescending(Orderable)
                       .FirstOrDefault()
                   ?? rows.FirstOrDefault(r => r.ProductOffice?.IsVendor == true && Orderable(r) >= quantity);
        }

        /// <summary>Max orderable for a variant across offices (for UI limits).</summary>
        public static int MaxFor(IEnumerable<ProductInventory> rows) =>
            rows.Select(Orderable).DefaultIfEmpty(0).Max();

        /// <summary>
        /// Atomically subtracts the stock for every counted line in the cart. Must run inside the caller's
        /// transaction. Returns human-readable problems; if any, the caller must roll back.
        /// </summary>
        public async Task<List<string>> DeductForCartAsync(int cartId)
        {
            var problems = new List<string>();

            var lines = await _context.ProductItems
                .Include(p => p.Product)
                .Include(p => p.ProductSize)
                .Include(p => p.ProductColor)
                .Where(p => p.ProductCartId == cartId)
                .ToListAsync();

            foreach (var line in lines)
            {
                var qty = line.Quantity ?? 0;
                if (line.ProductInventoryId == null || qty <= 0)
                {
                    problems.Add($"{Describe(line)} is no longer available.");
                    continue;
                }

                var row = await _context.ProductInventory.Include(i => i.ProductOffice)
                    .AsNoTracking().FirstOrDefaultAsync(i => i.Id == line.ProductInventoryId);

                if (row == null || row.IsDiscontinued)
                {
                    problems.Add($"{Describe(line)} is no longer available.");
                    continue;
                }

                if (row.ProductOffice?.IsVendor == true)
                {
                    if (!row.IsAvailable) problems.Add($"{Describe(line)} is no longer available.");
                    continue; // no counts for vendors
                }

                // conditional UPDATE: succeeds only if enough stock is still there (safe against concurrent orders)
                var affected = await _context.ProductInventory
                    .Where(i => i.Id == row.Id && i.Quantity >= qty)
                    .ExecuteUpdateAsync(s => s.SetProperty(i => i.Quantity, i => i.Quantity - qty));

                if (affected == 0)
                {
                    var left = Math.Max(0, (await _context.ProductInventory.AsNoTracking()
                        .Where(i => i.Id == row.Id).Select(i => i.Quantity).FirstOrDefaultAsync()) ?? 0);
                    problems.Add($"Only {left} left of {Describe(line)} (you asked for {qty}).");
                    continue;
                }

                await _context.ProductItems.Where(p => p.ProductItemId == line.ProductItemId)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.StockDeducted, true));
            }

            return problems;
        }

        /// <summary>Gives back stock taken at submit (order rejected or cancelled). Idempotent per line.</summary>
        public async Task RestoreForCartAsync(int cartId)
        {
            var lines = await _context.ProductItems
                .Where(p => p.ProductCartId == cartId && p.StockDeducted && p.ProductInventoryId != null)
                .Select(p => new { p.ProductItemId, p.ProductInventoryId, Qty = p.Quantity ?? 0 })
                .ToListAsync();

            foreach (var l in lines)
            {
                await _context.ProductInventory.Where(i => i.Id == l.ProductInventoryId)
                    .ExecuteUpdateAsync(s => s.SetProperty(i => i.Quantity, i => (i.Quantity ?? 0) + l.Qty));
                await _context.ProductItems.Where(p => p.ProductItemId == l.ProductItemId)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.StockDeducted, false));
            }
        }

        private static string Describe(ProductItem line)
        {
            var parts = new List<string> { line.Product?.Name ?? "An item" };
            if (!string.IsNullOrWhiteSpace(line.ProductSize?.Name)) parts.Add(line.ProductSize!.Name.Trim());
            if (!string.IsNullOrWhiteSpace(line.ProductColor?.Name)) parts.Add(line.ProductColor!.Name.Trim());
            return string.Join(" – ", parts);
        }
    }
}
