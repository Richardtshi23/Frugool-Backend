using HolyWater.Server.Controllers;
using HolyWater.Server.Models;
using HolyWater.Server.services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace HolyWater.Server.Tests;

public class AuthSessionTests
{
    private static (AuthController ctl, AppDbContext db, DefaultHttpContext http) Build(string? cookie)
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Key"] = "unit_test_key_that_is_long_enough_for_hmac_256",
            ["Jwt:Issuer"] = "i",
            ["Jwt:Audience"] = "a"
        }).Build();
        var http = new DefaultHttpContext();
        if (cookie != null) http.Request.Headers.Cookie = "refreshToken=" + Uri.EscapeDataString(cookie);
        var ctl = new AuthController(db, new TokenService(cfg), cfg)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
        return (ctl, db, http);
    }

    [Fact]
    public async Task Refresh_ReusesRecentToken_AndSetsCrossSiteCookie()
    {
        var (ctl, db, http) = Build("tok");
        db.UserAccounts.Add(new UserAccount { Id = 1, Email = "u@x.com", Username = "u", PasswordHash = "h", DateOfBirth = "d", Gender = "g" });
        db.RefreshTokens.Add(new RefreshToken { Token = "tok", UserId = 1, CreatedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddDays(5) });
        await db.SaveChangesAsync();

        var result = await ctl.Refresh();

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(1, await db.RefreshTokens.CountAsync(t => !t.Revoked));
        var setCookie = http.Response.Headers.SetCookie.ToString();
        Assert.Contains("path=/api/auth", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=none", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Refresh_WithoutCookie_IsUnauthorized()
    {
        var (ctl, _, _) = Build(null);
        Assert.IsType<UnauthorizedResult>(await ctl.Refresh());
    }
}
