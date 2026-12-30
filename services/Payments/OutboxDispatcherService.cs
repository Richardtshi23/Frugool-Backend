using HolyWater.Server.Interfaces;
using HolyWater.Server.PaymentSettings;
using Microsoft.Extensions.Options;

namespace HolyWater.Server.services.Payments
{
    // Periodically flushes the DB outbox to RabbitMQ and replays webhooks spooled to disk while the DB was down.
    public class OutboxDispatcherService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly PaymentSpool _spool;
        private readonly PaymentsOptions _options;
        private readonly ILogger<OutboxDispatcherService> _log;

        public OutboxDispatcherService(IServiceScopeFactory scopes, PaymentSpool spool,
            IOptions<PaymentsOptions> options, ILogger<OutboxDispatcherService> log)
        {
            _scopes = scopes;
            _spool = spool;
            _options = options.Value;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    await ReplaySpoolAsync(scope.ServiceProvider.GetRequiredService<IPaymentService>(), stoppingToken);
                    await scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>().DispatchPendingAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Outbox dispatch cycle failed");
                }

                await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, _options.OutboxPollSeconds)), stoppingToken)
                    .ContinueWith(_ => { });
            }
        }

        public async Task ReplaySpoolAsync(IPaymentService payments, CancellationToken ct)
        {
            foreach (var (file, item) in _spool.ReadAll())
            {
                await payments.IngestWebhookAsync(item.EventId, item.Body, ct);
                _spool.Delete(file);
            }
        }
    }
}
