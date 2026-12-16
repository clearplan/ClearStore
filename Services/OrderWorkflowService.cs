using ClearStore.Data;
using ClearStore.Models;
using Microsoft.EntityFrameworkCore;

namespace ClearStore.Services
{
    public record OrderActionResult(bool Success, string Message);

    /// <summary>
    /// Order state changes. Every change is a conditional UPDATE on the expected current status, so two admins
    /// clicking at once (or a double-click) can never apply the same transition twice.
    /// Submitted -> Approved -> Complete;  Submitted -> Rejected | Cancelled (both give stock back).
    /// </summary>
    public class OrderWorkflowService
    {
        private readonly StoreContext _context;
        private readonly StockService _stock;
        private readonly AuditService _audit;

        public OrderWorkflowService(StoreContext context, StockService stock, AuditService audit)
        {
            _context = context;
            _stock = stock;
            _audit = audit;
        }

        public async Task<OrderActionResult> ApproveAsync(int orderId)
        {
            var user = _audit.CurrentUser;
            var now = DateTime.UtcNow;
            var n = await _context.ProductOrders
                .Where(o => o.ProductOrderId == orderId && o.StatusId == OrderStatus.Submitted)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.StatusId, OrderStatus.Approved)
                    .SetProperty(o => o.ApprovedBy, user)
                    .SetProperty(o => o.ApprovedDate, now)
                    .SetProperty(o => o.ModifiedDate, now));

            if (n == 0) return new(false, "This order is no longer waiting for approval.");

            _audit.Add("ProductOrder", orderId.ToString(), "Approved");
            await _context.SaveChangesAsync();
            return new(true, "Order approved.");
        }

        public async Task<OrderActionResult> RejectAsync(int orderId, string? note)
        {
            if (string.IsNullOrWhiteSpace(note))
                return new(false, "Enter a note explaining why the order is being rejected.");
            note = note.Trim();

            var user = _audit.CurrentUser;
            var now = DateTime.UtcNow;
            await using var tx = _context.Database.CurrentTransaction == null ? await _context.Database.BeginTransactionAsync() : null;

            var order = await _context.ProductOrders.AsNoTracking().FirstOrDefaultAsync(o => o.ProductOrderId == orderId);
            if (order == null) return new(false, "Order not found.");

            var n = await _context.ProductOrders
                .Where(o => o.ProductOrderId == orderId && o.StatusId == OrderStatus.Submitted)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.StatusId, OrderStatus.Rejected)
                    .SetProperty(o => o.RejectedBy, user)
                    .SetProperty(o => o.RejectedDate, now)
                    .SetProperty(o => o.RejectionNote, note)
                    .SetProperty(o => o.ModifiedDate, now));

            if (n == 0) return new(false, "This order is no longer waiting for approval.");

            if (order.ProductCartId != null) await _stock.RestoreForCartAsync(order.ProductCartId.Value);
            _audit.Add("ProductOrder", orderId.ToString(), "Rejected", note);
            await _context.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync();
            return new(true, "Order rejected. Stock was returned to inventory.");
        }

        /// <summary>The requester withdraws their own order while it is still waiting for approval.</summary>
        public async Task<OrderActionResult> CancelAsync(int orderId, string? requesterUserId)
        {
            var user = _audit.CurrentUser;
            var now = DateTime.UtcNow;
            await using var tx = _context.Database.CurrentTransaction == null ? await _context.Database.BeginTransactionAsync() : null;

            var order = await _context.ProductOrders.AsNoTracking()
                .Where(o => o.ProductOrderId == orderId
                            && _context.ProductCarts.Any(c => c.ProductCartId == o.ProductCartId && c.UserId == requesterUserId))
                .FirstOrDefaultAsync();
            if (order == null) return new(false, "Order not found.");

            var n = await _context.ProductOrders
                .Where(o => o.ProductOrderId == orderId && o.StatusId == OrderStatus.Submitted)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.StatusId, OrderStatus.Cancelled)
                    .SetProperty(o => o.CancelledBy, user)
                    .SetProperty(o => o.CancelledDate, now)
                    .SetProperty(o => o.ModifiedDate, now));

            if (n == 0) return new(false, "Only orders that are still waiting for approval can be cancelled.");

            if (order.ProductCartId != null) await _stock.RestoreForCartAsync(order.ProductCartId.Value);
            _audit.Add("ProductOrder", orderId.ToString(), "Cancelled", "by requester");
            await _context.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync();
            return new(true, "Your order was cancelled.");
        }

        public async Task<OrderActionResult> CompleteAsync(int orderId)
        {
            var user = _audit.CurrentUser;
            var now = DateTime.UtcNow;
            var n = await _context.ProductOrders
                .Where(o => o.ProductOrderId == orderId && o.StatusId == OrderStatus.Approved)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.StatusId, OrderStatus.Complete)
                    .SetProperty(o => o.CompletedBy, user)
                    .SetProperty(o => o.CompletedDate, now)
                    .SetProperty(o => o.ModifiedDate, now));

            if (n == 0) return new(false, "Only approved orders can be completed.");

            _audit.Add("ProductOrder", orderId.ToString(), "Completed");
            await _context.SaveChangesAsync();
            return new(true, "Order marked complete.");
        }
    }
}
