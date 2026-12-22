using ClearStore.Data;
using ClearStore.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text;
using System.Text.Json;

namespace ClearStore.Controllers
{
    /// <summary>Stock screens: a fast count sheet for every variant, and a size x colour grid per product.</summary>
    [Authorize(Policy = ClearStore.Security.Policies.Catalog)]
    public class ProductInventoryController : Controller
    {
        private static readonly JsonSerializerOptions CamelCase = new(JsonSerializerDefaults.Web);
        private readonly StoreContext _context;
        private readonly SettingsService _settings;

        public ProductInventoryController(StoreContext context, SettingsService settings)
        {
            _context = context;
            _settings = settings;
        }

        public record StockLine(int Id, int ProductId, string Product, bool ProductShown, string? Size, string? Color, int OfficeId, string Office, bool Vendor,
            int? Quantity, int? Threshold, bool Discontinued, bool Available, string Status, string StatusLabel, string Search);

        public class CountSheetModel
        {
            public List<StockLine> Lines { get; set; } = new();
            public List<(int Id, string Name, bool Vendor)> Offices { get; set; } = new();
            public List<(int Id, string Name)> ProductsWithoutStock { get; set; } = new();
            public int DefaultThreshold { get; set; }
        }

        public class MatrixModel
        {
            public int ProductId { get; set; }
            public string ProductName { get; set; } = "";
            public bool ProductShown { get; set; }
            public int? ImageId { get; set; }
            public string DataJson { get; set; } = "{}";
        }

        /// <summary>Count sheet: one line per variant, grouped by product, edit-in-place.</summary>
        public async Task<IActionResult> Index()
        {
            var defaultThreshold = await _settings.GetIntAsync(SettingsService.Keys.LowStockThreshold);

            var raw = await _context.ProductInventory.AsNoTracking()
                .Select(r => new
                {
                    r.Id, r.ProductId, r.Quantity, r.Threshold, r.IsDiscontinued, r.IsAvailable,
                    Product = r.Product!.Name, Shown = r.Product.IsVisible, ProductThreshold = r.Product.LowStockThreshold,
                    Size = r.ProductSize != null ? r.ProductSize.Name : null,
                    Color = r.ProductColor != null ? r.ProductColor.Name : null,
                    OfficeId = r.ProductOfficeId ?? 0,
                    Office = r.ProductOffice != null ? r.ProductOffice.Location : "",
                    Vendor = r.ProductOffice != null && r.ProductOffice.IsVendor,
                    Gender = r.Product.ProductGender != null ? r.Product.ProductGender.Name : null
                })
                .ToListAsync();

            var lines = raw.OrderBy(r => r.Product).ThenBy(r => r.Size).ThenBy(r => r.Color).ThenBy(r => r.OfficeId)
                .Select(r =>
                {
                    var row = new Models.ProductInventory { Quantity = r.Quantity, Threshold = r.Threshold, IsDiscontinued = r.IsDiscontinued, IsAvailable = r.IsAvailable };
                    var (code, label) = StockService.StatusOf(row, r.Vendor, r.ProductThreshold, defaultThreshold);
                    return new StockLine(r.Id, r.ProductId ?? 0, r.Product ?? "?", r.Shown, r.Size?.Trim(), r.Color?.Trim(), r.OfficeId, r.Office?.Trim() ?? "", r.Vendor,
                        r.Quantity, r.Threshold, r.IsDiscontinued, r.IsAvailable, code, label,
                        string.Join(' ', new[] { r.Product, r.Size?.Trim(), r.Color?.Trim(), r.Office?.Trim(), r.Gender?.Trim() }.Where(x => !string.IsNullOrWhiteSpace(x))));
                }).ToList();

            var withStock = lines.Select(l => l.ProductId).ToHashSet();
            var model = new CountSheetModel
            {
                Lines = lines,
                DefaultThreshold = defaultThreshold,
                Offices = (await _context.ProductOffices.AsNoTracking().OrderBy(o => o.Id).ToListAsync()).Select(o => (o.Id, o.Location?.Trim() ?? "", o.IsVendor)).ToList(),
                ProductsWithoutStock = (await _context.Products.AsNoTracking().OrderBy(p => p.Name).Select(p => new { p.Id, p.Name }).ToListAsync())
                    .Where(p => !withStock.Contains(p.Id)).Select(p => (p.Id, p.Name ?? "")).ToList()
            };
            return View(model);
        }

