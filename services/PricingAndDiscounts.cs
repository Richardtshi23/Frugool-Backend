using HolyWater.Server.Models;
using Microsoft.EntityFrameworkCore;

namespace HolyWater.Server.services
{
    public record ShippingQuote(decimal Subtotal, decimal Shipping, bool IsFree, decimal FlatRate,
        decimal FreeShippingThreshold, decimal AmountUntilFreeShipping, string Currency = "ZAR");

    public static class ShippingCalculator
    {
        public static ShippingQuote Quote(decimal subtotal, ShippingOptions options)
        {
            subtotal = Math.Max(subtotal, 0m);
            var free = subtotal <= 0m || subtotal >= options.FreeThreshold;
            var shipping = free ? 0m : Math.Round(options.FlatRate, 2);
            var until = subtotal <= 0m || free ? 0m : Math.Round(options.FreeThreshold - subtotal, 2);
            return new ShippingQuote(Math.Round(subtotal, 2), shipping, free, options.FlatRate, options.FreeThreshold, until);
        }
    }

    public record OrderTotals(decimal Subtotal, decimal Shipping, decimal Discount, decimal Total)
    {
        // Shipping is judged on the pre-discount subtotal so a code can never push the customer under the threshold.
        public static OrderTotals Compute(decimal subtotal, decimal discount, ShippingOptions options)
        {
            subtotal = Math.Round(subtotal, 2);
            discount = Math.Clamp(Math.Round(discount, 2), 0m, subtotal);
            var shipping = ShippingCalculator.Quote(subtotal, options).Shipping;
            return new OrderTotals(subtotal, shipping, discount, subtotal - discount + shipping);
        }
    }

    public class DiscountResult
    {
        public bool Valid { get; init; }
        public string? Message { get; init; }
        public DiscountCode? Code { get; init; }
        public decimal Amount { get; init; }

        public static DiscountResult Fail(string message) => new() { Valid = false, Message = message };
    }

    public static class DiscountRules
    {
        public static string Normalize(string? code) => (code ?? string.Empty).Trim().ToUpperInvariant();

        public static DiscountResult Evaluate(DiscountCode? code, DateTime nowUtc, string? email, decimal subtotal,
            int totalRedemptions, int emailRedemptions, bool emailHasPaidOrder)
        {
            if (code == null || !code.IsActive) return DiscountResult.Fail("This code is not valid.");
            if (code.ExpiresAtUtc != null && code.ExpiresAtUtc <= nowUtc) return DiscountResult.Fail("This code has expired.");
            if (code.UsageLimit != null && totalRedemptions >= code.UsageLimit)
                return DiscountResult.Fail("This code has reached its usage limit.");
            if (code.MinSubtotal != null && subtotal < code.MinSubtotal)
                return DiscountResult.Fail($"Spend at least R{code.MinSubtotal:0.00} to use this code.");

            var needsEmail = code.RestrictedToEmail != null || code.PerEmailSingleUse || code.FirstOrderOnly;
            var normalizedEmail = email?.Trim().ToLowerInvariant();
            if (needsEmail && string.IsNullOrEmpty(normalizedEmail)) return DiscountResult.Fail("Enter your email to use this code.");
            if (code.RestrictedToEmail != null && !string.Equals(code.RestrictedToEmail, normalizedEmail, StringComparison.OrdinalIgnoreCase))
                return DiscountResult.Fail("This code was issued to a different email address.");
            if (code.PerEmailSingleUse && emailRedemptions > 0) return DiscountResult.Fail("You have already used this code.");
            if (code.FirstOrderOnly && emailHasPaidOrder) return DiscountResult.Fail("This code is for first orders only.");

            var amount = code.Type == DiscountType.Percent
                ? Math.Round(subtotal * Math.Clamp(code.Value, 0m, 100m) / 100m, 2)
                : Math.Round(code.Value, 2);
            amount = Math.Clamp(amount, 0m, Math.Max(subtotal, 0m));
            if (amount <= 0m) return DiscountResult.Fail("This code does not apply to your cart.");
            return new DiscountResult { Valid = true, Code = code, Amount = amount };
        }
    }

    public interface IDiscountService
    {
        Task<DiscountResult> ValidateAsync(string? code, string? email, decimal subtotal, CancellationToken ct = default);
        Task RedeemAsync(int orderId, CancellationToken ct = default);
    }

    public class DiscountService : IDiscountService
    {
        private static readonly string[] PaidStatuses = { OrderStatus.Paid, OrderStatus.Fulfilled, OrderStatus.Processing };
        private readonly AppDbContext _db;
        private readonly TimeProvider _time;

        public DiscountService(AppDbContext db, TimeProvider time) { _db = db; _time = time; }

        public async Task<DiscountResult> ValidateAsync(string? code, string? email, decimal subtotal, CancellationToken ct = default)
        {
            var normalized = DiscountRules.Normalize(code);
            if (normalized.Length == 0) return DiscountResult.Fail("Enter a discount code.");

            var entity = await _db.DiscountCodes.AsNoTracking().FirstOrDefaultAsync(d => d.Code == normalized, ct);
            if (entity == null) return DiscountResult.Fail("This code is not valid.");

            var mail = email?.Trim().ToLowerInvariant();
            var total = await _db.DiscountRedemptions.CountAsync(r => r.DiscountCodeId == entity.Id, ct);
            var perEmail = string.IsNullOrEmpty(mail) ? 0
                : await _db.DiscountRedemptions.CountAsync(r => r.DiscountCodeId == entity.Id && r.Email == mail, ct);
            var hasOrder = !string.IsNullOrEmpty(mail)
                && await _db.Orders.AnyAsync(o => o.Email == mail && o.Status != null && PaidStatuses.Contains(o.Status), ct);

            return DiscountRules.Evaluate(entity, _time.GetUtcNow().UtcDateTime, mail, subtotal, total, perEmail, hasOrder);
        }

        // Called once the payment succeeded; idempotent per order.
        public async Task RedeemAsync(int orderId, CancellationToken ct = default)
        {
            var order = await _db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, ct);
            if (order?.DiscountCode == null || order.DiscountAmount <= 0) return;
            if (await _db.DiscountRedemptions.AnyAsync(r => r.OrderId == orderId, ct)) return;

            var code = await _db.DiscountCodes.FirstOrDefaultAsync(d => d.Code == order.DiscountCode, ct);
            if (code == null) return;

            code.TimesUsed++;
            _db.DiscountRedemptions.Add(new DiscountRedemption
            {
                DiscountCodeId = code.Id,
                Email = (order.Email ?? string.Empty).ToLowerInvariant(),
                OrderId = orderId,
                Amount = order.DiscountAmount,
                RedeemedAtUtc = _time.GetUtcNow().UtcDateTime
            });
            await _db.SaveChangesAsync(ct);
        }
    }
}
