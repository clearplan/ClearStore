using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ClearStore.Models
{
    /// <summary>A shipping label created for an order (Westborough items only; JNI ships direct).</summary>
    [Table("OrderShipment")]
    public class OrderShipment
    {
        public const string Pending = "Pending";
        public const string Active = "Active";
        public const string Voided = "Voided";

        [Key] public int OrderShipmentId { get; set; }
        public int ProductOrderId { get; set; }
        [StringLength(20)] public string Status { get; set; } = Pending;
        [StringLength(20)] public string Carrier { get; set; } = "FedEx";
        [StringLength(20)] public string? Environment { get; set; }
        [StringLength(60)] public string? ServiceType { get; set; }
        public decimal WeightLbs { get; set; }
        [StringLength(60)] public string? TrackingNumber { get; set; }
        public byte[]? LabelPdf { get; set; }
        [StringLength(256)] public string? CreatedBy { get; set; }
        public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
        [StringLength(256)] public string? VoidedBy { get; set; }
        public DateTime? VoidedDate { get; set; }
    }
}
