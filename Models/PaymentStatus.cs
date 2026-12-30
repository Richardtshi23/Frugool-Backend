namespace HolyWater.Server.Models
{
    public enum PaymentStatus
    {
        Pending = 0,
        Queued = 1,
        Processing = 2,
        Succeeded = 3,
        Failed = 4,
        Cancelled = 5,
        Expired = 6,
        DeadLettered = 7
    }

    public static class PaymentStatusExtensions
    {
        public static bool IsTerminal(this PaymentStatus status) =>
            status is PaymentStatus.Succeeded or PaymentStatus.Failed or PaymentStatus.Cancelled
                or PaymentStatus.Expired or PaymentStatus.DeadLettered;
    }
}
