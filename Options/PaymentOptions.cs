namespace HolyWater.Server.PaymentSettings
{
    public class RabbitMqOptions
    {
        public const string Section = "RabbitMq";
        public bool Enabled { get; set; } = true;
        public string Host { get; set; } = "localhost";
        public int Port { get; set; } = 5672;
        public string User { get; set; } = "guest";
        public string Password { get; set; } = string.Empty;
        public string VHost { get; set; } = "/";
    }

    public class StitchOptions
    {
        public const string Section = "Stitch";
        public string BaseUrl { get; set; } = "https://api.stitch.money";
        public string ClientId { get; set; } = string.Empty;
        public string ClientSecret { get; set; } = string.Empty;
        public string WebhookSecret { get; set; } = string.Empty;
        public string RedirectUrl { get; set; } = string.Empty;
    }

    public class PaymentsOptions
    {
        public const string Section = "Payments";
        public bool Enabled { get; set; } = true;
        public int MaxAttempts { get; set; } = 5;
        public int OutboxPollSeconds { get; set; } = 3;
        public int OutboxBatchSize { get; set; } = 20;
        public string SpoolPath { get; set; } = "App_Data/payment-spool";
        public int WebhookToleranceSeconds { get; set; } = 300;
    }
}
