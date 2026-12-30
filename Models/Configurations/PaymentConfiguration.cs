using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HolyWater.Server.Models.Configurations
{
    public class PaymentConfiguration : IEntityTypeConfiguration<Payment>
    {
        public void Configure(EntityTypeBuilder<Payment> b)
        {
            b.ToTable("Payments");
            b.HasKey(p => p.Id);
            b.Property(p => p.Reference).HasMaxLength(64).IsRequired();
            b.HasIndex(p => p.Reference).IsUnique();
            b.Property(p => p.Amount).HasPrecision(18, 2);
            b.Property(p => p.Currency).HasMaxLength(3).IsRequired();
            b.Property(p => p.Provider).HasMaxLength(32).IsRequired();
            b.Property(p => p.Email).HasMaxLength(256);
            b.Property(p => p.ProviderPaymentId).HasMaxLength(128);
            b.Property(p => p.RedirectUrl).HasMaxLength(2048);
            b.Property(p => p.LastError).HasMaxLength(2000);
            b.HasIndex(p => p.Status);
            b.HasIndex(p => p.OrderId);
        }
    }

    public class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
    {
        public void Configure(EntityTypeBuilder<OutboxMessage> b)
        {
            b.ToTable("OutboxMessages");
            b.HasKey(m => m.Id);
            b.Property(m => m.Type).HasMaxLength(100).IsRequired();
            b.Property(m => m.Payload).IsRequired();
            b.Property(m => m.LastError).HasMaxLength(2000);
            b.HasIndex(m => new { m.ProcessedAtUtc, m.NextAttemptAtUtc });
        }
    }

    public class InboxMessageConfiguration : IEntityTypeConfiguration<InboxMessage>
    {
        public void Configure(EntityTypeBuilder<InboxMessage> b)
        {
            b.ToTable("InboxMessages");
            b.HasKey(m => m.MessageId);
            b.Property(m => m.MessageId).HasMaxLength(200);
        }
    }
}
