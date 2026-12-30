using System.ComponentModel.DataAnnotations.Schema;

namespace HolyWater.Server.Models
{
    public class Cart
    {
        public int Id { get; set; }
        public int? UserId { get; set; }
        public string? SessionId { get; set; }
        public string? Email { get; set; }
        public CartStatus Status { get; set; } = CartStatus.Active;

        public DateTime CreatedAtUtc { get; set; }
        public DateTime UpdatedAtUtc { get; set; }
        public DateTime LastActivityAtUtc { get; set; }
        public DateTime? AbandonedAtUtc { get; set; }
        public DateTime? RecoveredAtUtc { get; set; }
        public DateTime? CheckedOutAtUtc { get; set; }

        public string? RecoveryToken { get; set; }
        public string? DiscountCode { get; set; }
        public int RecoveryEmailsSent { get; set; }
        public DateTime? LastRecoveryEmailAtUtc { get; set; }

        public string Currency { get; set; } = "ZAR";
        public int? OrderId { get; set; }
        public byte[] RowVersion { get; set; } = Array.Empty<byte>();

        public List<CartItem> Items { get; set; } = new();

        [NotMapped]
        public decimal Total => Items.Sum(i => i.UnitPriceSnapshot * i.Quantity);

        public static Cart Create(int? userId, string? sessionId, DateTime nowUtc) => new()
        {
            UserId = userId,
            SessionId = sessionId,
            Status = CartStatus.Active,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
            LastActivityAtUtc = nowUtc,
            RecoveryToken = Guid.NewGuid().ToString("N")
        };

        public CartItem AddItem(Product product, int quantity, DateTime nowUtc)
        {
            if (quantity <= 0) throw new ArgumentOutOfRangeException(nameof(quantity));

            var item = Items.FirstOrDefault(i => i.ProductId == product.Id);
            if (item == null)
            {
                item = new CartItem
                {
                    ProductId = product.Id,
                    Quantity = quantity,
                    AddedAtUtc = nowUtc
                };
                Items.Add(item);
            }
            else
            {
                item.Quantity += quantity;
            }

            item.UnitPriceSnapshot = product.Price;
            item.NameSnapshot = product.Name;
            item.ImageSnapshot = product.Image;
            item.Category = product.Category;
            item.UpdatedAtUtc = nowUtc;
            Touch(nowUtc);
            return item;
        }

        // Quantity of zero or less removes the line.
        public bool UpdateQty(int productId, int quantity, DateTime nowUtc)
        {
            var item = Items.FirstOrDefault(i => i.ProductId == productId);
            if (item == null) return false;

            if (quantity <= 0)
            {
                Items.Remove(item);
            }
            else
            {
                item.Quantity = quantity;
                item.UpdatedAtUtc = nowUtc;
            }
            Touch(nowUtc);
            return true;
        }

        public bool Remove(int productId, DateTime nowUtc) => UpdateQty(productId, 0, nowUtc);

        // Any customer activity on an abandoned cart means the customer came back.
        public void Touch(DateTime nowUtc)
        {
            LastActivityAtUtc = nowUtc;
            UpdatedAtUtc = nowUtc;
            if (Status == CartStatus.Abandoned || Status == CartStatus.Expired)
            {
                MarkRecovered(nowUtc);
            }
        }

        public bool IsAbandonable(DateTime nowUtc, TimeSpan inactivity) =>
            (Status == CartStatus.Active || Status == CartStatus.Recovered)
            && Items.Count > 0
            && LastActivityAtUtc <= nowUtc - inactivity;

        public bool MarkAbandoned(DateTime nowUtc)
        {
            if (Status != CartStatus.Active && Status != CartStatus.Recovered) return false;
            Status = CartStatus.Abandoned;
            AbandonedAtUtc = nowUtc;
            UpdatedAtUtc = nowUtc;
            return true;
        }

        public bool MarkRecovered(DateTime nowUtc)
        {
            if (Status != CartStatus.Abandoned && Status != CartStatus.Expired) return false;
            Status = CartStatus.Recovered;
            RecoveredAtUtc = nowUtc;
            LastActivityAtUtc = nowUtc;
            UpdatedAtUtc = nowUtc;
            return true;
        }

        public void MarkCheckedOut(int orderId, DateTime nowUtc)
        {
            Status = CartStatus.CheckedOut;
            OrderId = orderId;
            CheckedOutAtUtc = nowUtc;
            UpdatedAtUtc = nowUtc;
        }
    }
}
