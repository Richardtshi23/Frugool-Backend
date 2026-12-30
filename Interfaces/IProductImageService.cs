using HolyWater.Server.Models.Dtos;

namespace HolyWater.Server.Interfaces
{
    public record StoredImage(string Url, string? PublicId);

    public interface IImageStorage
    {
        Task<StoredImage> UploadAsync(Stream content, string fileName, string folder, CancellationToken ct = default);
        Task DeleteAsync(string publicId, CancellationToken ct = default);
        string GetThumbUrl(string url);
    }

    public class MediaValidationException : Exception
    {
        public MediaValidationException(string message) : base(message) { }
    }

    public interface IProductImageService
    {
        Task<List<ProductImageDto>> ListAsync(int productId, CancellationToken ct = default);
        Task<ProductImageDto> SetMainImageAsync(int productId, IFormFile file, string? alt = null, CancellationToken ct = default);
        Task<List<ProductImageDto>> AddSecondaryAsync(int productId, IReadOnlyList<IFormFile> files, IReadOnlyList<string>? alts = null, CancellationToken ct = default);
        Task<List<ProductImageDto>> SetPrimaryAsync(int productId, int imageId, CancellationToken ct = default);
        Task<List<ProductImageDto>> ReorderAsync(int productId, IReadOnlyList<int> imageIds, CancellationToken ct = default);
        Task<List<ProductImageDto>> DeleteAsync(int productId, int imageId, CancellationToken ct = default);
        Task DeleteAllAsync(int productId, CancellationToken ct = default);
    }
}
