using ClearStore.Data;
using ClearStore.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Graph;
using Microsoft.Graph.Me.SendMail;
using Microsoft.Graph.Models;
using System.Net;
using System.Text;

namespace ClearStore.Services
{
    /// <summary>
    /// Short order emails: items, who/where, and a link. Only the vendor email carries pictures (small inline thumbnails).
    /// Sent as the signed-in user (delegated Mail.Send).
    /// </summary>
    public class OrderEmailService
    {
        private readonly StoreContext _context;
        private readonly GraphServiceClient _graph;
        private readonly NotificationService _notifications;
        private readonly IHttpContextAccessor _http;

        public OrderEmailService(StoreContext context, GraphServiceClient graph, NotificationService notifications, IHttpContextAccessor http)
        {
            _context = context;
            _graph = graph;
            _notifications = notifications;
            _http = http;
        }

        private string OrderLink(int orderId)
        {
            var req = _http.HttpContext!.Request;
            return $"{req.Scheme}://{req.Host}/product-orders/details/{orderId}";
        }

        private string MyOrdersLink()
        {
            var req = _http.HttpContext!.Request;
            return $"{req.Scheme}://{req.Host}/my-orders";
        }

        private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

        private async Task<string> ItemsHtmlAsync(int? cartId)
        {
            var items = await _context.ProductItems.AsNoTracking()
                .Where(i => i.ProductCartId == cartId)
                .Select(i => new
                {
                    Name = i.Product != null ? i.Product.Name : "(removed product)",
                    Size = i.ProductSize != null ? i.ProductSize.Name : null,
                    Color = i.ProductColor != null ? i.ProductColor.Name : null,
                    Gender = i.Product != null && i.Product.ProductGender != null ? i.Product.ProductGender.Name : null,
                    Qty = i.Quantity ?? 0,
                    Vendor = i.ProductInventory != null && i.ProductInventory.ProductOffice != null && i.ProductInventory.ProductOffice.IsVendor
                })
                .ToListAsync();

            var sb = new StringBuilder("<table style=\"border-collapse:collapse;font-size:14px\"><thead><tr>" +
                "<th align=\"left\" style=\"padding:4px 12px 4px 0\">Qty</th><th align=\"left\" style=\"padding:4px 12px\">Item</th>" +
                "<th align=\"left\" style=\"padding:4px 12px\">Details</th><th align=\"left\" style=\"padding:4px 12px\">Ships from</th></tr></thead><tbody>");
            foreach (var i in items)
            {
                var details = string.Join(" · ", new[] { i.Size?.Trim(), i.Color?.Trim(), i.Gender?.Trim() }.Where(x => !string.IsNullOrWhiteSpace(x)));
                sb.Append($"<tr><td style=\"padding:4px 12px 4px 0\">{i.Qty}</td><td style=\"padding:4px 12px\">{E(i.Name)}</td>" +
                          $"<td style=\"padding:4px 12px\">{E(details)}</td><td style=\"padding:4px 12px\">{(i.Vendor ? "JNI" : "Westborough")}</td></tr>");
            }
            sb.Append("</tbody></table>");
            return sb.ToString();
        }

        private static string ShipTo(ProductOrder o)
        {
            var phone = Extensions.GeneralExtensions.FormatPhone(o.PhoneNumber);
            return $"<div><b>{E(o.Recipient)}</b></div><div>{E(o.Address)}</div><div>{E(o.City)}, {E(o.State?.Trim())} {E(o.ZipCode)}</div>" +
                   (string.IsNullOrEmpty(phone) ? "" : $"<div>{E(phone)}</div>") +
                   (string.IsNullOrWhiteSpace(o.Notes) ? "" : $"<div style=\"margin-top:6px\"><i>Notes:</i> {E(o.Notes)}</div>");
        }

        /// <summary>One email ready to send; Images are inline attachments referenced by "cid:" in the HTML.</summary>
        public record EmailDraft(string Subject, string Html, List<Recipient> To, List<Recipient> Cc, List<FileAttachment> Images);

