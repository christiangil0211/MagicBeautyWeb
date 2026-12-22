using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MagicBeauty.Store.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddHomeBannerMobileImage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MobileImageHeight",
                table: "HomeBanners",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "MobileImageUrl",
                table: "HomeBanners",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MobileImageWidth",
                table: "HomeBanners",
                type: "int",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MobileImageHeight",
                table: "HomeBanners");

            migrationBuilder.DropColumn(
                name: "MobileImageUrl",
                table: "HomeBanners");

            migrationBuilder.DropColumn(
                name: "MobileImageWidth",
                table: "HomeBanners");
        }
    }
}
