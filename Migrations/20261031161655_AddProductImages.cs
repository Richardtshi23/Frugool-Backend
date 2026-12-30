using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HolyWater.Server.Migrations
{
    /// <inheritdoc />
    public partial class AddProductImages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Table is created by AddCartDomain; copy each existing Product.Image into a primary gallery row.
            migrationBuilder.Sql(@"
INSERT INTO [ProductImages] ([ProductId], [Url], [Alt], [IsPrimary], [SortOrder], [CreatedAtUtc])
SELECT p.[Id], p.[Image], p.[Name], 1, 0, SYSUTCDATETIME()
FROM [tblProducts] p
WHERE p.[Image] IS NOT NULL AND LTRIM(RTRIM(p.[Image])) <> ''
  AND NOT EXISTS (SELECT 1 FROM [ProductImages] i WHERE i.[ProductId] = p.[Id] AND i.[IsPrimary] = 1);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM [ProductImages] WHERE [PublicId] IS NULL AND [IsPrimary] = 1 AND [SortOrder] = 0;");
        }
    }
}
