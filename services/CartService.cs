using HolyWater.Server.Interfaces;
using HolyWater.Server.Models;
using HolyWater.Server.Models.Dtos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HolyWater.Server.services
{
    public class CartService : ICartService
    {
        private static readonly CartStatus[] OpenStatuses = { CartStatus.Active, CartStatus.Abandoned, CartStatus.Recovered };

        private readonly AppDbContext _db;
        private readonly ICartRecoveryNotifier _notifier;
        private readonly CartOptions _options;
        private readonly RecoveryOptions _recovery;
        private readonly TimeProvider _time;
        private readonly ILogger<CartService> _logger;

        public CartService(AppDbContext db, ICartRecoveryNotifier notifier, IOptions<CartOptions> options,
            TimeProvider time, ILogger<CartService> logger, IOptions<RecoveryOptions>? recovery = null)
        {
            _db = db;
            _notifier = notifier;
            _options = options.Value;
            _recovery = recovery?.Value ?? new RecoveryOptions();
            _time = time;
            _logger = logger;
        }

        private DateTime Now => _time.GetUtcNow().UtcDateTime;

        private IQueryable<Cart> CartsWithItems => _db.Carts.Include(c => c.Items);

        private async Task<Cart?> FindOpenAsync(int? userId, string? sessionId, CancellationToken ct)
        {
            if (userId.HasValue)
            {
                return await CartsWithItems.Where(c => c.UserId == userId && OpenStatuses.Contains(c.Status))
                    .OrderByDescending(c => c.LastActivityAtUtc).FirstOrDefaultAsync(ct);
            }
            if (!string.IsNullOrWhiteSpace(sessionId))
            {
                return await CartsWithItems.Where(c => c.UserId == null && c.SessionId == sessionId && OpenStatuses.Contains(c.Status))
                    .OrderByDescending(c => c.LastActivityAtUtc).FirstOrDefaultAsync(ct);
            }
            throw new CartException("A signed-in user or X-Cart-Session header is required.");
        }

        public async Task<Cart> GetOrCreateAsync(int? userId, string? sessionId, CancellationToken ct = default)
        {
            var cart = await FindOpenAsync(userId, sessionId, ct);
            if (cart != null) return cart;

            cart = Cart.Create(userId, userId.HasValue ? null : sessionId, Now);
            _db.Carts.Add(cart);
            AddEvent(cart, CartEventTypes.Created);
            await _db.SaveChangesAsync(ct);
            return cart;
        }

        public Task<Cart?> GetCartAsync(int cartId, CancellationToken ct = default) =>
            CartsWithItems.FirstOrDefaultAsync(c => c.Id == cartId, ct);

        public async Task<Cart> AddItemAsync(int? userId, string? sessionId, int productId, int quantity, CancellationToken ct = default)
        {
            if (quantity <= 0) throw new CartException("Quantity must be at least 1.");
            var cart = await GetOrCreateAsync(userId, sessionId, ct);
            var product = await LoadProductAsync(productId, ct);

            var existing = cart.Items.FirstOrDefault(i => i.ProductId == productId)?.Quantity ?? 0;
            var toAdd = Math.Min(quantity, product.Qty - existing);
            if (toAdd <= 0)
            {
                if (existing > 0) { cart.Touch(Now); await _db.SaveChangesAsync(ct); return cart; }
                throw new CartException("Product is out of stock.");
            }

            cart.AddItem(product, toAdd, Now);
            AddEvent(cart, CartEventTypes.ItemAdded, $"{productId}x{toAdd}");
            await _db.SaveChangesAsync(ct);
            return cart;
        }

        public async Task<Cart> UpdateQtyAsync(int? userId, string? sessionId, int productId, int quantity, CancellationToken ct = default)
        {
            var cart = await GetOrCreateAsync(userId, sessionId, ct);
            var current = cart.Items.FirstOrDefault(i => i.ProductId == productId)
                ?? throw new CartException("Item is not in the cart.", notFound: true);

            if (quantity <= 0)
            {
                return await RemoveItemAsync(userId, sessionId, productId, ct);
            }

            var product = await LoadProductAsync(productId, ct);
            current.Quantity = Math.Min(quantity, Math.Max(product.Qty, 1));
            current.UnitPriceSnapshot = product.Price;
            current.UpdatedAtUtc = Now;
            cart.Touch(Now);
            await _db.SaveChangesAsync(ct);
            return cart;
        }

        public async Task<Cart> RemoveItemAsync(int? userId, string? sessionId, int productId, CancellationToken ct = default)
        {
            var cart = await GetOrCreateAsync(userId, sessionId, ct);
            var item = cart.Items.FirstOrDefault(i => i.ProductId == productId);
            if (item != null)
            {
                cart.Remove(productId, Now);
                _db.CartItems.Remove(item);
                AddEvent(cart, CartEventTypes.ItemRemoved, productId.ToString());
                await _db.SaveChangesAsync(ct);
            }
            return cart;
        }

        public async Task<Cart> ClearAsync(int? userId, string? sessionId, CancellationToken ct = default)
        {
            var cart = await GetOrCreateAsync(userId, sessionId, ct);
            if (cart.Items.Count > 0)
            {
                _db.CartItems.RemoveRange(cart.Items);
                cart.Items.Clear();
                cart.Touch(Now);
                AddEvent(cart, CartEventTypes.ItemRemoved, "all");
                await _db.SaveChangesAsync(ct);
            }
            return cart;
        }

        // Guest cart on the server and the client's localStorage mirror the same items, so lines
        // are combined with max() against the guest cart (not summed) to avoid double counting;
        // the combined set is then summed into the user's cart. Without a guest cart (repeat sync, or a\r\n        // device that mirrors the user's cart) lines are only raised to the requested quantity, never summed.
        public async Task<Cart> MergeAsync(int? userId, string? sessionId, IEnumerable<CartLineDto> lines, CancellationToken ct = default)
        {
            var incoming = new Dictionary<int, int>();
            Cart? guest = null;
            if (!string.IsNullOrWhiteSpace(sessionId))
            {
                guest = await CartsWithItems.Where(c => c.UserId == null && c.SessionId == sessionId && OpenStatuses.Contains(c.Status))
                    .OrderByDescending(c => c.LastActivityAtUtc).FirstOrDefaultAsync(ct);
                if (guest != null)
                    foreach (var i in guest.Items) incoming[i.ProductId] = i.Quantity;
            }
            foreach (var l in lines.Where(l => l.Quantity > 0))
                incoming[l.ProductId] = Math.Max(incoming.GetValueOrDefault(l.ProductId), l.Quantity);

            if (!userId.HasValue)
            {
                // Offline-to-online sync for a guest: the guest cart itself is the target.
                var target = await GetOrCreateAsync(null, sessionId, ct);
                await ApplyLinesAsync(target, incoming, replace: true, ct);
                await _db.SaveChangesAsync(ct);
                return target;
            }

            var cart = await GetOrCreateAsync(userId, null, ct);
            await ApplyLinesAsync(cart, incoming, replace: guest == null, ct);

            if (guest != null && guest.Id != cart.Id)
            {
                cart.Email ??= guest.Email;
                _db.Carts.Remove(guest);
            }
            await _db.SaveChangesAsync(ct);
            return cart;
        }

        private async Task ApplyLinesAsync(Cart cart, Dictionary<int, int> lines, bool replace, CancellationToken ct)
        {
            if (lines.Count == 0) return;
            var ids = lines.Keys.ToList();
            var products = await _db.Products.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);

            foreach (var (productId, qty) in lines)
            {
                if (!products.TryGetValue(productId, out var product) || !product.InStock || product.Qty <= 0) continue;

                var existing = cart.Items.FirstOrDefault(i => i.ProductId == productId);
                var current = existing?.Quantity ?? 0;
                var target = Math.Min(replace ? Math.Max(current, qty) : current + qty, product.Qty);
                var delta = target - current;
                if (delta <= 0) continue;

                cart.AddItem(product, delta, Now);
                    AddEvent(cart, CartEventTypes.ItemAdded, $"{productId}x{delta}");
            }
        }

        public async Task<Cart> SetEmailAsync(int? userId, string? sessionId, string email, CancellationToken ct = default)
        {
            var cart = await GetOrCreateAsync(userId, sessionId, ct);
            cart.Email = email.Trim();
            cart.UpdatedAtUtc = Now;
            await _db.SaveChangesAsync(ct);
            return cart;
        }

        public async Task<Cart> SetDiscountCodeAsync(int? userId, string? sessionId, string? code, CancellationToken ct = default)
        {
            var cart = await GetOrCreateAsync(userId, sessionId, ct);
            cart.DiscountCode = string.IsNullOrWhiteSpace(code) ? null : DiscountRules.Normalize(code);
            cart.UpdatedAtUtc = Now;
            await _db.SaveChangesAsync(ct);
            return cart;
        }

        public async Task<Cart?> RecoverAsync(string token, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(token)) return null;
            var cart = await CartsWithItems.FirstOrDefaultAsync(c => c.RecoveryToken == token, ct);
            if (cart == null || cart.Status == CartStatus.CheckedOut) return null;

            if (cart.MarkRecovered(Now))
            {
                AddEvent(cart, CartEventTypes.Recovered);
                await _db.SaveChangesAsync(ct);
            }
            return cart;
        }

        public async Task MarkCheckedOutAsync(int cartId, int orderId, CancellationToken ct = default)
        {
            var cart = await _db.Carts.FirstOrDefaultAsync(c => c.Id == cartId, ct);
            if (cart == null || cart.Status == CartStatus.CheckedOut) return;

            cart.MarkCheckedOut(orderId, Now);
            AddEvent(cart, CartEventTypes.CheckedOut, orderId.ToString());
            await _db.SaveChangesAsync(ct);
        }

        public async Task<PagedResult<AbandonedCartDto>> GetAbandonedAsync(AbandonedCartFilter filter, CancellationToken ct = default)
        {
            var page = Math.Max(filter.Page, 1);
            var pageSize = Math.Clamp(filter.PageSize, 1, 100);

            var query = _db.Carts.AsNoTracking().Where(c => c.Status == CartStatus.Abandoned);
            if (filter.OlderThanMinutes > 0)
            {
                var cutoff = Now.AddMinutes(-filter.OlderThanMinutes);
                query = query.Where(c => c.LastActivityAtUtc <= cutoff);
            }

            var total = await query.CountAsync(ct);
            var carts = await query.Include(c => c.Items)
                .OrderByDescending(c => c.AbandonedAtUtc)
                .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);

            return new PagedResult<AbandonedCartDto>
            {
                Page = page,
                PageSize = pageSize,
                TotalCount = total,
                Items = carts.Select(c => new AbandonedCartDto
                {
                    CartId = c.Id,
                    UserId = c.UserId,
                    Email = c.Email,
                    LastActivityAtUtc = c.LastActivityAtUtc,
                    AbandonedAtUtc = c.AbandonedAtUtc,
                    Total = c.Total,
                    ItemCount = c.Items.Sum(i => i.Quantity),
                    RecoveryEmailsSent = c.RecoveryEmailsSent,
                    Status = c.Status
                }).ToList()
            };
        }

        public async Task<AbandonedCartStatsDto> GetAbandonedStatsAsync(CancellationToken ct = default)
        {
            var abandoned = await _db.Carts.AsNoTracking().Where(c => c.Status == CartStatus.Abandoned)
                .Select(c => c.Items.Sum(i => i.UnitPriceSnapshot * i.Quantity)).ToListAsync(ct);
            var recovered = await _db.Carts.CountAsync(c => c.Status == CartStatus.Recovered || c.RecoveredAtUtc != null, ct);
            var checkedOut = await _db.Carts.CountAsync(c => c.Status == CartStatus.CheckedOut, ct);
            var everAbandoned = abandoned.Count + recovered;

            return new AbandonedCartStatsDto
            {
                AbandonedCount = abandoned.Count,
                AbandonedValue = abandoned.Sum(),
                RecoveredCount = recovered,
                CheckedOutCount = checkedOut,
                RecoveryRate = everAbandoned == 0 ? 0 : Math.Round((decimal)recovered / everAbandoned, 4)
            };
        }

        public async Task<bool> SendRecoveryEmailAsync(int cartId, CancellationToken ct = default)
        {
            var cart = await CartsWithItems.FirstOrDefaultAsync(c => c.Id == cartId, ct)
                ?? throw new CartException("Cart not found.", notFound: true);

            if (cart.Status != CartStatus.Abandoned) throw new CartException("Only abandoned carts can receive recovery emails.");
            if (string.IsNullOrWhiteSpace(cart.Email)) throw new CartException("Cart has no email address.");
            if (cart.RecoveryEmailsSent >= _options.MaxRecoveryEmails) return false;

            return await ClaimAndSendAsync(cart, ct);
        }

        // The claim (counter + timestamp) is saved before sending so a repeated run can never send the same step twice;
        // it is rolled back when the send fails so the step is retried on the next sweep.
        private async Task<bool> ClaimAndSendAsync(Cart cart, CancellationToken ct)
        {
            var previousSent = cart.RecoveryEmailsSent;
            var previousAt = cart.LastRecoveryEmailAtUtc;
            cart.RecoveryEmailsSent++;
            cart.LastRecoveryEmailAtUtc = Now;
            await _db.SaveChangesAsync(ct);
            try
            {
                await _notifier.NotifyAsync(cart, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Recovery email {Step} for cart {CartId} failed", cart.RecoveryEmailsSent, cart.Id);
                cart.RecoveryEmailsSent = previousSent;
                cart.LastRecoveryEmailAtUtc = previousAt;
                await _db.SaveChangesAsync(ct);
                return false;
            }
            AddEvent(cart, CartEventTypes.RecoveryEmailSent, cart.RecoveryEmailsSent.ToString());
            await _db.SaveChangesAsync(ct);
            return true;
        }

        // Sends the next due email of the 1h/24h/72h sequence for each abandoned cart that has a captured, non-unsubscribed email.
        public async Task<int> SendDueRecoveryEmailsAsync(CancellationToken ct = default)
        {
            if (!_recovery.Enabled) return 0;
            var now = Now;
            var carts = await CartsWithItems.Where(c => c.Status == CartStatus.Abandoned && c.Email != null && c.Items.Any()).ToListAsync(ct);
            var sent = 0;
            foreach (var cart in carts)
            {
                if (RecoverySchedule.DueStep(cart, now, _recovery, _options.MaxRecoveryEmails) == null) continue;
                var email = cart.Email!.Trim().ToLowerInvariant();
                if (await _db.Subscribers.AnyAsync(s => s.Email == email && s.UnsubscribedAtUtc != null, ct)) continue;
                if (await ClaimAndSendAsync(cart, ct)) sent++;
            }
            return sent;
        }

        public async Task<(int Abandoned, int Expired)> SweepAsync(CancellationToken ct = default)
        {
            var now = Now;
            var inactivity = TimeSpan.FromMinutes(_options.AbandonAfterMinutes);
            var activityCutoff = now - inactivity;

            var candidates = await CartsWithItems
                .Where(c => (c.Status == CartStatus.Active || c.Status == CartStatus.Recovered)
                            && c.LastActivityAtUtc <= activityCutoff && c.Items.Any())
                .ToListAsync(ct);

            var abandoned = 0;
            foreach (var cart in candidates.Where(c => c.IsAbandonable(now, inactivity)))
            {
                if (cart.MarkAbandoned(now))
                {
                    AddEvent(cart, CartEventTypes.Abandoned);
                    abandoned++;
                }
            }

            var expireCutoff = now.AddDays(-_options.ExpireAfterDays);
            var toExpire = await _db.Carts
                .Where(c => c.Status == CartStatus.Abandoned && c.AbandonedAtUtc != null && c.AbandonedAtUtc <= expireCutoff)
                .ToListAsync(ct);
            foreach (var cart in toExpire)
            {
                cart.Status = CartStatus.Expired;
                cart.UpdatedAtUtc = now;
            }

            if (abandoned > 0 || toExpire.Count > 0)
            {
                await _db.SaveChangesAsync(ct);
                _logger.LogInformation("Cart sweep: {Abandoned} abandoned, {Expired} expired", abandoned, toExpire.Count);
            }
            return (abandoned, toExpire.Count);
        }

        private async Task<Product> LoadProductAsync(int productId, CancellationToken ct)
        {
            var product = await _db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId, ct)
                ?? throw new CartException("Product not found.", notFound: true);
            if (!product.InStock) throw new CartException("Product is out of stock.");
            return product;
        }

        private void AddEvent(Cart cart, string type, string? data = null) =>
            _db.CartEvents.Add(new CartEvent { Cart = cart, Type = type, Data = data, AtUtc = Now });
    }
}