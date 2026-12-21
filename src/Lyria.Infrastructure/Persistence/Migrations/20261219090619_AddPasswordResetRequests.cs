using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Lyria.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddPasswordResetRequests : Migration
{
    private static readonly string[] RestablecimientoUsuarioFechaColumns = ["UsuarioId", "FechaCreacion"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "RestablecimientosContrasena",
            columns: table => new
            {
                RestablecimientoContrasenaId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UsuarioId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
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
                table.PrimaryKey("PK_RestablecimientosContrasena", x => x.RestablecimientoContrasenaId);
                table.CheckConstraint("CK_RestablecimientosContrasena_IntentosFallidos", "[IntentosFallidos] >= 0");
                table.CheckConstraint("CK_RestablecimientosContrasena_VersionCuentaSolicitud", "[VersionCuentaSolicitud] >= 0");
                table.ForeignKey(
                    name: "FK_RestablecimientosContrasena_Usuarios_UsuarioId",
                    column: x => x.UsuarioId,
                    principalTable: "Usuarios",
                    principalColumn: "UsuarioId",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_RestablecimientosContrasena_UsuarioId_FechaCreacion",
            table: "RestablecimientosContrasena",
            columns: RestablecimientoUsuarioFechaColumns);

        migrationBuilder.CreateIndex(
            name: "UX_RestablecimientosContrasena_UsuarioId_Vigente",
            table: "RestablecimientosContrasena",
            column: "UsuarioId",
            unique: true,
            filter: "[FechaUso] IS NULL AND [FechaRevocacion] IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "RestablecimientosContrasena");
    }
}