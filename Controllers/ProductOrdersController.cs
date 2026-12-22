using ClearStore.Data;
using ClearStore.Extensions;
using ClearStore.Models;
using ClearStore.Models.Dto;
using ClearStore.Security;
using ClearStore.Services;
using ClearStore.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Graph;
using Microsoft.Graph.Me.SendMail;
using Microsoft.Graph.Models;
using Microsoft.Graph.Models.ODataErrors;
using Microsoft.Identity.Web;
using System.Security.Claims;
using System.Text;

namespace ClearStore.Controllers
{
    [Route("product-orders")]
    [Authorize]
    [AuthorizeForScopes(ScopeKeySection = "MicrosoftGraph:Scopes")]
    public class ProductOrdersController : Controller
    {
        private readonly StoreContext _context;
        private readonly GraphServiceClient _client;
        private readonly StockService _stock;
        private readonly OrderWorkflowService _workflow;
        private readonly OrderEmailService _email;
        private readonly FedExService _fedex;
        private readonly SettingsService _settings;
        private readonly AuditService _audit;

        public ProductOrdersController(StoreContext context, GraphServiceClient client, StockService stock, OrderWorkflowService workflow, OrderEmailService email, FedExService fedex, SettingsService settings, AuditService audit)
        {
            _context = context;
            _client = client;
            _stock = stock;
            _workflow = workflow;
            _email = email;
            _fedex = fedex;
            _settings = settings;
            _audit = audit;
        }

        private const int OrdersPageSize = 50;

