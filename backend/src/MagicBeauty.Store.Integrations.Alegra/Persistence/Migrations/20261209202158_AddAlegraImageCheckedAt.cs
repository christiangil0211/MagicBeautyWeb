using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MagicBeauty.Store.Integrations.Alegra.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAlegraImageCheckedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ImageCheckedAt",
                schema: "alegra",
                table: "ProductLinks",
                type: "datetime2",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ImageCheckedAt",
                schema: "alegra",
                table: "ProductLinks");
        }
    }
}
