using HolyWater.Server.Interfaces;
using HolyWater.Server.Models;
using HolyWater.Server.Models.Dtos;
using Microsoft.EntityFrameworkCore;

namespace HolyWater.Server.services
{
    public class ProductsService : IProductsService
    {
        private readonly AppDbContext _context;
        private readonly StockOptions _stock;
        public ProductsService(AppDbContext context, Microsoft.Extensions.Options.IOptions<StockOptions>? stock = null)
        {
            _context = context;
            _stock = stock?.Value ?? new StockOptions();
        }
        public string SacredText()
        {
            string text = "Immerse yourself in the divine presence with our consecrated Holy Oil and Holy Water, blessed with prayer and reverence. Each bottle is more than a product — it is a sacred tool of spiritual connection, healing, and protection.\r\n\r\nAnointed in faith and prepared with deep spiritual care, our Holy Oil symbolizes God’s healing touch — a reminder that you are covered, guided, and restored by His grace. Use it in times of prayer, over your home, or for moments when you need spiritual strength.\r\n\r\nOur Holy Water, drawn and blessed through scripture and devotion, carries a purity that refreshes the spirit and cleanses the soul. Sprinkle it to protect your space, bless your family, or renew your own spiritual walk.\r\n\r\nThese sacred elements are not just rituals — they are invitations to deeper faith, divine peace, and healing that flows from above.";
            return text;
        }
        private IQueryable<ProductDto> Project(IQueryable<Product> source)
        {
            var low = _stock.LowStockThreshold;
            return source.Select(p => new ProductDto
            {
                Id = p.Id,
                Name = p.Name,
                Price = p.Price,
                Image = p.Image,
                Qty = p.Qty,
                Onsale = p.Onsale,
                Category = p.Category,
                OldPrice = p.OldPrice,
                Description = p.Description,
                Title = p.Title,
                InStock = p.InStock && p.Qty > 0,
                LowStock = p.InStock && p.Qty > 0 && p.Qty <= low,
                AverageRating = p.Reviews.Any(r => r.IsApproved) ? p.Reviews.Where(r => r.IsApproved).Average(r => r.rating) : 0,
                ReviewCount = p.Reviews.Count(r => r.IsApproved)
            });
        }

        public ProductDto[] GetAllProducts() => Project(_context.Products.AsNoTracking()).ToArray();

        public ProductDetailDto? GetProduct(int id)
        {
            var product = _context.Products.AsNoTracking().Include(x => x.Images).FirstOrDefault(x => x.Id == id);
            if (product == null) return null;

            var detail = ProductMapper.ToDetail(product);
            detail.InStock = product.InStock && product.Qty > 0;
            detail.LowStock = detail.InStock && product.Qty <= _stock.LowStockThreshold;
            var ratings = _context.Reviews.Where(r => r.ProductId == id && r.IsApproved).Select(r => r.rating).ToList();
            detail.ReviewCount = ratings.Count;
            detail.AverageRating = ratings.Count == 0 ? 0 : Math.Round(ratings.Average(), 2);
            return detail;
        }

        public ProductDto[] GetProductsByCategory(string category) =>
            Project(_context.Products.AsNoTracking().Where(x => x.Category == category)).ToArray();

        public PagedResult<ProductDto> GetProductsPage(ProductQuery query)
        {
            var page = Math.Max(query.Page, 1);
            var pageSize = Math.Clamp(query.PageSize, 1, 100);

            var q = _context.Products.AsNoTracking().AsQueryable();
            if (!string.IsNullOrWhiteSpace(query.Category)) q = q.Where(p => p.Category == query.Category);
            if (query.InStock == true) q = q.Where(p => p.InStock && p.Qty > 0);
            if (query.MinPrice != null) q = q.Where(p => p.Price >= query.MinPrice);
            if (query.MaxPrice != null) q = q.Where(p => p.Price <= query.MaxPrice);
            if (!string.IsNullOrWhiteSpace(query.Q))
            {
                var term = query.Q.Trim().ToLower();
                q = q.Where(p => p.Name.ToLower().Contains(term) || p.Description.ToLower().Contains(term));
            }

            var total = q.Count();
            var projected = Project(q);
            projected = (query.Sort ?? "newest").ToLowerInvariant() switch
            {
                "price_asc" => projected.OrderBy(p => p.Price).ThenBy(p => p.Id),
                "price_desc" => projected.OrderByDescending(p => p.Price).ThenBy(p => p.Id),
                "rating" => projected.OrderByDescending(p => p.AverageRating).ThenByDescending(p => p.ReviewCount).ThenBy(p => p.Id),
                _ => projected.OrderByDescending(p => p.Id)
            };

            return new PagedResult<ProductDto>
            {
                Page = page,
                PageSize = pageSize,
                TotalCount = total,
                Items = projected.Skip((page - 1) * pageSize).Take(pageSize).ToList()
            };
        }

        public ProductDto[]? GetRelated(int id, int take)
        {
            var product = _context.Products.AsNoTracking().Where(p => p.Id == id).Select(p => new { p.Category }).FirstOrDefault();
            if (product == null) return null;

            return Project(_context.Products.AsNoTracking().Where(p => p.Id != id && p.Category == product.Category))
                .OrderByDescending(p => p.InStock).ThenByDescending(p => p.AverageRating).ThenByDescending(p => p.Id)
                .Take(Math.Clamp(take, 1, 24)).ToArray();
        }
    }

    public class ProductQuery
    {
        public string? Category { get; set; }
        public string? Sort { get; set; }
        public bool? InStock { get; set; }
        public decimal? MinPrice { get; set; }
        public decimal? MaxPrice { get; set; }
        public string? Q { get; set; }
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 24;
    }
    public class ProductDto
{
    public int Id { get; set; }
    public string Name { get; set; }
    public decimal Price { get; set; }
    public string Image { get; set; }
    public int Qty { get; set; }
    public bool Onsale { get; set; }
    public string Category { get; set; }
    public decimal? OldPrice { get; set; }
    public string Description { get; set; }
    public string Title { get; set; }
    public bool InStock { get; set; }
    public bool LowStock { get; set; }
    public double AverageRating { get; set; }
    public int ReviewCount { get; set; }
}

}
