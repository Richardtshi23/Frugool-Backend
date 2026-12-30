using HolyWater.Server.Models.Dtos.Payments;

namespace HolyWater.Server.Interfaces
{
    public interface IPaymentPublisher
    {
        // Throws when the broker is unreachable or does not confirm the message.
        Task PublishAsync<T>(T message, string routingKey, CancellationToken ct = default);
    }

    public interface IPaymentGateway
    {
        Task<PaymentGatewayResult> CreatePaymentLinkAsync(PaymentRequestedMessage message, CancellationToken ct = default);
    }

    public interface IOutboxDispatcher
    {
        // Returns number of messages published.
        Task<int> DispatchPendingAsync(CancellationToken ct = default);
    }

    public interface IPaymentService
    {
        Task<CreatePaymentResponse> CreateAsync(CreatePaymentRequest request, int? userId, CancellationToken ct = default);
        Task<PaymentStatusDto?> GetStatusAsync(Guid paymentId, CancellationToken ct = default);
        // Stores the (already verified) webhook durably; returns false when it was a duplicate.
        Task<bool> IngestWebhookAsync(string eventId, string rawBody, CancellationToken ct = default);
        Task ProcessRequestedAsync(PaymentRequestedMessage message, CancellationToken ct = default);
        Task ProcessResultAsync(PaymentResultMessage message, CancellationToken ct = default);
        Task<List<PaymentStatusDto>> GetDeadLettersAsync(CancellationToken ct = default);
        Task<bool> RetryAsync(Guid paymentId, CancellationToken ct = default);
    }

    // Hook called once a payment succeeded (e.g. mark the cart checked out). Default is a no-op.
    public interface IPaymentCompletedHandler
    {
        Task OnPaymentSucceededAsync(int? cartId, int orderId, CancellationToken ct = default);
    }
}
