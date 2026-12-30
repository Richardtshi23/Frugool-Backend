using System.Security.Cryptography;
using System.Text;

namespace HolyWater.Server.services.Payments
{
    // Svix signature scheme: HMAC-SHA256 over "{id}.{timestamp}.{body}" using the base64 key after "whsec_".
    public static class StitchWebhookVerifier
    {
        public static bool Verify(string secret, string? id, string? timestamp, string? signatureHeader,
            string body, DateTimeOffset now, TimeSpan tolerance)
        {
            if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrEmpty(id)
                || string.IsNullOrEmpty(timestamp) || string.IsNullOrEmpty(signatureHeader))
                return false;

            if (!long.TryParse(timestamp, out var ts)) return false;
            var age = now - DateTimeOffset.FromUnixTimeSeconds(ts);
            if (age.Duration() > tolerance) return false;

            byte[] key;
            try
            {
                var raw = secret.StartsWith("whsec_", StringComparison.Ordinal) ? secret[6..] : secret;
                key = Convert.FromBase64String(raw);
            }
            catch (FormatException)
            {
                return false;
            }

            using var hmac = new HMACSHA256(key);
            var expected = hmac.ComputeHash(Encoding.UTF8.GetBytes($"{id}.{timestamp}.{body}"));

            foreach (var part in signatureHeader.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var pieces = part.Split(',', 2);
                if (pieces.Length != 2 || pieces[0] != "v1") continue;
                try
                {
                    if (CryptographicOperations.FixedTimeEquals(expected, Convert.FromBase64String(pieces[1])))
                        return true;
                }
                catch (FormatException) { }
            }
            return false;
        }
    }
}
