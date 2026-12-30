using HolyWater.Server.Interfaces;

namespace HolyWater.Server.services
{
    // Marks the shopper's cart as checked out once its payment succeeded.
    public class CartPaymentCompletedHandler : IPaymentCompletedHandler
    {
        private readonly ICartService _carts;
        private readonly ILogger<CartPaymentCompletedHandler> _logger;

        public CartPaymentCompletedHandler(ICartService carts, ILogger<CartPaymentCompletedHandler> logger)
        {
            _carts = carts;
            _logger = logger;
        }

        public async Task OnPaymentSucceededAsync(int? cartId, int orderId, CancellationToken ct = default)
        {
            if (cartId is null) return;
            try
            {
                await _carts.MarkCheckedOutAsync(cartId.Value, orderId, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The payment is already successful; a cart bookkeeping failure must not fail it.
                _logger.LogError(ex, "Could not mark cart {CartId} checked out for order {OrderId}", cartId, orderId);
            }
        }
    }
}
