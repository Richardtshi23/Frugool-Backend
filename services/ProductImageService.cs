using HolyWater.Server.Interfaces;
using HolyWater.Server.Models;
using HolyWater.Server.Models.Dtos;
using Microsoft.EntityFrameworkCore;

namespace HolyWater.Server.services
{
    public class ProductImageService : IProductImageService
    {
        readonly AppDbContext _db;
        readonly IImageStorage _storage;

        public ProductImageService(AppDbContext db, IImageStorage storage)
        {
            _db = db;
            _storage = storage;
        }

        static string Folder(int productId) => $"products/{productId}";

        async Task<Product> LoadAsync(int productId, CancellationToken ct)
        {
            var product = await _db.Products.Include(p => p.Images).FirstOrDefaultAsync(p => p.Id == productId, ct);
            return product ?? throw new KeyNotFoundException($"Product {productId} not found.");
        }

        static List<ProductImageDto> Snapshot(Product p) =>
            p.Images.OrderBy(i => i.IsPrimary ? 0 : 1).ThenBy(i => i.SortOrder).ThenBy(i => i.Id).Select(ProductMapper.ToDto).ToList();

        // Products created before the gallery existed only have Product.Image; materialise it as the primary row.
        static void EnsurePrimaryRow(Product p)
        {
            if (p.Images.Any(i => i.IsPrimary) || string.IsNullOrEmpty(p.Image)) return;
            p.Images.Add(new ProductImage { Url = p.Image, Alt = p.Name, IsPrimary = true, SortOrder = 0 });
        }

        static void Normalize(Product p)
        {
            var order = 1;
            foreach (var i in p.Images.Where(i => !i.IsPrimary).OrderBy(i => i.SortOrder).ThenBy(i => i.Id))
                i.SortOrder = order++;
            var primary = p.Images.FirstOrDefault(i => i.IsPrimary);
            if (primary != null) primary.SortOrder = 0;
            p.Image = primary?.Url ?? string.Empty;
        }

        async Task<ProductImage> UploadAsync(Product p, IFormFile file, string? alt, CancellationToken ct)
        {
            ImageValidator.Validate(file);
            await using var stream = file.OpenReadStream();
            var stored = await _storage.UploadAsync(stream, file.FileName, Folder(p.Id), ct);
            return new ProductImage { ProductId = p.Id, Url = stored.Url, PublicId = stored.PublicId, Alt = alt ?? p.Name };
        }

        public async Task<List<ProductImageDto>> ListAsync(int productId, CancellationToken ct = default)
            => Snapshot(await LoadAsync(productId, ct));

        public async Task<ProductImageDto> SetMainImageAsync(int productId, IFormFile file, string? alt = null, CancellationToken ct = default)
        {
            var p = await LoadAsync(productId, ct);
            ImageValidator.Validate(file);
            var fresh = await UploadAsync(p, file, alt, ct);

            var old = p.Images.Where(i => i.IsPrimary).ToList();
            foreach (var o in old) _db.ProductImages.Remove(o);
            await _db.SaveChangesAsync(ct); // free the single-primary unique index first

            fresh.IsPrimary = true;
            p.Images.Add(fresh);
            Normalize(p);
            await _db.SaveChangesAsync(ct);

            foreach (var o in old.Where(o => o.PublicId != null))
                await TryDeleteAsset(o.PublicId!, ct);
            return ProductMapper.ToDto(fresh);
        }

