using Microsoft.EntityFrameworkCore;

namespace HolyWater.Server.Models
{
    public class AppDbContext : DbContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        public DbSet<Product> Products { get; set; }
        public DbSet<Review> Reviews { get; set; }
        public DbSet<UserAccount> UserAccounts { get; set; }
        public DbSet<Orders> Orders { get; set; }
        public DbSet<RefreshToken> RefreshTokens { get; set; }
        public DbSet<Address> Addresses { get; set; }
        public DbSet<Cart> Carts { get; set; }
        public DbSet<CartItem> CartItems { get; set; }
        public DbSet<CartEvent> CartEvents { get; set; }
        public DbSet<OrderItem> OrderItems { get; set; }
        public DbSet<ProductImage> ProductImages { get; set; }
        public DbSet<Payment> Payments { get; set; }
        public DbSet<OutboxMessage> OutboxMessages { get; set; }
        public DbSet<InboxMessage> InboxMessages { get; set; }
        public DbSet<DiscountCode> DiscountCodes { get; set; }
        public DbSet<DiscountRedemption> DiscountRedemptions { get; set; }
        public DbSet<Subscriber> Subscribers { get; set; }
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ApplyConfiguration(new HolyWater.Server.Models.Configurations.CartConfiguration());
            modelBuilder.ApplyConfiguration(new HolyWater.Server.Models.Configurations.CartItemConfiguration());
            modelBuilder.ApplyConfiguration(new HolyWater.Server.Models.Configurations.CartEventConfiguration());
            modelBuilder.ApplyConfiguration(new HolyWater.Server.Models.Configurations.ProductImageConfiguration());
            modelBuilder.ApplyConfiguration(new HolyWater.Server.Models.Configurations.PaymentConfiguration());
            modelBuilder.ApplyConfiguration(new HolyWater.Server.Models.Configurations.OutboxMessageConfiguration());
            modelBuilder.ApplyConfiguration(new HolyWater.Server.Models.Configurations.InboxMessageConfiguration());
            var conversion = new ConversionConfiguration();
            modelBuilder.ApplyConfiguration<DiscountCode>(conversion);
            modelBuilder.ApplyConfiguration<DiscountRedemption>(conversion);
            modelBuilder.ApplyConfiguration<Subscriber>(conversion);
            modelBuilder.Entity<Orders>(o =>
            {
                o.Property(x => x.Subtotal).HasPrecision(18, 2);
                o.Property(x => x.ShippingAmount).HasPrecision(18, 2);
                o.Property(x => x.DiscountAmount).HasPrecision(18, 2);
                o.Property(x => x.Email).HasMaxLength(256);
                o.Property(x => x.DiscountCode).HasMaxLength(40);
                o.HasIndex(x => x.Reference);
            });
            modelBuilder.Entity<Review>().Property(r => r.Email).HasMaxLength(256);
            modelBuilder.Entity<Cart>().Property(c => c.DiscountCode).HasMaxLength(40);
            // Map Product to existing table
            modelBuilder.Entity<Product>().ToTable("tblProducts");

            // Optional: configure decimal precision for Price fields
            modelBuilder.Entity<Product>()
                .Property(p => p.Price)
                .HasPrecision(18, 2);

            modelBuilder.Entity<Orders>()
             .HasMany(o => o.Items)
             .WithOne(i => i.Order)
             .HasForeignKey(i => i.OrderId)
             .OnDelete(DeleteBehavior.Cascade);


            modelBuilder.Entity<Product>()
            .HasMany(p => p.Reviews)
            .WithOne(r => r.Product)
            .HasForeignKey(r => r.ProductId);

            modelBuilder.Entity<Product>()
                .Property(p => p.OldPrice)
                .HasPrecision(18, 2);

            modelBuilder.Entity<UserAccount>()
           .HasOne(u => u.Address)
           .WithOne(a => a.UserAccount)
           .HasForeignKey<Address>(a => a.UserId)
           .IsRequired(false); // <- Make Addre
        }

    }
}
