using HolyWater.Server.Interfaces;
using HolyWater.Server.Models.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HolyWater.Server.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(Roles = "Admin")]
    public class ProductsAdminController : ControllerBase
    {
        readonly IProductsAdminService _products;
        readonly IProductImageService _images;

        public ProductsAdminController(IProductsAdminService products, IProductImageService images)
        {
            _products = products;
            _images = images;
        }

        [HttpGet("get-All-Products")]
        public async Task<ActionResult<List<ProductListItemDto>>> GetAll(CancellationToken ct)
            => Ok(await _products.GetAllAsync(ct));

        [HttpGet("getProductById")]
        public Task<ActionResult<ProductDetailDto>> GetByQuery([FromQuery] int id, CancellationToken ct) => Get(id, ct);

        [HttpGet("getProductById/{id:int}")]
        public async Task<ActionResult<ProductDetailDto>> Get(int id, CancellationToken ct)
        {
            var product = await _products.GetByIdAsync(id, ct);
            return product == null ? NotFound() : Ok(product);
        }

        [HttpPost("AddProduct-with-image")]
        [RequestSizeLimit(60_000_000)]
        public async Task<ActionResult<ProductDetailDto>> Add([FromForm] ProductCreateRequest request, CancellationToken ct)
        {
            try
            {
                var created = await _products.CreateAsync(request, ct);
                return Created($"api/productsAdmin/getProductById/{created.Id}", created);
            }
            catch (MediaValidationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPut("updateProduct-with-image")]
        [RequestSizeLimit(60_000_000)]
        public Task<ActionResult<ProductDetailDto>> UpdateByQuery([FromForm] ProductUpdateRequest request, [FromQuery] int id, CancellationToken ct)
            => Update(id, request, ct);

        [HttpPut("{id:int}/updateProduct-with-image")]
        [RequestSizeLimit(60_000_000)]
        public async Task<ActionResult<ProductDetailDto>> Update(int id, [FromForm] ProductUpdateRequest request, CancellationToken ct)
        {
            try
            {
                var updated = await _products.UpdateAsync(id, request, ct);
                return updated == null ? NotFound() : Ok(updated);
            }
            catch (MediaValidationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpDelete("deleteProductById/{id:int}")]
        public async Task<IActionResult> Delete(int id, CancellationToken ct)
            => await _products.DeleteAsync(id, ct) ? NoContent() : NotFound();

        [HttpGet("{id:int}/images")]
        public Task<IActionResult> ListImages(int id, CancellationToken ct) => Run(() => _images.ListAsync(id, ct));

        [HttpPost("{id:int}/images")]
        [RequestSizeLimit(60_000_000)]
        public Task<IActionResult> AddImages(int id, [FromForm] List<IFormFile> files, [FromForm] List<string>? alts, CancellationToken ct)
            => Run(() => _images.AddSecondaryAsync(id, files, alts, ct));

        [HttpPut("{id:int}/images/{imageId:int}/primary")]
        public Task<IActionResult> SetPrimary(int id, int imageId, CancellationToken ct)
            => Run(() => _images.SetPrimaryAsync(id, imageId, ct));

        [HttpPut("{id:int}/images/order")]
        public Task<IActionResult> Reorder(int id, [FromBody] ReorderImagesRequest request, CancellationToken ct)
            => Run(() => _images.ReorderAsync(id, request.ImageIds, ct));

        [HttpDelete("{id:int}/images/{imageId:int}")]
        public Task<IActionResult> DeleteImage(int id, int imageId, CancellationToken ct)
            => Run(() => _images.DeleteAsync(id, imageId, ct));

        async Task<IActionResult> Run<T>(Func<Task<T>> action)
        {
            try { return Ok(await action()); }
            catch (KeyNotFoundException ex) { return NotFound(new { error = ex.Message }); }
            catch (MediaValidationException ex) { return BadRequest(new { error = ex.Message }); }
        }
    }
}
