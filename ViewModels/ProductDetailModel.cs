using ClearStore.Models;

namespace ClearStore.ViewModels
{
    public record VariantStock(int? ColorId, int? SizeId, int Quantity);

    public class ProductDetailModel
    {
        public string UserId { get; set; } = null!;

        public int Quantity { get; set; }

        public int? SelectedColorId { get; set; }

        public int? SelectedSizeId { get; set; }

        public Product Product { get; set; } = new Product();

        public List<ProductColor> ProductColors { get; set; } = new List<ProductColor>();

        public List<ProductGender> ProductGenders { get; set; } = new List<ProductGender>();

        public List<ProductSize> ProductSizes { get; set; } = new List<ProductSize>();

        /// <summary>Orderable quantity per colour/size (see StockService).</summary>
        public List<VariantStock> Variants { get; set; } = new();

        /// <summary>Largest orderable quantity of any variant (limit for products without colour/size).</summary>
        public int MaxQuantity { get; set; }

        public List<Product> SimilarProducts { get; set; } = new List<Product>();
    }
}
