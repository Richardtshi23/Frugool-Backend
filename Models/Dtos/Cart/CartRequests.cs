using System.ComponentModel.DataAnnotations;

namespace HolyWater.Server.Models.Dtos
{
    public class AddCartItemRequest
    {
        public int ProductId { get; set; }
        [Range(1, 999)]
        public int Quantity { get; set; } = 1;
    }

    public class UpdateCartItemRequest
    {
        [Range(0, 999)]
        public int Quantity { get; set; }
    }

    public class CartLineDto
    {
        public int ProductId { get; set; }
        [Range(1, 999)]
        public int Quantity { get; set; }
    }

    public class CartSyncRequest
    {
        public string? SessionId { get; set; }
        public List<CartLineDto> Items { get; set; } = new();
    }

    public class CartDiscountRequest
    {
        [Required, StringLength(40)] public string Code { get; set; } = string.Empty;
        [EmailAddress, StringLength(256)] public string? Email { get; set; }
    }

    public class CartEmailRequest
    {
        [Required, EmailAddress, StringLength(256)]
        public string Email { get; set; } = string.Empty;
    }
}
