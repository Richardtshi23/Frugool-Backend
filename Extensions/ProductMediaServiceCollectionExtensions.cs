using HolyWater.Server.Interfaces;
using HolyWater.Server.services;

namespace HolyWater.Server.Extensions
{
    public static class ProductMediaServiceCollectionExtensions
    {
        public static IServiceCollection AddProductMediaFeature(this IServiceCollection services, IConfiguration configuration)
        {
            services.AddScoped<IImageStorage, CloudinaryImageStorage>();
            services.AddScoped<IProductImageService, ProductImageService>();
            return services;
        }
    }
}
