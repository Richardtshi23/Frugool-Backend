using System.ComponentModel.DataAnnotations;

namespace HolyWater.Server.Models.Dtos
{
    public class ProductCreateRequest
    {
        [Required, StringLength(200)] public string Name { get; set; } = string.Empty;
        [Required, StringLength(300)] public string Title { get; set; } = string.Empty;
        [Range(0, 10000000)] public decimal Price { get; set; }
        [Range(0, 10000000)] public decimal OldPrice { get; set; }
        [StringLength(100)] public string? Category { get; set; }
        public string? Description { get; set; }
        public bool InStock { get; set; }
        public bool OnSale { get; set; }
        [Range(0, int.MaxValue)] public int Qty { get; set; }
        public IFormFile? MainImage { get; set; }
        public List<IFormFile>? SecondaryImages { get; set; }
        public List<string>? SecondaryAlts { get; set; }
    }

    public class ProductUpdateRequest : ProductCreateRequest
    {
        public List<int>? RemoveImageIds { get; set; }
        public int? NewPrimaryImageId { get; set; }
        public List<int>? ImageOrder { get; set; }
    }

    public class ReorderImagesRequest
    {
        public List<int> ImageIds { get; set; } = new();
    }

    public class ProductImageDto
    {
        public int Id { get; set; }
        public string Url { get; set; } = string.Empty;
        public string? ThumbUrl { get; set; }
        public string? Alt { get; set; }
        public bool IsPrimary { get; set; }
        public int SortOrder { get; set; }
    }

    public class GalleryImageDto
    {
        public string Url { get; set; } = string.Empty;
        public string Alt { get; set; } = string.Empty;
    }

    public class ProductDetailDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public decimal Price { get; set; }
        public decimal OldPrice { get; set; }
        public string Image { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public bool InStock { get; set; }
        public bool OnSale { get; set; }
        public int Qty { get; set; }
        public bool LowStock { get; set; }
        public double AverageRating { get; set; }
        public int ReviewCount { get; set; }
        public List<ProductImageDto> Images { get; set; } = new();
        public List<GalleryImageDto> GalleryImages { get; set; } = new();
    }

    public class ProductListItemDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public decimal Price { get; set; }
        public decimal OldPrice { get; set; }
        public string Image { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public bool InStock { get; set; }
        public bool OnSale { get; set; }
        public int Qty { get; set; }
        public bool LowStock { get; set; }
        public double AverageRating { get; set; }
        public int ReviewCount { get; set; }
        public int ImageCount { get; set; }
    }
}
