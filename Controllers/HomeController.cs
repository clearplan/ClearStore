using ClearStore.Data;
using ClearStore.Models;
using ClearStore.Models.Dto;
using ClearStore.Services;
using ClearStore.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Graph;
using Microsoft.Identity.Web;
using System.Security.Claims;

namespace ClearStore.Controllers
{
    [Authorize]
    [AuthorizeForScopes(ScopeKeySection = "MicrosoftGraph:Scopes")]
    public class HomeController : Controller
    {
        private readonly StoreContext _context;
        private readonly GraphServiceClient _client;
        private readonly IConfiguration _config;
        private readonly StockService _stock;

        public HomeController(StoreContext context, GraphServiceClient client, IConfiguration config, StockService stock)
        {
            _context = context;
            _client = client;
            _config = config;
            _stock = stock;
        }

        public async Task<IActionResult> Index(bool? isApparel = null)
        {
            // build the toke cache for the user
            var me = await _client.Me.GetAsync();

            var productQuery = _context.Products
                .Where(p => p.IsVisible == true)
                .Include(d => d.ProductGender)
                .AsNoTracking()
                .Where(p => _context.ProductInventory
                    .Any(pi => pi.ProductId == p.Id && pi.IsVisible == true
                        && ((pi.ProductOffice != null && pi.ProductOffice.IsVendor) ? pi.IsAvailable : pi.Quantity > 0)))
                .Select(p => new ProductDto
                {
                    Product = p,
                    ProductImageDto = _context.ProductImages
                        .Where(img => img.ProductId == p.Id)
                        .Select(img => new ProductImageDto
                        {
                            Id = img.Id,
                            ImageName = img.ImageName!
                        })
                        .FirstOrDefault()
                })
                .AsQueryable();

            if (isApparel.HasValue)
            {
                productQuery = productQuery.Where(d => d.Product.IsApparel == isApparel.Value);
            }

            var products = await productQuery
                .OrderByDescending(d => d.Product.ModifiedDate)
                .ToListAsync();

            ViewBag.OrderComplete = TempData["OrderComplete"] as bool?;
            ViewBag.CartCountError = TempData["CartCountError"] as bool?;
            ViewBag.ItemAdded = TempData["ItemAdded"] as bool?;
            ViewBag.OrderEmailFailed = TempData["OrderEmailFailed"] as bool?;
            ViewBag.IsApparel = isApparel;

            var productGenders = await _context.ProductGenders
                .AsNoTracking()
                .ToListAsync();

            var model = new HomeViewModel
            {
                ProductDto = products,
                ProductGenders = productGenders
            };

            return View(model);
        }


        [Route("details/{id}")]
        public async Task<IActionResult> Details(int id)
        {
            var user = (ClaimsPrincipal)User;
            var userId = user.FindFirst("uid")?.Value;

            var model = await BuildProductDetailModelAsync(id);

            return View(model);
        }


        [HttpPost]
        [ValidateAntiForgeryToken]
        [Route("details/{id}")]
        public async Task<IActionResult> Details(int id, ProductDetailModel model)
        {
            // never trust the posted user id / product id
            var userId = User.FindFirst("uid")?.Value;
            if (string.IsNullOrEmpty(userId))
            {
                return Forbid();
            }

            if (model.Quantity < 1)
            {
                ModelState.AddModelError(nameof(model.Quantity), "Enter a quantity of at least 1.");
            }

            if (ModelState.IsValid)
            {
                using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    var cart = await _context.ProductCarts
                        .FirstOrDefaultAsync(d => d.UserId == userId && d.Status == 1);

                    // what is already in the cart for this exact variant counts against stock too
                    var existingLines = cart == null
                        ? new List<ProductItem>()
                        : await _context.ProductItems
                            .Where(p => p.ProductCartId == cart.ProductCartId
                                        && p.ProductId == id
                                        && p.ProductColorId == model.SelectedColorId
                                        && p.ProductSizeId == model.SelectedSizeId)
                            .ToListAsync();
                    var alreadyInCart = existingLines.Sum(p => p.Quantity ?? 0);
                    var wanted = alreadyInCart + model.Quantity;

                    var inventoryItem = await _stock.ResolveAsync(id, model.SelectedColorId, model.SelectedSizeId, wanted);

                    if (inventoryItem == null)
                    {
                        var rows = await _context.ProductInventory.Include(i => i.ProductOffice)
                            .Where(i => i.ProductId == id && i.IsVisible == true
                                        && i.ProductColorId == model.SelectedColorId
                                        && i.ProductSizeId == model.SelectedSizeId)
                            .ToListAsync();
                        var max = StockService.MaxFor(rows);
                        var msg = max <= 0
                            ? "Sorry, that item is out of stock."
                            : alreadyInCart > 0
                                ? $"Only {max} available, and you already have {alreadyInCart} in your cart."
                                : $"Only {max} available.";
                        ModelState.AddModelError(nameof(model.Quantity), msg);
                    }
                    else
                    {
                        if (cart == null)
                        {
                            cart = new ProductCart { UserId = userId, Status = 1, CartGuid = Guid.NewGuid().ToString() };
                            await _context.ProductCarts.AddAsync(cart);
                            await _context.SaveChangesAsync();
                        }

                        var line = existingLines.FirstOrDefault(p => p.ProductInventoryId == inventoryItem.Id);
                        if (line != null)
                        {
                            line.Quantity = (line.Quantity ?? 0) + model.Quantity;
                        }
                        else
                        {
                            await _context.ProductItems.AddAsync(new ProductItem
                            {
                                ProductId = id,
                                UserId = userId,
                                Quantity = model.Quantity,
                                ProductCartId = cart.ProductCartId,
                                ProductColorId = model.SelectedColorId,
                                ProductSizeId = model.SelectedSizeId,
                                ProductInventoryId = inventoryItem.Id
                            });
                        }

                        // note: stock is NOT reserved here; it is checked again and subtracted when the order is submitted
                        await _context.SaveChangesAsync();
                        await transaction.CommitAsync();

                        TempData["ItemAdded"] = true;
                        return RedirectToAction(nameof(Index));
                    }
                }
                catch (Exception error)
                {
                    await transaction.RollbackAsync();
                    ModelState.AddModelError(string.Empty, error.Message);
                }
            }

