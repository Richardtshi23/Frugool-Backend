using HolyWater.Server.Interfaces;
using HolyWater.Server.Models;
using HolyWater.Server.Models.Dtos.Payments;
using HolyWater.Server.PaymentSettings;
using HolyWater.Server.services;
using HolyWater.Server.services.Payments;
using HolyWater.Server.Tests.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HolyWater.Server.Tests;

public class ConversionTests
{
    private static readonly DateTime Now = new(2026, 10, 31, 12, 0, 0, DateTimeKind.Utc);

    private sealed class SequenceRandom : IRandomSource
    {
        private readonly Queue<int> _values;
        public SequenceRandom(params int[] values) { _values = new Queue<int>(values); }
        public int Next(int maxExclusive) => _values.Count > 0 ? _values.Dequeue() : 0;
    }

    private sealed class CapturingQueue : IEmailQueue
    {
        public List<EmailMessage> Sent { get; } = new();
        public void Enqueue(EmailMessage message) => Sent.Add(message);
    }

    private sealed class CountingNotifier : ICartRecoveryNotifier
    {
        public List<int> Steps { get; } = new();
        public Task NotifyAsync(Cart cart, CancellationToken ct = default) { Steps.Add(cart.RecoveryEmailsSent); return Task.CompletedTask; }
    }

    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    // ---- shipping / totals ----

    [Theory]
    [InlineData(100, 63.99, false)]
    [InlineData(999.99, 63.99, false)]
    [InlineData(1000, 0, true)]
    [InlineData(2500, 0, true)]
    public void Shipping_is_flat_below_threshold_and_free_at_or_above(double subtotal, double expected, bool free)
    {
        var quote = ShippingCalculator.Quote((decimal)subtotal, new ShippingOptions());
        Assert.Equal((decimal)expected, quote.Shipping);
        Assert.Equal(free, quote.IsFree);
    }

    [Fact]
    public void Totals_include_shipping_and_judge_free_shipping_before_discount()
    {
        var options = new ShippingOptions { FlatRate = 63.99m, FreeThreshold = 1000m };
        var totals = OrderTotals.Compute(1000m, 100m, options);
        Assert.Equal(0m, totals.Shipping);
        Assert.Equal(900m, totals.Total);

        var small = OrderTotals.Compute(200m, 20m, options);
        Assert.Equal(200m - 20m + 63.99m, small.Total);
    }

    // ---- discount validation ----

    private static DiscountCode Code(Action<DiscountCode>? tweak = null)
    {
        var code = new DiscountCode { Id = 1, Code = "SAVE10", Type = DiscountType.Percent, Value = 10, IsActive = true };
        tweak?.Invoke(code);
        return code;
    }

    [Fact]
    public void Discount_percent_and_fixed_amounts_are_capped_at_subtotal()
    {
        Assert.Equal(25m, DiscountRules.Evaluate(Code(), Now, null, 250m, 0, 0, false).Amount);
        var fixedBig = Code(c => { c.Type = DiscountType.Fixed; c.Value = 500m; });
        Assert.Equal(250m, DiscountRules.Evaluate(fixedBig, Now, null, 250m, 0, 0, false).Amount);
    }

    [Fact]
    public void Discount_rejects_inactive_expired_limit_reached_and_min_subtotal()
    {
        Assert.False(DiscountRules.Evaluate(Code(c => c.IsActive = false), Now, null, 100m, 0, 0, false).Valid);
        Assert.False(DiscountRules.Evaluate(Code(c => c.ExpiresAtUtc = Now.AddMinutes(-1)), Now, null, 100m, 0, 0, false).Valid);
        Assert.False(DiscountRules.Evaluate(Code(c => c.UsageLimit = 2), Now, null, 100m, 2, 0, false).Valid);
        Assert.True(DiscountRules.Evaluate(Code(c => c.UsageLimit = 2), Now, null, 100m, 1, 0, false).Valid);
        Assert.False(DiscountRules.Evaluate(Code(c => c.MinSubtotal = 500m), Now, null, 100m, 0, 0, false).Valid);
    }