        private static string Wrap(string html) => $"<div style=\"font-family:Segoe UI,Arial,sans-serif;font-size:14px;max-width:720px\">{html}</div>";

        private async Task SendAsync(string subject, string html, IEnumerable<Recipient> to, IEnumerable<Recipient>? cc = null, List<FileAttachment>? images = null)
        {
            var toList = to.ToList();
            if (toList.Count == 0) throw new InvalidOperationException("No recipients are configured for this email (Admin > Notifications).");

            await _graph.Me.SendMail.PostAsync(new SendMailPostRequestBody
            {
                Message = new Message
                {
                    Subject = subject,
                    Body = new ItemBody { ContentType = BodyType.Html, Content = Wrap(html) },
                    ToRecipients = toList,
                    CcRecipients = cc?.ToList(),
                    Attachments = images is { Count: > 0 } ? images.Cast<Attachment>().ToList() : null
                },
                SaveToSentItems = true
            });
        }

        private static Recipient Addr(string a) => new() { EmailAddress = new EmailAddress { Address = a } };

        /// <summary>New order -> approvers (routing: OrderSubmitted).</summary>
        public async Task SendSubmittedAsync(ProductOrder order)
        {
            var to = await _notifications.ResolveAsync(NotificationEvents.OrderSubmitted, strictGroups: true);
            var link = OrderLink(order.ProductOrderId);
            var html = $"<p><b>New ClearStore order #{order.ProductOrderId}</b> is waiting for approval.</p>" +
                       $"<h4 style=\"margin:12px 0 4px\">Items</h4>{await ItemsHtmlAsync(order.ProductCartId)}" +
                       $"<h4 style=\"margin:12px 0 4px\">Ship to</h4>{ShipTo(order)}" +
                       $"<p style=\"margin-top:16px\"><a href=\"{link}\" style=\"background:#0b5cad;color:#fff;padding:8px 14px;border-radius:6px;text-decoration:none\">Review, approve or reject</a></p>" +
                       $"<p style=\"color:#666\">Or open: {link}</p>";
            await SendAsync($"New ClearStore order #{order.ProductOrderId} – {order.Recipient}", html, to);
        }

