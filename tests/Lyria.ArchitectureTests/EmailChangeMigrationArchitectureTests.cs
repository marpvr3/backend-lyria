using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Lyria.ArchitectureTests;

/// <summary>
/// Protege la migración <c>AddEmailChangeRequests</c> incorporada en el cierre de la entrega 8.2.3: es posterior a
/// <c>AddSecurityVersionToUsers</c>, solo crea la tabla <c>CambiosCorreo</c> con sus restricciones, clave foránea e índices
/// aprobados, no altera nada existente y no modifica las migraciones históricas. La ausencia de cambios pendientes entre el
/// modelo y la instantánea la comprueba <c>dotnet ef migrations has-pending-model-changes</c> en la validación (necesita el
/// diseñador de EF); aquí se verifica que la instantánea, el diseñador, la migración y la configuración coinciden.
/// </summary>
public class EmailChangeMigrationArchitectureTests
{
    private const string Migration = "20261216162620_AddEmailChangeRequests";

    private static string MigrationsDirectory => Path.Combine(FindRoot(), "src", "Lyria.Infrastructure", "Persistence", "Migrations");

    private static string FindRoot()
    {
        string? directory = AppContext.BaseDirectory;

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory, "Lyria.slnx")))
            {
                return directory;
            }

            directory = Directory.GetParent(directory)?.FullName;
        }

        throw new InvalidOperationException("No se encontró la raíz del repositorio.");
    }

    private static string Read(params string[] relative) => File.ReadAllText(Path.Combine([FindRoot(), .. relative]));

    private static string Up
    {
        get
        {
            string source = File.ReadAllText(Path.Combine(MigrationsDirectory, Migration + ".cs"));

            return source[source.IndexOf("void Up(", StringComparison.Ordinal)..source.IndexOf("void Down(", StringComparison.Ordinal)];
        }
    }

    // Huellas (SHA-256 del texto con saltos de línea LF y sin BOM) de TODAS las migraciones históricas, calculadas al cierre
    // de la entrega 8.2.3. Una migración ya incorporada no se edita: cualquier cambio de esquema es una migración nueva.
    private static readonly (string File, string Hash)[] HistoricalMigrations =
    [
        ("20260715044135_InitialCreate.Designer.cs", "93e77c32b10ee8272f10b04c786db78dde7d00aefa7cc95600784c51d16aaa46"),
        ("20260715065628_AddCategoryAndEstablishmentOptionalFields.cs", "98c64e41b7f4ef8a1e9b7a944a0c5547c99283be709417baf71322d79b1487cb"),
        ("20260715065628_AddCategoryAndEstablishmentOptionalFields.Designer.cs", "3b295cfde290930619112e18eded449d01fd9fc1b071b40cdae823c53d21218c"),
        ("20260717051643_AddEstablishmentBranches.cs", "e2033539eaecdcde2816ed285788d085903738d44f2c36422f228e5487fee701"),
        ("20260717051643_AddEstablishmentBranches.Designer.cs", "8584724d1803e69b2f87625190143cdc5b7a65eab0c92be006ce9ba08b11ac84"),
        ("20260719015215_AddRestrictions.cs", "54c38264453e75683d1922a3f6b3f1de12464184a47caa104f53217782fdf8aa"),
        ("20260719015215_AddRestrictions.Designer.cs", "20814067a843020e8f9855b5a22300f0ebef5864a5a9ab7f03d94dc3fd0044f0"),
        ("20260719033924_AddServices.cs", "4f5d2c13a6b90cbfb8eaff1a90e716983d4307217cdff95173d6757d650dd6c7"),
        ("20260719033924_AddServices.Designer.cs", "0f6301523bd2927c36ee611e5906a2a32c645628cc80ed431e591f5035affa5a"),
        ("20260719043043_AddEstablishmentBranchServices.cs", "d180dca7a98f94ac9f11839ed17d3f4391f63c962b3a151f91d34c71866c2785"),
        ("20260719043043_AddEstablishmentBranchServices.Designer.cs", "d9c40d34b9dba267baad2bad71f8e33220b391ced07598ceb93ffcafbd657b38"),
        ("20260719141433_AddEstablishmentBranchRestrictions.cs", "f1ac67aad8584a7dd21c64283dcf1ae28cbd11f65091b235de5e8d54e8322d01"),
        ("20260719141433_AddEstablishmentBranchRestrictions.Designer.cs", "637612e9b1d599fd7417a6aff0c9122a0aef0613f832fea2f3d56874a9f5025e"),
        ("20260719160000_RemoveEstablishmentCategoryCode.cs", "cdc2fc405bf7a69a1af0968b9ad09cfa9e709a389a2538ebaa45568103d5fef1"),
        ("20260719160000_RemoveEstablishmentCategoryCode.Designer.cs", "966a291f41463797facb058109a264302bec2571afc8d17c4df2d5cc6465e6f8"),
        ("20260723000000_AddApplicationLogs.cs", "136c37c6fd48270e64990fa831b8aec6d346f53c38d8fa8542a76b8275c316b8"),
        ("20260723000000_AddApplicationLogs.Designer.cs", "c45306c332df1b9b334d7e691841be20ec1a0869b53f3a312525d64ec6825219"),
        ("20260723222520_AddBranchSchedules.cs", "5176c1a9214885e51c9e41bb7ea92590ff7c0ad9aadc5e5c894f06530e358a7a"),
        ("20260723222520_AddBranchSchedules.Designer.cs", "676356b136e9979074aec118667e1b098d73428f323e25acf94e56b1731b9c19"),
        ("20260724053437_AddBranchImages.cs", "b2a4251f11b0e1207a331d88b0467e0321646eb26072e6a1b417cc1882b2cf5f"),
        ("20260724053437_AddBranchImages.Designer.cs", "253adaa759f638bed1a48db7acf13e23150614602cca99836ff030920c1e1d39"),
        ("20260725000000_AddBranchSpecialSchedulesAndTimeZone.cs", "5e3f863a4741b418c02d8ed98522799ecbfeb004fca97eebe0fe9741487e8c9a"),
        ("20260725000000_AddBranchSpecialSchedulesAndTimeZone.Designer.cs", "15ea7a0d1436e60026104582c912ff1490ac8f345248d7cfc87b42622dce91d1"),
        ("20260727064949_AddUsersRolesAndUserRoles.cs", "1dee0c2629a34874d81dd0d60fcf29dfbe772fc77191fe1ae4eb5c9b4294c2b7"),
        ("20260727064949_AddUsersRolesAndUserRoles.Designer.cs", "5fdf8f95b337004805ad9d30a70219e566efe36328a40c50bb0fecf9968aee24"),
        ("20260802055758_AddUserRestrictions.cs", "b34fcb0dd8a902c534d8e6952d160c93dea976fefaa3cdfff2a825349258a464"),
        ("20260802055758_AddUserRestrictions.Designer.cs", "c999025bf2b54a25ff8a0d5e3152f0d15de360015fcada4563032294dbcb07df"),
        ("20260804000728_RemoveCodeFromRoles.cs", "ef30dea42e94d196fee251d1742845a5f6d1a0ffe2f950dcb56ea004bf956725"),
        ("20260804000728_RemoveCodeFromRoles.Designer.cs", "2941d1f2f2ed3188b617b6417f23bcee993e60fc094bc62cd56665c5849228aa"),
        ("20260805003639_AddUserRefreshTokens.cs", "5ae2c717f1bfebbea920f820511f154ff8ba16628cedc3d351c4405e8f95f915"),
        ("20260805003639_AddUserRefreshTokens.Designer.cs", "93ee151a6928458cd2a994e66da58b512b4fd655ee067c984962ef10a4d35620"),
        ("20260806011115_AddUserEmailVerifications.cs", "70869982f6633aebb2ec62c92544f63a00ade0f8be8a7a875d47e4d6d075cae9"),
        ("20260806011115_AddUserEmailVerifications.Designer.cs", "3917c9186d7c6e8659c30d8ef586b643b085b029864b722219820d07912f7c09"),
        ("20261214170125_AddAuthorizationPermissions.cs", "1dc59949fbe4d9b045a9b522f4ea303ff9f37e3ee6055999cbcd7808a0540e35"),
        ("20261214170125_AddAuthorizationPermissions.Designer.cs", "6c9093df718c5a31e87807c694ab41410ac9ac38365f4288132558f60a86bfd8"),
        ("20261215232343_AddSecurityVersionToUsers.cs", "e9d28cd2cafb713b334e246020065b440661bd69345c577db012be71fa05e845"),
        ("20261215232343_AddSecurityVersionToUsers.Designer.cs", "72e83ee7486888e6e9a32864c063b9fd39824af00cfea975bca1f01cef5cfca2"),
        ("InitialCreate.cs", "6495436697de83ee06788f1c53c9f2be1947833b3b1332299b015c8334f4f6e6")
    ];

    private static string Fingerprint(string path)
    {
        string text = File.ReadAllText(path).TrimStart('﻿').Replace("\r\n", "\n", StringComparison.Ordinal);

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    [Fact]
    public void TheMigration_FollowsAddSecurityVersionToUsers_BothStillExist_AndOnlyThePasswordResetAndImageStorageMigrationsFollowIt()
    {
        string[] ids = [.. Directory.EnumerateFiles(MigrationsDirectory, "2*.cs")
            .Select(path => Path.GetFileName(path))
            .Where(name => !name.EndsWith(".Designer.cs", StringComparison.Ordinal))
            .Select(name => name[..name.IndexOf('_', StringComparison.Ordinal)])
            .Order(StringComparer.Ordinal)];

        string securityVersion = "20261215232343";
        string emailChange = "20261216162620";

        Assert.Contains(securityVersion, ids);
        Assert.Contains(emailChange, ids);
        Assert.True(string.CompareOrdinal(emailChange, securityVersion) > 0);
        Assert.Equal("20261221021117", ids[^1]);
        Assert.Equal("20261219090619", ids[^2]);
        Assert.Equal(emailChange, ids[^3]);
        Assert.Equal(securityVersion, ids[^4]);
        Assert.True(File.Exists(Path.Combine(MigrationsDirectory, Migration + ".Designer.cs")));
    }

    [Fact]
    public void TheUp_ContainsExclusivelyTheCreationOfCambiosCorreo_ItsConstraintsForeignKeyAndIndexes()
    {
        string up = Up;

        // CreateTable + 2 CreateIndex y nada mas.
        Assert.Equal(3, Regex.Count(up, @"migrationBuilder\."));
        Assert.Equal(1, Regex.Count(up, @"migrationBuilder\.CreateTable\("));
        Assert.Equal(2, Regex.Count(up, @"migrationBuilder\.CreateIndex\("));
        Assert.Contains("name: \"CambiosCorreo\"", up, StringComparison.Ordinal);

        foreach (string expected in new[]
                 {
                     "table.PrimaryKey(\"PK_CambiosCorreo\"",
                     "CK_CambiosCorreo_IntentosFallidos", "[IntentosFallidos] >= 0",
                     "CK_CambiosCorreo_VersionCuentaSolicitud", "[VersionCuentaSolicitud] >= 0",
                     "FK_CambiosCorreo_Usuarios_UsuarioId", "principalTable: \"Usuarios\"", "ReferentialAction.Restrict",
                     "IX_CambiosCorreo_UsuarioId_FechaCreacion",
                     "UX_CambiosCorreo_UsuarioId_Vigente", "unique: true",
                     "filter: \"[FechaUso] IS NULL AND [FechaRevocacion] IS NULL\"",
                     "varchar(64)", "nvarchar(254)"
                 })
        {
            Assert.Contains(expected, up, StringComparison.Ordinal);
        }

        foreach (string forbidden in new[]
                 {
                     "AddColumn", "AlterColumn", "DropColumn", "DropTable", "DropIndex", "DropForeignKey", "DropPrimaryKey",
                     "RenameColumn", "RenameTable", "RenameIndex", "Sql(", "InsertData", "UpdateData", "DeleteData",
                     "AddCheckConstraint", "AddForeignKey", "EnsureSchema", "CreateSequence"
                 })
        {
            Assert.DoesNotContain(forbidden, up, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheDown_OnlyDropsCambiosCorreo()
    {
        string source = File.ReadAllText(Path.Combine(MigrationsDirectory, Migration + ".cs"));
        string down = source[source.IndexOf("void Down(", StringComparison.Ordinal)..];

        Assert.Equal(1, Regex.Count(down, @"migrationBuilder\."));
        Assert.Contains("migrationBuilder.DropTable(", down, StringComparison.Ordinal);
        Assert.Contains("name: \"CambiosCorreo\"", down, StringComparison.Ordinal);
        Assert.DoesNotContain("Sql(", down, StringComparison.Ordinal);
    }

    [Fact]
    public void TheHistoricalMigrations_AreUnchanged_AndNoneWasRemoved()
    {
        string[] onDisk = [.. Directory.EnumerateFiles(MigrationsDirectory, "*.cs")
            .Select(path => Path.GetFileName(path)!)
            .Where(name => !name.StartsWith("LyriaDbContextModelSnapshot", StringComparison.Ordinal)
                           && !name.StartsWith(Migration, StringComparison.Ordinal)
                           && !name.StartsWith("20261219090619_AddPasswordResetRequests", StringComparison.Ordinal)
                           && !name.StartsWith("20261221021117_AddImageStorageMetadata", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)];

        Assert.Equal(HistoricalMigrations.Select(m => m.File).Order(StringComparer.Ordinal), onDisk);

        foreach ((string file, string hash) in HistoricalMigrations)
        {
            Assert.True(
                hash == Fingerprint(Path.Combine(MigrationsDirectory, file)),
                $"La migracion historica {file} fue modificada: un cambio de esquema requiere una migracion nueva.");
        }
    }

    [Fact]
    public void ThePasswordResetMigration_UpCreatesOnlyItsTable_ConstraintsForeignKeyAndTwoIndexes_AndDownOnlyDropsIt()
    {
        string source = File.ReadAllText(Path.Combine(MigrationsDirectory, "20261219090619_AddPasswordResetRequests.cs"));
        string up = source[source.IndexOf("void Up(", StringComparison.Ordinal)..source.IndexOf("void Down(", StringComparison.Ordinal)];
        string down = source[source.IndexOf("void Down(", StringComparison.Ordinal)..];

        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(up, @"migrationBuilder\.CreateTable"));
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Count(up, @"migrationBuilder\.CreateIndex"));
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Count(up, @"migrationBuilder\."));
        Assert.Contains("name: \"RestablecimientosContrasena\"", up, StringComparison.Ordinal);
        Assert.Contains("CK_RestablecimientosContrasena_IntentosFallidos", up, StringComparison.Ordinal);
        Assert.Contains("CK_RestablecimientosContrasena_VersionCuentaSolicitud", up, StringComparison.Ordinal);
        Assert.Contains("onDelete: ReferentialAction.Restrict", up, StringComparison.Ordinal);
        Assert.Contains("UX_RestablecimientosContrasena_UsuarioId_Vigente", up, StringComparison.Ordinal);
        Assert.Contains("filter: \"[FechaUso] IS NULL AND [FechaRevocacion] IS NULL\"", up, StringComparison.Ordinal);
        Assert.DoesNotContain("DropTable", up, StringComparison.Ordinal);
        Assert.DoesNotContain("AlterColumn", up, StringComparison.Ordinal);
        Assert.DoesNotContain("migrationBuilder.Sql", up, StringComparison.Ordinal);

        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(down, @"migrationBuilder\."));
        Assert.Contains("migrationBuilder.DropTable", down, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(MigrationsDirectory, "20261219090619_AddPasswordResetRequests.Designer.cs")));
    }

    [Fact]
    public void TheSnapshotTheDesignerTheMigrationAndTheConfiguration_DescribeTheSameTable()
    {
        string snapshot = File.ReadAllText(Path.Combine(MigrationsDirectory, "LyriaDbContextModelSnapshot.cs"));
        string designer = File.ReadAllText(Path.Combine(MigrationsDirectory, Migration + ".Designer.cs"));
        string configuration = Read("src", "Lyria.Infrastructure", "Persistence", "Configurations", "EmailChangeRequestConfiguration.cs");

        Assert.Contains($"[Migration(\"{Migration[..14]}_AddEmailChangeRequests\")]", designer, StringComparison.Ordinal);

        string[] names =
        [
            "CambiosCorreo", "CambioCorreoId", "UsuarioId", "NuevoCorreo", "CodigoHash", "VersionCuentaSolicitud",
            "FechaCreacion", "FechaExpiracion", "FechaUso", "FechaRevocacion", "IntentosFallidos",
            "PK_CambiosCorreo", "FK_CambiosCorreo_Usuarios_UsuarioId", "UX_CambiosCorreo_UsuarioId_Vigente",
            "IX_CambiosCorreo_UsuarioId_FechaCreacion", "CK_CambiosCorreo_IntentosFallidos", "CK_CambiosCorreo_VersionCuentaSolicitud"
        ];

        foreach (string name in names)
        {
            Assert.Contains(name, configuration, StringComparison.Ordinal);
            Assert.Contains(name, snapshot, StringComparison.Ordinal);
            Assert.Contains(name, designer, StringComparison.Ordinal);
        }

        Assert.Contains("Lyria.Domain.Users.EmailChanges.EmailChangeRequest", snapshot, StringComparison.Ordinal);
        Assert.Contains("[FechaUso] IS NULL AND [FechaRevocacion] IS NULL", snapshot, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSnapshot_StillDescribesEveryPreviousTable_TheMigrationOnlyAddedTheNewOne()
    {
        string snapshot = File.ReadAllText(Path.Combine(MigrationsDirectory, "LyriaDbContextModelSnapshot.cs"));

        foreach (string table in new[]
                 {
                     "Usuarios", "UsuarioRefreshTokens", "UsuarioVerificacionesCorreo", "EventosSeguridad", "UsuarioRoles",
                     "Permisos", "Establecimientos", "Sedes"
                 })
        {
            Assert.Contains($"\"{table}\"", snapshot, StringComparison.Ordinal);
        }

        Assert.Contains("CK_Usuarios_VersionSeguridad", snapshot, StringComparison.Ordinal);
    }
}