        /// <summary>Per-product grid: sizes down, colours across, one grid per office.</summary>
        public async Task<IActionResult> Edit(int productId)
        {
            var product = await _context.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId);
            if (product == null) return RedirectToAction(nameof(Index));

            var defaultThreshold = await _settings.GetIntAsync(SettingsService.Keys.LowStockThreshold);
            var offices = await _context.ProductOffices.AsNoTracking().OrderBy(o => o.Id).ToListAsync();
            var rows = await _context.ProductInventory.AsNoTracking().Where(r => r.ProductId == productId).ToListAsync();
            var vendorOffices = offices.Where(o => o.IsVendor).Select(o => o.Id).ToHashSet();

            var data = new
            {
                productId,
                isApparel = product.IsApparel,
                defaultThreshold,
                productThreshold = product.LowStockThreshold,
                offices = offices.Select(o => new { id = o.Id, name = o.Location?.Trim(), vendor = o.IsVendor }),
                sizes = (await _context.ProductSizes.AsNoTracking().OrderBy(s => s.Id).ToListAsync()).Select(s => new { id = s.Id, name = s.Name?.Trim() }),
                colors = (await _context.ProductColors.AsNoTracking().OrderBy(c => c.Name).ToListAsync()).Select(c => new { id = c.Id, name = c.Name?.Trim() }),
                photos = await _context.ProductImages.AsNoTracking().Where(i => i.ProductId == productId).OrderBy(i => i.Id)
                    .Select(i => new { id = i.Id, colorId = i.ProductColorId }).ToListAsync(),
                rows = rows.Select(r =>
                {
                    var (code, label) = StockService.StatusOf(r, vendorOffices.Contains(r.ProductOfficeId ?? 0), product.LowStockThreshold, defaultThreshold);
                    return new { id = r.Id, sizeId = r.ProductSizeId, colorId = r.ProductColorId, officeId = r.ProductOfficeId, quantity = r.Quantity, threshold = r.Threshold, discontinued = r.IsDiscontinued, available = r.IsAvailable, status = code, label };
                })
            };

            var image = await _context.ProductImages.AsNoTracking().Where(i => i.ProductId == productId).Select(i => (int?)i.Id).FirstOrDefaultAsync();
            return View(new MatrixModel
            {
                ProductId = productId, ProductName = product.Name ?? "", ProductShown = product.IsVisible, ImageId = image,
                DataJson = JsonSerializer.Serialize(data, CamelCase)
            });
        }

        private static string Csv(object? v)
        {
            var s = v?.ToString() ?? "";
            return s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }

        [HttpGet]
        public async Task<IActionResult> Export()
        {
            var defaultThreshold = await _settings.GetIntAsync(SettingsService.Keys.LowStockThreshold);
            var rows = await _context.ProductInventory.AsNoTracking()
                .Select(r => new
                {
                    r.Id, Product = r.Product!.Name, Size = r.ProductSize != null ? r.ProductSize.Name : null, Color = r.ProductColor != null ? r.ProductColor.Name : null,
                    Office = r.ProductOffice != null ? r.ProductOffice.Location : null, Vendor = r.ProductOffice != null && r.ProductOffice.IsVendor,
                    r.Quantity, r.Threshold, r.IsDiscontinued, r.IsAvailable, ProductThreshold = r.Product.LowStockThreshold, Shown = r.Product.IsVisible
                }).ToListAsync();

            var sb = new StringBuilder("Id,Product,Size,Color,Office,Quantity,Status,Low-stock threshold,Shown in store\r\n");
            foreach (var r in rows.OrderBy(r => r.Product).ThenBy(r => r.Size).ThenBy(r => r.Color))
            {
                var (_, label) = StockService.StatusOf(new Models.ProductInventory { Quantity = r.Quantity, Threshold = r.Threshold, IsDiscontinued = r.IsDiscontinued, IsAvailable = r.IsAvailable }, r.Vendor, r.ProductThreshold, defaultThreshold);
                sb.Append(string.Join(',', new[] { Csv(r.Id), Csv(r.Product), Csv(r.Size?.Trim()), Csv(r.Color?.Trim()), Csv(r.Office?.Trim()),
                    Csv(r.Vendor ? "vendor" : r.Quantity), Csv(label), Csv(r.Threshold ?? r.ProductThreshold ?? defaultThreshold), Csv(r.Shown ? "Yes" : "No") })).Append("\r\n");
            }
            return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", "store-inventory.csv");
        }
    }
}
