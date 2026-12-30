namespace HolyWater.Server.Models.Dtos
{
    public class AbandonedCartDto
    {
        public int CartId { get; set; }
        public int? UserId { get; set; }
        public string? Email { get; set; }
        public DateTime LastActivityAtUtc { get; set; }
        public DateTime? AbandonedAtUtc { get; set; }
        public decimal Total { get; set; }
        public int ItemCount { get; set; }
        public int RecoveryEmailsSent { get; set; }
        public CartStatus Status { get; set; }
    }

    public class AbandonedCartStatsDto
    {
        public int AbandonedCount { get; set; }
        public decimal AbandonedValue { get; set; }
        public int RecoveredCount { get; set; }
        public int CheckedOutCount { get; set; }
        public decimal RecoveryRate { get; set; }
    }

    public class AbandonedCartFilter
    {
        public int OlderThanMinutes { get; set; }
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 20;
    }

    public class PagedResult<T>
    {
        public List<T> Items { get; set; } = new();
        public int Page { get; set; }
        public int PageSize { get; set; }
        public int TotalCount { get; set; }
    }
}