        public async Task<List<ProductImageDto>> AddSecondaryAsync(int productId, IReadOnlyList<IFormFile> files, IReadOnlyList<string>? alts = null, CancellationToken ct = default)
        {
            var p = await LoadAsync(productId, ct);
            if (files.Count == 0) return Snapshot(p);

            foreach (var f in files) ImageValidator.Validate(f);
            if (p.Images.Count(i => !i.IsPrimary) + files.Count > ImageValidator.MaxSecondaryImages)
                throw new MediaValidationException($"A product can have at most {ImageValidator.MaxSecondaryImages} additional images.");

            EnsurePrimaryRow(p);
            var next = p.Images.Where(i => !i.IsPrimary).Select(i => i.SortOrder).DefaultIfEmpty(0).Max() + 1;
            for (var n = 0; n < files.Count; n++)
            {
                var alt = alts != null && n < alts.Count && !string.IsNullOrWhiteSpace(alts[n]) ? alts[n].Trim() : null;
                var img = await UploadAsync(p, files[n], alt, ct);
                img.SortOrder = next++;
                p.Images.Add(img);
            }
            Normalize(p);
            await _db.SaveChangesAsync(ct);
            return Snapshot(p);
        }

        public async Task<List<ProductImageDto>> SetPrimaryAsync(int productId, int imageId, CancellationToken ct = default)
        {
            var p = await LoadAsync(productId, ct);
            EnsurePrimaryRow(p);
            var target = p.Images.FirstOrDefault(i => i.Id == imageId) ?? throw new KeyNotFoundException($"Image {imageId} not found.");
            if (target.IsPrimary) return Snapshot(p);

            var current = p.Images.FirstOrDefault(i => i.IsPrimary);
            if (current != null)
            {
                current.IsPrimary = false;
                current.SortOrder = target.SortOrder;
                await _db.SaveChangesAsync(ct);
            }
            target.IsPrimary = true;
            Normalize(p);
            await _db.SaveChangesAsync(ct);
            return Snapshot(p);
        }

        public async Task<List<ProductImageDto>> ReorderAsync(int productId, IReadOnlyList<int> imageIds, CancellationToken ct = default)
        {
            var p = await LoadAsync(productId, ct);
            EnsurePrimaryRow(p);
            var ids = imageIds.Distinct().ToList();
            if (ids.Any(id => p.Images.All(i => i.Id != id)))
                throw new MediaValidationException("Image order contains images that do not belong to this product.");

            var order = 1;
            foreach (var id in ids)
            {
                var img = p.Images.First(i => i.Id == id);
                if (!img.IsPrimary) img.SortOrder = order++;
            }
            // Images not mentioned keep their relative order after the listed ones.
            foreach (var img in p.Images.Where(i => !i.IsPrimary && !ids.Contains(i.Id)).OrderBy(i => i.SortOrder).ThenBy(i => i.Id))
                img.SortOrder = order++;
            Normalize(p);
            await _db.SaveChangesAsync(ct);
            return Snapshot(p);
        }

        public async Task<List<ProductImageDto>> DeleteAsync(int productId, int imageId, CancellationToken ct = default)
        {
            var p = await LoadAsync(productId, ct);
            var img = p.Images.FirstOrDefault(i => i.Id == imageId) ?? throw new KeyNotFoundException($"Image {imageId} not found.");

            p.Images.Remove(img);
            _db.ProductImages.Remove(img);
            await _db.SaveChangesAsync(ct);

            if (img.IsPrimary)
            {
                var promote = p.Images.OrderBy(i => i.SortOrder).ThenBy(i => i.Id).FirstOrDefault();
                if (promote != null) promote.IsPrimary = true;
            }
            Normalize(p);
            await _db.SaveChangesAsync(ct);

            if (img.PublicId != null) await TryDeleteAsset(img.PublicId, ct);
            return Snapshot(p);
        }

        public async Task DeleteAllAsync(int productId, CancellationToken ct = default)
        {
            var images = await _db.ProductImages.Where(i => i.ProductId == productId).ToListAsync(ct);
            foreach (var i in images.Where(i => i.PublicId != null))
                await TryDeleteAsset(i.PublicId!, ct);
            _db.ProductImages.RemoveRange(images);
            await _db.SaveChangesAsync(ct);
        }

        async Task TryDeleteAsset(string publicId, CancellationToken ct)
        {
            try { await _storage.DeleteAsync(publicId, ct); }
            catch { /* orphaned remote asset is acceptable; DB state is the source of truth */ }
        }
    }
}
