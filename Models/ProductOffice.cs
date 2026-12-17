using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace ClearStore.Models
{
    [Table("ProductOffice")]
    public partial class ProductOffice
    {
        [Key]
        [Column("ProductOfficeId")]
        public int Id { get; set; }

        [StringLength(100)]
        public string? Location { get; set; } = null!;

        public bool CanShip { get; set; }

        /// <summary>Third-party vendor (e.g. JNI): fulfils items directly, no quantity tracking.</summary>
        public bool IsVendor { get; set; }

        /// <summary>Vendor order inbox; one or more addresses separated by ; or ,</summary>
        [StringLength(512)] public string? VendorEmail { get; set; }
        [StringLength(200)] public string? Address { get; set; }
        [StringLength(100)] public string? City { get; set; }
        [StringLength(50)] public string? State { get; set; }
        [StringLength(20)] public string? ZipCode { get; set; }
        [StringLength(40)] public string? Phone { get; set; }
    }
}
