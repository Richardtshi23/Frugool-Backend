using System.Threading.RateLimiting;
using HolyWater.Server.Models;
using HolyWater.Server.services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.ComponentModel.DataAnnotations;

namespace HolyWater.Server.Controllers
{
    [ApiController]
    [Route("api/shipping")]
    public class ShippingController : ControllerBase
    {
        private readonly ShippingOptions _options;
        public ShippingController(IOptions<ShippingOptions> options) { _options = options.Value; }

        [HttpGet("quote")]
        public IActionResult Quote([FromQuery] decimal subtotal)
        {
            if (subtotal < 0 || subtotal > 100_000_000) return BadRequest(new { message = "Invalid subtotal." });
            return Ok(ShippingCalculator.Quote(subtotal, _options));
        }
    }

    public class DiscountValidateRequest
    {
        [Required, StringLength(40)] public string Code { get; set; } = string.Empty;
        [EmailAddress, StringLength(256)] public string? Email { get; set; }
        [Range(0, 100_000_000)] public decimal Subtotal { get; set; }
    }

    [ApiController]
    [Route("api/discounts")]
    public class DiscountsController : ControllerBase
    {
        private readonly IDiscountService _discounts;
        public DiscountsController(IDiscountService discounts) { _discounts = discounts; }

        [HttpPost("validate")]
        [EnableRateLimiting("discount")]
        public async Task<IActionResult> Validate([FromBody] DiscountValidateRequest request, CancellationToken ct)
        {
            var result = await _discounts.ValidateAsync(request.Code, request.Email, request.Subtotal, ct);
            return Ok(new
            {
                valid = result.Valid,
                message = result.Message,
                code = result.Code?.Code,
                type = result.Code?.Type.ToString(),
                value = result.Code?.Value,
                discountAmount = result.Amount,
                expiresAtUtc = result.Code?.ExpiresAtUtc
            });
        }
    }

    public class DiscountCodeRequest
    {
        [Required, StringLength(40, MinimumLength = 3), RegularExpression("^[A-Za-z0-9_-]+$")] public string Code { get; set; } = string.Empty;
        public DiscountType Type { get; set; }
        [Range(0.01, 1_000_000)] public decimal Value { get; set; }
        public DateTime? ExpiresAtUtc { get; set; }
        [Range(1, int.MaxValue)] public int? UsageLimit { get; set; }
        public bool PerEmailSingleUse { get; set; }
        public bool FirstOrderOnly { get; set; }
        public bool IsActive { get; set; } = true;
        [Range(0, 100_000_000)] public decimal? MinSubtotal { get; set; }
    }

    [ApiController]
    [Route("api/admin/discounts")]
    [Authorize(Roles = "Admin")]
    public class AdminDiscountsController : ControllerBase
    {
        private readonly AppDbContext _db;
        private readonly TimeProvider _time;
        public AdminDiscountsController(AppDbContext db, TimeProvider time) { _db = db; _time = time; }

        [HttpGet]
        public async Task<IActionResult> List([FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
        {
            pageSize = Math.Clamp(pageSize, 1, 200);
            var items = await _db.DiscountCodes.AsNoTracking().OrderByDescending(d => d.Id)
                .Skip((Math.Max(page, 1) - 1) * pageSize).Take(pageSize).ToListAsync(ct);
            return Ok(items);
        }

        [HttpGet("{id:int}")]
        public async Task<IActionResult> Get(int id, CancellationToken ct)
        {
            var item = await _db.DiscountCodes.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
            return item == null ? NotFound() : Ok(item);
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] DiscountCodeRequest request, CancellationToken ct)
        {
            var error = Validate(request);
            if (error != null) return BadRequest(new { message = error });

            var code = DiscountRules.Normalize(request.Code);
            if (await _db.DiscountCodes.AnyAsync(d => d.Code == code, ct)) return Conflict(new { message = "Code already exists." });

            var entity = new DiscountCode { CreatedAtUtc = _time.GetUtcNow().UtcDateTime, Source = "admin" };
            Apply(entity, request, code);
            _db.DiscountCodes.Add(entity);
            await _db.SaveChangesAsync(ct);
            return CreatedAtAction(nameof(Get), new { id = entity.Id }, entity);
        }

        [HttpPut("{id:int}")]
        public async Task<IActionResult> Update(int id, [FromBody] DiscountCodeRequest request, CancellationToken ct)
        {
            var error = Validate(request);
            if (error != null) return BadRequest(new { message = error });

            var entity = await _db.DiscountCodes.FirstOrDefaultAsync(d => d.Id == id, ct);
            if (entity == null) return NotFound();

            var code = DiscountRules.Normalize(request.Code);
            if (await _db.DiscountCodes.AnyAsync(d => d.Code == code && d.Id != id, ct)) return Conflict(new { message = "Code already exists." });

            Apply(entity, request, code);
            await _db.SaveChangesAsync(ct);
            return Ok(entity);
        }

        [HttpDelete("{id:int}")]
        public async Task<IActionResult> Delete(int id, CancellationToken ct)
        {
            var entity = await _db.DiscountCodes.FirstOrDefaultAsync(d => d.Id == id, ct);
            if (entity == null) return NotFound();
            // Codes that were already redeemed are only deactivated so order history stays consistent.
            if (await _db.DiscountRedemptions.AnyAsync(r => r.DiscountCodeId == id, ct)) entity.IsActive = false;
            else _db.DiscountCodes.Remove(entity);
            await _db.SaveChangesAsync(ct);
            return NoContent();
        }

        private static string? Validate(DiscountCodeRequest r) =>
            r.Type == DiscountType.Percent && r.Value > 100 ? "Percent discounts cannot exceed 100." : null;

        private static void Apply(DiscountCode e, DiscountCodeRequest r, string code)
        {
            e.Code = code;
            e.Type = r.Type;
            e.Value = r.Value;
            e.ExpiresAtUtc = r.ExpiresAtUtc;
            e.UsageLimit = r.UsageLimit;
            e.PerEmailSingleUse = r.PerEmailSingleUse;
            e.FirstOrderOnly = r.FirstOrderOnly;
            e.IsActive = r.IsActive;
            e.MinSubtotal = r.MinSubtotal;
        }
    }

