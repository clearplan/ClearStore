using ClearStore.Data;
using ClearStore.Models;
using ClearStore.Models.Dto;
using ClearStore.Services;
using ClearStore.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Threading.Tasks;

namespace ClearStore.Controllers
{
    [Authorize(Policy = ClearStore.Security.Policies.Catalog)]
    public class ProductsController : Controller
    {
        private readonly StoreContext _context;
        private readonly SettingsService _settings;

        public ProductsController(StoreContext context, SettingsService settings)
        {
            _context = context;
            _settings = settings;
        }

        public class CatalogRow
        {
            public required Product Product { get; set; }
            public int? ImageId { get; set; }
            public string? Gender { get; set; }
            public int Variants { get; set; }
            public int Stock { get; set; }
            public int VendorLines { get; set; }
            public int Low { get; set; }
            public int Out { get; set; }
            public int Negative { get; set; }
            public bool Orderable { get; set; }
            public bool NeedsAttention => Low > 0 || Out > 0 || Negative > 0 || (Product.IsVisible && !Orderable);
            public string Search => string.Join(' ', new[] { Product.Name, Product.Description, Gender, Product.IsApparel ? "apparel" : "non-apparel" }.Where(x => !string.IsNullOrWhiteSpace(x)));
        }

        public async Task<IActionResult> Index()
        {
            var defaultThreshold = await _settings.GetIntAsync(SettingsService.Keys.LowStockThreshold);

            var products = await _context.Products.AsNoTracking()
                .Select(p => new
                {
                    Product = p,
                    ImageId = _context.ProductImages.Where(i => i.ProductId == p.Id).Select(i => (int?)i.Id).FirstOrDefault(),
                    Gender = p.ProductGender != null ? p.ProductGender.Name : null
                })
                .OrderByDescending(x => x.Product.ModifiedDate)
                .ToListAsync();

            var inv = await _context.ProductInventory.AsNoTracking()
                .Select(r => new { r.ProductId, r.Quantity, r.Threshold, r.IsDiscontinued, r.IsAvailable, Vendor = r.ProductOffice != null && r.ProductOffice.IsVendor })
                .ToListAsync();
            var byProduct = inv.ToLookup(r => r.ProductId);

            var rows = products.Select(x =>
            {
                var row = new CatalogRow { Product = x.Product, ImageId = x.ImageId, Gender = x.Gender?.Trim() };
                foreach (var r in byProduct[x.Product.Id].Where(r => !r.IsDiscontinued))
                {
                    row.Variants++;
                    var (code, _) = StockService.StatusOf(new ProductInventory { Quantity = r.Quantity, Threshold = r.Threshold, IsAvailable = r.IsAvailable }, r.Vendor, x.Product.LowStockThreshold, defaultThreshold);
                    if (r.Vendor) { row.VendorLines++; if (r.IsAvailable) row.Orderable = true; continue; }
                    row.Stock += Math.Max(0, r.Quantity ?? 0);
                    if (code == "low") row.Low++; else if (code == "out") row.Out++; else if (code == "negative") row.Negative++;
                    if ((r.Quantity ?? 0) > 0) row.Orderable = true;
                }
                return row;
            }).ToList();

            return View(rows);
        }

        /// <summary>Colors offered for tagging photos: the product's own stock colors, or every color if it has none yet.</summary>
        private async Task<List<ProductColor>> PhotoColorsAsync(int productId)
        {
            var colors = await _context.ProductColors.AsNoTracking()
                .Where(c => _context.ProductInventory.Any(i => i.ProductId == productId && i.ProductColorId == c.Id)
                            || _context.ProductImages.Any(p => p.ProductId == productId && p.ProductColorId == c.Id))
                .OrderBy(c => c.Name).ToListAsync();
            return colors.Count > 0 ? colors : await _context.ProductColors.AsNoTracking().OrderBy(c => c.Name).ToListAsync();
        }

