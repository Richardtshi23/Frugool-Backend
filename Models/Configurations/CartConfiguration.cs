using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HolyWater.Server.Models.Configurations
{
    public class CartConfiguration : IEntityTypeConfiguration<Cart>
    {
        public void Configure(EntityTypeBuilder<Cart> b)
        {
            b.ToTable("Carts");
            b.Property(c => c.SessionId).HasMaxLength(64);
            b.Property(c => c.Email).HasMaxLength(256);
            b.Property(c => c.RecoveryToken).HasMaxLength(64);
            b.Property(c => c.Currency).HasMaxLength(3).IsRequired();
            b.Property(c => c.Status).HasConversion<int>();
            b.Property(c => c.RowVersion).IsRowVersion();
            b.Ignore(c => c.Total);

            b.HasMany(c => c.Items).WithOne(i => i.Cart!).HasForeignKey(i => i.CartId).OnDelete(DeleteBehavior.Cascade);

            b.HasIndex(c => new { c.Status, c.LastActivityAtUtc });
            b.HasIndex(c => c.RecoveryToken).IsUnique().HasFilter("[RecoveryToken] IS NOT NULL");
            b.HasIndex(c => c.UserId);
            b.HasIndex(c => c.SessionId);
        }
    }

    public class CartItemConfiguration : IEntityTypeConfiguration<CartItem>
    {
        public void Configure(EntityTypeBuilder<CartItem> b)
        {
            b.ToTable("CartItems");
            b.Property(i => i.UnitPriceSnapshot).HasPrecision(18, 2);
            b.Property(i => i.NameSnapshot).HasMaxLength(256).IsRequired();
            b.Property(i => i.ImageSnapshot).HasMaxLength(1024);
            b.Property(i => i.Category).HasMaxLength(128);
            b.HasOne(i => i.Product).WithMany().HasForeignKey(i => i.ProductId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(i => new { i.CartId, i.ProductId }).IsUnique();
        }
    }

    public class CartEventConfiguration : IEntityTypeConfiguration<CartEvent>
    {
        public void Configure(EntityTypeBuilder<CartEvent> b)
        {
            b.ToTable("CartEvents");
            b.Property(e => e.Type).HasMaxLength(50).IsRequired();
            b.Property(e => e.Data).HasMaxLength(1000);
            b.HasOne(e => e.Cart).WithMany().HasForeignKey(e => e.CartId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(e => new { e.CartId, e.AtUtc });
        }
    }
}
