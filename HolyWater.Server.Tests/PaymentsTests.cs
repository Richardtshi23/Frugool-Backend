using System.Security.Cryptography;
using System.Text;
using HolyWater.Server.Interfaces;
using HolyWater.Server.Models;
using HolyWater.Server.Models.Dtos.Payments;
using HolyWater.Server.PaymentSettings;
using HolyWater.Server.services.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HolyWater.Server.Tests.Payments;

internal sealed class TestClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class FakePublisher : IPaymentPublisher
{
    public bool Down { get; set; }
    public List<(string Key, string Json)> Published { get; } = new();

    public Task PublishAsync<T>(T message, string routingKey, CancellationToken ct = default)
    {
        if (Down) throw new BrokerUnavailableException();
        Published.Add((routingKey, message is RawJson raw ? raw.Json : System.Text.Json.JsonSerializer.Serialize(message)));
        return Task.CompletedTask;
    }
}

internal sealed class FakeGateway : IPaymentGateway
{
    public bool Fail { get; set; }
    public int Calls { get; private set; }

    public Task<PaymentGatewayResult> CreatePaymentLinkAsync(PaymentRequestedMessage message, CancellationToken ct = default)
    {
        Calls++;
        if (Fail) throw new HttpRequestException("stitch down");
        return Task.FromResult(new PaymentGatewayResult { RedirectUrl = "https://pay.test/" + message.Reference, ProviderPaymentId = "pl_1" });
    }
}

internal sealed class RecordingCompletedHandler : IPaymentCompletedHandler
{
    public List<(int? CartId, int OrderId)> Calls { get; } = new();
    public Task OnPaymentSucceededAsync(int? cartId, int orderId, CancellationToken ct = default)
    {
        Calls.Add((cartId, orderId));
        return Task.CompletedTask;
    }
}

internal sealed class PaymentFixture : IDisposable
{
    public AppDbContext Db { get; }
    public TestClock Clock { get; } = new();
    public FakePublisher Publisher { get; } = new();
    public FakeGateway Gateway { get; } = new();
    public RecordingCompletedHandler Completed { get; } = new();
    public PaymentsOptions Options { get; } = new() { MaxAttempts = 3 };
    public string SpoolDir { get; } = Path.Combine(AppContext.BaseDirectory, "spool-" + Guid.NewGuid().ToString("N"));

    public PaymentFixture()
    {
        var opts = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        Db = new AppDbContext(opts);
        Db.Products.AddRange(
            new Product { Id = 1, Name = "Lamp", Title = "Lamp", Price = 100m, Image = "i", Category = "c", Description = "d", InStock = true, Qty = 5 },
            new Product { Id = 2, Name = "Bowl", Title = "Bowl", Price = 49.5m, Image = "i", Category = "c", Description = "d", InStock = true, Qty = 1 });
        Db.SaveChanges();
    }

    public PaymentService Service() => new(Db, Gateway, Completed, new MemoryCache(new MemoryCacheOptions()),
        Microsoft.Extensions.Options.Options.Create(Options), Clock, NullLogger<PaymentService>.Instance);

    public OutboxDispatcher Dispatcher() => new(Db, Publisher, Microsoft.Extensions.Options.Options.Create(Options),
        Clock, NullLogger<OutboxDispatcher>.Instance);

    public PaymentSpool Spool() => new(Microsoft.Extensions.Options.Options.Create(new PaymentsOptions { SpoolPath = SpoolDir }),
        new FakeEnv(), NullLogger<PaymentSpool>.Instance);

    public static CreatePaymentRequest Request(params (int Id, int Qty)[] items) => new()
    {
        Email = "a@b.co",
        Items = items.Select(i => new CheckoutItemDto { ProductId = i.Id, Quantity = i.Qty }).ToList(),
        Shipping = new ShippingDto { Name = "N", Address = "A", City = "C", Postal = "1" }
    };

    public void Dispose()
    {
        Db.Dispose();
        if (Directory.Exists(SpoolDir)) Directory.Delete(SpoolDir, true);
    }

    private sealed class FakeEnv : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }
}

