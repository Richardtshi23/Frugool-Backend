using HolyWater.Server.Interfaces;
using Microsoft.Extensions.Options;

namespace HolyWater.Server.services
{
    public class AbandonedCartService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly CartOptions _options;
        private readonly ILogger<AbandonedCartService> _logger;

        public AbandonedCartService(IServiceScopeFactory scopes, IOptions<CartOptions> options, ILogger<AbandonedCartService> logger)
        {
            _scopes = scopes;
            _options = options.Value;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var interval = TimeSpan.FromMinutes(Math.Max(_options.SweepIntervalMinutes, 1));
            using var timer = new PeriodicTimer(interval);

            do
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    var carts = scope.ServiceProvider.GetRequiredService<ICartService>();
                    await carts.SweepAsync(stoppingToken);
                    await carts.SendDueRecoveryEmailsAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Abandoned cart sweep failed");
                }
            }
            while (await WaitAsync(timer, stoppingToken));
        }

        private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
        {
            try { return await timer.WaitForNextTickAsync(ct); }
            catch (OperationCanceledException) { return false; }
        }
    }
}
