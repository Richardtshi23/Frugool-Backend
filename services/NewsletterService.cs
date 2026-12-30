using System.Net.Mail;
using System.Security.Cryptography;
using HolyWater.Server.Interfaces;
using HolyWater.Server.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HolyWater.Server.services
{
    public interface IRandomSource
    {
        // Uniform integer in [0, maxExclusive).
        int Next(int maxExclusive);
    }

    public class CryptoRandomSource : IRandomSource
    {
        public int Next(int maxExclusive) => RandomNumberGenerator.GetInt32(maxExclusive);
    }

    public static class CodeGenerator
    {
        private const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

        public static string Generate(string prefix, int length = 6)
        {
            var chars = new char[length];
            for (var i = 0; i < length; i++) chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
            return prefix + "-" + new string(chars);
        }

        public static string Token() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
    }

    public static class EmailAddresses
    {
        public static string? Normalize(string? email)
        {
            if (string.IsNullOrWhiteSpace(email) || email.Length > 256) return null;
            var trimmed = email.Trim();
            try
            {
                var parsed = new MailAddress(trimmed);
                return parsed.Address == trimmed && parsed.Host.Contains('.') ? trimmed.ToLowerInvariant() : null;
            }
            catch (FormatException) { return null; }
        }
    }

    public record RewardDto(string Code, int Percent, DateTime ExpiresAtUtc, bool FirstOrderOnly, bool IsExisting);
    public record SubscribeResult(bool Subscribed, bool AlreadySubscribed, RewardDto? Reward);

    public interface INewsletterService
    {
        Task<SubscribeResult> SubscribeAsync(string? email, string? segment, string? source, bool consent, CancellationToken ct = default);
        Task<bool> UnsubscribeAsync(string? token, CancellationToken ct = default);
        Task<bool> IsSuppressedAsync(string email, CancellationToken ct = default);
        Task<string> GetUnsubscribeTokenAsync(string email, CancellationToken ct = default);
    }

    public class NewsletterService : INewsletterService
    {
        public const string PopupSource = "popup";
        private readonly AppDbContext _db;
        private readonly IEmailQueue _queue;
        private readonly EmailTemplates _templates;
        private readonly PopupOptions _popup;
        private readonly IRandomSource _random;
        private readonly TimeProvider _time;

        public NewsletterService(AppDbContext db, IEmailQueue queue, EmailTemplates templates, IOptions<PopupOptions> popup,
            IRandomSource random, TimeProvider time)
        {
            _db = db;
            _queue = queue;
            _templates = templates;
            _popup = popup.Value;
            _random = random;
            _time = time;
        }

        private DateTime Now => _time.GetUtcNow().UtcDateTime;

        // Weighted draw; the caller never influences the outcome.
        public static int DrawPercent(PopupTier[] tiers, IRandomSource random)
        {
            var total = tiers.Sum(t => Math.Max(t.Weight, 0));
            if (total <= 0) return tiers[0].Percent;
            var roll = random.Next(total);
            foreach (var tier in tiers)
            {
                roll -= Math.Max(tier.Weight, 0);
                if (roll < 0) return tier.Percent;
            }
            return tiers[^1].Percent;
        }

        public async Task<SubscribeResult> SubscribeAsync(string? email, string? segment, string? source, bool consent, CancellationToken ct = default)
        {
            var normalized = EmailAddresses.Normalize(email) ?? throw new ArgumentException("A valid email address is required.");
            if (!consent) throw new ArgumentException("Consent is required to subscribe.");

            var seg = Clean(segment, "general");
            var src = Clean(source, PopupSource);

            var sub = await _db.Subscribers.FirstOrDefaultAsync(s => s.Email == normalized, ct);
            var already = sub is { ConsentAtUtc: not null, UnsubscribedAtUtc: null };
            if (sub == null)
            {
                sub = new Subscriber { Email = normalized, CreatedAtUtc = Now, UnsubscribeToken = CodeGenerator.Token() };
                _db.Subscribers.Add(sub);
            }
            sub.Segment = seg;
            sub.Source = src;
            sub.ConsentAtUtc = Now;
            sub.UnsubscribedAtUtc = null;

            var existing = await FindRewardAsync(normalized, ct);
            if (existing != null)
            {
                await SaveSubscriberAsync(ct);
                return new SubscribeResult(true, already, ToDto(existing, true));
            }

            var reward = new DiscountCode
            {
                Code = await UniqueCodeAsync(ct),
                Type = DiscountType.Percent,
                Value = DrawPercent(_popup.EffectiveTiers, _random),
                ExpiresAtUtc = Now.AddDays(Math.Max(_popup.ExpiryDays, 1)),
                UsageLimit = 1,
                PerEmailSingleUse = true,
                FirstOrderOnly = true,
                IsActive = true,
                RestrictedToEmail = normalized,
                Source = PopupSource,
                CreatedAtUtc = Now
            };
            _db.DiscountCodes.Add(reward);

            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Concurrent double-submit: the other request won, return its reward instead of rolling again.
                _db.ChangeTracker.Clear();
                var winner = await FindRewardAsync(normalized, ct) ?? throw new InvalidOperationException("Could not store reward.");
                return new SubscribeResult(true, true, ToDto(winner, true));
            }

            _queue.Enqueue(_templates.Welcome(normalized, reward, sub.UnsubscribeToken));
            return new SubscribeResult(true, already, ToDto(reward, false));
        }

        public async Task<bool> UnsubscribeAsync(string? token, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(token) || token.Length > 64) return false;
            var sub = await _db.Subscribers.FirstOrDefaultAsync(s => s.UnsubscribeToken == token, ct);
            if (sub == null) return false;
            if (sub.UnsubscribedAtUtc == null)
            {
                sub.UnsubscribedAtUtc = Now;
                await _db.SaveChangesAsync(ct);
            }
            return true;
        }

        public Task<bool> IsSuppressedAsync(string email, CancellationToken ct = default)
        {
            var normalized = email.Trim().ToLowerInvariant();
            return _db.Subscribers.AnyAsync(s => s.Email == normalized && s.UnsubscribedAtUtc != null, ct);
        }

        public async Task<string> GetUnsubscribeTokenAsync(string email, CancellationToken ct = default)
        {
            var normalized = email.Trim().ToLowerInvariant();
            var sub = await _db.Subscribers.FirstOrDefaultAsync(s => s.Email == normalized, ct);
            if (sub != null) return sub.UnsubscribeToken;

            sub = new Subscriber
            {
                Email = normalized,
                Segment = "cart",
                Source = "cart",
                CreatedAtUtc = Now,
                UnsubscribeToken = CodeGenerator.Token()
            };
            _db.Subscribers.Add(sub);
            await _db.SaveChangesAsync(ct);
            return sub.UnsubscribeToken;
        }

        private Task<DiscountCode?> FindRewardAsync(string email, CancellationToken ct) =>
            _db.DiscountCodes.AsNoTracking().FirstOrDefaultAsync(d => d.Source == PopupSource && d.RestrictedToEmail == email, ct);

        private async Task SaveSubscriberAsync(CancellationToken ct)
        {
            try { await _db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { _db.ChangeTracker.Clear(); }
        }

        private async Task<string> UniqueCodeAsync(CancellationToken ct)
        {
            for (var i = 0; i < 5; i++)
            {
                var code = CodeGenerator.Generate("MYST");
                if (!await _db.DiscountCodes.AnyAsync(d => d.Code == code, ct)) return code;
            }
            return CodeGenerator.Generate("MYST", 10);
        }

        private static RewardDto ToDto(DiscountCode c, bool existing) =>
            new(c.Code, (int)c.Value, c.ExpiresAtUtc ?? DateTime.MaxValue, c.FirstOrderOnly, existing);

        private static string Clean(string? value, string fallback)
        {
            var v = new string((value ?? string.Empty).Trim().ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray());
            return v.Length == 0 ? fallback : v[..Math.Min(v.Length, 30)];
        }
    }

    // Real implementation of the recovery hook: sends email number cart.RecoveryEmailsSent (already counted by the caller).
    public class CartRecoveryNotifier : ICartRecoveryNotifier
    {
        private readonly AppDbContext _db;
        private readonly IEmailSender _sender;
        private readonly INewsletterService _newsletter;
        private readonly EmailTemplates _templates;
        private readonly RecoveryOptions _options;
        private readonly TimeProvider _time;

        public CartRecoveryNotifier(AppDbContext db, IEmailSender sender, INewsletterService newsletter, EmailTemplates templates,
            IOptions<RecoveryOptions> options, TimeProvider time)
        {
            _db = db;
            _sender = sender;
            _newsletter = newsletter;
            _templates = templates;
            _options = options.Value;
            _time = time;
        }

        public async Task NotifyAsync(Cart cart, CancellationToken ct = default)
        {
            var email = EmailAddresses.Normalize(cart.Email);
            if (email == null || cart.Items.Count == 0) return;
            if (await _newsletter.IsSuppressedAsync(email, ct)) return;

            var step = Math.Max(cart.RecoveryEmailsSent, 1);
            DiscountCode? discount = null;
            if (_options.DiscountOnStep > 0 && step == _options.DiscountOnStep)
                discount = await GetOrCreateDiscountAsync(email, ct);

            var token = await _newsletter.GetUnsubscribeTokenAsync(email, ct);
            await _sender.SendAsync(_templates.CartRecovery(cart, step, token, discount), ct);
        }

        private async Task<DiscountCode> GetOrCreateDiscountAsync(string email, CancellationToken ct)
        {
            var now = _time.GetUtcNow().UtcDateTime;
            var existing = await _db.DiscountCodes.AsNoTracking()
                .Where(d => d.Source == "recovery" && d.RestrictedToEmail == email && (d.ExpiresAtUtc == null || d.ExpiresAtUtc > now))
                .FirstOrDefaultAsync(ct);
            if (existing != null) return existing;

            var code = new DiscountCode
            {
                Code = CodeGenerator.Generate("BACK"),
                Type = DiscountType.Percent,
                Value = _options.DiscountPercent,
                ExpiresAtUtc = now.AddDays(Math.Max(_options.DiscountValidDays, 1)),
                UsageLimit = 1,
                PerEmailSingleUse = true,
                FirstOrderOnly = false,
                IsActive = true,
                RestrictedToEmail = email,
                Source = "recovery",
                CreatedAtUtc = now
            };
            _db.DiscountCodes.Add(code);
            await _db.SaveChangesAsync(ct);
            return code;
        }
    }
}