public class PaymentServiceTests
{
    [Fact]
    public async Task Create_reprices_from_db_and_writes_order_payment_outbox()
    {
        using var f = new PaymentFixture();
        var res = await f.Service().CreateAsync(PaymentFixture.Request((1, 2), (1, 1), (2, 1)), userId: 7);

        Assert.True(res.Queued);
        Assert.Equal(PaymentStatus.Queued, res.Status);
        var order = await f.Db.Orders.Include(o => o.Items).SingleAsync();
        Assert.Equal(349.5m + 63.99m, order.TotalAmount); // 3 x 100 + 49.5 + flat shipping (under the free threshold)
        Assert.Equal(OrderStatus.Pending, order.Status);
        Assert.Equal(2, order.Items.Count);
        var payment = await f.Db.Payments.SingleAsync();
        Assert.Equal(order.Id, payment.OrderId);
        Assert.Equal(349.5m + 63.99m, payment.Amount);
        var outbox = await f.Db.OutboxMessages.SingleAsync();
        Assert.Equal("payments.requested", outbox.Type);
        Assert.Null(outbox.ProcessedAtUtc);
        Assert.Contains(payment.Id.ToString(), outbox.Payload);
    }

    [Fact]
    public async Task Create_rejects_insufficient_stock_without_writing()
    {
        using var f = new PaymentFixture();
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service().CreateAsync(PaymentFixture.Request((2, 2)), null));
        Assert.Empty(f.Db.Orders);
        Assert.Empty(f.Db.OutboxMessages);
    }

    [Fact]
    public async Task Webhook_is_deduplicated_by_event_id()
    {
        using var f = new PaymentFixture();
        var svc = f.Service();
        var body = "{\"data\":{\"externalReference\":\"R1\",\"status\":\"completed\"}}";

        Assert.True(await svc.IngestWebhookAsync("evt_1", body));
        Assert.False(await svc.IngestWebhookAsync("evt_1", body));
        Assert.Single(f.Db.OutboxMessages);
        Assert.Single(f.Db.InboxMessages);
    }

    [Fact]
    public async Task Successful_result_marks_paid_decrements_stock_once()
    {
        using var f = new PaymentFixture();
        var svc = f.Service();
        var created = await svc.CreateAsync(PaymentFixture.Request((1, 2)), 7);
        var msg = new PaymentResultMessage { ProviderEventId = "evt_1", Reference = created.Reference, ProviderStatus = "completed" };

        await svc.ProcessResultAsync(msg);
        await svc.ProcessResultAsync(msg); // redelivery
        await svc.ProcessResultAsync(new PaymentResultMessage { ProviderEventId = "evt_2", Reference = created.Reference, ProviderStatus = "completed" });

        var order = await f.Db.Orders.SingleAsync();
        Assert.Equal(OrderStatus.Paid, order.Status);
        Assert.NotNull(order.PaidAtUtc);
        Assert.Equal(3, (await f.Db.Products.FindAsync(1))!.Qty);
        Assert.Single(f.Completed.Calls);
        Assert.Equal(PaymentStatus.Succeeded, (await f.Db.Payments.SingleAsync()).Status);
    }

    [Fact]
    public async Task Requested_message_stores_redirect_url_and_is_idempotent()
    {
        using var f = new PaymentFixture();
        var svc = f.Service();
        var created = await svc.CreateAsync(PaymentFixture.Request((1, 1)), null);
        var msg = new PaymentRequestedMessage { PaymentId = created.PaymentId, Reference = created.Reference, Amount = 100m };

        await svc.ProcessRequestedAsync(msg);
        await svc.ProcessRequestedAsync(msg);

        Assert.Equal(1, f.Gateway.Calls);
        var status = await svc.GetStatusAsync(created.PaymentId);
        Assert.Equal(PaymentStatus.Pending, status!.Status);
        Assert.StartsWith("https://pay.test/", status.RedirectUrl);
    }

    [Fact]
    public async Task Gateway_failures_retry_then_dead_letter_and_can_be_requeued()
    {
        using var f = new PaymentFixture();
        f.Gateway.Fail = true;
        var svc = f.Service();
        var created = await svc.CreateAsync(PaymentFixture.Request((1, 1)), null);
        var msg = new PaymentRequestedMessage { PaymentId = created.PaymentId, Reference = created.Reference, Amount = 100m };

        await Assert.ThrowsAsync<HttpRequestException>(() => svc.ProcessRequestedAsync(msg));
        await Assert.ThrowsAsync<HttpRequestException>(() => svc.ProcessRequestedAsync(msg));
        await svc.ProcessRequestedAsync(msg); // 3rd attempt hits MaxAttempts

        Assert.Equal(PaymentStatus.DeadLettered, (await f.Db.Payments.SingleAsync()).Status);
        Assert.Equal(OrderStatus.Failed, (await f.Db.Orders.SingleAsync()).Status);

        Assert.True(await svc.RetryAsync(created.PaymentId));
        Assert.Equal(PaymentStatus.Queued, (await f.Db.Payments.SingleAsync()).Status);
        Assert.Equal(2, f.Db.OutboxMessages.Count());
    }
}

public class OutboxDispatcherTests
{
    private static async Task Seed(PaymentFixture f)
    {
        await f.Service().CreateAsync(PaymentFixture.Request((1, 1)), null);
    }