        public IActionResult Create()
        {
            var colorCategories = _context.ProductColorCategories.ToList();
            var genders = _context.ProductGenders.ToList();

            var model = new ProductCrudModel
            {
                ProductColorCategories = colorCategories,
                ProductGenders = genders
            };

            return View(model);
        }


        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(ProductCrudModel model)
        {
            using var transation = await _context.Database.BeginTransactionAsync();
            var productImages = new List<ProductImage>();

            try
            {
                if (ModelState.IsValid)
                {
                    await _context.Products.AddAsync(model.Product);
                    await _context.SaveChangesAsync();

                    if (model.ProductImages != null)
                    {
                        foreach (var image in model.ProductImages)
                        {
                            if (image.Length > 0)
                            {
                                string path = Path.GetFileName(image?.FileName)!;
                                string fileExtension = Path.GetExtension(path);
                                string imageName = string.Concat(Convert.ToString(Guid.NewGuid()), fileExtension);

                                var productImage = new ProductImage()
                                {
                                    ImageName = imageName,
                                    ProductId = model.Product.Id
                                };

                                using (var stream = new MemoryStream())
                                {
                                    await image!.CopyToAsync(stream);
                                    productImage.ImageData = stream.ToArray();
                                }

                                productImages.Add(productImage);
                            }
                            else
                            {
                                ModelState.AddModelError(string.Empty, "The uploaded image does not contain identifiable data. Please upload a valid image.");
                            }
                        }

                        if (productImages != null)
                        {
                            await _context.ProductImages.AddRangeAsync(productImages);
                        }
                    }

                    await _context.SaveChangesAsync();
                    await transation.CommitAsync();

                    return RedirectToAction(nameof(Index));
                }
            }
            catch (Exception ex)
            {
                ModelState.AddModelError(string.Empty, $"{ex.Message}");
                return View(model);
            }

            var colorCategories = _context.ProductColorCategories.ToList();
            var genders = _context.ProductGenders.ToList();

            model.ProductColorCategories = colorCategories;
            model.ProductGenders = genders;

            return View(model);
        }


        public async Task<IActionResult> Edit(int id)
        {
            var product = await _context.Products.FindAsync(id);

            if (product == null)
            {
                return RedirectToAction(nameof(Index));
            }

            var colorCategories = _context.ProductColorCategories.ToList();
            var genders = _context.ProductGenders.ToList();
            var images = _context.ProductImages.Where(d => d.ProductId == product.Id).ToList();
            ViewBag.PhotoColors = await PhotoColorsAsync(product.Id);

            var model = new ProductCrudModel
            {
                Product = product,
                ProductColorCategories = colorCategories,
                ProductGenders = genders,
                Images = images
            };

            return View(model);
        }


        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, ProductCrudModel model)
        {
            using var transaction = await _context.Database.BeginTransactionAsync();
            var productImages = new List<ProductImage>();

            try
            {
                if (ModelState.IsValid)
                {
                    _context.Products.Update(model.Product);

                    // add new product images - don't update existing ones
                    if (model.ProductImages != null && model.ProductImages.Count > 0)
                    {
                        foreach (var image in model.ProductImages)
                        {
                            if (image.Length > 0)
                            {
                                string path = Path.GetFileName(image?.FileName)!;
                                string fileExtension = Path.GetExtension(path);
                                string imageName = string.Concat(Convert.ToString(Guid.NewGuid()), fileExtension);

                                var productImage = new ProductImage()
                                {
                                    ImageName = imageName,
                                    ProductId = model.Product.Id
                                };

                                using (var stream = new MemoryStream())
                                {
                                    await image!.CopyToAsync(stream);
                                    productImage.ImageData = stream.ToArray();
                                }

                                productImages.Add(productImage);
                            }
                            else
                            {
                                ModelState.AddModelError(string.Empty, "The uploaded image does not contain identifiable data. Please upload a valid image.");
                            }
                        }

                        if (productImages != null)
                        {
                            await _context.ProductImages.AddRangeAsync(productImages);
                        }
                    }

                    await _context.SaveChangesAsync();  
                    await transaction.CommitAsync();

                    return RedirectToAction(nameof(Index));
                }
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                ModelState.AddModelError(string.Empty, $"An error occurred updating this product: {ex.Message}");
                return View(model);
            }

            var colorCategories = _context.ProductColorCategories.ToList();
            var genders = _context.ProductGenders.ToList();
            var images = _context.ProductImages.Where(d => d.ProductId == model.Product.Id).ToList();
            ViewBag.PhotoColors = await PhotoColorsAsync(model.Product.Id);

            model.ProductColorCategories = colorCategories;
            model.ProductGenders = genders;
            model.Images = images;

            return View(model);
        }
    }
}
