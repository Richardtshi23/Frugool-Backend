using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using HolyWater.Server.Interfaces;
using HolyWater.Server.Models.Dtos.Payments;
using HolyWater.Server.PaymentSettings;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace HolyWater.Server.services.Payments
{
    public class StitchPaymentGateway : IPaymentGateway
    {
        private const string TokenCacheKey = "stitch-access-token";

        private readonly HttpClient _http;
        private readonly IMemoryCache _cache;
        private readonly StitchOptions _options;

        public StitchPaymentGateway(HttpClient http, IMemoryCache cache, IOptions<StitchOptions> options)
        {
            _http = http;
            _cache = cache;
            _options = options.Value;
        }

        public async Task<PaymentGatewayResult> CreatePaymentLinkAsync(PaymentRequestedMessage message, CancellationToken ct = default)
        {
            var token = await GetTokenAsync(ct);

            using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/payment-links")
            {
                Content = JsonContent.Create(new
                {
                    amount = (long)Math.Round(message.Amount * 100m, MidpointRounding.AwayFromZero),
                    currency = message.Currency,
                    reference = message.Reference,
                    redirectUrl = string.IsNullOrWhiteSpace(_options.RedirectUrl)
                        ? "https://frugool.com/payment-return" : _options.RedirectUrl
                })
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await _http.SendAsync(request, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized) _cache.Remove(TokenCacheKey);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"Stitch payment-link request failed with status {(int)response.StatusCode}.");

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            var url = root.TryGetProperty("url", out var u) ? u.GetString() : null;
            if (string.IsNullOrEmpty(url))
                throw new InvalidOperationException("Stitch response did not contain a payment url.");

            return new PaymentGatewayResult
            {
                RedirectUrl = url,
                ProviderPaymentId = root.TryGetProperty("id", out var id) ? id.ToString() : null
            };
        }

        private async Task<string> GetTokenAsync(CancellationToken ct)
        {
            if (_cache.TryGetValue(TokenCacheKey, out string? cached) && cached != null) return cached;

            if (string.IsNullOrWhiteSpace(_options.ClientId) || string.IsNullOrWhiteSpace(_options.ClientSecret))
                throw new InvalidOperationException("Stitch credentials are not configured (Stitch:ClientId / Stitch:ClientSecret).");

            using var response = await _http.PostAsJsonAsync("api/v1/token",
                new { clientId = _options.ClientId, clientSecret = _options.ClientSecret }, ct);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"Stitch token request failed with status {(int)response.StatusCode}.");

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var token = doc.RootElement.GetProperty("access_token").GetString()
                ?? throw new InvalidOperationException("Stitch token response was empty.");
            var expires = doc.RootElement.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var s) ? s : 300;

            _cache.Set(TokenCacheKey, token, TimeSpan.FromSeconds(Math.Max(30, expires - 60)));
            return token;
        }
    }
}
