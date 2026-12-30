using HolyWater.Server.Interfaces;
using HolyWater.Server.Models;
using HolyWater.Server.Models.Dtos;
using Microsoft.EntityFrameworkCore;

namespace HolyWater.Server.services
{
    public class ProductsAdminService : IProductsAdminService
    {
        readonly AppDbContext _context;
        readonly IProductImageService _images;

        public ProductsAdminService(AppDbContext context, IProductImageService images)
        {
            _context = context;
            _images = images;
        }

        public Task<List<ProductListItemDto>> GetAllAsync(CancellationToken ct = default) =>
            _context.Products.AsNoTracking()
                .OrderBy(p => p.Id)
                .Select(p => new ProductListItemDto
                {
                    Id = p.Id,
                    Name = p.Name,
                    Title = p.Title,
                    Price = p.Price,
                    OldPrice = p.OldPrice,
                    Image = p.Image,
                    Category = p.Category,
                    InStock = p.InStock,
                    OnSale = p.Onsale,
                    Qty = p.Qty,
                    ImageCount = p.Images.Count
                })
                .ToListAsync(ct);

        public async Task<ProductDetailDto?> GetByIdAsync(int id, CancellationToken ct = default)
        {
            var p = await _context.Products.AsNoTracking().Include(x => x.Images).FirstOrDefaultAsync(x => x.Id == id, ct);
            return p == null ? null : ProductMapper.ToDetail(p);
        }

        public async Task<ProductDetailDto> CreateAsync(ProductCreateRequest r, CancellationToken ct = default)
        {
            if (r.MainImage != null) ImageValidator.Validate(r.MainImage);
            foreach (var f in r.SecondaryImages ?? new()) ImageValidator.Validate(f);
            if ((r.SecondaryImages?.Count ?? 0) > ImageValidator.MaxSecondaryImages)
                throw new MediaValidationException($"A product can have at most {ImageValidator.MaxSecondaryImages} additional images.");

            var product = new Product { Image = string.Empty, Reviews = new List<Review>() };
            Apply(product, r);
            _context.Products.Add(product);
            await _context.SaveChangesAsync(ct);

            try
            {
                if (r.MainImage != null) await _images.SetMainImageAsync(product.Id, r.MainImage, null, ct);
                if (r.SecondaryImages?.Count > 0) await _images.AddSecondaryAsync(product.Id, r.SecondaryImages, r.SecondaryAlts, ct);
            }
            catch
            {
                await _images.DeleteAllAsync(product.Id, CancellationToken.None);
                _context.Products.Remove(product);
                await _context.SaveChangesAsync(CancellationToken.None);
                throw;
            }

            return (await GetByIdAsync(product.Id, ct))!;
        }

        public async Task<ProductDetailDto?> UpdateAsync(int id, ProductUpdateRequest r, CancellationToken ct = default)
        {
            var product = await _context.Products.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (product == null) return null;

            if (r.MainImage != null) ImageValidator.Validate(r.MainImage);
            foreach (var f in r.SecondaryImages ?? new()) ImageValidator.Validate(f);

            Apply(product, r);
            await _context.SaveChangesAsync(ct);

            foreach (var imageId in r.RemoveImageIds ?? new())
            {
                try { await _images.DeleteAsync(id, imageId, ct); }
                catch (KeyNotFoundException) { /* already gone */ }
            }
            if (r.MainImage != null)
                await _images.SetMainImageAsync(id, r.MainImage, null, ct);
            else if (r.NewPrimaryImageId is int primaryId)
                await _images.SetPrimaryAsync(id, primaryId, ct);
            if (r.SecondaryImages?.Count > 0)
                await _images.AddSecondaryAsync(id, r.SecondaryImages, r.SecondaryAlts, ct);
            if (r.ImageOrder?.Count > 0)
                await _images.ReorderAsync(id, r.ImageOrder, ct);

            return await GetByIdAsync(id, ct);
        }

        public async Task<bool> DeleteAsync(int id, CancellationToken ct = default)
        {
            var item = await _context.Products.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (item == null) return false;
            await _images.DeleteAllAsync(id, ct);
            _context.Products.Remove(item);
            await _context.SaveChangesAsync(ct);
            return true;
        }

        static void Apply(Product p, ProductCreateRequest r)
        {
            p.Name = r.Name;
            p.Title = r.Title;
            p.Price = r.Price;
            p.OldPrice = r.OldPrice;
            p.Category = r.Category ?? string.Empty;
            p.Description = r.Description ?? string.Empty;
            p.InStock = r.InStock;
            p.Onsale = r.OnSale;
            p.Qty = r.Qty;
        }
    }
}
