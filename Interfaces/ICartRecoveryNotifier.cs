using HolyWater.Server.Models;

namespace HolyWater.Server.Interfaces
{
    // Hook for sending recovery emails; the default implementation only logs.
    public interface ICartRecoveryNotifier
    {
        Task NotifyAsync(Cart cart, CancellationToken ct = default);
    }
}
