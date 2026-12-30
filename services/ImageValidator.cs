using HolyWater.Server.Interfaces;

namespace HolyWater.Server.services
{
    public static class ImageValidator
    {
        public const long MaxBytes = 5 * 1024 * 1024;
        public const int MaxSecondaryImages = 8;

        static readonly Dictionary<string, string[]> AllowedTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["image/jpeg"] = new[] { ".jpg", ".jpeg" },
            ["image/png"] = new[] { ".png" },
            ["image/webp"] = new[] { ".webp" },
        };

        public static void Validate(IFormFile file)
        {
            if (file == null || file.Length == 0)
                throw new MediaValidationException("Image file is empty.");
            if (file.Length > MaxBytes)
                throw new MediaValidationException($"'{file.FileName}' exceeds the {MaxBytes / (1024 * 1024)} MB limit.");
            if (!AllowedTypes.TryGetValue(file.ContentType ?? string.Empty, out var exts)
                || !exts.Contains(Path.GetExtension(file.FileName), StringComparer.OrdinalIgnoreCase))
                throw new MediaValidationException($"'{file.FileName}' must be a JPEG, PNG or WebP image.");

            Span<byte> head = stackalloc byte[12];
            using var s = file.OpenReadStream();
            var read = s.Read(head);
            if (!HasImageSignature(head[..read]))
                throw new MediaValidationException($"'{file.FileName}' is not a valid image.");
        }

        static bool HasImageSignature(ReadOnlySpan<byte> h)
        {
            if (h.Length >= 3 && h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF) return true;
            if (h.Length >= 8 && h[0] == 0x89 && h[1] == 0x50 && h[2] == 0x4E && h[3] == 0x47) return true;
            return h.Length >= 12 && h[0] == 'R' && h[1] == 'I' && h[2] == 'F' && h[3] == 'F'
                && h[8] == 'W' && h[9] == 'E' && h[10] == 'B' && h[11] == 'P';
        }
    }
}
