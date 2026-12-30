using HolyWater.Server.Interfaces;
using HolyWater.Server.Models;
using HolyWater.Server.Models.Dtos;
using HolyWater.Server.services;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Text.RegularExpressions;

namespace HolyWater.Server.Controllers
{
    [Route("api/cart")]
    [ApiController]
    public class CartController : ControllerBase
    {
        public const string SessionHeader = "X-Cart-Session";
        private static readonly Regex SessionPattern = new("^[A-Za-z0-9-]{8,64}$", RegexOptions.Compiled);

        private readonly ICartService _carts;
        private readonly AppDbContext _db;
        private readonly IDiscountService _discounts;
        private readonly ShippingOptions _shipping;
        private readonly StockOptions _stock;

        public CartController(ICartService carts, AppDbContext db, IDiscountService discounts,
            IOptions<ShippingOptions> shipping, IOptions<StockOptions> stock)
        {
            _carts = carts;
            _db = db;
            _discounts = discounts;
            _shipping = shipping.Value;
            _stock = stock.Value;
        }

        // Adds server-side stock, shipping and discount figures to the cart snapshot.
        private async Task<CartDto> PresentAsync(Models.Cart cart, string? emailOverride = null, CancellationToken ct = default)
        {
            var dto = CartDto.From(cart);
            var ids = dto.Items.Select(i => i.ProductId).ToList();
            var stock = await _db.Products.AsNoTracking().Where(p => ids.Contains(p.Id))
                .Select(p => new { p.Id, p.Qty, p.InStock }).ToDictionaryAsync(p => p.Id, ct);
            foreach (var item in dto.Items)
            {
                var qty = stock.TryGetValue(item.ProductId, out var s) && s.InStock ? s.Qty : 0;
                item.AvailableQty = qty;
                item.LowStock = qty > 0 && qty <= _stock.LowStockThreshold;
            }

            var subtotal = dto.Items.Sum(i => i.UnitPrice * i.Quantity);
            decimal discount = 0m;
            if (!string.IsNullOrEmpty(cart.DiscountCode))
            {
                var result = await _discounts.ValidateAsync(cart.DiscountCode, emailOverride ?? cart.Email, subtotal, ct);
                if (result.Valid) { discount = result.Amount; dto.DiscountCode = result.Code!.Code; }
            }

            var totals = OrderTotals.Compute(subtotal, discount, _shipping);
            var quote = ShippingCalculator.Quote(subtotal, _shipping);
            dto.Subtotal = totals.Subtotal;
            dto.Shipping = totals.Shipping;
            dto.DiscountAmount = totals.Discount;
            dto.GrandTotal = totals.Total;
            dto.FreeShippingThreshold = quote.FreeShippingThreshold;
            dto.AmountUntilFreeShipping = quote.AmountUntilFreeShipping;
            dto.IsFreeShipping = quote.IsFree;
            return dto;
        }

        [HttpPost("discount")]
        public async Task<ActionResult<CartDto>> ApplyDiscount([FromBody] CartDiscountRequest request, CancellationToken ct)
        {
            var userId = CurrentUserId;
            var session = SessionId;
            if (userId == null && session == null)
                return BadRequest(new { message = $"Sign in or send a valid {SessionHeader} header." });

            var cart = await _carts.GetOrCreateAsync(userId, session, ct);
            var email = request.Email ?? cart.Email;
            var result = await _discounts.ValidateAsync(request.Code, email, cart.Total, ct);
            if (!result.Valid) return BadRequest(new { message = result.Message });

            cart = await _carts.SetDiscountCodeAsync(userId, session, result.Code!.Code, ct);
            return Ok(await PresentAsync(cart, email, ct));
        }

        [HttpDelete("discount")]
        public Task<ActionResult<CartDto>> RemoveDiscount(CancellationToken ct) =>
            RunAsync((u, s) => _carts.SetDiscountCodeAsync(u, s, null, ct));

        private int? CurrentUserId =>
            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

        private string? SessionId
        {
            get
            {
                var value = Request.Headers[SessionHeader].FirstOrDefault();
                return value != null && SessionPattern.IsMatch(value) ? value : null;
            }
        }