    public class SubscribeRequest
    {
        [Required, EmailAddress, StringLength(256)] public string Email { get; set; } = string.Empty;
        [StringLength(50)] public string? Segment { get; set; }
        [StringLength(30)] public string? Source { get; set; }
        public bool Consent { get; set; }
    }

    [ApiController]
    [Route("api/newsletter")]
    public class NewsletterController : ControllerBase
    {
        private readonly INewsletterService _newsletter;
        public NewsletterController(INewsletterService newsletter) { _newsletter = newsletter; }

        [HttpPost("subscribe")]
        [EnableRateLimiting("newsletter")]
        public async Task<IActionResult> Subscribe([FromBody] SubscribeRequest request, CancellationToken ct)
        {
            try
            {
                var r = await _newsletter.SubscribeAsync(request.Email, request.Segment, request.Source, request.Consent, ct);
                return Ok(new
                {
                    subscribed = r.Subscribed,
                    alreadySubscribed = r.AlreadySubscribed,
                    reward = r.Reward == null ? null : new
                    {
                        code = r.Reward.Code,
                        percent = r.Reward.Percent,
                        expiresAtUtc = r.Reward.ExpiresAtUtc,
                        firstOrderOnly = r.Reward.FirstOrderOnly,
                        isExisting = r.Reward.IsExisting
                    }
                });
            }
            catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        }

        [HttpGet("unsubscribe")]
        [EnableRateLimiting("newsletter")]
        public async Task<IActionResult> Unsubscribe([FromQuery] string? token, CancellationToken ct) =>
            await _newsletter.UnsubscribeAsync(token, ct)
                ? Ok(new { unsubscribed = true })
                : NotFound(new { message = "Unsubscribe link is invalid." });
    }

    [ApiController]
    public class SeoController : ControllerBase
    {
        private readonly AppDbContext _db;
        private readonly SiteOptions _site;
        public SeoController(AppDbContext db, IOptions<SiteOptions> site) { _db = db; _site = site.Value; }

        [HttpGet("/robots.txt")]
        public ContentResult Robots()
        {
            var baseUrl = _site.ClientBaseUrl.TrimEnd('/');
            var body = $"User-agent: *\nAllow: /\nDisallow: /admin\nDisallow: /adminOrders\nDisallow: /adminAbandonedCarts\nDisallow: /checkout\nDisallow: /accountSettings\nDisallow: /api/\nSitemap: {Request.Scheme}://{Request.Host}/sitemap.xml\n";
            return Content(body, "text/plain");
        }

        [HttpGet("/sitemap.xml")]
        public async Task<ContentResult> Sitemap(CancellationToken ct)
        {
            var baseUrl = _site.ClientBaseUrl.TrimEnd('/');
            var products = await _db.Products.AsNoTracking().Select(p => p.Id).ToListAsync(ct);
            var categories = await _db.Products.AsNoTracking().Select(p => p.Category).Distinct().ToListAsync(ct);

            var xml = new System.Text.StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">\n");
            void Add(string path) => xml.Append("  <url><loc>").Append(System.Net.WebUtility.HtmlEncode(baseUrl + path)).Append("</loc></url>\n");
            Add("/");
            Add("/item/display/all");
            Add("/shipping-returns");
            Add("/contact-us");
            Add("/our-mission");
            foreach (var c in categories.Where(c => !string.IsNullOrWhiteSpace(c)).OrderBy(c => c))
                Add("/item/category/" + Uri.EscapeDataString(c));
            foreach (var id in products.OrderBy(i => i)) Add("/listItem/" + id);
            xml.Append("</urlset>\n");
            return Content(xml.ToString(), "application/xml");
        }
    }
}
