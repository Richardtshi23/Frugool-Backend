using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HolyWater.Server.Models
{
    public enum DiscountType { Percent = 0, Fixed = 1 }

    public class DiscountCode
    {
        public int Id { get; set; }
        [MaxLength(40)] public string Code { get; set; } = string.Empty;
        public DiscountType Type { get; set; }
        public decimal Value { get; set; }
        public DateTime? ExpiresAtUtc { get; set; }
        public int? UsageLimit { get; set; }
        public int TimesUsed { get; set; }
        public bool PerEmailSingleUse { get; set; }
        public bool FirstOrderOnly { get; set; }
        public bool IsActive { get; set; } = true;
        public decimal? MinSubtotal { get; set; }
        // Reward codes (popup / recovery) only work for the email they were issued to.
        [MaxLength(256)] public string? RestrictedToEmail { get; set; }
        [MaxLength(30)] public string? Source { get; set; }
        public DateTime CreatedAtUtc { get; set; }
    }

    public class DiscountRedemption
    {
        public int Id { get; set; }
        public int DiscountCodeId { get; set; }
        [MaxLength(256)] public string Email { get; set; } = string.Empty;
        public int OrderId { get; set; }
        public decimal Amount { get; set; }
        public DateTime RedeemedAtUtc { get; set; }
    }

    public class Subscriber
    {
        public int Id { get; set; }
        [MaxLength(256)] public string Email { get; set; } = string.Empty;
        [MaxLength(50)] public string Segment { get; set; } = "general";
        [MaxLength(30)] public string Source { get; set; } = "popup";
        // Null when the row only exists so that transactional/recovery mail can carry an unsubscribe link.
        public DateTime? ConsentAtUtc { get; set; }
        public DateTime CreatedAtUtc { get; set; }
        [MaxLength(64)] public string UnsubscribeToken { get; set; } = string.Empty;
        public DateTime? UnsubscribedAtUtc { get; set; }
    }

    public class ConversionConfiguration :
        IEntityTypeConfiguration<DiscountCode>, IEntityTypeConfiguration<DiscountRedemption>, IEntityTypeConfiguration<Subscriber>
    {
        public void Configure(EntityTypeBuilder<DiscountCode> b)
        {
            b.ToTable("DiscountCodes");
            b.Property(x => x.Value).HasPrecision(18, 2);
            b.Property(x => x.MinSubtotal).HasPrecision(18, 2);
            b.HasIndex(x => x.Code).IsUnique();
            b.HasIndex(x => new { x.Source, x.RestrictedToEmail });
        }

        public void Configure(EntityTypeBuilder<DiscountRedemption> b)
        {
            b.ToTable("DiscountRedemptions");
            b.Property(x => x.Amount).HasPrecision(18, 2);
            b.HasIndex(x => new { x.DiscountCodeId, x.Email });
            b.HasIndex(x => x.OrderId).IsUnique();
        }

        public void Configure(EntityTypeBuilder<Subscriber> b)
        {
            b.ToTable("Subscribers");
            b.HasIndex(x => x.Email).IsUnique();
            b.HasIndex(x => x.UnsubscribeToken).IsUnique();
        }
    }
}
