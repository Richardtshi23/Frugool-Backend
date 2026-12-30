using HolyWater.Server.Interfaces;
using HolyWater.Server.Models;
using HolyWater.Server.services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using static HolyWater.Server.Models.AuthDTO;

namespace HolyWater.Server.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class AuthController : ControllerBase
    {
        private readonly AppDbContext _db;
        private readonly ITokenService _tokens;
        private readonly IConfiguration _config;

        public AuthController(AppDbContext db, ITokenService tokens, IConfiguration config)
        {
            _db = db;
            _tokens = tokens;
            _config = config;
        }

        [HttpPost("register")]
        public async Task<IActionResult> Register(userDTO dto)
        {
            var exists = await _db.UserAccounts.AnyAsync(u => u.Email == dto.email);
            if (exists) return BadRequest("Email already registered.");

            var user = new UserAccount
            {
                Email = dto.email,
                Username = dto.username,
                ContactNumber = dto.contactNumber,
                Gender = dto.gender,
                DateOfBirth = dto.dateOfBirth,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.password),
                Address = new Address
                {
                    Line1 = dto.address.line1,
                    Line2 = dto.address.line2,
                    City = dto.address.city,
                    ProvinceOrState = dto.address.province,
                    PostalCode = dto.address.postalCode,
                    Country = dto.address.country
                }
                };
            _db.UserAccounts.Add(user);
            await _db.SaveChangesAsync();
            return Ok();
        }

        [HttpPost("login")]
        public async Task<IActionResult> Login(LoginDto dto)
        {
            var user = await _db.UserAccounts.Include(u => u.RefreshTokens).SingleOrDefaultAsync(u => u.Email == dto.Email);
            if (user == null || !BCrypt.Net.BCrypt.Verify(dto.Password, user.PasswordHash))
                return Unauthorized("Invalid credentials");

            var accessToken = _tokens.CreateAccessToken(user, out var accessExpiresAt);
            var refreshDays = int.Parse(_config["Jwt:RefreshTokenExpirationDays"] ?? "14");
            var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

            var refreshToken = _tokens.CreateRefreshToken(ip, user.Id, DateTime.UtcNow, refreshDays);
            user.RefreshTokens?.Add(refreshToken);
            await _db.SaveChangesAsync();

            // Remove the legacy Path=/ cookie older logins created, then set the real one.
            Response.Cookies.Delete("refreshToken", new CookieOptions { Path = "/", Secure = true, SameSite = SameSiteMode.None });
            SetRefreshCookie(refreshToken.Token, refreshToken.ExpiresAt);

            return Ok(new AuthResponseDto(accessToken, accessExpiresAt, user.Email));
        }

        [HttpPost("refresh")]
        public async Task<IActionResult> Refresh()
        {
            if (!Request.Cookies.TryGetValue("refreshToken", out var token)) return Unauthorized();

            var stored = await _db.RefreshTokens.Include(rt => rt.User).SingleOrDefaultAsync(rt => rt.Token == token);
            if (stored == null || stored.ExpiresAt <= DateTime.UtcNow || stored.Revoked) return Unauthorized();

            // create new access token
            var user = stored.User!;
            var accessToken = _tokens.CreateAccessToken(user, out var accessExpiresAt);

            // Rotate only once the token is over an hour old, so concurrent refreshes (tabs, retries) don't revoke each other.
            var active = stored;
            if (stored.CreatedAt <= DateTime.UtcNow.AddHours(-1))
            {
                stored.Revoked = true;
                var refreshDays = int.Parse(_config["Jwt:RefreshTokenExpirationDays"] ?? "14");
                var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                active = _tokens.CreateRefreshToken(ip, user.Id, DateTime.UtcNow, refreshDays);
                user.RefreshTokens?.Add(active);
                await _db.SaveChangesAsync();
            }

            SetRefreshCookie(active.Token, active.ExpiresAt);

            return Ok(new AuthResponseDto(accessToken, accessExpiresAt, user.Email));
        }

        // Login, refresh and logout must use identical attributes or the browser keeps a stale copy.
        private void SetRefreshCookie(string value, DateTime expiresUtc)
        {
            Response.Cookies.Append("refreshToken", value, new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.None,
                Expires = new DateTimeOffset(DateTime.SpecifyKind(expiresUtc, DateTimeKind.Utc)),
                Path = "/api/auth"
            });
        }

        [HttpPost("logout")]
        public async Task<IActionResult> Logout()
        {
            if (!Request.Cookies.TryGetValue("refreshToken", out var token)) { /* just clear cookie */ }

            if (token != null)
            {
                var stored = await _db.RefreshTokens.SingleOrDefaultAsync(rt => rt.Token == token);
                if (stored != null)
                {
                    stored.Revoked = true;
                    await _db.SaveChangesAsync();
                }
            }

            Response.Cookies.Delete("refreshToken", new CookieOptions { Path = "/", Secure = true, SameSite = SameSiteMode.None });
            SetRefreshCookie("", DateTime.UtcNow.AddDays(-1));
            return Ok();
        }

        [Authorize]
        [HttpGet("me")]
        public async Task<IActionResult> Me()
        {
            var userId = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? "0");
            var user = await _db.UserAccounts
       .Where(x => x.Id == userId)
       .Select(x => new {
           id = x.Id,
           email = x.Email,
           fullName = x.Username,
           phone = x.ContactNumber,
           address = x.Address.Line1 + x.Address.Line2,
           city = x.Address.City,
           province = x.Address.ProvinceOrState,
           postalCode = x.Address.PostalCode
       })
       .FirstOrDefaultAsync();

            if (user == null)
                return NotFound();

            return Ok(user);
        }
    }
}
