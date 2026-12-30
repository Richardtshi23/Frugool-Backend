using HolyWater.Server.Models.Dtos;

namespace HolyWater.Server.Interfaces
{
    public interface IProductsAdminService
    {
        Task<List<ProductListItemDto>> GetAllAsync(CancellationToken ct = default);
        Task<ProductDetailDto?> GetByIdAsync(int id, CancellationToken ct = default);
        Task<ProductDetailDto> CreateAsync(ProductCreateRequest request, CancellationToken ct = default);
        Task<ProductDetailDto?> UpdateAsync(int id, ProductUpdateRequest request, CancellationToken ct = default);
        Task<bool> DeleteAsync(int id, CancellationToken ct = default);
    }
}
