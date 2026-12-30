using HolyWater.Server.Interfaces;
using HolyWater.Server.Models;

namespace HolyWater.Server.services
{
    public class LoggingCartRecoveryNotifier : ICartRecoveryNotifier
    {
        private readonly ILogger<LoggingCartRecoveryNotifier> _logger;

        public LoggingCartRecoveryNotifier(ILogger<LoggingCartRecoveryNotifier> logger) { _logger = logger; }

        public Task NotifyAsync(Cart cart, CancellationToken ct = default)
        {
            _logger.LogInformation("Cart recovery email (stub) for cart {CartId} to {Email}, token {Token}",
                cart.Id, cart.Email, cart.RecoveryToken);
            return Task.CompletedTask;
        }
    }
}