    [Fact]
    public void Discount_enforces_per_email_first_order_and_email_restriction()
    {
        var perEmail = Code(c => c.PerEmailSingleUse = true);
        Assert.False(DiscountRules.Evaluate(perEmail, Now, null, 100m, 0, 0, false).Valid); // email required
        Assert.False(DiscountRules.Evaluate(perEmail, Now, "a@b.co", 100m, 1, 1, false).Valid);
        Assert.True(DiscountRules.Evaluate(perEmail, Now, "a@b.co", 100m, 1, 0, false).Valid);

        var first = Code(c => c.FirstOrderOnly = true);
        Assert.False(DiscountRules.Evaluate(first, Now, "a@b.co", 100m, 0, 0, emailHasPaidOrder: true).Valid);
        Assert.True(DiscountRules.Evaluate(first, Now, "a@b.co", 100m, 0, 0, emailHasPaidOrder: false).Valid);

        var restricted = Code(c => c.RestrictedToEmail = "owner@b.co");
        Assert.False(DiscountRules.Evaluate(restricted, Now, "other@b.co", 100m, 0, 0, false).Valid);
        Assert.True(DiscountRules.Evaluate(restricted, Now, "OWNER@b.co", 100m, 0, 0, false).Valid);
    }

    [Fact]
    public async Task Payment_applies_server_side_discount_and_shipping_and_never_trusts_client_totals()
    {
        using var f = new PaymentFixture();
        f.Db.DiscountCodes.Add(new DiscountCode { Code = "SAVE10", Type = DiscountType.Percent, Value = 10, IsActive = true });
        await f.Db.SaveChangesAsync();
        var discounts = new DiscountService(f.Db, f.Clock);
        var svc = new PaymentService(f.Db, f.Gateway, f.Completed, new MemoryCache(new MemoryCacheOptions()),
            Options.Create(f.Options), f.Clock, NullLogger<PaymentService>.Instance, discounts, Options.Create(new ShippingOptions()));

        var request = PaymentFixture.Request((1, 2)); // 200
        request.DiscountCode = "save10";
        var res = await svc.CreateAsync(request, userId: null); // guest

        Assert.Equal(200m, res.Subtotal);
        Assert.Equal(20m, res.DiscountAmount);
        Assert.Equal(63.99m, res.Shipping);
        Assert.Equal(243.99m, res.Total);
        var order = await f.Db.Orders.SingleAsync();
        Assert.Null(order.UserId);
        Assert.Equal("a@b.co", order.Email);
        Assert.Equal(243.99m, (await f.Db.Payments.SingleAsync()).Amount);
    }

    // ---- stock ----

