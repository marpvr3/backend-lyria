using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Lyria.Infrastructure.Persistence.Migrations;
/// <inheritdoc />
public partial class AddAuthorizationPermissions : Migration
{
    private static readonly string[] PermisoSeedColumns = ["PermisoId", "Codigo", "FechaCreacion", "FechaActualizacion"];
    private static readonly string[] UsuarioRolVigenteColumns = ["UsuarioId", "RolId", "AlcanceTipo", "EstablecimientoId", "SedeId"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "FinalizadoPorUsuarioId",
            table: "UsuarioRoles",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "OrigenAsignacion",
            table: "UsuarioRoles",
            type: "varchar(20)",
            unicode: false,
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "OtorgadoPorUsuarioId",
            table: "UsuarioRoles",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "EventosSeguridad",
            columns: table => new
            {
                EventoSeguridadId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                FechaEvento = table.Column<DateTime>(type: "datetime2", nullable: false),
                TipoEvento = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                Resultado = table.Column<string>(type: "varchar(9)", unicode: false, maxLength: 9, nullable: false),
                ActorUsuarioId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                OperadorBaseDatos = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                RecursoTipo = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: true),
                RecursoId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Codigo = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: true),
                Detalle = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                CorrelacionId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_EventosSeguridad", x => x.EventoSeguridadId);
                table.ForeignKey(
                    name: "FK_EventosSeguridad_Usuarios_ActorUsuarioId",
                    column: x => x.ActorUsuarioId,
                    principalTable: "Usuarios",
                    principalColumn: "UsuarioId",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "Permisos",
            columns: table => new
            {
                PermisoId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Codigo = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                FechaCreacion = table.Column<DateTime>(type: "datetime2", nullable: false),
                FechaActualizacion = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Permisos", x => x.PermisoId);
            });

        migrationBuilder.CreateTable(
            name: "RolPermisos",
            columns: table => new
            {
                RolId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                PermisoId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                FechaCreacion = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RolPermisos", x => new { x.RolId, x.PermisoId });
                table.ForeignKey(
                    name: "FK_RolPermisos_Permisos_PermisoId",
                    column: x => x.PermisoId,
                    principalTable: "Permisos",
                    principalColumn: "PermisoId",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_RolPermisos_Roles_RolId",
                    column: x => x.RolId,
                    principalTable: "Roles",
                    principalColumn: "RolId",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.InsertData(
            table: "Permisos",
            columns: PermisoSeedColumns,
            values: new object[,]
            {
                { new Guid("063a4ba4-9e4d-4b3f-805a-0c6b1bfb8a02"), "admin:assign-roles", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), null },
                { new Guid("0954eb56-68d6-4b99-a8fc-dabde280c86e"), "branches:manage-services", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), null },
                { new Guid("10b6f981-a697-44a8-954b-a73fd58ae1ea"), "branches:manage-hours", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), null },
                { new Guid("33f09cc1-35da-412a-934b-5484b3bded79"), "branches:update", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), null },
                { new Guid("4622c164-0c48-4902-82df-872f914694df"), "branches:create", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), null },
                { new Guid("5638b65a-12a0-42cc-84b7-5e4100104ede"), "admin:manage-users", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), null },
                { new Guid("5938f385-2ceb-4483-8ac3-3c7f73c5df1f"), "branches:change-status", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), null },
                { new Guid("795d2635-22e5-4f0f-b4d3-1b5dc7c0d676"), "establishments:create", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), null },
                { new Guid("af45dabb-b1ad-48a8-8715-b36d4112e997"), "establishments:change-status", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), null },
                { new Guid("dc385140-83a5-4a91-82ee-3c4bd92bd82d"), "branches:manage-dietary", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), null },
                { new Guid("dd7d4a13-4220-4312-acfe-212e53f5b9af"), "admin:manage-catalogs", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), null },
                { new Guid("de1c2da7-682e-449f-8bb1-546bb9d3241f"), "admin:manage-roles", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), null },
                { new Guid("e384c53e-5e90-4764-aa39-dff90f8ddf89"), "establishments:update", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), null },
                { new Guid("ed588566-6d49-42a0-bb4d-9ee773b5c9ba"), "branches:manage-images", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), null }
            });

        migrationBuilder.CreateIndex(
            name: "IX_UsuarioRoles_FinalizadoPorUsuarioId",
            table: "UsuarioRoles",
            column: "FinalizadoPorUsuarioId",
            filter: "[FinalizadoPorUsuarioId] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_UsuarioRoles_OtorgadoPorUsuarioId",
            table: "UsuarioRoles",
            column: "OtorgadoPorUsuarioId",
            filter: "[OtorgadoPorUsuarioId] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "UX_UsuarioRoles_Vigente",
            table: "UsuarioRoles",
            columns: UsuarioRolVigenteColumns,
            unique: true,
            filter: "[Activo] = 1 AND [FechaFinalizacion] IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_EventosSeguridad_ActorUsuarioId",
            table: "EventosSeguridad",
            column: "ActorUsuarioId",
            filter: "[ActorUsuarioId] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "UX_Permisos_Codigo",
            table: "Permisos",
            column: "Codigo",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_RolPermisos_PermisoId",
            table: "RolPermisos",
            column: "PermisoId");

        migrationBuilder.AddForeignKey(
            name: "FK_UsuarioRoles_Usuarios_FinalizadoPorUsuarioId",
            table: "UsuarioRoles",
            column: "FinalizadoPorUsuarioId",
            principalTable: "Usuarios",
            principalColumn: "UsuarioId",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_UsuarioRoles_Usuarios_OtorgadoPorUsuarioId",
            table: "UsuarioRoles",
            column: "OtorgadoPorUsuarioId",
            principalTable: "Usuarios",
            principalColumn: "UsuarioId",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_UsuarioRoles_Usuarios_FinalizadoPorUsuarioId",
            table: "UsuarioRoles");

        migrationBuilder.DropForeignKey(
            name: "FK_UsuarioRoles_Usuarios_OtorgadoPorUsuarioId",
            table: "UsuarioRoles");

        migrationBuilder.DropTable(
            name: "EventosSeguridad");

        migrationBuilder.DropTable(
            name: "RolPermisos");

        migrationBuilder.DropTable(
            name: "Permisos");

        migrationBuilder.DropIndex(
            name: "IX_UsuarioRoles_FinalizadoPorUsuarioId",
            table: "UsuarioRoles");

        migrationBuilder.DropIndex(
            name: "IX_UsuarioRoles_OtorgadoPorUsuarioId",
            table: "UsuarioRoles");

        migrationBuilder.DropIndex(
            name: "UX_UsuarioRoles_Vigente",
            table: "UsuarioRoles");

        migrationBuilder.DropColumn(
            name: "FinalizadoPorUsuarioId",
            table: "UsuarioRoles");

        migrationBuilder.DropColumn(
            name: "OrigenAsignacion",
            table: "UsuarioRoles");

        migrationBuilder.DropColumn(
            name: "OtorgadoPorUsuarioId",
            table: "UsuarioRoles");
    }
}
