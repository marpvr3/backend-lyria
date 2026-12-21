using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Lyria.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddEmailChangeRequests : Migration
{
    private static readonly string[] CambioCorreoUsuarioFechaColumns = ["UsuarioId", "FechaCreacion"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CambiosCorreo",
            columns: table => new
            {
                CambioCorreoId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UsuarioId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                NuevoCorreo = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: false),
                CodigoHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                VersionCuentaSolicitud = table.Column<int>(type: "int", nullable: false),
                FechaCreacion = table.Column<DateTime>(type: "datetime2", nullable: false),
                FechaExpiracion = table.Column<DateTime>(type: "datetime2", nullable: false),
                FechaUso = table.Column<DateTime>(type: "datetime2", nullable: true),
                FechaRevocacion = table.Column<DateTime>(type: "datetime2", nullable: true),
                IntentosFallidos = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CambiosCorreo", x => x.CambioCorreoId);
                table.CheckConstraint("CK_CambiosCorreo_IntentosFallidos", "[IntentosFallidos] >= 0");
                table.CheckConstraint("CK_CambiosCorreo_VersionCuentaSolicitud", "[VersionCuentaSolicitud] >= 0");
                table.ForeignKey(
                    name: "FK_CambiosCorreo_Usuarios_UsuarioId",
                    column: x => x.UsuarioId,
                    principalTable: "Usuarios",
                    principalColumn: "UsuarioId",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CambiosCorreo_UsuarioId_FechaCreacion",
            table: "CambiosCorreo",
            columns: CambioCorreoUsuarioFechaColumns);

        migrationBuilder.CreateIndex(
            name: "UX_CambiosCorreo_UsuarioId_Vigente",
            table: "CambiosCorreo",
            column: "UsuarioId",
            unique: true,
            filter: "[FechaUso] IS NULL AND [FechaRevocacion] IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CambiosCorreo");
    }
}