        private async Task<ActionResult<CartDto>> RunAsync(Func<int?, string?, Task<Models.Cart>> action)
        {
            var userId = CurrentUserId;
            var session = SessionId;
            if (userId == null && session == null)
                return BadRequest(new { message = $"Sign in or send a valid {SessionHeader} header." });

            try
            {
                return Ok(await PresentAsync(await action(userId, session)));
            }
            catch (CartException ex) when (ex.NotFound) { return NotFound(new { message = ex.Message }); }
            catch (CartException ex) { return BadRequest(new { message = ex.Message }); }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict(new { message = "The cart was modified by another request. Please retry." });
            }
        }

        [HttpGet]
        public Task<ActionResult<CartDto>> Get(CancellationToken ct) =>
            RunAsync((u, s) => _carts.GetOrCreateAsync(u, s, ct));

        [HttpPost("items")]
        public Task<ActionResult<CartDto>> AddItem([FromBody] AddCartItemRequest request, CancellationToken ct) =>
            RunAsync((u, s) => _carts.AddItemAsync(u, s, request.ProductId, request.Quantity, ct));

        [HttpPut("items/{productId:int}")]
        public Task<ActionResult<CartDto>> UpdateItem(int productId, [FromBody] UpdateCartItemRequest request, CancellationToken ct) =>
            RunAsync((u, s) => _carts.UpdateQtyAsync(u, s, productId, request.Quantity, ct));

        [HttpDelete("items/{productId:int}")]
        public Task<ActionResult<CartDto>> RemoveItem(int productId, CancellationToken ct) =>
            RunAsync((u, s) => _carts.RemoveItemAsync(u, s, productId, ct));

        [HttpDelete]
        public Task<ActionResult<CartDto>> Clear(CancellationToken ct) =>
            RunAsync((u, s) => _carts.ClearAsync(u, s, ct));

        [HttpPost("sync")]
        public Task<ActionResult<CartDto>> Sync([FromBody] CartSyncRequest request, CancellationToken ct)
        {
            // The header wins; the body SessionId is accepted for clients that cannot set headers.
            var session = SessionId ?? (request.SessionId != null && SessionPattern.IsMatch(request.SessionId) ? request.SessionId : null);
            var userId = CurrentUserId;
            if (userId == null && session == null)
                return Task.FromResult<ActionResult<CartDto>>(BadRequest(new { message = $"Sign in or send a valid {SessionHeader} header." }));

            return RunAsync((u, _) => _carts.MergeAsync(u, session, request.Items ?? new(), ct));
        }

        [HttpPost("email")]
        public Task<ActionResult<CartDto>> SetEmail([FromBody] CartEmailRequest request, CancellationToken ct) =>
            RunAsync((u, s) => _carts.SetEmailAsync(u, s, request.Email, ct));

        [HttpGet("recover/{token}")]
        [AllowAnonymous]
        public async Task<ActionResult<CartDto>> Recover(string token, CancellationToken ct)
        {
            var cart = await _carts.RecoverAsync(token, ct);
            return cart == null ? NotFound(new { message = "Recovery link is invalid or the cart was already checked out." }) : Ok(await PresentAsync(cart, null, ct));
        }

        [HttpGet("admin/abandoned")]
        [Authorize(Roles = "Admin")]
        public async Task<ActionResult<PagedResult<AbandonedCartDto>>> GetAbandoned(
            [FromQuery] int olderThanMinutes = 0, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
            Ok(await _carts.GetAbandonedAsync(new AbandonedCartFilter { OlderThanMinutes = olderThanMinutes, Page = page, PageSize = pageSize }, ct));

        [HttpGet("admin/abandoned/stats")]
        [Authorize(Roles = "Admin")]
        public async Task<ActionResult<AbandonedCartStatsDto>> GetAbandonedStats(CancellationToken ct) =>
            Ok(await _carts.GetAbandonedStatsAsync(ct));

        [HttpPost("admin/{id:int}/recovery-email")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> SendRecoveryEmail(int id, CancellationToken ct)
        {
            try
            {
                var sent = await _carts.SendRecoveryEmailAsync(id, ct);
                return sent ? Ok(new { sent = true }) : Conflict(new { sent = false, message = "Maximum recovery emails already sent." });
            }
            catch (CartException ex) when (ex.NotFound) { return NotFound(new { message = ex.Message }); }
            catch (CartException ex) { return BadRequest(new { message = ex.Message }); }
        }
    }
}
