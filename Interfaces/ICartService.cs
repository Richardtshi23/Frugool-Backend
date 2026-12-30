using HolyWater.Server.Models;
using HolyWater.Server.Models.Dtos;

namespace HolyWater.Server.Interfaces
{
    public class CartException : Exception
    {
        public bool NotFound { get; }
        public CartException(string message, bool notFound = false) : base(message) { NotFound = notFound; }
    }

    public interface ICartService
    {
        Task<Cart> GetOrCreateAsync(int? userId, string? sessionId, CancellationToken ct = default);
        Task<Cart?> GetCartAsync(int cartId, CancellationToken ct = default);
        Task<Cart> AddItemAsync(int? userId, string? sessionId, int productId, int quantity, CancellationToken ct = default);
        Task<Cart> UpdateQtyAsync(int? userId, string? sessionId, int productId, int quantity, CancellationToken ct = default);
        Task<Cart> RemoveItemAsync(int? userId, string? sessionId, int productId, CancellationToken ct = default);
        Task<Cart> ClearAsync(int? userId, string? sessionId, CancellationToken ct = default);
        Task<Cart> MergeAsync(int? userId, string? sessionId, IEnumerable<CartLineDto> lines, CancellationToken ct = default);
        Task<Cart> SetEmailAsync(int? userId, string? sessionId, string email, CancellationToken ct = default);
        Task<Cart?> RecoverAsync(string token, CancellationToken ct = default);
        Task MarkCheckedOutAsync(int cartId, int orderId, CancellationToken ct = default);
        Task<PagedResult<AbandonedCartDto>> GetAbandonedAsync(AbandonedCartFilter filter, CancellationToken ct = default);
        Task<AbandonedCartStatsDto> GetAbandonedStatsAsync(CancellationToken ct = default);
        Task<bool> SendRecoveryEmailAsync(int cartId, CancellationToken ct = default);
        Task<(int Abandoned, int Expired)> SweepAsync(CancellationToken ct = default);
        Task<int> SendDueRecoveryEmailsAsync(CancellationToken ct = default);
        Task<Cart> SetDiscountCodeAsync(int? userId, string? sessionId, string? code, CancellationToken ct = default);
    }
}
