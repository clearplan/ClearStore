using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

#nullable disable
namespace ClearStore.Models
{
    [Table("ProductOrder")]
    public partial class ProductOrder
    {
        [Key]
        public int ProductOrderId { get; set; }

        public int? ProductCartId { get; set; }

        [StringLength(100)]
        public string Recipient { get; set; }

        [StringLength(256)]
        public string Address { get; set; }

        [StringLength(100)]
        public string City { get; set; }

        [StringLength(3)]
        public string State { get; set; }

        // Stored as text so leading zeros survive (e.g. 01581). Legacy int column "ZipCode" is retired.
        [Column("ZipCodeText")]
        [StringLength(10)]
        [Display(Name = "Zip Code")]
        [Required]
        [RegularExpression(@"^\d{5}(-\d{4})?$", ErrorMessage = "Enter a 5-digit zip code.")]
        public string ZipCode { get; set; }

        [DataType(DataType.PhoneNumber)]
        [Display(Name = "Phone Number")]
        [Column("PhoneNumberText")]
        [StringLength(20)]
        public string PhoneNumber { get; set; }

        public string Notes { get; set; }

        public DateTime? CreatedDate { get; set; }

        public DateTime? ModifiedDate { get; set; }

        [StringLength(100)]
        public string Email { get; set; }

        [Column("Status")]
        public int? StatusId { get; set; }

        [ForeignKey(nameof(StatusId))]
        public ProductOrderStatusCategory StatusCategory { get; set; }

        public string ApprovedBy { get; set; }
        public DateTime? ApprovedDate { get; set; }
        public string RejectedBy { get; set; }
        public DateTime? RejectedDate { get; set; }
        public string RejectionNote { get; set; }
        public string CancelledBy { get; set; }
        public DateTime? CancelledDate { get; set; }
        public string CompletedBy { get; set; }
        public DateTime? CompletedDate { get; set; }

        /// <summary>Order existed before the approval workflow (kept out of approval and vendor-invoice queues).</summary>
        public bool IsLegacy { get; set; }

        /// <summary>When the vendor (JNI) lines of this order were emailed to the vendor.</summary>
        public DateTime? VendorSentDate { get; set; }
        public string? VendorSentBy { get; set; }

        /// <summary>Per-order package weight override for shipping labels (null = use the default setting).</summary>
        public decimal? ShipWeightLbs { get; set; }

    }
}
