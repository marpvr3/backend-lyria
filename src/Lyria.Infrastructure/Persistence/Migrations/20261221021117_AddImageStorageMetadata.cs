using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Lyria.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddImageStorageMetadata : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ClaveAlmacenamiento",
            table: "ImagenesSede",
            type: "varchar(300)",
            unicode: false,
            maxLength: 300,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TipoMime",
            table: "ImagenesSede",
            type: "varchar(100)",
            unicode: false,
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "LogoClaveAlmacenamiento",
            table: "Establecimientos",
            type: "varchar(300)",
            unicode: false,
            maxLength: 300,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "UX_ImagenesSede_ClaveAlmacenamiento",
            table: "ImagenesSede",
            column: "ClaveAlmacenamiento",
            unique: true,
            filter: "[ClaveAlmacenamiento] IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "UX_ImagenesSede_ClaveAlmacenamiento",
            table: "ImagenesSede");

        migrationBuilder.DropColumn(
            name: "ClaveAlmacenamiento",
            table: "ImagenesSede");

        migrationBuilder.DropColumn(
            name: "TipoMime",
            table: "ImagenesSede");

        migrationBuilder.DropColumn(
            name: "LogoClaveAlmacenamiento",
            table: "Establecimientos");
    }
}
