using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace ClearStore.Models
{
    [Table("ProductInventory")]
    public partial class ProductInventory
    {
        [Key]
        [Column("ProductInventoryId")]
        public int Id { get; set; }

        public int? ProductId { get; set; }

        public int? ProductSizeId { get; set; }

        public int? ProductColorId { get; set; }

        public int? Quantity { get; set; }

        public int? ProductOfficeId { get; set; }

        public int? Threshold { get; set; }

        /// <summary>Legacy per-variant flag, no longer read. Kept so the previous build still works; the store uses <see cref="IsDiscontinued"/>.</summary>
        public bool? IsVisible { get; set; }

        /// <summary>This size/colour has been retired: never shown or orderable, whatever the stock.</summary>
        public bool IsDiscontinued { get; set; }

        /// <summary>For vendor-office rows only: can this item currently be ordered? (Quantity is ignored for vendors.)</summary>
        public bool IsAvailable { get; set; } = true;

        [JsonIgnore]
        public Product? Product { get; set; }

        [JsonIgnore]
        public ProductSize? ProductSize { get; set; }

        [JsonIgnore]
        public ProductColor? ProductColor { get; set; }

        [JsonIgnore]
        public ProductOffice? ProductOffice { get; set; }

        [NotMapped]
        public bool? Selected { get; set; }
    }
}
