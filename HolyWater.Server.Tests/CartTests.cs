using HolyWater.Server.Interfaces;
using HolyWater.Server.Models;
using HolyWater.Server.Models.Dtos;
using HolyWater.Server.services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HolyWater.Server.Tests;

public class CartTests
{
    private sealed class FakeTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CountingNotifier : ICartRecoveryNotifier
    {
        public int Calls { get; private set; }
        public Task NotifyAsync(Cart cart, CancellationToken ct = default) { Calls++; return Task.CompletedTask; }
    }

    private static (CartService Svc, AppDbContext Db, FakeTime Time, CountingNotifier Notifier) Create(CartOptions? options = null)
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Products.AddRange(
            new Product { Id = 1, Name = "Lamp", Title = "Lamp", Category = "Home", Description = "d", Image = "i1", Price = 100m, InStock = true, Qty = 5 },
            new Product { Id = 2, Name = "Plug", Title = "Plug", Category = "Home", Description = "d", Image = "i2", Price = 49.5m, InStock = true, Qty = 10 },
            new Product { Id = 3, Name = "Gone", Title = "Gone", Category = "Home", Description = "d", Image = "i3", Price = 10m, InStock = false, Qty = 0 });
        db.SaveChanges();

        var time = new FakeTime();
        var notifier = new CountingNotifier();
        var svc = new CartService(db, notifier, Options.Create(options ?? new CartOptions()), time, NullLogger<CartService>.Instance);
        return (svc, db, time, notifier);
    }

    private const string Guest = "guest-session-1";

    [Fact]
    public void Total_SumsUnitPriceTimesQuantity()
    {
        var now = DateTime.UtcNow;
        var cart = Cart.Create(null, Guest, now);
        cart.AddItem(new Product { Id = 1, Name = "A", Price = 100m }, 2, now);
        cart.AddItem(new Product { Id = 2, Name = "B", Price = 49.5m }, 3, now);
        cart.AddItem(new Product { Id = 1, Name = "A", Price = 100m }, 1, now);

        Assert.Equal(2, cart.Items.Count);
        Assert.Equal(300m + 148.5m, cart.Total);
    }

    [Fact]
    public async Task AddItem_CapsAtStockAndRejectsOutOfStock()
    {
        var (svc, _, _, _) = Create();

        var cart = await svc.AddItemAsync(null, Guest, 1, 99);
        Assert.Equal(5, cart.Items.Single().Quantity);

        await Assert.ThrowsAsync<CartException>(() => svc.AddItemAsync(null, Guest, 3, 1));
        await Assert.ThrowsAsync<CartException>(() => svc.AddItemAsync(null, Guest, 404, 1));
    }

    [Fact]
    public async Task UpdateQtyToZero_RemovesLine()
    {
        var (svc, _, _, _) = Create();
        await svc.AddItemAsync(null, Guest, 1, 2);

        var cart = await svc.UpdateQtyAsync(null, Guest, 1, 0);

        Assert.Empty(cart.Items);
        Assert.Equal(0m, cart.Total);
    }

    [Fact]
    public async Task Merge_GuestIntoUser_SumsWithoutDoubleCountingClientMirror()
    {
        var (svc, db, _, _) = Create();
        await svc.AddItemAsync(7, null, 1, 1);
        await svc.AddItemAsync(null, Guest, 1, 2);
        await svc.SetEmailAsync(null, Guest, "a@b.co");

        // Client localStorage mirrors the guest cart (1 x2) and also has product 2.
        var merged = await svc.MergeAsync(7, Guest, new[]
        {
            new CartLineDto { ProductId = 1, Quantity = 2 },
            new CartLineDto { ProductId = 2, Quantity = 1 }
        });

        Assert.Equal(7, merged.UserId);
        Assert.Equal(3, merged.Items.Single(i => i.ProductId == 1).Quantity);
        Assert.Equal(1, merged.Items.Single(i => i.ProductId == 2).Quantity);
        Assert.Equal("a@b.co", merged.Email);
        Assert.Equal(1, await db.Carts.CountAsync());
    }

    [Fact]
    public async Task Merge_RepeatSyncWithoutGuestCart_DoesNotDoubleCount()
    {
        var (svc, _, _, _) = Create();
        await svc.AddItemAsync(7, null, 1, 4);

        var merged = await svc.MergeAsync(7, null, new[] { new CartLineDto { ProductId = 1, Quantity = 4 } });

        Assert.Equal(4, merged.Items.Single().Quantity);
    }

    [Fact]
    public async Task Merge_GuestSumIsCappedAtProductStock()
    {
        var (svc, _, _, _) = Create();
        await svc.AddItemAsync(7, null, 1, 4);
        await svc.AddItemAsync(null, Guest, 1, 4);

        var merged = await svc.MergeAsync(7, Guest, Array.Empty<CartLineDto>());

        Assert.Equal(5, merged.Items.Single().Quantity);
    }

    [Fact]
    public async Task Sweep_AbandonsOnlyInactiveCartsWithItems()
    {
        var (svc, db, time, _) = Create();
        await svc.AddItemAsync(null, "stale-session-1", 1, 1);
        await svc.GetOrCreateAsync(null, "empty-session-1");

        time.Now = time.Now.AddMinutes(30);
        await svc.AddItemAsync(null, "fresh-session-1", 2, 1);
        time.Now = time.Now.AddMinutes(31);

        var (abandoned, expired) = await svc.SweepAsync();

        Assert.Equal(1, abandoned);
        Assert.Equal(0, expired);
        var statuses = await db.Carts.ToDictionaryAsync(c => c.SessionId!, c => c.Status);
        Assert.Equal(CartStatus.Abandoned, statuses["stale-session-1"]);
        Assert.Equal(CartStatus.Active, statuses["fresh-session-1"]);
        Assert.Equal(CartStatus.Active, statuses["empty-session-1"]);
        Assert.Single(db.CartEvents.Where(e => e.Type == CartEventTypes.Abandoned));
    }

    [Fact]
    public async Task Sweep_ExpiresLongAbandonedCarts()
    {
        var (svc, db, time, _) = Create();
        await svc.AddItemAsync(null, Guest, 1, 1);
        time.Now = time.Now.AddHours(2);
        await svc.SweepAsync();

        time.Now = time.Now.AddDays(31);
        var (_, expired) = await svc.SweepAsync();

        Assert.Equal(1, expired);
        Assert.Equal(CartStatus.Expired, (await db.Carts.SingleAsync()).Status);
    }

    [Fact]
    public async Task ActivityOrRecoveryToken_RecoversAbandonedCart()
    {
        var (svc, db, time, _) = Create();
        var cart = await svc.AddItemAsync(null, Guest, 1, 1);
        var token = cart.RecoveryToken!;
        time.Now = time.Now.AddHours(2);
        await svc.SweepAsync();

        var recovered = await svc.RecoverAsync(token);
        Assert.Equal(CartStatus.Recovered, recovered!.Status);
        Assert.NotNull(recovered.RecoveredAtUtc);

        // A recovered cart that goes quiet again can be abandoned again.
        time.Now = time.Now.AddHours(2);
        var (abandoned, _) = await svc.SweepAsync();
        Assert.Equal(1, abandoned);
        Assert.Equal(CartStatus.Abandoned, (await db.Carts.SingleAsync()).Status);

        // Shopping again flips it back to Recovered.
        await svc.AddItemAsync(null, Guest, 2, 1);
        Assert.Equal(CartStatus.Recovered, (await db.Carts.SingleAsync()).Status);
    }

    [Fact]
    public async Task CheckedOutCart_CannotBeRecoveredAndNewCartStartsFresh()
    {
        var (svc, db, _, _) = Create();
        var cart = await svc.AddItemAsync(null, Guest, 1, 1);
        await svc.MarkCheckedOutAsync(cart.Id, 99);

        Assert.Null(await svc.RecoverAsync(cart.RecoveryToken!));
        var next = await svc.GetOrCreateAsync(null, Guest);
        Assert.NotEqual(cart.Id, next.Id);
        Assert.Equal(99, (await db.Carts.FindAsync(cart.Id))!.OrderId);
    }

    [Fact]
    public async Task AbandonedQuery_AndRecoveryEmail_RespectLimits()
    {
        var (svc, _, time, notifier) = Create(new CartOptions { MaxRecoveryEmails = 1 });
        await svc.AddItemAsync(null, Guest, 1, 2);
        await svc.SetEmailAsync(null, Guest, "a@b.co");
        time.Now = time.Now.AddHours(2);
        await svc.SweepAsync();

        var page = await svc.GetAbandonedAsync(new AbandonedCartFilter { OlderThanMinutes = 30 });
        var dto = Assert.Single(page.Items);
        Assert.Equal(200m, dto.Total);
        Assert.Equal(2, dto.ItemCount);

        Assert.Empty((await svc.GetAbandonedAsync(new AbandonedCartFilter { OlderThanMinutes = 600 })).Items);

        Assert.True(await svc.SendRecoveryEmailAsync(dto.CartId));
        Assert.False(await svc.SendRecoveryEmailAsync(dto.CartId));
        Assert.Equal(1, notifier.Calls);
    }

    [Fact]
    public async Task PaymentCompletedHandler_MarksCartCheckedOut_AndIgnoresMissingCart()
    {
        var (svc, db, _, _) = Create();
        var cart = await svc.AddItemAsync(null, Guest, 1, 1);
        var handler = new CartPaymentCompletedHandler(svc, NullLogger<CartPaymentCompletedHandler>.Instance);

        await handler.OnPaymentSucceededAsync(null, 5);
        await handler.OnPaymentSucceededAsync(9999, 5);
        await handler.OnPaymentSucceededAsync(cart.Id, 5);

        var saved = await db.Carts.SingleAsync();
        Assert.Equal(CartStatus.CheckedOut, saved.Status);
        Assert.Equal(5, saved.OrderId);
    }
}