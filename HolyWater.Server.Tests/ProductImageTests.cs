using HolyWater.Server.Interfaces;
using HolyWater.Server.Models;
using HolyWater.Server.Models.Dtos;
using HolyWater.Server.services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace HolyWater.Server.Tests;

public class ProductImageTests
{
    class FakeStorage : IImageStorage
    {
        public List<string> Deleted { get; } = new();
        int _n;
        public Task<StoredImage> UploadAsync(Stream content, string fileName, string folder, CancellationToken ct = default)
        {
            var id = $"{folder}/{++_n}";
            return Task.FromResult(new StoredImage($"https://cdn.test/image/upload/{id}.jpg", id));
        }
        public Task DeleteAsync(string publicId, CancellationToken ct = default) { Deleted.Add(publicId); return Task.CompletedTask; }
        public string GetThumbUrl(string url) => url;
    }

    static IFormFile Jpeg(string name = "a.jpg", int length = 64, string contentType = "image/jpeg", byte[]? head = null)
    {
        var bytes = new byte[length];
        var src = head ?? new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 };
        Array.Copy(src, bytes, Math.Min(src.Length, length));
        return new FormFile(new MemoryStream(bytes), 0, length, "file", name) { Headers = new HeaderDictionary(), ContentType = contentType };
    }

    static (AppDbContext db, ProductsAdminService admin, ProductImageService images, FakeStorage storage) Setup()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = new AppDbContext(options);
        var storage = new FakeStorage();
        var images = new ProductImageService(db, storage);
        return (db, new ProductsAdminService(db, images), images, storage);
    }

    static ProductCreateRequest NewRequest(IFormFile? main = null, params IFormFile[] extra) => new()
    {
        Name = "Cam", Title = "Smart Cam", Price = 100m, OldPrice = 150m, Category = "SmartHome",
        Description = "desc", InStock = true, OnSale = false, Qty = 5,
        MainImage = main, SecondaryImages = extra.ToList()
    };

    [Fact]
    public async Task UpdateAsync_PersistsChangedFields_WithoutNewImage()
    {
        var (db, admin, _, _) = Setup();
        var created = await admin.CreateAsync(NewRequest(Jpeg()));

        var update = new ProductUpdateRequest
        {
            Name = "Cam 2", Title = "New Title", Price = 80m, OldPrice = 120m, Category = "PetTech",
            Description = "changed", InStock = false, OnSale = true, Qty = 9
        };
        var result = await admin.UpdateAsync(created.Id, update);

        Assert.NotNull(result);
        var saved = await db.Products.AsNoTracking().SingleAsync();
        Assert.Equal("Cam 2", saved.Name);
        Assert.Equal(80m, saved.Price);
        Assert.Equal("PetTech", saved.Category);
        Assert.True(saved.Onsale);
        Assert.Equal(9, saved.Qty);
        Assert.Equal(created.Image, saved.Image);
        Assert.Single(result!.Images);
    }

    [Fact]
    public async Task UpdateAsync_UnknownProduct_ReturnsNull()
    {
        var (_, admin, _, _) = Setup();
        Assert.Null(await admin.UpdateAsync(123, new ProductUpdateRequest { Name = "x", Title = "x" }));
    }

    [Fact]
    public async Task CreateAsync_StoresPrimaryAndOrderedSecondaries_AndKeepsProductImageInSync()
    {
        var (_, admin, _, _) = Setup();
        var created = await admin.CreateAsync(NewRequest(Jpeg("m.jpg"), Jpeg("s1.jpg"), Jpeg("s2.jpg")));

        Assert.Equal(3, created.Images.Count);
        Assert.Equal(new[] { 0, 1, 2 }, created.Images.Select(i => i.SortOrder));
        var primary = Assert.Single(created.Images, i => i.IsPrimary);
        Assert.Equal(primary.Url, created.Image);
        Assert.Equal(3, created.GalleryImages.Count);
    }

    [Fact]
    public async Task ReorderAsync_ChangesSecondaryOrder_PrimaryStaysFirst()
    {
        var (_, admin, images, _) = Setup();
        var created = await admin.CreateAsync(NewRequest(Jpeg(), Jpeg(), Jpeg()));
        var s = created.Images.Where(i => !i.IsPrimary).ToList();

        var result = await images.ReorderAsync(created.Id, new[] { s[1].Id, s[0].Id });

        Assert.True(result[0].IsPrimary);
        Assert.Equal(new[] { s[1].Id, s[0].Id }, result.Skip(1).Select(i => i.Id));
    }

    [Fact]
    public async Task DeleteAsync_Primary_PromotesNextImageAndDeletesAsset()
    {
        var (db, admin, images, storage) = Setup();
        var created = await admin.CreateAsync(NewRequest(Jpeg(), Jpeg()));
        var primary = created.Images.Single(i => i.IsPrimary);
        var second = created.Images.Single(i => !i.IsPrimary);

        var result = await images.DeleteAsync(created.Id, primary.Id);

        var left = Assert.Single(result);
        Assert.Equal(second.Id, left.Id);
        Assert.True(left.IsPrimary);
        Assert.Equal(second.Url, (await db.Products.AsNoTracking().SingleAsync()).Image);
        Assert.Single(storage.Deleted);
    }

    [Fact]
    public async Task SetMainImageAsync_ReplacesPrimary()
    {
        var (db, admin, images, storage) = Setup();
        var created = await admin.CreateAsync(NewRequest(Jpeg(), Jpeg()));

        var fresh = await images.SetMainImageAsync(created.Id, Jpeg("new.jpg"));

        var all = await images.ListAsync(created.Id);
        Assert.Equal(2, all.Count);
        Assert.Equal(fresh.Id, Assert.Single(all, i => i.IsPrimary).Id);
        Assert.Equal(fresh.Url, (await db.Products.AsNoTracking().SingleAsync()).Image);
        Assert.Single(storage.Deleted);
    }

    [Fact]
    public async Task AddSecondaryAsync_LegacyProduct_MaterialisesPrimaryFromImageUrl()
    {
        var (db, _, images, _) = Setup();
        db.Products.Add(new Product { Name = "Old", Title = "Old", Category = "c", Description = "d", Image = "/images/old.jpg", Price = 1m });
        await db.SaveChangesAsync();
        var id = db.Products.Single().Id;

        var result = await images.AddSecondaryAsync(id, new[] { Jpeg() });

        Assert.Equal(2, result.Count);
        Assert.Equal("/images/old.jpg", result.Single(i => i.IsPrimary).Url);
    }

    [Fact]
    public async Task AddSecondaryAsync_RejectsMoreThanEight()
    {
        var (_, admin, images, _) = Setup();
        var created = await admin.CreateAsync(NewRequest(Jpeg()));

        await images.AddSecondaryAsync(created.Id, Enumerable.Range(0, 8).Select(_ => Jpeg()).ToList());
        await Assert.ThrowsAsync<MediaValidationException>(() => images.AddSecondaryAsync(created.Id, new[] { Jpeg() }));
    }

    [Theory]
    [InlineData("a.gif", "image/gif", 64)]
    [InlineData("a.jpg", "text/plain", 64)]
    [InlineData("a.jpg", "image/jpeg", 6 * 1024 * 1024)]
    [InlineData("a.jpg", "image/jpeg", 0)]
    public void Validator_RejectsBadFiles(string name, string type, int length)
    {
        Assert.Throws<MediaValidationException>(() => ImageValidator.Validate(Jpeg(name, length, type)));
    }

    [Fact]
    public void Validator_RejectsSpoofedContent()
    {
        var spoof = Jpeg("a.png", 64, "image/png", new byte[] { 0x4D, 0x5A, 0x90, 0x00 });
        Assert.Throws<MediaValidationException>(() => ImageValidator.Validate(spoof));
    }

    [Fact]
    public void Thumb_InsertsTransformOnlyForCloudinaryUrls()
    {
        Assert.Contains("/image/upload/c_fill", ImageUrls.Thumb("https://res.cloudinary.com/x/image/upload/v1/a.jpg"));
        Assert.Equal("/images/a.jpg", ImageUrls.Thumb("/images/a.jpg"));
    }
}
