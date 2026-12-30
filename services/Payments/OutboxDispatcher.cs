using HolyWater.Server.Interfaces;
using HolyWater.Server.Models;
using HolyWater.Server.PaymentSettings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HolyWater.Server.services.Payments
{
    public class OutboxDispatcher : IOutboxDispatcher
    {
        private readonly AppDbContext _db;
        private readonly IPaymentPublisher _publisher;
        private readonly PaymentsOptions _options;
        private readonly TimeProvider _time;
        private readonly ILogger<OutboxDispatcher> _log;

        public OutboxDispatcher(AppDbContext db, IPaymentPublisher publisher, IOptions<PaymentsOptions> options,
            TimeProvider time, ILogger<OutboxDispatcher> log)
        {
            _db = db;
            _publisher = publisher;
            _options = options.Value;
            _time = time;
            _log = log;
        }

        public static TimeSpan Backoff(int attempts) =>
            TimeSpan.FromSeconds(Math.Min(5 * Math.Pow(2, Math.Max(0, attempts - 1)), 15 * 60));

        public async Task<int> DispatchPendingAsync(CancellationToken ct = default)
        {
            var now = _time.GetUtcNow().UtcDateTime;
            var batch = await _db.OutboxMessages
                .Where(m => m.ProcessedAtUtc == null && m.NextAttemptAtUtc <= now)
                .OrderBy(m => m.CreatedAtUtc)
                .Take(_options.OutboxBatchSize)
                .ToListAsync(ct);

            var published = 0;
            foreach (var msg in batch)
            {
                try
                {
                    await _publisher.PublishAsync(new RawJson(msg.Payload), msg.Type, ct);
                    msg.ProcessedAtUtc = _time.GetUtcNow().UtcDateTime;
                    msg.LastError = null;
                    published++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    msg.Attempts++;
                    msg.LastError = ex.Message.Length > 1900 ? ex.Message[..1900] : ex.Message;
                    msg.NextAttemptAtUtc = _time.GetUtcNow().UtcDateTime + Backoff(msg.Attempts);
                    _log.LogWarning("Outbox message {Id} not published (attempt {Attempts}): {Error}", msg.Id, msg.Attempts, ex.Message);
                    break; // broker is likely down; do not hammer it with the rest of the batch
                }
            }

            await _db.SaveChangesAsync(ct);
            return published;
        }
    }

    // Wraps an already serialized JSON payload so publishers send it verbatim.
    public sealed record RawJson(string Json);
}