        [Authorize(Policy = Policies.Orders)]
        public async Task<IActionResult> Index(int? status = null, string? q = null, int page = 1)
        {
            var counts = await _context.ProductOrders.AsNoTracking()
                .GroupBy(o => o.StatusId).Select(g => new { g.Key, N = g.Count() }).ToListAsync();
            ViewBag.Counts = counts.ToDictionary(c => c.Key ?? OrderStatus.Submitted, c => c.N);
            ViewBag.Status = status;
            ViewBag.Notice = TempData["Notice"];
            ViewBag.Error = TempData["Error"];

            var query = _context.ProductOrders.AsNoTracking().Include(d => d.StatusCategory).AsQueryable();
            if (status.HasValue) query = query.Where(o => o.StatusId == status.Value);

            // every word must match something on the order: number, name, email, address, phone, or an ordered product
            q = q?.Trim();
            foreach (var word in (q ?? "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(8))
            {
                var like = "%" + word.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%";
                int? asId = int.TryParse(word.TrimStart('#'), out var n) ? n : null;
                query = query.Where(o => (asId != null && o.ProductOrderId == asId)
                    || EF.Functions.Like(o.Recipient, like) || EF.Functions.Like(o.Email, like) || EF.Functions.Like(o.City, like)
                    || EF.Functions.Like(o.State, like) || EF.Functions.Like(o.Address, like) || EF.Functions.Like(o.ZipCode, like)
                    || EF.Functions.Like(o.PhoneNumber, like)
                    || _context.ProductItems.Any(pi => pi.ProductCartId == o.ProductCartId && pi.Product != null && EF.Functions.Like(pi.Product.Name, like)));
            }

            var total = await query.CountAsync();
            var pages = Math.Max(1, (int)Math.Ceiling(total / (double)OrdersPageSize));
            page = Math.Clamp(page, 1, pages);
            ViewBag.Query = q; ViewBag.Page = page; ViewBag.Pages = pages; ViewBag.Total = total;

            var orders = await query.OrderByDescending(d => d.ProductOrderId).Skip((page - 1) * OrdersPageSize).Take(OrdersPageSize).ToListAsync();
            return View(orders);
        }


        [Route("create/{cartId}")]
        public async Task<IActionResult> Create(int cartId)
        {
            var userCart = await _context.ProductCarts
                .Where(d => d.ProductCartId == cartId && d.Status == 1)
                .Include(d => d.ProductItems)
                .OrderByDescending(d => d.ProductCartId)
                .FirstOrDefaultAsync();

            if (userCart == null)
            {
                return RedirectToAction("Index", "Home");
            }

            var me = await _client.Me.GetAsync();
            var user = (ClaimsPrincipal)User;
            var emailAddress = user.FindFirst("preferred_username")?.Value;

            var orderItems = await _context.ProductItems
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

            if (!orderItems.Any())
            {
                TempData["CartCountError"] = true;
                return RedirectToAction("Index", "Home");
            }

            var model = new ProductOrderModel
            {
                ProductCart = userCart,
                OrderItems = orderItems,
            };

            ViewBag.EmailAddress = emailAddress;

            return View(model);
        }


        [Route("create/{cartId}")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(int cartId, ProductOrderModel model)
        {
            var userId = ((ClaimsPrincipal)User).FindFirst("uid")?.Value;

            // the cart comes from the route and must belong to the signed-in user (never from the posted form)
            var ownCart = await _context.ProductCarts
                .FirstOrDefaultAsync(d => d.ProductCartId == cartId && d.Status == 1 && d.UserId == userId);

            if (ownCart == null)
            {
                return RedirectToAction("Index", "Home");
            }

            if (model.ProductOrder != null)
            {
                // server-owned fields (never trust the posted form)
                model.ProductOrder.ProductOrderId = 0;
                model.ProductOrder.ProductCartId = ownCart.ProductCartId;
                model.ProductOrder.Email = ((ClaimsPrincipal)User).FindFirst("preferred_username")?.Value;
                model.ProductOrder.StatusId = OrderStatus.Submitted;
                model.ProductOrder.CreatedDate = DateTime.UtcNow;
                model.ProductOrder.ModifiedDate = DateTime.UtcNow;
                model.ProductOrder.IsLegacy = false;
                ModelState.Remove("ProductOrder.Email");
            }

            if (ModelState.IsValid)
            {
                var committed = false;
                using var transaction = await _context.Database.BeginTransactionAsync();

                try
                {
                    // stock is checked and subtracted atomically here (see StockService)
                    var problems = await _stock.DeductForCartAsync(ownCart.ProductCartId);

                    if (problems.Count > 0)
                    {
                        await transaction.RollbackAsync();
                        foreach (var problem in problems)
                        {
                            ModelState.AddModelError(string.Empty, problem);
                        }
                        ModelState.AddModelError(string.Empty, "Please update your cart and try again. Nothing was ordered and nothing was subtracted from stock.");
                    }
                    else
                    {
                        ownCart.Status = 2;

                        await _context.ProductOrders.AddAsync(model.ProductOrder!);
                        await _context.SaveChangesAsync();
                        await transaction.CommitAsync();
                        committed = true;
                    }
                }
                catch (Exception ex)
                {
                    await transaction.RollbackAsync();
                    ModelState.AddModelError(string.Empty, $"An error occurred placing this order: {ex.Message}");
                }

                if (committed)
                {
                    // the order is already saved: an email problem must not undo it
                    try
                    {
                        await _email.SendSubmittedAsync(model.ProductOrder!);
                    }
                    catch (Exception)
                    {
                        TempData["OrderEmailFailed"] = true;
                    }

                    TempData["OrderComplete"] = true;
                    return RedirectToAction("Index", "Home");
                }
            }

            // redisplay the checkout form
            _context.ChangeTracker.Clear();
            var userCart = await _context.ProductCarts
                .Where(d => d.ProductCartId == cartId && d.Status == 1)
                .Include(d => d.ProductItems)
                .FirstOrDefaultAsync();

            model.ProductCart = userCart;
            model.OrderItems = await BuildOrderItemsAsync(cartId);

            var user = (ClaimsPrincipal)User;
            ViewBag.EmailAddress = user.FindFirst("preferred_username")?.Value;

            return View(model);
        }


        private Task<List<ProductDetailDto>> BuildOrderItemsAsync(int cartId) =>
            _context.ProductItems
                .Where(pi => pi.ProductCartId == cartId)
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
                    Image = _context.ProductImages.Where(d => d.ProductId == pi.ProductId).OrderByDescending(d => d.ProductColorId == pi.ProductColorId).ThenBy(d => d.Id).Select(i => i.ImageData).FirstOrDefault(),
                    ImageDetail = _context.ProductImages
                        .Where(d => d.ProductId == pi.ProductId).OrderByDescending(d => d.ProductColorId == pi.ProductColorId).ThenBy(d => d.Id)
                        .Select(i => new ImageDetail { ImageId = i.Id, ImageData = i.ImageData, ImageName = i.ImageName ?? string.Empty })
                        .FirstOrDefault()
                })
                .ToListAsync();

        // ---------- admin: order details and workflow ----------

        [Authorize(Policy = Policies.Orders)]
        [Route("details/{id}")]
        public async Task<IActionResult> Details(int id)
        {
            var order = await _context.ProductOrders.AsNoTracking().Include(o => o.StatusCategory)
                .FirstOrDefaultAsync(o => o.ProductOrderId == id);

            if (order == null)
            {
                return RedirectToAction(nameof(Index));
            }

            var items = await _context.ProductItems.AsNoTracking()
                .Where(pi => pi.ProductCartId == order.ProductCartId)
                .Select(pi => new ProductOrderItemDto
                {
                    IsApparel = pi.Product != null ? (bool?)pi.Product.IsApparel : null,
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
                    ImageDetail = _context.ProductImages
                        .Where(d => d.ProductId == pi.ProductId).OrderByDescending(d => d.ProductColorId == pi.ProductColorId).ThenBy(d => d.Id)
                        .Select(i => new ImageDetail { ImageId = i.Id, ImageData = i.ImageData, ImageName = i.ImageName ?? string.Empty })
                        .FirstOrDefault()
                })
                .ToListAsync();

            // which office each line ships from (vendor lines go to JNI)
            var rowIds = items.Where(i => i.ProductInventoryId != null).Select(i => i.ProductInventoryId!.Value).ToList();
            var vendorRows = await _context.ProductInventory.AsNoTracking()
                .Where(i => rowIds.Contains(i.Id) && i.ProductOffice != null && i.ProductOffice.IsVendor)
                .Select(i => i.Id).ToListAsync();
            ViewBag.VendorRows = new HashSet<int>(vendorRows);

            // shipping label (Westborough lines only)
            var cfg = await _fedex.GetConfigAsync();
            ViewBag.FedExReady = cfg.IsComplete;
            ViewBag.FedExEnv = cfg.Environment;
            ViewBag.HasStockedLines = items.Any(i => i.ProductInventoryId == null || !vendorRows.Contains(i.ProductInventoryId.Value));
            ViewBag.DefaultWeight = order.ShipWeightLbs ?? await _settings.GetDecimalAsync(SettingsService.Keys.DefaultShipWeightLbs);
            ViewBag.Shipment = await _context.OrderShipments.AsNoTracking()
                .Where(x => x.ProductOrderId == id && x.Status == OrderShipment.Active)
                .Select(x => new { x.OrderShipmentId, x.TrackingNumber, x.WeightLbs, x.CreatedBy, x.CreatedDate, x.Environment, x.PickupRequestId }).FirstOrDefaultAsync();
            var pickupId = (int?)ViewBag.Shipment?.PickupRequestId;
            ViewBag.Pickup = pickupId == null ? null : await _context.PickupRequests.AsNoTracking().Where(p => p.PickupRequestId == pickupId)
                .Select(p => new { p.PickupDate, p.ReadyTime, p.CloseTime, p.ConfirmationCode }).FirstOrDefaultAsync();
            ViewBag.Timeline = await BuildTimelineAsync(order);
            ViewBag.DefaultReady = cfg.PickupReadyTime;
            ViewBag.DefaultClose = cfg.PickupCloseTime;

            ViewBag.Notice = TempData["Notice"];
            ViewBag.Error = TempData["Error"];
            ViewBag.EmailWarning = TempData["EmailWarning"];

            return View(new ProductOrderDetailModel { ProductOrder = order, ProductOrderItems = items });
        }


        /// <summary>
        /// Create the FedEx label for the Westborough items of an approved order, optionally validating (and correcting) the
        /// address first and requesting a pickup for the chosen day.
        /// </summary>
        [Authorize(Policy = Policies.Process)]
        [HttpPost("label/{id}")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateLabel(int id, decimal weight, bool validateAddress = false, bool requestPickup = false,
            string? pickupDate = null, string? readyTime = null, string? closeTime = null)
        {
            IActionResult Back(string key, string msg) { TempData[key] = msg; return RedirectToAction(nameof(Details), new { id }); }

            var order = await _context.ProductOrders.FirstOrDefaultAsync(o => o.ProductOrderId == id);
            if (order == null) return NotFound();
            if (order.StatusId != OrderStatus.Approved && order.StatusId != OrderStatus.Complete)
                return Back("Error", "Labels can only be created for approved orders.");
            if (weight <= 0 || weight > 150) return Back("Error", "Enter a package weight between 0.1 and 150 lbs.");
            weight = Math.Round(weight, 1);

            var cfg = await _fedex.GetConfigAsync();
            if (!cfg.IsComplete) return Back("Error", "FedEx isn't set up yet (Admin > FedEx).");

            DateOnly pDate = default;
            if (requestPickup && !TryPickupDate(pickupDate, out pDate, out var dateError)) return Back("Error", dateError);

            var hasStocked = await _context.ProductItems.AnyAsync(i => i.ProductCartId == order.ProductCartId &&
                (i.ProductInventory == null || i.ProductInventory.ProductOffice == null || !i.ProductInventory.ProductOffice.IsVendor));
            if (!hasStocked) return Back("Error", "Everything on this order ships direct from JNI, so there is nothing to label.");

            if (await _context.OrderShipments.AnyAsync(x => x.ProductOrderId == id && (x.Status == OrderShipment.Active ||
                    (x.Status == OrderShipment.Pending && x.CreatedDate > DateTime.UtcNow.AddMinutes(-2)))))
                return Back("Error", "This order already has a label (or one is being created right now).");

            // 1. address validation (writes the standardized address back to the order)
            bool? residential = null;
            string? validationNote = null;
            if (validateAddress)
            {
                try
                {
                    var check = await _fedex.ValidateAddressAsync(cfg, order.Address, order.City, order.State, order.ZipCode);
                    if (!check.Valid)
                        return Back("Error", "FedEx couldn't confirm this address: " + string.Join(" ", check.Problems) +
                                             " Fix the address (Edit address) and try again, or untick \"Validate address\" to print anyway.");

                    residential = check.Classification switch { "RESIDENTIAL" => true, "BUSINESS" => false, _ => (bool?)null };
                    if (check.Changed)
                    {
                        var before = $"{order.Address}, {order.City}, {order.State?.Trim()} {order.ZipCode}";
                        order.Address = check.Street; order.City = check.City; order.State = check.State; order.ZipCode = check.Zip;
                        order.ModifiedDate = DateTime.UtcNow;
                        _audit.Add("ProductOrder", id.ToString(), "Address validated", $"FedEx standardized the address. Was: {before} | Now: {check.Street}, {check.City}, {check.State} {check.Zip} ({check.Classification})");
                        validationNote = "Address standardized by FedEx and saved to the order. ";
                    }
                    else
                    {
                        _audit.Add("ProductOrder", id.ToString(), "Address validated", $"FedEx confirmed the address ({check.Classification})");
                        validationNote = "Address confirmed by FedEx. ";
                    }
                    await _context.SaveChangesAsync();
                }
                catch (Exception ex) when (ex is FedExException or HttpRequestException)
                {
                    // FedEx's validation service itself being down is not a problem with the address: carry on and say so.
                    var down = ex is HttpRequestException || ex.Message.Contains("SYSTEM.UNEXPECTED", StringComparison.OrdinalIgnoreCase)
                        || ex.Message.Contains("SERVICE.UNAVAILABLE", StringComparison.OrdinalIgnoreCase) || ex.Message.StartsWith("HTTP 5");
                    if (!down) return Back("Error", "Address validation failed: " + ex.Message + " (untick \"Validate address\" to print without it).");

                    _audit.Add("ProductOrder", id.ToString(), "Address validation unavailable", ex.Message);
                    await _context.SaveChangesAsync();
                    validationNote = "FedEx address validation was unavailable, so the address was not checked. ";
                }
            }

            // 2. reserve the one live label for this order (unique index) BEFORE calling FedEx, so a double-click can't create two
            var stale = DateTime.UtcNow.AddMinutes(-2);
            await _context.OrderShipments.Where(x => x.ProductOrderId == id && x.Status == OrderShipment.Pending && x.CreatedDate < stale).ExecuteDeleteAsync();
            var row = new OrderShipment
            {
                ProductOrderId = id, Status = OrderShipment.Pending, Environment = cfg.Environment, ServiceType = cfg.ServiceType,
                WeightLbs = weight, CreatedBy = _audit.CurrentUser
            };
            try
            {
                _context.OrderShipments.Add(row);
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                _context.Entry(row).State = EntityState.Detached;
                return Back("Error", "This order already has a label (or one is being created right now).");
            }

            try
            {
                var (tracking, pdf) = await _fedex.CreateLabelAsync(cfg, order, weight, residential);
                row.TrackingNumber = tracking; row.LabelPdf = pdf; row.Status = OrderShipment.Active;
                order.ShipWeightLbs = weight;
                _audit.Add("ProductOrder", id.ToString(), "FedEx label created", $"{cfg.Environment} {tracking} {weight} lb");
                await _context.SaveChangesAsync();
            }
            catch (Exception ex) when (ex is FedExException or HttpRequestException)
            {
                _context.OrderShipments.Remove(row);
                await _context.SaveChangesAsync();
                return Back("Error", "FedEx couldn't create the label: " + ex.Message);
            }

            // 3. optional pickup (the label stays even if this fails; it can be scheduled again from the order page)
            var msg = $"{validationNote}FedEx label created (tracking {row.TrackingNumber}).";
            if (requestPickup)
            {
                try { msg += " " + await EnsurePickupAsync(cfg, pDate, readyTime, closeTime, row); }
                catch (Exception ex) when (ex is FedExException or HttpRequestException)
                {
                    TempData["EmailWarning"] = "The label was created, but the pickup couldn't be scheduled: " + ex.Message;
                }
            }
            return Back("Notice", msg);
        }


        private static bool TryPickupDate(string? text, out DateOnly date, out string error)
        {
            error = "";
            if (!DateOnly.TryParse(text, out date)) { error = "Choose a pickup date."; return false; }
            var today = DateOnly.FromDateTime(DateTime.Now);
            if (date < today) { error = "The pickup date can't be in the past."; return false; }
            if (date > today.AddDays(14)) { error = "FedEx pickups can only be scheduled up to two weeks ahead."; return false; }
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) { error = "Choose a weekday for the Ground pickup."; return false; }
            return true;
        }


        /// <summary>One pickup per day: later labels for the same day join the existing pickup instead of requesting another.</summary>
        private async Task<string> EnsurePickupAsync(FedExConfig cfg, DateOnly date, string? ready, string? close, OrderShipment shipment)
        {
            var day = date.ToDateTime(TimeOnly.MinValue);
            var existing = await _context.PickupRequests.FirstOrDefaultAsync(p => p.PickupDate == day && p.Environment == cfg.Environment && p.Status == PickupRequest.Active);
            if (existing != null)
            {
                shipment.PickupRequestId = existing.PickupRequestId;
                _audit.Add("ProductOrder", shipment.ProductOrderId.ToString(), "Added to pickup", $"{date:ddd MMM d} (confirmation {existing.ConfirmationCode})");
                await _context.SaveChangesAsync();
                return $"Added to the FedEx pickup already scheduled for {date:ddd MMM d} (confirmation {existing.ConfirmationCode}).";
            }

            var readyT = FedExService.NormalizeTime(ready, cfg.PickupReadyTime);
            var closeT = FedExService.NormalizeTime(close, cfg.PickupCloseTime);
            var pending = new PickupRequest { PickupDate = day, Environment = cfg.Environment, ReadyTime = readyT, CloseTime = closeT, Status = PickupRequest.Pending, CreatedBy = _audit.CurrentUser };
            try { _context.PickupRequests.Add(pending); await _context.SaveChangesAsync(); }
            catch (DbUpdateException)
            {
                _context.Entry(pending).State = EntityState.Detached;
                throw new FedExException("Another pickup for that day is being scheduled right now; try again in a moment.");
            }

            try
            {
                var (code, location) = await _fedex.CreatePickupAsync(cfg, date, readyT, closeT);
                pending.ConfirmationCode = code; pending.Location = location; pending.Status = PickupRequest.Active;
                shipment.PickupRequestId = pending.PickupRequestId;
                _audit.Add("ProductOrder", shipment.ProductOrderId.ToString(), "Pickup scheduled", $"{date:ddd MMM d}, ready {readyT}, latest {closeT}, confirmation {code}");
                await _context.SaveChangesAsync();
                return $"FedEx pickup scheduled for {date:ddd MMM d} (confirmation {code}).";
            }
            catch
            {
                _context.PickupRequests.Remove(pending);
                await _context.SaveChangesAsync();
                throw;
            }
        }


        /// <summary>Which times FedEx offers for a pickup on a date (used by the label dialog).</summary>
        [Authorize(Policy = Policies.Process)]
        [HttpGet("pickup-options")]
        public async Task<IActionResult> PickupOptions(string date)
        {
            if (!TryPickupDate(date, out var d, out var error)) return BadRequest(new { error });
            var cfg = await _fedex.GetConfigAsync();
            if (!cfg.IsComplete) return BadRequest(new { error = "FedEx isn't set up yet." });

            var day = d.ToDateTime(TimeOnly.MinValue);
            var existing = await _context.PickupRequests.AsNoTracking()
                .FirstOrDefaultAsync(p => p.PickupDate == day && p.Environment == cfg.Environment && p.Status == PickupRequest.Active);
            if (existing != null) return Json(new { existing = true, code = existing.ConfirmationCode, ready = existing.ReadyTime, close = existing.CloseTime });

            try
            {
                var options = await _fedex.GetPickupOptionsAsync(cfg, d);
                return Json(new { existing = false, options });
            }
            catch (Exception ex) when (ex is FedExException or HttpRequestException)
            {
                return BadRequest(new { error = ex.Message });
            }
        }


        /// <summary>Schedule (or join) a pickup for an order whose label already exists.</summary>
        [Authorize(Policy = Policies.Process)]
        [HttpPost("label/pickup/{id}")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SchedulePickup(int id, string? pickupDate, string? readyTime, string? closeTime)
        {
            IActionResult Back(string key, string msg) { TempData[key] = msg; return RedirectToAction(nameof(Details), new { id }); }
            var row = await _context.OrderShipments.FirstOrDefaultAsync(x => x.ProductOrderId == id && x.Status == OrderShipment.Active);
            if (row == null) return Back("Error", "Create the label first.");
            if (row.PickupRequestId != null) return Back("Error", "This label already has a pickup.");
            if (!TryPickupDate(pickupDate, out var d, out var err)) return Back("Error", err);
            var cfg = await _fedex.GetConfigAsync();
            try { return Back("Notice", await EnsurePickupAsync(cfg, d, readyTime, closeTime, row)); }
            catch (Exception ex) when (ex is FedExException or HttpRequestException) { return Back("Error", "FedEx couldn't schedule the pickup: " + ex.Message); }
        }


        /// <summary>Cancel the day's pickup (only when this order's label is the only one on it).</summary>
        [Authorize(Policy = Policies.Process)]
        [HttpPost("label/pickup/cancel/{id}")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelPickup(int id)
        {
            IActionResult Back(string key, string msg) { TempData[key] = msg; return RedirectToAction(nameof(Details), new { id }); }
            var row = await _context.OrderShipments.FirstOrDefaultAsync(x => x.ProductOrderId == id && x.Status == OrderShipment.Active);
            if (row?.PickupRequestId == null) return Back("Error", "This label has no pickup.");

            var pickup = await _context.PickupRequests.FirstAsync(p => p.PickupRequestId == row.PickupRequestId);
            var others = await _context.OrderShipments.CountAsync(x => x.PickupRequestId == pickup.PickupRequestId && x.Status == OrderShipment.Active && x.OrderShipmentId != row.OrderShipmentId);
            if (others > 0) return Back("Error", $"{others} other label(s) are on this day's pickup, so it can't be cancelled from here. Remove them first, or call FedEx.");

            try
            {
                var cfg = await _fedex.GetConfigAsync();
                await _fedex.CancelPickupAsync(cfg, pickup.ConfirmationCode!, DateOnly.FromDateTime(pickup.PickupDate));
            }
            catch (Exception ex) when (ex is FedExException or HttpRequestException)
            {
                return Back("Error", "FedEx couldn't cancel the pickup: " + ex.Message);
            }

            pickup.Status = PickupRequest.Cancelled; pickup.CancelledBy = _audit.CurrentUser; pickup.CancelledDate = DateTime.UtcNow;
            row.PickupRequestId = null;
            _audit.Add("ProductOrder", id.ToString(), "Pickup cancelled", $"{pickup.PickupDate:ddd MMM d}, confirmation {pickup.ConfirmationCode}");
            await _context.SaveChangesAsync();
            return Back("Notice", "Pickup cancelled.");
        }


        /// <summary>Correct the ship-to address (e.g. after FedEx says it can't be validated).</summary>
        [Authorize(Policy = Policies.Orders)]
        [HttpPost("address/{id}")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditAddress(int id, string? address, string? city, string? state, string? zip, string? phone)
        {
            IActionResult Back(string key, string msg) { TempData[key] = msg; return RedirectToAction(nameof(Details), new { id }); }
            var order = await _context.ProductOrders.FirstOrDefaultAsync(o => o.ProductOrderId == id);
            if (order == null) return NotFound();
            if (order.StatusId is OrderStatus.Rejected or OrderStatus.Cancelled) return Back("Error", "This order is closed.");

            address = address?.Trim(); city = city?.Trim(); state = state?.Trim().ToUpperInvariant(); zip = zip?.Trim();
            if (string.IsNullOrEmpty(address) || string.IsNullOrEmpty(city)) return Back("Error", "Street address and city are required.");
            if (state == null || !System.Text.RegularExpressions.Regex.IsMatch(state, "^[A-Z]{2}$")) return Back("Error", "Enter the state as a 2-letter code.");
            if (zip == null || !System.Text.RegularExpressions.Regex.IsMatch(zip, @"^\d{5}(-\d{4})?$")) return Back("Error", "Enter a 5-digit zip code (or ZIP+4).");
            var digits = System.Text.RegularExpressions.Regex.Replace(phone ?? "", @"\D", "");

            var before = $"{order.Address}, {order.City}, {order.State?.Trim()} {order.ZipCode}, {order.PhoneNumber}";
            order.Address = address; order.City = city; order.State = state; order.ZipCode = zip;
            if (digits.Length >= 10) order.PhoneNumber = digits;
            order.ModifiedDate = DateTime.UtcNow;
            _audit.Add("ProductOrder", id.ToString(), "Address edited", $"Was: {before} | Now: {address}, {city}, {state} {zip}, {order.PhoneNumber}");
            await _context.SaveChangesAsync();

            var note = order.VendorSentDate != null ? " The JNI email was already sent with the old address – use \"Resend JNI email\" to send the corrected one." : "";
            return Back("Notice", "Address updated." + note);
        }


        [Authorize(Policy = Policies.Orders)]
        [HttpGet("label/{id}/pdf")]
        public async Task<IActionResult> LabelPdf(int id)
        {
            var pdf = await _context.OrderShipments.AsNoTracking()
                .Where(x => x.ProductOrderId == id && x.Status == OrderShipment.Active).Select(x => x.LabelPdf).FirstOrDefaultAsync();
            if (pdf == null) return NotFound();
            Response.Headers["Content-Disposition"] = $"inline; filename=\"fedex-order-{id}.pdf\"";
            return File(pdf, "application/pdf");
        }


        /// <summary>Cancel the FedEx shipment (e.g. wrong weight/address) so a new label can be made.</summary>
        [Authorize(Policy = Policies.Process)]
        [HttpPost("label/void/{id}")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> VoidLabel(int id)
        {
            var row = await _context.OrderShipments.FirstOrDefaultAsync(x => x.ProductOrderId == id && x.Status == OrderShipment.Active);
            if (row == null)
            {
                TempData["Error"] = "There is no active label to void.";
                return RedirectToAction(nameof(Details), new { id });
            }

            try
            {
                var cfg = await _fedex.GetConfigAsync();
                await _fedex.CancelAsync(cfg, row.TrackingNumber!);
            }
            catch (Exception ex) when (ex is FedExException or HttpRequestException)
            {
                TempData["Error"] = "FedEx couldn't cancel the shipment: " + ex.Message;
                return RedirectToAction(nameof(Details), new { id });
            }

            row.Status = OrderShipment.Voided; row.VoidedBy = _audit.CurrentUser; row.VoidedDate = DateTime.UtcNow;
            _audit.Add("ProductOrder", id.ToString(), "FedEx label voided", row.TrackingNumber);
            await _context.SaveChangesAsync();
            TempData["Notice"] = "Label voided. You can create a new one.";
            return RedirectToAction(nameof(Details), new { id });
        }


        [Authorize(Policy = Policies.Approve)]
        [HttpPost("approve/{id}")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Approve(int id)
        {
            var result = await _workflow.ApproveAsync(id);
            if (!result.Success)
            {
                TempData["Error"] = result.Message;
                return RedirectToAction(nameof(Details), new { id });
            }

            TempData["Notice"] = result.Message;
            await TrySendAsync(id, o => _email.SendApprovedAsync(o), "the approval email to the requester");
            await TrySendAsync(id, o => _email.SendVendorAsync(o), "the order email to the vendor (JNI)");
            return RedirectToAction(nameof(Details), new { id });
        }


        /// <summary>Re-send the vendor (JNI) email for an approved/complete order.</summary>
        [Authorize(Policy = Policies.Orders)]
        [HttpPost("resend-vendor/{id}")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResendVendor(int id)
        {
            var order = await _context.ProductOrders.AsNoTracking().FirstOrDefaultAsync(o => o.ProductOrderId == id);
            if (order == null) return NotFound();
            if (order.StatusId != OrderStatus.Approved && order.StatusId != OrderStatus.Complete)
            {
                TempData["Error"] = "Only approved orders can be sent to the vendor.";
                return RedirectToAction(nameof(Details), new { id });
            }

            await TrySendAsync(id, o => _email.SendVendorAsync(o), "the order email to the vendor (JNI)");
            if (TempData["EmailWarning"] == null) TempData["Notice"] = "Vendor email sent.";
            return RedirectToAction(nameof(Details), new { id });
        }


        [Authorize(Policy = Policies.Approve)]
        [HttpPost("reject/{id}")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Reject(int id, string? note)
        {
            var result = await _workflow.RejectAsync(id, note);
            if (!result.Success)
            {
                TempData["Error"] = result.Message;
                return RedirectToAction(nameof(Details), new { id });
            }

            TempData["Notice"] = result.Message;
            await TrySendAsync(id, o => _email.SendRejectedAsync(o), "the rejection email to the requester");
            return RedirectToAction(nameof(Details), new { id });
        }


        [Authorize(Policy = Policies.Process)]
        [HttpPost("complete/{id}")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Complete(int id)
        {
            var result = await _workflow.CompleteAsync(id);
            TempData[result.Success ? "Notice" : "Error"] = result.Message;
            return RedirectToAction(nameof(Details), new { id });
        }


        /// <summary>Re-send the requester email for an approved or rejected order (e.g. after a failed send).</summary>
        [Authorize(Policy = Policies.Orders)]
        [HttpPost("resend/{id}")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Resend(int id)
        {
            var order = await _context.ProductOrders.AsNoTracking().FirstOrDefaultAsync(o => o.ProductOrderId == id);
            if (order == null) return NotFound();

            if (order.StatusId == OrderStatus.Rejected)
                await TrySendAsync(id, o => _email.SendRejectedAsync(o), "the rejection email to the requester");
            else if (order.StatusId == OrderStatus.Approved || order.StatusId == OrderStatus.Complete)
                await TrySendAsync(id, o => _email.SendApprovedAsync(o), "the approval email to the requester");
            else if (order.StatusId == OrderStatus.Submitted)
                await TrySendAsync(id, o => _email.SendSubmittedAsync(o), "the approval-request email");

            if (TempData["EmailWarning"] == null) TempData["Notice"] = "Email sent.";
            return RedirectToAction(nameof(Details), new { id });
        }


        public record TimelineEvent(DateTime? When, string Title, string? By, string? Detail, string Kind);

        /// <summary>One chronological history of the order: status changes, emails, label, pickup, address changes.</summary>
        private async Task<List<TimelineEvent>> BuildTimelineAsync(ProductOrder o)
        {
            var ev = new List<TimelineEvent>();
            void Add(DateTime? when, string title, string? by = null, string? detail = null, string kind = "info") => ev.Add(new(when, title, by, detail, kind));

            Add(o.CreatedDate, "Order submitted", o.Email, null, "submit");
            if (o.ApprovedDate != null) Add(o.ApprovedDate, "Approved", o.ApprovedBy, null, "good");
            if (o.RejectedDate != null) Add(o.RejectedDate, "Rejected", o.RejectedBy, o.RejectionNote, "bad");
            if (o.CancelledDate != null) Add(o.CancelledDate, "Cancelled by requester", o.CancelledBy, "Stock returned", "bad");
            if (o.CompletedDate != null && !o.IsLegacy) Add(o.CompletedDate, "Marked complete", o.CompletedBy, null, "good");
            if (o.VendorSentDate != null) Add(o.VendorSentDate, "Sent to JNI", o.VendorSentBy, "Email with the JNI items and ship-to address", "info");

            foreach (var sh in await _context.OrderShipments.AsNoTracking().Where(x => x.ProductOrderId == o.ProductOrderId && x.Status != OrderShipment.Pending)
                         .Select(x => new { x.CreatedDate, x.CreatedBy, x.TrackingNumber, x.WeightLbs, x.Environment, x.VoidedDate, x.VoidedBy, x.Status }).ToListAsync())
            {
                Add(sh.CreatedDate, "FedEx label created", sh.CreatedBy, $"Tracking {sh.TrackingNumber} · {sh.WeightLbs} lb{(sh.Environment == "sandbox" ? " · sandbox test label" : "")}", "info");
                if (sh.Status == OrderShipment.Voided && sh.VoidedDate != null) Add(sh.VoidedDate, "FedEx label voided", sh.VoidedBy, $"Tracking {sh.TrackingNumber}", "bad");
            }

            // audit entries not already represented above (email sends, address changes, pickups)
            var covered = new[] { "Approved", "Rejected", "Cancelled", "Completed", "FedEx label created", "FedEx label voided" };
            foreach (var a in await _context.AuditLogs.AsNoTracking()
                         .Where(a => a.Entity == "ProductOrder" && a.EntityId == o.ProductOrderId.ToString() && !covered.Contains(a.Action))
                         .OrderBy(a => a.EventDate).ToListAsync())
            {
                // The vendor email is already shown as "Sent to JNI" (from the order's own sent date): don't list it twice.
                // Earlier sends (before a resend) stay visible.
                if (a.Action == "Email sent" && a.Detail != null && a.Detail.Contains("(JNI)") && o.VendorSentDate != null
                    && Math.Abs((a.EventDate - o.VendorSentDate.Value).TotalMinutes) < 2) continue;

                var kind = a.Action.Contains("cancel", StringComparison.OrdinalIgnoreCase) ? "bad" : "info";
                Add(a.EventDate, a.Action, a.User, a.Detail, kind);
            }

            return ev.OrderBy(e => e.When ?? DateTime.MaxValue).ToList();
        }


        private async Task TrySendAsync(int orderId, Func<ProductOrder, Task> send, string what)
        {
            try
            {
                var order = await _context.ProductOrders.AsNoTracking().FirstAsync(o => o.ProductOrderId == orderId);
                await send(order);
                _audit.Add("ProductOrder", orderId.ToString(), "Email sent", what);
                await _context.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                var msg = $"The status was saved, but {what} could not be sent ({ex.Message}).";
                TempData["EmailWarning"] = TempData["EmailWarning"] is string prev ? prev + " " + msg : msg;
            }
        }
    }
}
