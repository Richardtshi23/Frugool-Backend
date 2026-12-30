namespace HolyWater.Server.Models
{
    public class InboxMessage
    {
        public string MessageId { get; set; } = string.Empty;
        public DateTime ReceivedAtUtc { get; set; }
    }
}
