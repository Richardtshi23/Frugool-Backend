using HolyWater.Server.Models;
using HolyWater.Server.Models.Dtos;

namespace HolyWater.Server.services
{
    public static class ProductMapper
    {
        public static ProductImageDto ToDto(ProductImage i) => new()
        {
            Id = i.Id,
            Url = i.Url,
            ThumbUrl = ImageUrls.Thumb(i.Url),
            Alt = i.Alt,
            IsPrimary = i.IsPrimary,
            SortOrder = i.SortOrder
        };

        public static ProductDetailDto ToDetail(Product p)
        {
            var images = p.Images.OrderBy(i => i.IsPrimary ? 0 : 1).ThenBy(i => i.SortOrder).ThenBy(i => i.Id).ToList();
            var gallery = images.Select(i => new GalleryImageDto { Url = i.Url, Alt = i.Alt ?? p.Name ?? string.Empty }).ToList();
            // Legacy products with only Product.Image still get a one-item gallery.
            if (gallery.Count == 0 && !string.IsNullOrEmpty(p.Image))
                gallery.Add(new GalleryImageDto { Url = p.Image, Alt = p.Name ?? string.Empty });

            return new ProductDetailDto
            {
                Id = p.Id,
                Name = p.Name,
                Title = p.Title,
                Price = p.Price,
                OldPrice = p.OldPrice,
                Image = p.Image ?? string.Empty,
                Category = p.Category,
                Description = p.Description,
                InStock = p.InStock,
                OnSale = p.Onsale,
                Qty = p.Qty,
                Images = images.Select(ToDto).ToList(),
                GalleryImages = gallery
            };
        }
    }
}
