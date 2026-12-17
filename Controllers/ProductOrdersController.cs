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

        [Authorize(Policy = Policies.Orders)]
        public async Task<IActionResult> Index(int? status = null)
        {
            var counts = await _context.ProductOrders.AsNoTracking()
                .GroupBy(o => o.StatusId).Select(g => new { g.Key, N = g.Count() }).ToListAsync();
            ViewBag.Counts = counts.ToDictionary(c => c.Key ?? OrderStatus.Submitted, c => c.N);
            ViewBag.Status = status;
            ViewBag.Notice = TempData["Notice"];
            ViewBag.Error = TempData["Error"];

            var query = _context.ProductOrders.AsNoTracking().Include(d => d.StatusCategory).AsQueryable();
            if (status.HasValue) query = query.Where(o => o.StatusId == status.Value);

            var orders = await query.OrderByDescending(d => d.ProductOrderId).ToListAsync();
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
                            .Where(d => d.ProductId == pi.ProductId)
                            .Select(i => i.ImageData)
                            .FirstOrDefault(),
                        ImageDetail = _context.ProductImages
                            .Where(d => d.ProductId == pi.ProductId)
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
                    Image = _context.ProductImages.Where(d => d.ProductId == pi.ProductId).Select(i => i.ImageData).FirstOrDefault(),
                    ImageDetail = _context.ProductImages
                        .Where(d => d.ProductId == pi.ProductId)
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
                        .Where(d => d.ProductId == pi.ProductId)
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
                .Select(x => new { x.OrderShipmentId, x.TrackingNumber, x.WeightLbs, x.CreatedBy, x.CreatedDate, x.Environment }).FirstOrDefaultAsync();

            ViewBag.Notice = TempData["Notice"];
            ViewBag.Error = TempData["Error"];
            ViewBag.EmailWarning = TempData["EmailWarning"];

            return View(new ProductOrderDetailModel { ProductOrder = order, ProductOrderItems = items });
        }


        /// <summary>Create the FedEx label for the Westborough items of an approved order.</summary>
        [Authorize(Policy = Policies.Process)]
        [HttpPost("label/{id}")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateLabel(int id, decimal weight)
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

            var hasStocked = await _context.ProductItems.AnyAsync(i => i.ProductCartId == order.ProductCartId &&
                (i.ProductInventory == null || i.ProductInventory.ProductOffice == null || !i.ProductInventory.ProductOffice.IsVendor));
            if (!hasStocked) return Back("Error", "Everything on this order ships direct from JNI, so there is nothing to label.");

            // reserve the one live label for this order (unique index) BEFORE calling FedEx, so a double-click can't create two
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
                var (tracking, pdf) = await _fedex.CreateLabelAsync(cfg, order, weight);
                row.TrackingNumber = tracking; row.LabelPdf = pdf; row.Status = OrderShipment.Active;
                order.ShipWeightLbs = weight;
                _audit.Add("ProductOrder", id.ToString(), "FedEx label created", $"{cfg.Environment} {tracking} {weight} lb");
                await _context.SaveChangesAsync();
                return Back("Notice", $"FedEx label created (tracking {tracking}).");
            }
            catch (Exception ex) when (ex is FedExException or HttpRequestException)
            {
                _context.OrderShipments.Remove(row);
                await _context.SaveChangesAsync();
                return Back("Error", "FedEx couldn't create the label: " + ex.Message);
            }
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


        private async Task TrySendAsync(int orderId, Func<ProductOrder, Task> send, string what)
        {
            try
            {
                var order = await _context.ProductOrders.AsNoTracking().FirstAsync(o => o.ProductOrderId == orderId);
                await send(order);
            }
            catch (Exception ex)
            {
                var msg = $"The status was saved, but {what} could not be sent ({ex.Message}).";
                TempData["EmailWarning"] = TempData["EmailWarning"] is string prev ? prev + " " + msg : msg;
            }
        }
    }
}
