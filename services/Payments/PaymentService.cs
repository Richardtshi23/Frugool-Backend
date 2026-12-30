using System.Text.Json;
using HolyWater.Server.Interfaces;
using HolyWater.Server.Models;
using HolyWater.Server.Models.Dtos.Payments;
using HolyWater.Server.PaymentSettings;
using HolyWater.Server.services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace HolyWater.Server.services.Payments
{
    public class PaymentService : IPaymentService
    {
        public const string RequestedKey = "payments.requested";
        public const string ResultsKey = "payments.results";

        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private readonly AppDbContext _db;
        private readonly IPaymentGateway _gateway;
        private readonly IPaymentCompletedHandler _completed;
        private readonly IMemoryCache _cache;
        private readonly PaymentsOptions _options;
        private readonly TimeProvider _time;
        private readonly ILogger<PaymentService> _log;
        private readonly IDiscountService? _discounts;
        private readonly ShippingOptions _shipping;

        public PaymentService(AppDbContext db, IPaymentGateway gateway, IPaymentCompletedHandler completed,
            IMemoryCache cache, IOptions<PaymentsOptions> options, TimeProvider time, ILogger<PaymentService> log,
            IDiscountService? discounts = null, IOptions<ShippingOptions>? shipping = null)
        {
            _discounts = discounts;
            _shipping = shipping?.Value ?? new ShippingOptions();
            _db = db;
            _gateway = gateway;
            _completed = completed;
            _cache = cache;
            _options = options.Value;
            _time = time;
            _log = log;
        }

        private DateTime Now => _time.GetUtcNow().UtcDateTime;

        public async Task<CreatePaymentResponse> CreateAsync(CreatePaymentRequest request, int? userId, CancellationToken ct = default)
        {
            var lines = request.Items
                .Where(i => i.Quantity > 0)
                .GroupBy(i => i.ProductId)
                .Select(g => new CheckoutItemDto { ProductId = g.Key, Quantity = g.Sum(x => x.Quantity) })
                .ToList();
            if (lines.Count == 0) throw new ArgumentException("No items to pay for.");

            var ids = lines.Select(l => l.ProductId).ToList();
            var products = await _db.Products.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);

            var email = request.Email.Trim().ToLowerInvariant();
            var now = Now;
            var reference = "FG-" + Guid.NewGuid().ToString("N")[..20].ToUpperInvariant();
            var order = new Orders
            {
                UserId = userId,
                Email = email,
                Username = request.Shipping.Name,
                Reference = reference,
                OrderDate = now,
                Status = OrderStatus.Pending,
                ShippingAddress = request.Shipping.Address,
                ShippingCity = request.Shipping.City,
                ShippingPostalCode = request.Shipping.Postal,
                ShippingCountry = request.Shipping.Country
            };

            foreach (var line in lines)
            {
                if (!products.TryGetValue(line.ProductId, out var p))
                    throw new ArgumentException($"Product {line.ProductId} does not exist.");
                if (!p.InStock || p.Qty <= 0)
                    throw new ArgumentException($"'{p.Name}' is out of stock.");
                if (p.Qty < line.Quantity)
                    throw new ArgumentException($"'{p.Name}' only has {p.Qty} left.");

                order.Items.Add(new OrderItem
                {
                    ProductId = p.Id,
                    ProductName = p.Name,
                    ProductImage = p.Image,
                    Category = p.Category,
                    Quantity = line.Quantity,
                    UnitPrice = p.Price,
                    Subtotal = p.Price * line.Quantity
                });
            }
            var subtotal = order.Items.Sum(i => i.Subtotal);
            decimal discount = 0m;
            if (!string.IsNullOrWhiteSpace(request.DiscountCode))
            {
                if (_discounts == null) throw new ArgumentException("Discount codes are not available.");
                var result = await _discounts.ValidateAsync(request.DiscountCode, email, subtotal, ct);
                if (!result.Valid) throw new ArgumentException(result.Message ?? "Invalid discount code.");
                discount = result.Amount;
                order.DiscountCode = result.Code!.Code;
            }
            var totals = OrderTotals.Compute(subtotal, discount, _shipping);
            order.Subtotal = totals.Subtotal;
            order.ShippingAmount = totals.Shipping;
            order.DiscountAmount = totals.Discount;
            order.TotalAmount = totals.Total;

            var payment = new Payment
            {
                Id = Guid.NewGuid(),
                Reference = reference,
                CartId = request.CartId,
                UserId = userId,
                Email = email,
                Amount = order.TotalAmount,
                Status = PaymentStatus.Queued,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            order.PaymentId = payment.Id;

            _db.Orders.Add(order);
            _db.Payments.Add(payment);
            // Order id is generated on save, so the outbox row is added in a second step of the same transaction.
            await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
            await _db.SaveChangesAsync(ct);

            payment.OrderId = order.Id;
            _db.OutboxMessages.Add(NewOutbox(RequestedKey, new PaymentRequestedMessage
            {
                PaymentId = payment.Id,
                Reference = reference,
                Amount = payment.Amount,
                Currency = payment.Currency,
                Email = email,
                OrderId = order.Id,
                CartId = request.CartId
            }, now));
            await _db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);

            Cache(payment);
            return new CreatePaymentResponse
            {
                PaymentId = payment.Id,
                Reference = reference,
                Status = payment.Status,
                Queued = true,
                OrderNumber = reference,
                Subtotal = order.Subtotal,
                Shipping = order.ShippingAmount,
                DiscountAmount = order.DiscountAmount,
                Total = order.TotalAmount,
                Message = "Your payment has been queued. Poll the status endpoint for the payment link."
            };
        }

        public async Task<PaymentStatusDto?> GetStatusAsync(Guid paymentId, CancellationToken ct = default)
        {
            try
            {
                var p = await _db.Payments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == paymentId, ct);
                if (p == null) return null;
                var dto = ToDto(p);
                _cache.Set(CacheKey(paymentId), dto, TimeSpan.FromMinutes(10));
                return dto;
            }
            catch (Exception ex) when (ex is not OperationCanceledException
                                       && _cache.TryGetValue(CacheKey(paymentId), out PaymentStatusDto? _))
            {
                _log.LogWarning(ex, "Database unavailable, serving payment status from cache");
                return _cache.Get<PaymentStatusDto>(CacheKey(paymentId));
            }
        }

        public async Task<bool> IngestWebhookAsync(string eventId, string rawBody, CancellationToken ct = default)
        {
            string? reference, status;
            try
            {
                using var doc = JsonDocument.Parse(rawBody);
                var data = doc.RootElement.TryGetProperty("data", out var d) ? d : default;
                reference = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("externalReference", out var r)
                    ? r.GetString() : null;
                status = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("status", out var s)
                    ? s.GetString() : null;
            }
            catch (JsonException)
            {
                return true; // unparseable payload can never be processed; acknowledge it
            }

            if (string.IsNullOrEmpty(reference)) return true;

            if (await _db.InboxMessages.AnyAsync(m => m.MessageId == eventId, ct)) return false;

            var now = Now;
            _db.InboxMessages.Add(new InboxMessage { MessageId = eventId, ReceivedAtUtc = now });
            _db.OutboxMessages.Add(NewOutbox(ResultsKey, new PaymentResultMessage
            {
                ProviderEventId = eventId,
                Reference = reference,
                ProviderStatus = status ?? string.Empty
            }, now));

            try
            {
                await _db.SaveChangesAsync(ct);
                return true;
            }
            catch (DbUpdateException)
            {
                _db.ChangeTracker.Clear();
                if (await _db.InboxMessages.AnyAsync(m => m.MessageId == eventId, ct)) return false;
                throw;
            }
        }

        public async Task ProcessRequestedAsync(PaymentRequestedMessage message, CancellationToken ct = default)
        {
            var payment = await _db.Payments.FirstOrDefaultAsync(p => p.Id == message.PaymentId, ct);
            if (payment == null)
            {
                _log.LogWarning("Payment {PaymentId} not found for requested message", message.PaymentId);
                return;
            }
            if (payment.Status.IsTerminal() || payment.RedirectUrl != null) return;

            payment.Attempts++;
            payment.Status = PaymentStatus.Processing;
            payment.UpdatedAtUtc = Now;
            await _db.SaveChangesAsync(ct);

            try
            {
                var result = await _gateway.CreatePaymentLinkAsync(message, ct);
                payment.RedirectUrl = result.RedirectUrl;
                payment.ProviderPaymentId = result.ProviderPaymentId;
                payment.Status = PaymentStatus.Pending;
                payment.LastError = null;
                payment.UpdatedAtUtc = Now;
                await _db.SaveChangesAsync(ct);
                Cache(payment);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                payment.LastError = Truncate(ex.Message);
                payment.UpdatedAtUtc = Now;

                if (payment.Attempts >= _options.MaxAttempts)
                {
                    payment.Status = PaymentStatus.DeadLettered;
                    await SetOrderStatusAsync(payment.OrderId, OrderStatus.Failed, ct);
                    await _db.SaveChangesAsync(ct);
                    Cache(payment);
                    _log.LogError(ex, "Payment {PaymentId} dead-lettered after {Attempts} attempts", payment.Id, payment.Attempts);
                    return;
                }

                payment.Status = PaymentStatus.Queued;
                await _db.SaveChangesAsync(ct);
                Cache(payment);
                throw; // consumer schedules a delayed retry
            }
        }

        public async Task ProcessResultAsync(PaymentResultMessage message, CancellationToken ct = default)
        {
            var processedKey = "processed:" + message.ProviderEventId;
            if (await _db.InboxMessages.AnyAsync(m => m.MessageId == processedKey, ct)) return;

            var payment = await _db.Payments.FirstOrDefaultAsync(p => p.Reference == message.Reference, ct);
            if (payment == null)
            {
                _log.LogWarning("Webhook for unknown payment reference {Reference}", message.Reference);
                return;
            }

            var target = MapStatus(message.ProviderStatus);
            var now = Now;
            int? succeededOrderId = null;

            var canTransition = target != null && payment.Status != target
                && (!payment.Status.IsTerminal() || target == PaymentStatus.Succeeded);

            if (canTransition)
            {
                payment.Status = target!.Value;
                payment.UpdatedAtUtc = now;
                payment.CompletedAtUtc = now;

                var order = payment.OrderId == null ? null
                    : await _db.Orders.Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == payment.OrderId, ct);
                if (order != null)
                {
                    order.Status = target switch
                    {
                        PaymentStatus.Succeeded => OrderStatus.Paid,
                        PaymentStatus.Cancelled => OrderStatus.Cancelled,
                        PaymentStatus.Expired => OrderStatus.Expired,
                        _ => OrderStatus.Failed
                    };

                    if (target == PaymentStatus.Succeeded)
                    {
                        order.PaymentMethod = payment.Provider;
                        order.PaidAtUtc = now;
                        succeededOrderId = order.Id;
                        await DecrementStockAsync(order, ct);
                    }
                }
            }

            _db.InboxMessages.Add(new InboxMessage { MessageId = processedKey, ReceivedAtUtc = now });
            await _db.SaveChangesAsync(ct);
            Cache(payment);

            if (succeededOrderId != null)
                await _completed.OnPaymentSucceededAsync(payment.CartId, succeededOrderId.Value, ct);
        }

        public async Task<List<PaymentStatusDto>> GetDeadLettersAsync(CancellationToken ct = default)
        {
            var items = await _db.Payments.AsNoTracking()
                .Where(p => p.Status == PaymentStatus.DeadLettered)
                .OrderByDescending(p => p.UpdatedAtUtc).Take(200).ToListAsync(ct);
            return items.Select(ToDto).ToList();
        }

        public async Task<bool> RetryAsync(Guid paymentId, CancellationToken ct = default)
        {
            var p = await _db.Payments.FirstOrDefaultAsync(x => x.Id == paymentId && x.Status == PaymentStatus.DeadLettered, ct);
            if (p == null) return false;

            var now = Now;
            p.Status = PaymentStatus.Queued;
            p.Attempts = 0;
            p.LastError = null;
            p.UpdatedAtUtc = now;
            await SetOrderStatusAsync(p.OrderId, OrderStatus.Pending, ct);
            _db.OutboxMessages.Add(NewOutbox(RequestedKey, new PaymentRequestedMessage
            {
                PaymentId = p.Id,
                Reference = p.Reference,
                Amount = p.Amount,
                Currency = p.Currency,
                Email = p.Email ?? string.Empty,
                OrderId = p.OrderId,
                CartId = p.CartId
            }, now));
            await _db.SaveChangesAsync(ct);
            Cache(p);
            return true;
        }

        public static PaymentStatus? MapStatus(string? providerStatus) => providerStatus?.ToLowerInvariant() switch
        {
            "completed" or "paid" or "succeeded" => PaymentStatus.Succeeded,
            "failed" => PaymentStatus.Failed,
            "cancelled" or "canceled" => PaymentStatus.Cancelled,
            "expired" => PaymentStatus.Expired,
            _ => null
        };

        private async Task DecrementStockAsync(Orders order, CancellationToken ct)
        {
            var ids = order.Items.Where(i => i.ProductId != null).Select(i => i.ProductId!.Value).ToList();
            var products = await _db.Products.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
            foreach (var item in order.Items)
            {
                if (item.ProductId != null && products.TryGetValue(item.ProductId.Value, out var p))
                {
                    p.Qty = Math.Max(0, p.Qty - item.Quantity);
                    if (p.Qty == 0) p.InStock = false;
                }
            }
        }

        private async Task SetOrderStatusAsync(int? orderId, string status, CancellationToken ct)
        {
            if (orderId == null) return;
            var order = await _db.Orders.FirstOrDefaultAsync(o => o.Id == orderId, ct);
            if (order != null) order.Status = status;
        }

        private OutboxMessage NewOutbox<T>(string type, T payload, DateTime now) => new()
        {
            Id = Guid.NewGuid(),
            Type = type,
            Payload = JsonSerializer.Serialize(payload, Json),
            CreatedAtUtc = now,
            NextAttemptAtUtc = now
        };

        private static PaymentStatusDto ToDto(Payment p) => new()
        {
            PaymentId = p.Id,
            Reference = p.Reference,
            Status = p.Status,
            OrderId = p.OrderId,
            RedirectUrl = p.RedirectUrl
        };

        private void Cache(Payment p) => _cache.Set(CacheKey(p.Id), ToDto(p), TimeSpan.FromMinutes(10));
        private static string CacheKey(Guid id) => "payment-status:" + id;
        private static string Truncate(string s) => s.Length <= 1900 ? s : s[..1900];
    }
}
