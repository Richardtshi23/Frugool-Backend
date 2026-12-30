using System.Threading.RateLimiting;
using HolyWater.Server.Interfaces;
using HolyWater.Server.services;
using Microsoft.Extensions.Options;

namespace HolyWater.Server.Extensions
{
    public static class ConversionServiceCollectionExtensions
    {
        public static IServiceCollection AddConversionFeatures(this IServiceCollection services, IConfiguration config)
        {
            services.Configure<ShippingOptions>(config.GetSection(ShippingOptions.SectionName));
            services.Configure<StockOptions>(config.GetSection(StockOptions.SectionName));
            services.Configure<SiteOptions>(config.GetSection(SiteOptions.SectionName));
            services.Configure<SmtpOptions>(config.GetSection(SmtpOptions.SectionName));
            services.Configure<RecoveryOptions>(config.GetSection(RecoveryOptions.SectionName));
            services.Configure<PopupOptions>(config.GetSection(PopupOptions.SectionName));
            services.AddSingleton(TimeProvider.System);

            services.AddSingleton<EmailTemplates>();
            services.AddSingleton<EmailDispatcherService>();
            services.AddSingleton<IEmailQueue>(sp => sp.GetRequiredService<EmailDispatcherService>());
            services.AddHostedService(sp => sp.GetRequiredService<EmailDispatcherService>());
            services.AddScoped<IEmailSender>(sp =>
                string.IsNullOrWhiteSpace(sp.GetRequiredService<IOptions<SmtpOptions>>().Value.Host)
                    ? ActivatorUtilities.CreateInstance<LoggingEmailSender>(sp)
                    : ActivatorUtilities.CreateInstance<SmtpEmailSender>(sp));

            services.AddSingleton<IRandomSource, CryptoRandomSource>();
            services.AddScoped<IDiscountService, DiscountService>();
            services.AddScoped<INewsletterService, NewsletterService>();
            services.AddScoped<CartPaymentCompletedHandler>();
            // Replaces the cart-only handler: also redeems discounts and queues the confirmation email.
            services.AddScoped<IPaymentCompletedHandler, PaymentCompletedPipeline>();

            services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                void Add(string name, int permits, TimeSpan window) =>
                    options.AddPolicy(name, ctx => RateLimitPartition.GetFixedWindowLimiter(
                        name + ":" + (ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                        _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = window, QueueLimit = 0 }));
                Add("newsletter", 5, TimeSpan.FromMinutes(1));
                Add("discount", 20, TimeSpan.FromMinutes(1));
                Add("track", 10, TimeSpan.FromMinutes(1));
                Add("review", 5, TimeSpan.FromMinutes(1));
            });
            return services;
        }
    }
}
