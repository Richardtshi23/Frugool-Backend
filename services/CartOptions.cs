namespace HolyWater.Server.services
{
    public class CartOptions
    {
        public const string SectionName = "Cart";
        public int AbandonAfterMinutes { get; set; } = 60;
        public int ExpireAfterDays { get; set; } = 30;
        public int MaxRecoveryEmails { get; set; } = 3;
        public int SweepIntervalMinutes { get; set; } = 5;
    }
}
