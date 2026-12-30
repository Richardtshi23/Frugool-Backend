namespace HolyWater.Server.Models
{
    public class Payment
    {
        public Guid Id { get; set; }
        public string Reference { get; set; } = string.Empty;
        public int? OrderId { get; set; }
        public int? CartId { get; set; }
        public int? UserId { get; set; }
        public string? Email { get; set; }
        public decimal Amount { get; set; }
        public string Currency { get; set; } = "ZAR";
        public PaymentStatus Status { get; set; }
        public string Provider { get; set; } = "Stitch";
        public string? ProviderPaymentId { get; set; }
        public string? RedirectUrl { get; set; }
        public string? LastError { get; set; }
        public int Attempts { get; set; }
        public DateTime CreatedAtUtc { get; set; }
        public DateTime UpdatedAtUtc { get; set; }
        public DateTime? CompletedAtUtc { get; set; }
    }
}