    [Fact]
    public async Task Checkout_rejects_quantity_above_stock_and_out_of_stock()
    {
        using var f = new PaymentFixture();
        var ex = await Assert.ThrowsAsync<ArgumentException>(() => f.Service().CreateAsync(PaymentFixture.Request((2, 2)), null));
        Assert.Contains("only has 1 left", ex.Message);

        f.Db.Products.Single(p => p.Id == 2).Qty = 0;
        await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service().CreateAsync(PaymentFixture.Request((2, 1)), null));
        Assert.Empty(f.Db.Orders);
    }

    [Fact]
    public void Product_list_flags_low_stock_and_sorts_by_price()
    {
        using var db = NewDb();
        db.Products.AddRange(
            new Product { Id = 1, Name = "A", Title = "A", Price = 30, Category = "c", Description = "d", Image = "i", InStock = true, Qty = 3 },
            new Product { Id = 2, Name = "B", Title = "B", Price = 10, Category = "c", Description = "d", Image = "i", InStock = true, Qty = 50 },
            new Product { Id = 3, Name = "C", Title = "C", Price = 20, Category = "c", Description = "d", Image = "i", InStock = false, Qty = 0 });
        db.SaveChanges();
        var svc = new ProductsService(db);

        var page = svc.GetProductsPage(new ProductQuery { Sort = "price_asc", InStock = true });
        Assert.Equal(new[] { 2, 1 }, page.Items.Select(p => p.Id));
        Assert.True(page.Items.Single(p => p.Id == 1).LowStock);
        Assert.False(page.Items.Single(p => p.Id == 2).LowStock);
        Assert.DoesNotContain(svc.GetRelated(1, 4)!, p => p.Id == 1);
    }

    // ---- popup reward ----

    private static (NewsletterService Svc, AppDbContext Db, CapturingQueue Queue) Newsletter(params int[] rolls)
    {
        var db = NewDb();
        var queue = new CapturingQueue();
        var svc = new NewsletterService(db, queue, new EmailTemplates(Options.Create(new SiteOptions())),
            Options.Create(new PopupOptions()), new SequenceRandom(rolls), new TestClock());
        return (svc, db, queue);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(69, 10)]
    [InlineData(70, 15)]
    [InlineData(94, 15)]
    [InlineData(95, 25)]
    [InlineData(99, 25)]
    public void Popup_draw_uses_weighted_tiers(int roll, int expectedPercent) =>
        Assert.Equal(expectedPercent, NewsletterService.DrawPercent(new PopupOptions().EffectiveTiers, new SequenceRandom(roll)));

    [Fact]
    public async Task Popup_reward_is_server_drawn_single_use_and_cannot_be_re_rolled()
    {
        var (svc, db, queue) = Newsletter(96, 0); // second roll would be 10% if a re-roll happened
        var first = await svc.SubscribeAsync(" Shopper@Example.com ", "holy-water", "popup", true);
        var again = await svc.SubscribeAsync("shopper@example.com", "holy-water", "popup", true);

        Assert.Equal(25, first.Reward!.Percent);
        Assert.False(first.Reward.IsExisting);
        Assert.True(again.Reward!.IsExisting);
        Assert.Equal(first.Reward.Code, again.Reward.Code);
        Assert.Equal(25, again.Reward.Percent);

        var code = await db.DiscountCodes.SingleAsync();
        Assert.Equal("shopper@example.com", code.RestrictedToEmail);
        Assert.Equal(1, code.UsageLimit);
        Assert.True(code.FirstOrderOnly && code.PerEmailSingleUse);
        Assert.Equal(Now.AddDays(7), code.ExpiresAtUtc);
        Assert.Single(queue.Sent); // welcome email only once
        Assert.Contains(code.Code, queue.Sent[0].HtmlBody);
        Assert.Single(db.Subscribers);
    }

    [Fact]
    public async Task Popup_requires_consent_and_valid_email()
    {
        var (svc, _, _) = Newsletter();
        await Assert.ThrowsAsync<ArgumentException>(() => svc.SubscribeAsync("a@b.co", null, null, consent: false));
        await Assert.ThrowsAsync<ArgumentException>(() => svc.SubscribeAsync("not-an-email", null, null, consent: true));
    }

    [Fact]
    public async Task Popup_reward_code_only_works_for_its_own_email_once()
    {
        var (svc, db, _) = Newsletter(0);
        var reward = (await svc.SubscribeAsync("a@b.co", null, null, true)).Reward!;
        var discounts = new DiscountService(db, new TestClock());

        Assert.True((await discounts.ValidateAsync(reward.Code, "a@b.co", 300m)).Valid);
        Assert.False((await discounts.ValidateAsync(reward.Code, "thief@b.co", 300m)).Valid);

        db.DiscountRedemptions.Add(new DiscountRedemption { DiscountCodeId = db.DiscountCodes.Single().Id, Email = "a@b.co", OrderId = 1 });
        await db.SaveChangesAsync();
        Assert.False((await discounts.ValidateAsync(reward.Code, "a@b.co", 300m)).Valid);
    }

    // ---- abandoned cart recovery sequence ----

    private static RecoveryOptions Recovery() => new();

    private static Cart AbandonedCart(DateTime lastActivity, string? email = "a@b.co", int sent = 0, DateTime? lastEmail = null) => new()
    {
        Status = CartStatus.Abandoned,
        Email = email,
        LastActivityAtUtc = lastActivity,
        RecoveryEmailsSent = sent,
        LastRecoveryEmailAtUtc = lastEmail
    };

    [Fact]
    public void Recovery_schedule_follows_1h_24h_72h_and_stops_after_three()
    {
        var opts = Recovery();
        var cart = AbandonedCart(Now);
        Assert.Null(RecoverySchedule.DueStep(cart, Now.AddMinutes(59), opts, 3));
        Assert.Equal(1, RecoverySchedule.DueStep(cart, Now.AddMinutes(60), opts, 3));

        cart.RecoveryEmailsSent = 1; cart.LastRecoveryEmailAtUtc = Now.AddMinutes(60);
        Assert.Null(RecoverySchedule.DueStep(cart, Now.AddHours(23), opts, 3));
        Assert.Equal(2, RecoverySchedule.DueStep(cart, Now.AddHours(24), opts, 3));

        cart.RecoveryEmailsSent = 2; cart.LastRecoveryEmailAtUtc = Now.AddHours(24);
        Assert.Equal(3, RecoverySchedule.DueStep(cart, Now.AddHours(72), opts, 3));

        cart.RecoveryEmailsSent = 3;
        Assert.Null(RecoverySchedule.DueStep(cart, Now.AddDays(30), opts, 3));
    }

    [Fact]
    public void Recovery_schedule_skips_carts_without_email_or_no_longer_abandoned()
    {
        var opts = Recovery();
        Assert.Null(RecoverySchedule.DueStep(AbandonedCart(Now, email: null), Now.AddDays(2), opts, 3));
        foreach (var status in new[] { CartStatus.CheckedOut, CartStatus.Recovered, CartStatus.Active })
        {
            var cart = AbandonedCart(Now);
            cart.Status = status;
            Assert.Null(RecoverySchedule.DueStep(cart, Now.AddDays(2), opts, 3));
        }
    }

    [Fact]
    public async Task Recovery_run_is_idempotent_capped_and_respects_unsubscribe()
    {
        var db = NewDb();
        var time = new TestClock { Now = new DateTimeOffset(Now, TimeSpan.Zero) };
        var notifier = new CountingNotifier();
        var svc = new CartService(db, notifier, Options.Create(new CartOptions()), time, NullLogger<CartService>.Instance,
            Options.Create(Recovery()));

        var cart = AbandonedCart(Now);
        cart.Items.Add(new CartItem { ProductId = 1, Quantity = 1, NameSnapshot = "Lamp", UnitPriceSnapshot = 10m });
        var unsubscribed = AbandonedCart(Now, email: "nope@b.co");
        unsubscribed.Items.Add(new CartItem { ProductId = 1, Quantity = 1, NameSnapshot = "Lamp", UnitPriceSnapshot = 10m });
        db.Carts.AddRange(cart, unsubscribed);
        db.Subscribers.Add(new Subscriber { Email = "nope@b.co", UnsubscribeToken = "t", UnsubscribedAtUtc = Now });
        await db.SaveChangesAsync();

        time.Now = time.Now.AddMinutes(61);
        Assert.Equal(1, await svc.SendDueRecoveryEmailsAsync());
        Assert.Equal(0, await svc.SendDueRecoveryEmailsAsync()); // same tick again: nothing new

        time.Now = time.Now.AddHours(24);
        Assert.Equal(1, await svc.SendDueRecoveryEmailsAsync());
        time.Now = time.Now.AddHours(72);
        Assert.Equal(1, await svc.SendDueRecoveryEmailsAsync());
        time.Now = time.Now.AddDays(10);
        Assert.Equal(0, await svc.SendDueRecoveryEmailsAsync()); // max 3

        Assert.Equal(new[] { 1, 2, 3 }, notifier.Steps);
        Assert.Equal(0, (await db.Carts.FindAsync(unsubscribed.Id))!.RecoveryEmailsSent);
    }
}
