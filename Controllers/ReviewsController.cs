using HolyWater.Server.Models;
using HolyWater.Server.services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace HolyWater.Server.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class ReviewsController : ControllerBase
    {
        private static readonly string[] PaidStatuses = { OrderStatus.Paid, OrderStatus.Fulfilled, OrderStatus.Processing };
        private readonly AppDbContext _db;

        public ReviewsController(AppDbContext db)
        {
            _db = db;
        }

        [HttpPost("add-review")]
        [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("review")]
        public async Task<IActionResult> AddReview([FromBody] Reviewdto review, CancellationToken ct)
        {
            if (!await _db.Products.AnyAsync(p => p.Id == review.ProductId, ct)) return NotFound(new { message = "Product not found." });

            var email = EmailAddresses.Normalize(review.Email);
            var verified = email != null && await _db.Orders.AnyAsync(o =>
                o.Email == email && o.Status != null && PaidStatuses.Contains(o.Status)
                && o.Items.Any(i => i.ProductId == review.ProductId), ct);

            _db.Reviews.Add(new Review
            {
                Comment = review.Comment.Trim(),
                CreatedAt = DateTime.UtcNow,
                ProductId = review.ProductId,
                rating = review.Rating,
                Name = review.Name.Trim(),
                Email = email,
                IsVerifiedBuyer = verified,
                IsApproved = false
            });
            await _db.SaveChangesAsync(ct);
            return Accepted(new { message = "Thanks! Your review will appear after moderation.", isVerifiedBuyer = verified });
        }

        [HttpGet("get-reviews")]
        public async Task<IActionResult> GetProductReviews(int productId, CancellationToken ct)
        {
            var reviews = await _db.Reviews.AsNoTracking()
                .Where(r => r.ProductId == productId && r.IsApproved)
                .OrderByDescending(r => r.CreatedAt)
                .Select(r => new { r.Id, r.Name, r.Comment, r.rating, r.CreatedAt, r.IsVerifiedBuyer })
                .ToListAsync(ct);
            return Ok(reviews);
        }

        [HttpGet("summary")]
        public async Task<IActionResult> Summary(int productId, CancellationToken ct)
        {
            var ratings = await _db.Reviews.AsNoTracking().Where(r => r.ProductId == productId && r.IsApproved)
                .Select(r => r.rating).ToListAsync(ct);
            var histogram = Enumerable.Range(1, 5).ToDictionary(i => i.ToString(), i => ratings.Count(r => r == i));
            return Ok(new
            {
                average = ratings.Count == 0 ? 0 : Math.Round(ratings.Average(), 2),
                count = ratings.Count,
                histogram
            });
        }

        [HttpGet("admin/pending")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> Pending(CancellationToken ct) =>
            Ok(await _db.Reviews.AsNoTracking().Where(r => !r.IsApproved).OrderBy(r => r.CreatedAt).Take(200)
                .Select(r => new { r.Id, r.ProductId, r.Name, r.Email, r.Comment, r.rating, r.CreatedAt, r.IsVerifiedBuyer })
                .ToListAsync(ct));

        [HttpPost("admin/{id:int}/approve")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> Approve(int id, CancellationToken ct)
        {
            var review = await _db.Reviews.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (review == null) return NotFound();
            review.IsApproved = true;
            await _db.SaveChangesAsync(ct);
            return Ok(new { approved = true });
        }

        [HttpDelete("admin/{id:int}")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> Delete(int id, CancellationToken ct)
        {
            var review = await _db.Reviews.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (review == null) return NotFound();
            _db.Reviews.Remove(review);
            await _db.SaveChangesAsync(ct);
            return NoContent();
        }

        [HttpDelete("delete-review")]
        [Authorize(Roles = "Admin")]
        public Task<IActionResult> DeleteLegacy([FromQuery] int id, CancellationToken ct) => Delete(id, ct);

        public class Reviewdto
        {
            public int ProductId { get; set; }
            [Required, StringLength(100)] public string Name { get; set; } = string.Empty;
            [Required, StringLength(2000)] public string Comment { get; set; } = string.Empty;
            [Range(1, 5)] public int Rating { get; set; }
            [EmailAddress, StringLength(256)] public string? Email { get; set; }
            public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        }
    }
}
