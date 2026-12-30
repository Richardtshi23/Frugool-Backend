namespace HolyWater.Server.Models
{
    public class OutboxMessage
    {
        public Guid Id { get; set; }
        public string Type { get; set; } = string.Empty; // routing key
        public string Payload { get; set; } = string.Empty;
        public DateTime CreatedAtUtc { get; set; }
        public DateTime? ProcessedAtUtc { get; set; }
        public int Attempts { get; set; }
        public DateTime NextAttemptAtUtc { get; set; }
        public string? LastError { get; set; }
    }
}
