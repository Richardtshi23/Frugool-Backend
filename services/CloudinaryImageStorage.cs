using CloudinaryDotNet;
using CloudinaryDotNet.Actions;
using HolyWater.Server.Interfaces;

namespace HolyWater.Server.services
{
    public class CloudinaryImageStorage : IImageStorage
    {
        readonly Cloudinary _cloudinary;
        public CloudinaryImageStorage(Cloudinary cloudinary) => _cloudinary = cloudinary;

        public async Task<StoredImage> UploadAsync(Stream content, string fileName, string folder, CancellationToken ct = default)
        {
            var result = await _cloudinary.UploadAsync(new ImageUploadParams
            {
                File = new FileDescription(fileName, content),
                Folder = folder,
                // Keep aspect ratio; only downscale very large originals.
                Transformation = new Transformation().Width(1600).Height(1600).Crop("limit")
            }, ct);

            if (result.Error != null)
                throw new InvalidOperationException($"Image upload failed: {result.Error.Message}");
            return new StoredImage(result.SecureUrl.ToString(), result.PublicId);
        }

        public async Task DeleteAsync(string publicId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(publicId)) return;
            await _cloudinary.DestroyAsync(new DeletionParams(publicId));
        }

        public string GetThumbUrl(string url) => ImageUrls.Thumb(url);
    }

    public static class ImageUrls
    {
        public static string Thumb(string url)
        {
            const string marker = "/image/upload/";
            var i = url.IndexOf(marker, StringComparison.Ordinal);
            if (i < 0) return url;
            return url.Insert(i + marker.Length, "c_fill,w_300,h_300,q_auto,f_auto/");
        }
    }
}