            var errors = ModelState.Where(m => m.Value?.Errors.Count > 0).ToDictionary(m => m.Key, m => m.Value!.Errors.Select(e => e.ErrorMessage).ToList());
            var rebuilt = await BuildProductDetailModelAsync(id);
            rebuilt.SelectedColorId = model.SelectedColorId;
            rebuilt.SelectedSizeId = model.SelectedSizeId;
            ModelState.Clear();
            foreach (var kv in errors)
                foreach (var e in kv.Value)
                    ModelState.AddModelError(kv.Key, e);

            return View(rebuilt);
        }


        private async Task<ProductDetailModel> BuildProductDetailModelAsync(int id)
        {
            var userId = User.FindFirst("uid")?.Value;

            var model = new ProductDetailModel
            {
                UserId = userId ?? string.Empty
            };

            var product = await _context.Products
                .Where(d => d.Id == id && d.IsVisible == true)
                .Include(d => d.ProductGender)
                .Include(d => d.ProductImages)
                .FirstOrDefaultAsync();

            if (product == null)
            {
                return model;
            }

            var productGenders = await _context.ProductGenders.ToListAsync();

            var similarProducts = await _context.Products
                .Where(d => d.IsApparel == product.IsApparel
                            && d.Id != product.Id
                            && d.IsVisible
                            && d.ProductGenderId == product.ProductGenderId)
                .Include(d => d.ProductImages)
                .OrderByDescending(d => d.ModifiedDate)
                .Take(4)
                .ToListAsync();

            var inventory = _context.ProductInventory.Where(d => d.ProductId == id && d.IsVisible == true);

            // orderable quantity per colour/size across offices (counted stock, or "available" for vendor rows)
            var stockRows = await _context.ProductInventory.AsNoTracking()
                .Include(i => i.ProductOffice)
                .Where(d => d.ProductId == id && d.IsVisible == true)
                .ToListAsync();
            model.Variants = stockRows
                .GroupBy(r => new { r.ProductColorId, r.ProductSizeId })
                .Select(g => new VariantStock(g.Key.ProductColorId, g.Key.ProductSizeId, StockService.MaxFor(g)))
                .ToList();
            model.MaxQuantity = model.Variants.Select(v => v.Quantity).DefaultIfEmpty(0).Max();

            if (product.IsApparel)
            {
                var availableColors = _context.ProductColors
                    .Join(inventory, c => c.Id, i => i.ProductColorId, (c, i) => new { c, i })
                    .GroupBy(g => new { g.c.Id, g.c.Name })
                    .Select(s => new ProductColor
                    {
                        Id = s.Key.Id,
                        Name = s.Key.Name
                    }).ToList();

                model.ProductColors = availableColors;

                var availableSizes = _context.ProductSizes
                    .Join(inventory, s => s.Id, i => i.ProductSizeId, (s, i) => new { s, i })
                    .GroupBy(g => new { g.s.Id, g.s.Name })
                    .Select(x => new ProductSize
                    {
                        Id = x.Key.Id,
                        Name = x.Key.Name,
                        SizeQuantity = 0
                    }).ToList();

                foreach (var size in availableSizes)
                {
                    size.SizeQuantity = model.Variants.Where(v => v.SizeId == size.Id)
                        .Select(v => v.Quantity).DefaultIfEmpty(0).Max();
                }

                model.ProductSizes = availableSizes;
            }

            model.Product = product;
            model.ProductGenders = productGenders;
            model.SimilarProducts = similarProducts;

            return model;
        }
    }
}
