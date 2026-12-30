using HolyWater.Server.Models;
using Microsoft.EntityFrameworkCore;

namespace HolyWater.Server.Tests;

public class SmokeTests
{
    [Fact]
    public async Task DbContext_CanPersistAndReadBackProduct()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new AppDbContext(options);
        db.Products.Add(new Product { Name = "Smoke", Title = "Smoke", Category = "Test", Description = "d", Image = "i", Price = 1m });
        await db.SaveChangesAsync();

        Assert.Equal(1, await db.Products.CountAsync());
    }
}
