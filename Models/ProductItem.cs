using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace ClearStore.Models
{
    [Table("ProductItem")]
    public partial class ProductItem
    {
        [Key]
        public int ProductItemId { get; set; }

        public int? ProductId { get; set; }

        public int? ProductSizeId { get; set; }

        public int? ProductColorId { get; set; }

        public int? ProductGenderId { get; set; }

        public string? UserId { get; set; }

        public int? Quantity { get; set; }

        public int? ProductCartId { get; set; }

        public int? ProductInventoryId { get; set; }

        /// <summary>True once stock for this line was taken out of inventory at order submit (so it can be restored on reject/cancel).</summary>
        public bool StockDeducted { get; set; }

        /// <summary>Vendor (JNI) invoice number this line was billed on; <see cref="VendorInvoices.Legacy"/> = intentionally excluded.</summary>
        [StringLength(60)] public string? VendorInvoice { get; set; }
        [StringLength(256)] public string? VendorInvoicedBy { get; set; }
        public DateTime? VendorInvoicedDate { get; set; }


        [ForeignKey(nameof(ProductId))]
        public virtual Product? Product { get; set; }

        [ForeignKey(nameof(ProductSizeId))]
        public virtual ProductSize? ProductSize { get; set; }

        [ForeignKey(nameof(ProductColorId))]
        public virtual ProductColor? ProductColor { get; set; }
        
        //[ForeignKey(nameof(ProductGenderId))]
        //public virtual ProductGender? ProductGender { get; set; }

        [ForeignKey(nameof(ProductCartId))]
        public virtual ProductCart? ProductCart { get; set; }

        [ForeignKey(nameof(ProductInventoryId))]
        public virtual ProductInventory? ProductInventory { get; set; }

        [NotMapped]
        public bool? SelectedColor { get; set; }

        [NotMapped]
        public bool? SelectedSize { get; set; }

    }
}

namespace ClearStore.Models
{
    public static class VendorInvoices
    {
        public const string Legacy = "LEGACY";
    }
}
