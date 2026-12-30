using HolyWater.Server.Models;
using HolyWater.Server.Models.Dtos;
using HolyWater.Server.services;

namespace HolyWater.Server.Interfaces
{
    public interface IProductsService
    {
        ProductDto[] GetProductsByCategory(string category);
        ProductDetailDto? GetProduct(int id);
        ProductDto[] GetAllProducts();
        Models.Dtos.PagedResult<ProductDto> GetProductsPage(ProductQuery query);
        ProductDto[]? GetRelated(int id, int take);
    }
}
