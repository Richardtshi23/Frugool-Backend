namespace HolyWater.Server.Models
{
    public class CartItem
    {
        public int Id { get; set; }
        public int CartId { get; set; }
        public int ProductId { get; set; }
        public int Quantity { get; set; }
        public decimal UnitPriceSnapshot { get; set; }
        public string NameSnapshot { get; set; } = string.Empty;
        public string? ImageSnapshot { get; set; }
        public string? Category { get; set; }
        public DateTime AddedAtUtc { get; set; }
        public DateTime UpdatedAtUtc { get; set; }

        public Cart? Cart { get; set; }
        public Product? Product { get; set; }
    }
}
