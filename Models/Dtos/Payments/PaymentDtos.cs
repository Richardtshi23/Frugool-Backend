using System.ComponentModel.DataAnnotations;

namespace HolyWater.Server.Models.Dtos.Payments
{
    public class CheckoutItemDto
    {
        public int ProductId { get; set; }
        public int Quantity { get; set; }
    }

    public class ShippingDto
    {
        [Required, MaxLength(200)] public string Name { get; set; } = string.Empty;
        [MaxLength(50)] public string? Phone { get; set; }
        [Required, MaxLength(500)] public string Address { get; set; } = string.Empty;
        [Required, MaxLength(200)] public string City { get; set; } = string.Empty;
        [Required, MaxLength(20)] public string Postal { get; set; } = string.Empty;
        [MaxLength(2)] public string Country { get; set; } = "ZA";
    }

    public class CreatePaymentRequest
    {
        [Required, EmailAddress, MaxLength(256)] public string Email { get; set; } = string.Empty;
        public int? CartId { get; set; }
        [MaxLength(40)] public string? DiscountCode { get; set; }
        [Required, MinLength(1), MaxLength(100)] public List<CheckoutItemDto> Items { get; set; } = new();
        [Required] public ShippingDto Shipping { get; set; } = new();
    }

    public class CreatePaymentResponse
    {
        public Guid PaymentId { get; set; }
        public string Reference { get; set; } = string.Empty;
        public PaymentStatus Status { get; set; }
        public string? RedirectUrl { get; set; }
        public bool Queued { get; set; }
        public string OrderNumber { get; set; } = string.Empty;
        public decimal Subtotal { get; set; }
        public decimal Shipping { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal Total { get; set; }
        public string? Message { get; set; }
    }

    public class PaymentStatusDto
    {
        public Guid PaymentId { get; set; }
        public string Reference { get; set; } = string.Empty;
        public PaymentStatus Status { get; set; }
        public int? OrderId { get; set; }
        public string? RedirectUrl { get; set; }
    }

    public class PaymentRequestedMessage
    {
        public Guid PaymentId { get; set; }
        public string Reference { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public string Currency { get; set; } = "ZAR";
        public string Email { get; set; } = string.Empty;
        public int? OrderId { get; set; }
        public int? CartId { get; set; }
    }

    public class PaymentResultMessage
    {
        public string ProviderEventId { get; set; } = string.Empty;
        public string Reference { get; set; } = string.Empty;
        public string ProviderStatus { get; set; } = string.Empty;
    }

    public class PaymentGatewayResult
    {
        public string? ProviderPaymentId { get; set; }
        public string RedirectUrl { get; set; } = string.Empty;
    }

    public class LegacyPaymentRequest
    {
        public string Email { get; set; } = string.Empty;
        public int? UserId { get; set; }
        public LegacyMetadata? Metadata { get; set; }
    }

    public class LegacyMetadata
    {
        public List<LegacyItem> Items { get; set; } = new();
        public string? City { get; set; }
        public string? Postal { get; set; }
        public string? Address { get; set; }
        public string? Phone { get; set; }
        public string? Name { get; set; }
    }

    public class LegacyItem
    {
        public int? Id { get; set; }
        public int Qty { get; set; }
    }
}
