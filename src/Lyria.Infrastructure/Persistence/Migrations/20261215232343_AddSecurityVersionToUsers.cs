using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Lyria.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddSecurityVersionToUsers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "VersionSeguridad",
            table: "Usuarios",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddCheckConstraint(
            name: "CK_Usuarios_VersionSeguridad",
            table: "Usuarios",
            sql: "[VersionSeguridad] >= 0");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_Usuarios_VersionSeguridad",
            table: "Usuarios");

        migrationBuilder.DropColumn(
            name: "VersionSeguridad",
            table: "Usuarios");
    }
}
