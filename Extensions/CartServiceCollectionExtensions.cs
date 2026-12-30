using HolyWater.Server.Interfaces;
using HolyWater.Server.services;

namespace HolyWater.Server.Extensions
{
    public static class CartServiceCollectionExtensions
    {
        public static IServiceCollection AddCartFeature(this IServiceCollection services, IConfiguration configuration)
        {
            services.Configure<CartOptions>(configuration.GetSection(CartOptions.SectionName));
            services.AddSingleton(TimeProvider.System);
            services.AddScoped<ICartRecoveryNotifier, CartRecoveryNotifier>();
            services.AddScoped<ICartService, CartService>();
            services.AddScoped<IPaymentCompletedHandler, CartPaymentCompletedHandler>();
            services.AddHostedService<AbandonedCartService>();
            return services;
        }
    }
}
