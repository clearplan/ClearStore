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
        public int? PickupRequestId { get; set; }
    }

    /// <summary>A FedEx Ground pickup for one day; every label that day joins it.</summary>
    [Table("PickupRequest")]
    public class PickupRequest
    {
        public const string Pending = "Pending";
        public const string Active = "Active";
        public const string Cancelled = "Cancelled";

        [Key] public int PickupRequestId { get; set; }
        public DateTime PickupDate { get; set; }
        [StringLength(20)] public string? ReadyTime { get; set; }
        [StringLength(20)] public string? CloseTime { get; set; }
        [StringLength(60)] public string? ConfirmationCode { get; set; }
        [StringLength(60)] public string? Location { get; set; }
        [StringLength(20)] public string Status { get; set; } = Pending;
        [StringLength(20)] public string? Environment { get; set; }
        [StringLength(256)] public string? CreatedBy { get; set; }
        public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
        [StringLength(256)] public string? CancelledBy { get; set; }
        public DateTime? CancelledDate { get; set; }
    }
}
