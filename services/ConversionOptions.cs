namespace HolyWater.Server.services
{
    public class ShippingOptions
    {
        public const string SectionName = "Shipping";
        public decimal FlatRate { get; set; } = 63.99m;
        // Subtotal (before discount) at or above which shipping is free.
        public decimal FreeThreshold { get; set; } = 1000m;
    }

    public class StockOptions
    {
        public const string SectionName = "Stock";
        public int LowStockThreshold { get; set; } = 5;
    }

    public class SiteOptions
    {
        public const string SectionName = "Site";
        public string ClientBaseUrl { get; set; } = "http://localhost:4200";
        public string StoreName { get; set; } = "Frugool";
    }

    public class SmtpOptions
    {
        public const string SectionName = "Smtp";
        // Empty Host => emails are written to the log instead of being sent.
        public string Host { get; set; } = string.Empty;
        public int Port { get; set; } = 587;
        public string User { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public string FromAddress { get; set; } = "no-reply@example.com";
        public string FromName { get; set; } = "Frugool";
        public bool UseSsl { get; set; } = true;
    }

    public class RecoveryOptions
    {
        public const string SectionName = "Recovery";
        public bool Enabled { get; set; } = true;
        // Minutes after the last cart activity at which email 1, 2, 3 are due.
        public int[]? StepsMinutes { get; set; }
        public int[] EffectiveSteps => StepsMinutes is { Length: > 0 } ? StepsMinutes : new[] { 60, 1440, 4320 };
        public int MinGapMinutes { get; set; } = 30;
        // 1-based step that carries a discount code (0 = never).
        public int DiscountOnStep { get; set; } = 3;
        public int DiscountPercent { get; set; } = 10;
        public int DiscountValidDays { get; set; } = 7;
    }

    public class PopupTier
    {
        public int Percent { get; set; }
        public int Weight { get; set; }
    }

    public class PopupOptions
    {
        public const string SectionName = "Popup";
        public PopupTier[]? Tiers { get; set; }
        public PopupTier[] EffectiveTiers => Tiers is { Length: > 0 } ? Tiers : new PopupTier[]
        {
            new() { Percent = 10, Weight = 70 },
            new() { Percent = 15, Weight = 25 },
            new() { Percent = 25, Weight = 5 }
        };
        public int ExpiryDays { get; set; } = 7;
    }
}
