using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ClearStore.Models
{
    public enum StoreCapability
    {
        ManageCatalog,
        ApproveOrders,
        ProcessOrders,
        ReconcileInvoices,
        ViewReports,
        ManageAdmins,
        ManageSettings
    }

    [Table("StoreAdmin")]
    public class StoreAdmin
    {
        [Key]
        public int StoreAdminId { get; set; }
        [StringLength(256)]
        public string UserPrincipalName { get; set; } = "";
        [StringLength(64)]
        public string? ObjectId { get; set; }
        [StringLength(256)]
        public string? DisplayName { get; set; }
        public bool IsActive { get; set; } = true;

        public bool CanManageCatalog { get; set; }
        public bool CanApproveOrders { get; set; }
        public bool CanProcessOrders { get; set; }
        public bool CanReconcileInvoices { get; set; }
        public bool CanViewReports { get; set; }
        public bool CanManageAdmins { get; set; }
        public bool CanManageSettings { get; set; }

        public string? AddedBy { get; set; }
        public DateTime AddedDate { get; set; } = DateTime.UtcNow;
        public string? ModifiedBy { get; set; }
        public DateTime? ModifiedDate { get; set; }

        public bool Has(StoreCapability c) => c switch
        {
            StoreCapability.ManageCatalog => CanManageCatalog,
            StoreCapability.ApproveOrders => CanApproveOrders,
            StoreCapability.ProcessOrders => CanProcessOrders,
            StoreCapability.ReconcileInvoices => CanReconcileInvoices,
            StoreCapability.ViewReports => CanViewReports,
            StoreCapability.ManageAdmins => CanManageAdmins,
            StoreCapability.ManageSettings => CanManageSettings,
            _ => false
        };

        public void Set(StoreCapability c, bool value)
        {
            switch (c)
            {
                case StoreCapability.ManageCatalog: CanManageCatalog = value; break;
                case StoreCapability.ApproveOrders: CanApproveOrders = value; break;
                case StoreCapability.ProcessOrders: CanProcessOrders = value; break;
                case StoreCapability.ReconcileInvoices: CanReconcileInvoices = value; break;
                case StoreCapability.ViewReports: CanViewReports = value; break;
                case StoreCapability.ManageAdmins: CanManageAdmins = value; break;
                case StoreCapability.ManageSettings: CanManageSettings = value; break;
            }
        }
    }

    public static class NotificationEvents
    {
        public const string OrderSubmitted = "OrderSubmitted";
        public const string OrderApproved = "OrderApproved";
        public const string OrderRejected = "OrderRejected";
        public const string OrderShipped = "OrderShipped";
        public const string VendorOrderSent = "VendorOrderSent";
        public const string LowStock = "LowStock";

        public static readonly (string Key, string Title, string Help)[] All =
        {
            (OrderSubmitted, "Order submitted", "Sent to approvers when someone places an order."),
            (OrderApproved, "Order approved", "Copy of the approval (the requester is always notified)."),
            (OrderRejected, "Order rejected", "Copy of the rejection note (the requester is always notified)."),
            (OrderShipped, "Order shipped", "Copy of the shipping notice."),
            (VendorOrderSent, "Order sent to vendor", "Copy of the email sent to JNI."),
            (LowStock, "Low stock", "Alerts when an item drops below its threshold."),
        };
    }

    [Table("NotificationRoute")]
    public class NotificationRoute
    {
        [Key]
        public int NotificationRouteId { get; set; }
        [StringLength(50)]
        public string EventType { get; set; } = "";
        [StringLength(10)]
        public string RecipientType { get; set; } = "Address"; // Address | Group
        [StringLength(256)]
        public string Recipient { get; set; } = "";
        [StringLength(256)]
        public string? Label { get; set; }
        public bool IsActive { get; set; } = true;
        public string? AddedBy { get; set; }
        public DateTime AddedDate { get; set; } = DateTime.UtcNow;
    }

    [Table("StoreSetting")]
    public class StoreSetting
    {
        [Key]
        [StringLength(100)]
        public string SettingKey { get; set; } = "";
        public string? SettingValue { get; set; }
        public string? ModifiedBy { get; set; }
        public DateTime? ModifiedDate { get; set; }
    }

    [Table("AuditLog")]
    public class AuditLog
    {
        [Key]
        public long AuditLogId { get; set; }
        public DateTime EventDate { get; set; } = DateTime.UtcNow;
        [Column("User")]
        public string? User { get; set; }
        [StringLength(100)]
        public string Entity { get; set; } = "";
        [StringLength(100)]
        public string? EntityId { get; set; }
        [StringLength(100)]
        public string Action { get; set; } = "";
        public string? Detail { get; set; }
    }
}
