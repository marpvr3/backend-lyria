using Xunit;

namespace Lyria.ArchitectureTests;

/// <summary>
/// Valida el alcance exacto de la migración RemoveCodeFromRoles: debe eliminar
/// únicamente el índice y la columna asociados a Code, preservando el resto de
/// la tabla Roles y sin tocar UsuarioRoles ni otras tablas.
/// </summary>
public class RemoveCodeFromRolesMigrationTests
{
    private const string MigrationFileName = "20260804000728_RemoveCodeFromRoles.cs";

    [Fact]
    public void Migration_DropsUniqueIndexOnCodigo()
    {
        string source = ReadMigrationFile();

        Assert.Contains("DropIndex", source, StringComparison.Ordinal);
        Assert.Contains("UX_Roles_Codigo", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Migration_DropsCodigoColumnFromRoles()
    {
        string source = ReadMigrationFile();

        Assert.Contains("DropColumn", source, StringComparison.Ordinal);
        Assert.Contains("name: \"Codigo\"", source, StringComparison.Ordinal);
        Assert.Contains("table: \"Roles\"", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Migration_DoesNotDropOrRecreateRolesTable()
    {
        string source = ReadMigrationFile();

        Assert.DoesNotContain("DropTable", source, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateTable", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Migration_PreservesRemainingRoleColumns()
    {
        string source = ReadMigrationFile();

        foreach (string column in new[]
        {
            "RolId",
            "Nombre",
            "Descripcion",
            "Activo",
            "FechaCreacion",
            "FechaActualizacion"
        })
        {
            Assert.DoesNotContain($"name: \"{column}\"", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Migration_DoesNotTouchUserRolesOrOtherTables()
    {
        string source = ReadMigrationFile();

        foreach (string table in new[]
        {
            "UsuarioRoles",
            "Usuarios",
            "CategoriasEstablecimiento",
            "Establecimientos",
            "Sedes",
            "Restricciones",
            "Servicios",
            "LogsAplicacion"
        })
        {
            Assert.DoesNotContain(table, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Migration_DoesNotAlterKeysOrForeignKeys()
    {
        string source = ReadMigrationFile();

        foreach (string api in new[]
        {
            "DropPrimaryKey",
            "AddPrimaryKey",
            "DropForeignKey",
            "AddForeignKey"
        })
        {
            Assert.DoesNotContain(api, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Migration_DoesNotSeedOrMutateRoleData()
    {
        string source = ReadMigrationFile();

        foreach (string api in new[] { "InsertData", "UpdateData", "DeleteData", "Sql(" })
        {
            Assert.DoesNotContain(api, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Snapshot_DoesNotContainRoleCodeMapping()
    {
        string snapshot = ReadSnapshotFile();

        // La aserción no debe cumplirse por vacuidad: el snapshot tiene que declarar Role.
        Assert.NotEmpty(ExtractRoleBlocks(snapshot));
        Assert.Empty(FindRoleCodeMappings(snapshot));
    }

    // --- Evidencia de que la aserción sigue detectando Role.Code y admite otras entidades ---

    [Fact]
    public void RoleCodeMappingCheck_DetectsAColumnMappedFromRole()
    {
        string snapshot = RoleBlock(
            """
                    b.Property<string>("Code")
                        .IsRequired()
                        .HasColumnName("Codigo");
            """);

        Assert.NotEmpty(FindRoleCodeMappings(snapshot));
    }

    [Fact]
    public void RoleCodeMappingCheck_DetectsACodePropertyOnRole_EvenWithAnotherColumnName()
    {
        string snapshot = RoleBlock(
            """
                    b.Property<string>("Code")
                        .HasColumnName("Otro");
            """);

        Assert.NotEmpty(FindRoleCodeMappings(snapshot));
    }

    [Fact]
    public void RoleCodeMappingCheck_DetectsTheRoleCodeUniqueIndexAnywhere()
    {
        string snapshot = RoleBlock("""b.Property<string>("Name");""") +
            """
                modelBuilder.Entity("Lyria.Domain.Otra", b =>
                {
                    b.HasIndex("Code").IsUnique().HasDatabaseName("UX_Roles_Codigo");
                });
            """;

        Assert.NotEmpty(FindRoleCodeMappings(snapshot));
    }

    [Fact]
    public void RoleCodeMappingCheck_DetectsACodeMappingInASecondRoleBlock()
    {
        string snapshot =
            RoleBlock("""b.Property<string>("Name");""") +
            RoleBlock("""b.Property<string>("X").HasColumnName("Codigo");""");

        Assert.NotEmpty(FindRoleCodeMappings(snapshot));
    }

    [Fact]
    public void RoleCodeMappingCheck_AllowsACodigoColumnInOtherEntities()
    {
        string snapshot =
            RoleBlock("""b.Property<string>("Name").HasColumnName("Nombre");""") +
            """
                modelBuilder.Entity("Lyria.Domain.Permissions.Permission", b =>
                {
                    b.Property<string>("Code")
                        .IsRequired()
                        .HasColumnName("Codigo");
                });

                modelBuilder.Entity("Lyria.Domain.Roles.RolePermissions.RolePermission", b =>
                {
                    b.Property<string>("Code").HasColumnName("Codigo");
                });
            """;

        Assert.Empty(FindRoleCodeMappings(snapshot));
    }

    [Fact]
    public void RoleCodeMappingCheck_DoesNotConfuseRoleWithEntitiesWhoseNameStartsWithRole()
    {
        string snapshot = RoleBlock("""b.Property<string>("Name");""") +
            """
                modelBuilder.Entity("Lyria.Domain.Roles.RolePermissions.RolePermission", b =>
                {
                    b.Property<string>("Code").HasColumnName("Codigo");
                });
            """;

        Assert.Single(ExtractRoleBlocks(snapshot));
        Assert.Empty(FindRoleCodeMappings(snapshot));
    }

    private const string RoleEntityHeader =
        "modelBuilder.Entity(\"Lyria.Domain.Roles.Role\", b =>";

    private static string RoleBlock(string body) =>
        $"{RoleEntityHeader}\n{{\n{body}\n}});\n";

    /// <summary>
    /// Devuelve el texto de cada bloque de la entidad Role del snapshot: desde su cabecera hasta
    /// la siguiente declaración de entidad. La comilla de cierre de la cabecera evita confundirla
    /// con entidades cuyo nombre empieza por Role (por ejemplo RolePermission).
    /// </summary>
    private static List<string> ExtractRoleBlocks(string snapshot)
    {
        List<string> blocks = [];
        int start = snapshot.IndexOf(RoleEntityHeader, StringComparison.Ordinal);

        while (start >= 0)
        {
            int bodyStart = start + RoleEntityHeader.Length;
            int next = snapshot.IndexOf("modelBuilder.Entity(", bodyStart, StringComparison.Ordinal);
            int end = next >= 0 ? next : snapshot.Length;

            blocks.Add(snapshot[start..end]);
            start = snapshot.IndexOf(RoleEntityHeader, bodyStart, StringComparison.Ordinal);
        }

        return blocks;
    }

    /// <summary>
    /// Mapeos de Role.Code que no deben reaparecer. Otras entidades pueden mapear una columna
    /// Codigo, por lo que solo se inspeccionan los bloques de Role y el índice histórico de Roles.
    /// </summary>
    private static List<string> FindRoleCodeMappings(string snapshot)
    {
        List<string> violations = [];

        if (snapshot.Contains("UX_Roles_Codigo", StringComparison.Ordinal))
        {
            violations.Add("Índice UX_Roles_Codigo");
        }

        foreach (string block in ExtractRoleBlocks(snapshot))
        {
            if (block.Contains("HasColumnName(\"Codigo\")", StringComparison.Ordinal))
            {
                violations.Add("Role mapea una columna Codigo");
            }

            if (block.Contains("Property<string>(\"Code\")", StringComparison.Ordinal))
            {
                violations.Add("Role declara la propiedad Code");
            }
        }

        return violations;
    }

    [Fact]
    public void HistoricalMigration_StillDeclaresCodigoColumn()
    {
        // La migración histórica que creó la tabla no debe editarse.
        string source = ReadMigrationFile("20260727064949_AddUsersRolesAndUserRoles.cs");

        Assert.Contains("Codigo", source, StringComparison.Ordinal);
        Assert.Contains("UX_Roles_Codigo", source, StringComparison.Ordinal);
    }

    private static string ReadMigrationFile(string fileName = MigrationFileName)
    {
        string path = Path.Combine(
            FindSourceDirectory(), "src", "Lyria.Infrastructure",
            "Persistence", "Migrations", fileName);

        Assert.True(File.Exists(path), $"No se encontró la migración en: {path}");

        return File.ReadAllText(path);
    }

    private static string ReadSnapshotFile()
    {
        string path = Path.Combine(
            FindSourceDirectory(), "src", "Lyria.Infrastructure",
            "Persistence", "Migrations", "LyriaDbContextModelSnapshot.cs");

        Assert.True(File.Exists(path), $"No se encontró el snapshot en: {path}");

        return File.ReadAllText(path);
    }

    private static string FindSourceDirectory()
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
}
