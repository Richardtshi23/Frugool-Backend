namespace HolyWater.Server.Models
{
    public static class CartEventTypes
    {
        public const string Created = "Created";
        public const string ItemAdded = "ItemAdded";
        public const string ItemRemoved = "ItemRemoved";
        public const string Abandoned = "Abandoned";
        public const string RecoveryEmailSent = "RecoveryEmailSent";
        public const string Recovered = "Recovered";
        public const string CheckedOut = "CheckedOut";
    }

    public class CartEvent
    {
        public int Id { get; set; }
        public int CartId { get; set; }
        public string Type { get; set; } = string.Empty;
        public string? Data { get; set; }
        public DateTime AtUtc { get; set; }
        public Cart? Cart { get; set; }
    }
}