        /// <summary>Approved -> requester (copy to OrderApproved routing).</summary>
        public async Task SendApprovedAsync(ProductOrder order)
        {
            if (string.IsNullOrWhiteSpace(order.Email)) throw new InvalidOperationException("The order has no requester email address.");
            var cc = await _notifications.ResolveAsync(NotificationEvents.OrderApproved);
            var html = $"<p>Good news – your ClearStore order <b>#{order.ProductOrderId}</b> was approved and is being processed.</p>" +
                       $"<h4 style=\"margin:12px 0 4px\">Items</h4>{await ItemsHtmlAsync(order.ProductCartId)}" +
                       $"<h4 style=\"margin:12px 0 4px\">Ship to</h4>{ShipTo(order)}" +
                       $"<p><a href=\"{MyOrdersLink()}\">View your orders</a></p>";
            await SendAsync($"Your ClearStore order #{order.ProductOrderId} was approved", html, new[] { Addr(order.Email) }, cc.Where(c => !string.Equals(c.EmailAddress?.Address, order.Email, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>Rejected -> requester with the admin's note (copy to OrderRejected routing).</summary>
        public async Task SendRejectedAsync(ProductOrder order)
        {
            if (string.IsNullOrWhiteSpace(order.Email)) throw new InvalidOperationException("The order has no requester email address.");
            var cc = await _notifications.ResolveAsync(NotificationEvents.OrderRejected);
            var html = $"<p>Your ClearStore order <b>#{order.ProductOrderId}</b> was not approved.</p>" +
                       $"<p style=\"padding:8px 12px;border-left:4px solid #c0392b;background:#fafafa\"><b>Reason:</b> {E(order.RejectionNote)}</p>" +
                       $"<h4 style=\"margin:12px 0 4px\">Items</h4>{await ItemsHtmlAsync(order.ProductCartId)}" +
                       "<p>If you still need these items, please place a new order.</p>" +
                       $"<p><a href=\"{MyOrdersLink()}\">View your orders</a></p>";
            await SendAsync($"Your ClearStore order #{order.ProductOrderId} was not approved", html, new[] { Addr(order.Email) }, cc.Where(c => !string.Equals(c.EmailAddress?.Address, order.Email, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>
        /// The photo to show for an ordered product and color, or null when we can't tell which one is right
        /// (a wrong-color picture could make the vendor ship the wrong item, so no picture is better).
        /// </summary>
        private async Task<int?> PickPhotoAsync(int productId, int? colorId)
        {
            var photos = await _context.ProductImages.AsNoTracking().Where(p => p.ProductId == productId)
                .OrderBy(p => p.Id).Select(p => new { p.Id, p.ProductColorId }).ToListAsync();
            if (photos.Count == 0) return null;
            if (colorId == null) return photos[0].Id;                               // no color was ordered

            var match = photos.FirstOrDefault(p => p.ProductColorId == colorId);
            if (match != null) return match.Id;

            var untagged = photos.FirstOrDefault(p => p.ProductColorId == null);    // never a photo tagged as another color
            if (untagged == null) return null;
            if (photos.Count == 1) return untagged.Id;

            var colors = await _context.ProductInventory.AsNoTracking().Where(i => i.ProductId == productId && i.ProductColorId != null)
                .Select(i => i.ProductColorId).Distinct().CountAsync();
            return colors <= 1 ? untagged.Id : null;                                // several photos of a one-color item are fine
        }

        /// <summary>Builds (but does not send) one email per vendor office on the order, containing only that vendor's lines.</summary>
        public async Task<List<EmailDraft>> BuildVendorEmailsAsync(ProductOrder order)
        {
            var lines = await _context.ProductItems.AsNoTracking()
                .Where(i => i.ProductCartId == order.ProductCartId && i.ProductInventory != null && i.ProductInventory.ProductOffice != null && i.ProductInventory.ProductOffice.IsVendor)
                .Select(i => new
                {
                    OfficeId = i.ProductInventory!.ProductOfficeId,
                    i.ProductId,
                    i.ProductColorId,
                    Name = i.Product != null ? i.Product.Name : "(removed product)",
                    Size = i.ProductSize != null ? i.ProductSize.Name : null,
                    Color = i.ProductColor != null ? i.ProductColor.Name : null,
                    Gender = i.Product != null && i.Product.ProductGender != null ? i.Product.ProductGender.Name : null,
                    Qty = i.Quantity ?? 0
                }).ToListAsync();

            var drafts = new List<EmailDraft>();
            if (lines.Count == 0) return drafts;

            // one thumbnail per photo actually needed, chosen by the ordered color
            var photoFor = new Dictionary<(int Product, int? Color), int>();
            var thumbnails = new Dictionary<int, (byte[] Jpeg, int Width, int Height)>();
            foreach (var key in lines.Where(l => l.ProductId != null).Select(l => (Product: l.ProductId!.Value, Color: l.ProductColorId)).Distinct())
            {
                if (await PickPhotoAsync(key.Product, key.Color) is not int imageId) continue;
                if (!thumbnails.ContainsKey(imageId))
                {
                    var data = await _context.ProductImages.AsNoTracking().Where(p => p.Id == imageId).Select(p => p.ImageData).FirstOrDefaultAsync();
                    if (EmailThumbnail.Create(data) is not { } thumb) continue;
                    thumbnails[imageId] = thumb;
                }
                photoFor[key] = imageId;
            }

            var cc = (await _notifications.ResolveAsync(NotificationEvents.VendorOrderSent)).ToList();
            foreach (var group in lines.GroupBy(l => l.OfficeId))
            {
                var office = await _context.ProductOffices.AsNoTracking().FirstAsync(o => o.Id == group.Key);
                var addrs = (office.VendorEmail ?? "").Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (addrs.Length == 0)
                    throw new InvalidOperationException($"No order email is set for {office.Location?.Trim()} (Admin > Office locations).");

                var images = new Dictionary<int, FileAttachment>();
                var sb = new StringBuilder("<table style=\"border-collapse:collapse;font-size:14px\"><thead><tr>" +
                    "<th align=\"left\" style=\"padding:4px 12px 4px 0\">Photo</th><th align=\"left\" style=\"padding:4px 12px\">Qty</th>" +
                    "<th align=\"left\" style=\"padding:4px 12px\">Item</th><th align=\"left\" style=\"padding:4px 12px\">Details</th></tr></thead><tbody>");
                foreach (var l in group)
                {
                    var photo = "";
                    if (l.ProductId is int pid && photoFor.TryGetValue((pid, l.ProductColorId), out var imageId))
                    {
                        var t = thumbnails[imageId];
                        var cid = $"photo-{imageId}";
                        images[imageId] = new FileAttachment { OdataType = "#microsoft.graph.fileAttachment", Name = $"{cid}.jpg", ContentType = "image/jpeg", ContentBytes = t.Jpeg, ContentId = cid, IsInline = true };
                        photo = $"<img src=\"cid:{cid}\" width=\"{t.Width}\" height=\"{t.Height}\" alt=\"{E(l.Name)}\" style=\"display:block\">";
                    }
                    var details = string.Join(" · ", new[] { l.Size?.Trim(), l.Color?.Trim(), l.Gender?.Trim() }.Where(x => !string.IsNullOrWhiteSpace(x)));
                    const string cell = "padding:6px 12px;border-top:1px solid #e1e6eb;vertical-align:middle";
                    sb.Append($"<tr><td width=\"120\" align=\"center\" style=\"{cell};padding-left:0\">{photo}</td><td style=\"{cell}\">{l.Qty}</td>" +
                              $"<td style=\"{cell}\">{E(l.Name)}</td><td style=\"{cell}\">{E(details)}</td></tr>");
                }
                sb.Append("</tbody></table>");

                var html = $"<p>Please fulfil the following ClearPlan store order and <b>ship it directly to the recipient below</b>. " +
                           $"Please reference <b>ClearStore order #{order.ProductOrderId}</b> on your invoice.</p>" +
                           $"<h4 style=\"margin:12px 0 4px\">Items</h4>{sb}" +
                           "<p style=\"color:#666;font-size:12px\">Please go by the size and color listed.</p>" +
                           $"<h4 style=\"margin:12px 0 4px\">Ship to</h4>{ShipTo(order)}";

                drafts.Add(new EmailDraft($"ClearPlan order #{order.ProductOrderId} – please ship to {order.Recipient}", html,
                    addrs.Select(Addr).ToList(), cc, images.Values.ToList()));
            }
            return drafts;
        }

        /// <summary>
        /// Approved -> each vendor (e.g. JNI) gets ONLY its own lines, with the customer ship-to.
        /// Returns the number of vendor emails sent (0 = the order has no vendor lines).
        /// </summary>
        public async Task<int> SendVendorAsync(ProductOrder order)
        {
            var drafts = await BuildVendorEmailsAsync(order);
            if (drafts.Count == 0) return 0;

            foreach (var d in drafts) await SendAsync(d.Subject, d.Html, d.To, d.Cc, d.Images);

            var now = DateTime.UtcNow;
            var who = _http.HttpContext?.User.FindFirst("preferred_username")?.Value;
            await _context.ProductOrders.Where(o => o.ProductOrderId == order.ProductOrderId)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.VendorSentDate, now).SetProperty(o => o.VendorSentBy, who));
            return drafts.Count;
        }
    }
}
