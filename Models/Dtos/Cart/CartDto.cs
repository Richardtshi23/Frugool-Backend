namespace HolyWater.Server.Models.Dtos
{
    public class CartItemDto
    {
        public int ProductId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Image { get; set; }
        public decimal UnitPrice { get; set; }
        public int Quantity { get; set; }
        public int AvailableQty { get; set; }
        public bool LowStock { get; set; }
    }

    public class CartDto
    {
        public int Id { get; set; }
        public CartStatus Status { get; set; }
        public List<CartItemDto> Items { get; set; } = new();
        public decimal Total { get; set; }
        public DateTime LastActivityAtUtc { get; set; }
        public string? Email { get; set; }
        // Total (above) stays the items-only subtotal for backwards compatibility.
        public decimal Subtotal { get; set; }
        public decimal Shipping { get; set; }
        public string? DiscountCode { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal GrandTotal { get; set; }
        public decimal FreeShippingThreshold { get; set; }
        public decimal AmountUntilFreeShipping { get; set; }
        public bool IsFreeShipping { get; set; }

        public static CartDto From(Cart cart) => new()
        {
            Id = cart.Id,
            Status = cart.Status,
            Total = cart.Total,
            LastActivityAtUtc = cart.LastActivityAtUtc,
            Email = cart.Email,
            Items = cart.Items.OrderBy(i => i.AddedAtUtc).ThenBy(i => i.ProductId).Select(i => new CartItemDto
            {
                ProductId = i.ProductId,
                Name = i.NameSnapshot,
                Image = i.ImageSnapshot,
                UnitPrice = i.UnitPriceSnapshot,
                Quantity = i.Quantity
            }).ToList()
        };
    }
}
