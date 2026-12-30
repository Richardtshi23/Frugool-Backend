using HolyWater.Server.Interfaces;
using HolyWater.Server.Models;
using Microsoft.EntityFrameworkCore;

namespace HolyWater.Server.services
{
    // Runs after a payment succeeded. Every step is isolated: nothing here may fail or delay the payment flow.
    public class PaymentCompletedPipeline : IPaymentCompletedHandler
    {
        private readonly CartPaymentCompletedHandler _cart;
        private readonly IDiscountService _discounts;
        private readonly AppDbContext _db;
        private readonly IEmailQueue _queue;
        private readonly EmailTemplates _templates;
        private readonly TimeProvider _time;
        private readonly ILogger<PaymentCompletedPipeline> _log;

        public PaymentCompletedPipeline(CartPaymentCompletedHandler cart, IDiscountService discounts, AppDbContext db,
            IEmailQueue queue, EmailTemplates templates, TimeProvider time, ILogger<PaymentCompletedPipeline> log)
        {
            _cart = cart;
            _discounts = discounts;
            _db = db;
            _queue = queue;
            _templates = templates;
            _time = time;
            _log = log;
        }

        public async Task OnPaymentSucceededAsync(int? cartId, int orderId, CancellationToken ct = default)
        {
            await Safe(() => _cart.OnPaymentSucceededAsync(cartId, orderId, ct), "mark cart checked out", orderId);
            await Safe(() => _discounts.RedeemAsync(orderId, ct), "redeem discount", orderId);
            await Safe(() => SendConfirmationAsync(orderId, ct), "queue confirmation email", orderId);
        }

        private async Task SendConfirmationAsync(int orderId, CancellationToken ct)
        {
            var order = await _db.Orders.Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == orderId, ct);
            if (order == null || order.ConfirmationSentAtUtc != null || EmailAddresses.Normalize(order.Email) == null) return;

            order.ConfirmationSentAtUtc = _time.GetUtcNow().UtcDateTime;
            await _db.SaveChangesAsync(ct);
            _queue.Enqueue(_templates.OrderConfirmation(order));
        }

        private async Task Safe(Func<Task> step, string what, int orderId)
        {
            try { await step(); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex, "Post-payment step '{Step}' failed for order {OrderId}", what, orderId);
            }
        }
    }
}