    [Fact]
    public async Task Broker_down_keeps_message_unprocessed_and_backs_off()
    {
        using var f = new PaymentFixture();
        await Seed(f);
        f.Publisher.Down = true;

        var sent = await f.Dispatcher().DispatchPendingAsync();

        Assert.Equal(0, sent);
        var msg = await f.Db.OutboxMessages.SingleAsync();
        Assert.Null(msg.ProcessedAtUtc);
        Assert.Equal(1, msg.Attempts);
        Assert.True(msg.NextAttemptAtUtc > f.Clock.Now.UtcDateTime);
        Assert.NotNull(msg.LastError);

        // Not due yet: a second pass must not touch the broker or the attempt counter.
        await f.Dispatcher().DispatchPendingAsync();
        Assert.Equal(1, (await f.Db.OutboxMessages.SingleAsync()).Attempts);
    }

    [Fact]
    public async Task Broker_back_up_delivers_buffered_message_exactly_once()
    {
        using var f = new PaymentFixture();
        await Seed(f);
        f.Publisher.Down = true;
        await f.Dispatcher().DispatchPendingAsync();

        f.Publisher.Down = false;
        f.Clock.Now = f.Clock.Now.AddMinutes(1);
        Assert.Equal(1, await f.Dispatcher().DispatchPendingAsync());
        Assert.Equal(0, await f.Dispatcher().DispatchPendingAsync());

        Assert.Single(f.Publisher.Published);
        Assert.Equal("payments.requested", f.Publisher.Published[0].Key);
        Assert.NotNull((await f.Db.OutboxMessages.SingleAsync()).ProcessedAtUtc);
    }

    [Fact]
    public void Backoff_grows_and_is_capped()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), OutboxDispatcher.Backoff(1));
        Assert.Equal(TimeSpan.FromSeconds(10), OutboxDispatcher.Backoff(2));
        Assert.Equal(TimeSpan.FromMinutes(15), OutboxDispatcher.Backoff(50));
    }
}

public class SpoolAndWebhookTests
{
    [Fact]
    public async Task Spooled_webhooks_are_replayed_into_the_outbox_and_removed()
    {
        using var f = new PaymentFixture();
        var spool = f.Spool();
        spool.Append("evt_9", "{\"data\":{\"externalReference\":\"R9\",\"status\":\"failed\"}}");
        var svc = new OutboxDispatcherService(null!, spool, Microsoft.Extensions.Options.Options.Create(f.Options), NullLogger<OutboxDispatcherService>.Instance);

        await svc.ReplaySpoolAsync(f.Service(), default);
        await svc.ReplaySpoolAsync(f.Service(), default);

        Assert.Empty(spool.ReadAll());
        Assert.Equal("payments.results", (await f.Db.OutboxMessages.SingleAsync()).Type);
    }

    private static (string Secret, string Id, string Ts, string Body, string Sig) Signed(DateTimeOffset now)
    {
        var key = RandomNumberGenerator.GetBytes(24);
        var secret = "whsec_" + Convert.ToBase64String(key);
        var id = "msg_1";
        var ts = now.ToUnixTimeSeconds().ToString();
        var body = "{\"a\":1}";
        using var h = new HMACSHA256(key);
        var sig = "v1," + Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes($"{id}.{ts}.{body}")));
        return (secret, id, ts, body, sig);
    }

    [Fact]
    public void Verifier_accepts_valid_signature()
    {
        var now = DateTimeOffset.UtcNow;
        var s = Signed(now);
        Assert.True(StitchWebhookVerifier.Verify(s.Secret, s.Id, s.Ts, "v1,bad " + s.Sig, s.Body, now, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void Verifier_rejects_tampered_body_wrong_secret_and_replay()
    {
        var now = DateTimeOffset.UtcNow;
        var s = Signed(now);
        Assert.False(StitchWebhookVerifier.Verify(s.Secret, s.Id, s.Ts, s.Sig, s.Body + " ", now, TimeSpan.FromMinutes(5)));
        Assert.False(StitchWebhookVerifier.Verify("whsec_" + Convert.ToBase64String(new byte[24]), s.Id, s.Ts, s.Sig, s.Body, now, TimeSpan.FromMinutes(5)));
        Assert.False(StitchWebhookVerifier.Verify(s.Secret, s.Id, s.Ts, s.Sig, s.Body, now.AddMinutes(10), TimeSpan.FromMinutes(5)));
        Assert.False(StitchWebhookVerifier.Verify("", s.Id, s.Ts, s.Sig, s.Body, now, TimeSpan.FromMinutes(5)));
    }
}
