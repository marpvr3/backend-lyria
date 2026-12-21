using System.Reflection;
using System.Text.RegularExpressions;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Results;
using Xunit;

namespace Lyria.ArchitectureTests;

/// <summary>
/// Protege las decisiones de la entrega 5 (ADR-024): todas las operaciones que otorgan o reducen
/// privilegios pasan por un único ejecutor transaccional con bloqueo común, el bloqueo es
/// <c>sp_getapplock</c> con propietario Transaction y espera finita, nada de esto está conectado
/// todavía a un endpoint, y el procedimiento de aprovisionamiento no contiene datos reales.
/// </summary>
public partial class AdministrativeGuardsArchitectureTests
{
    private static readonly Assembly ApplicationAssembly = typeof(PermissionEvaluator).Assembly;
    private static readonly Assembly InfrastructureAssembly = typeof(Infrastructure.DependencyInjection).Assembly;

    private static string Root => FindRoot();

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine([Root, .. parts]));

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

    private static IEnumerable<string> SourceFiles(string project) =>
        Directory.EnumerateFiles(Path.Combine(Root, "src", project), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    // --- Capas ---

    [Fact]
    public void TheAdministrativeWriterContract_LivesInApplication_AndEveryOperationReturnsAResult()
    {
        Type contract = typeof(IAdministrativeWriter);

        Assert.True(contract.IsInterface);
        Assert.Equal(ApplicationAssembly, contract.Assembly);
        Assert.Equal(7, contract.GetMethods().Length);
        Assert.All(contract.GetMethods(), method =>
        {
            Type returned = method.ReturnType;
            Assert.True(returned.IsGenericType && returned.GetGenericTypeDefinition() == typeof(Task<>));
            Type inner = returned.GetGenericArguments()[0];
            Assert.True(typeof(Result).IsAssignableFrom(inner), $"{method.Name} no devuelve un Result.");
        });
    }

    [Fact]
    public void TheCoordinationTypes_AreInternalToInfrastructure()
    {
        string[] names =
        [
            "AdministrativeWriter", "AdministrativeOperationRunner", "SqlServerAdministrativeLock",
            "IAdministrativeLock", "SecurityEventRecorder", "AdministratorCapacityQuery"
        ];

        foreach (string name in names)
        {
            Type type = Assert.Single(
                InfrastructureAssembly.GetTypes(),
                candidate => candidate.Name == name);

            Assert.False(type.IsPublic, $"{name} no debe ser público.");
        }
    }

    [Fact]
    public void TheAuditTypes_DoNotDependOnSecretsOrAuthenticationServices()
    {
        Type[] forbidden =
        [
            typeof(IPasswordHasher), typeof(IAccessTokenService), typeof(IRefreshTokenGenerator)
        ];

        foreach (Type audited in new[] { typeof(AccessAudit), typeof(SecurityEventThrottle) })
        {
            foreach (ConstructorInfo constructor in audited.GetConstructors())
            {
                Assert.DoesNotContain(
                    constructor.GetParameters().Select(p => p.ParameterType),
                    parameter => forbidden.Contains(parameter));
            }
        }
    }

    [Fact]
    public void ASecurityEventDraft_CannotBeMutated_AndItsConstructorIsPrivate()
    {
        Type draft = typeof(SecurityEventDraft);

        Assert.Empty(draft.GetConstructors(BindingFlags.Public | BindingFlags.Instance));
        Assert.All(
            draft.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.Name != "EqualityContract"),
            property => Assert.True(
                property.SetMethod is null || property.SetMethod.ReturnParameter.GetRequiredCustomModifiers()
                    .Any(m => m.Name == "IsExternalInit"),
                $"{property.Name} no debe poder modificarse."));
    }

    // --- Un único camino transaccional ---

    [Fact]
    public void EveryWriterOperation_GoesThroughTheSharedRunner()
    {
        string writer = Read("src", "Lyria.Infrastructure", "Persistence", "Administration", "AdministrativeWriter.cs");

        Assert.Equal(7, Regex.Count(writer, @"runner\.RunAsync"));
        Assert.DoesNotContain("BeginTransaction", writer, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateExecutionStrategy", writer, StringComparison.Ordinal);
        Assert.DoesNotContain("AcquireAsync", writer, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyTheRunner_OpensTheAdministrativeTransaction_AndTakesTheExclusiveLockFirst()
    {
        string runner = Read("src", "Lyria.Infrastructure", "Persistence", "Administration", "AdministrativeOperationRunner.cs");

        Assert.Contains("CreateExecutionStrategy", runner, StringComparison.Ordinal);
        Assert.Contains("BeginTransactionAsync", runner, StringComparison.Ordinal);
        Assert.Contains("AdministrativeLockMode.Exclusive", runner, StringComparison.Ordinal);

        int lockIndex = runner.IndexOf("administrativeLock.AcquireAsync", StringComparison.Ordinal);
        int grantsIndex = runner.IndexOf("GetUserGrantsAsync", StringComparison.Ordinal);

        Assert.True(lockIndex >= 0 && grantsIndex > lockIndex, "El bloqueo debe adquirirse antes de leer las concesiones.");
    }

    [Fact]
    public void TheDeniedEvent_IsRecordedAfterTheRollback_WithAnIndependentContext()
    {
        string runner = Read("src", "Lyria.Infrastructure", "Persistence", "Administration", "AdministrativeOperationRunner.cs");
        string recorder = Read("src", "Lyria.Infrastructure", "Persistence", "Administration", "SecurityEventRecorder.cs");

        Assert.True(
            runner.IndexOf("RollbackAsync", StringComparison.Ordinal)
            < runner.IndexOf("recorder.RecordAsync(afterRollback", StringComparison.Ordinal));
        Assert.Contains("new LyriaDbContext(options, timeProvider)", recorder, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMobileRegistrationWriter_TakesASharedLock_AndChecksTheRolePermissionsInsideTheTransaction()
    {
        string writer = Read("src", "Lyria.Infrastructure", "Persistence", "Repositories", "MobileRegistrationWriter.cs");

        Assert.Contains("AdministrativeLockMode.Shared", writer, StringComparison.Ordinal);
        Assert.Contains("RolePermission", writer, StringComparison.Ordinal);
        Assert.True(
            writer.IndexOf("AcquireSharedLockAsync(cancellationToken)", StringComparison.Ordinal)
            < writer.IndexOf("AddAsync(user", StringComparison.Ordinal));
    }

    // --- sp_getapplock ---

    [Fact]
    public void Only_TheLockClass_UsesSpGetAppLock_WithATransactionOwnerAndAFiniteTimeout()
    {
        string[] users = [.. SourceFiles("Lyria.Infrastructure")
            .Concat(SourceFiles("Lyria.Application"))
            .Concat(SourceFiles("Lyria.Api"))
            .Where(file => File.ReadAllText(file).Contains("sp_getapplock", StringComparison.Ordinal))
            .Select(Path.GetFileName)!];

        // Además del bloqueo administrativo existe un único bloqueo más, el de la galería de imágenes de una
        // sede. Es otro recurso, con otro propósito y sin relación con los privilegios: se declara aquí para
        // que ningún otro archivo pueda usar sp_getapplock sin pasar por una revisión.
        Assert.Equal(["AdministrativeLock.cs", "BranchGalleryLock.cs"], users);

        string source = Read("src", "Lyria.Infrastructure", "Persistence", "Administration", "AdministrativeLock.cs");

        Assert.Contains("@LockOwner = 'Transaction'", source, StringComparison.Ordinal);
        Assert.DoesNotContain("'Session'", source, StringComparison.Ordinal);
        Assert.DoesNotContain("@LockTimeout = -1", source, StringComparison.Ordinal);
        Assert.Contains("@LockTimeout = @Timeout", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TheGalleryLock_IsAnIndependentResource_WithAFiniteTimeout_ThatNeverTouchesTheAdministrativeOne()
    {
        string source = Read("src", "Lyria.Infrastructure", "Persistence", "Administration", "BranchGalleryLock.cs");

        // Propietario de sesión: la carga de imágenes no abre una transacción explícita, y SQL Server libera
        // los bloqueos de sesión al restablecer la conexión.
        Assert.Contains("@LockOwner = 'Session'", source, StringComparison.Ordinal);
        Assert.Contains("@LockTimeout = @Timeout", source, StringComparison.Ordinal);
        Assert.DoesNotContain("@LockTimeout = -1", source, StringComparison.Ordinal);
        Assert.Contains("Lyria.BranchGallery:", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Lyria.AdminCapacity", source, StringComparison.Ordinal);
        Assert.DoesNotContain("AdministrativeLockMode", source, StringComparison.Ordinal);

        // El bloqueo administrativo no sabe nada de galerías.
        string admin = Read("src", "Lyria.Infrastructure", "Persistence", "Administration", "AdministrativeLock.cs");
        Assert.DoesNotContain("BranchGallery", admin, StringComparison.Ordinal);
    }

    // --- Nada conectado todavía ---

    [Fact]
    public void TheAdministrativeWriter_IsUsedExactlyByTheFiveAuthorizedHandlers_AndByNoController()
    {
        // Sustituye a la garantia temporal de la entrega 5 («ningun handler lo usa todavia»).
        string[] expected =
        [
            "AssignRoleToUserCommandHandler", "ChangeUserStatusCommandHandler", "FinalizeUserRoleCommandHandler",
            "SetRoleActiveStatusCommandHandler", "SetUserRoleActiveStatusCommandHandler"
        ];

        string[] handlers = [.. SourceFiles("Lyria.Application")
            .Where(file => file.Contains($"{Path.DirectorySeparatorChar}Features{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(file => File.ReadAllText(file).Contains("IAdministrativeWriter", StringComparison.Ordinal))
            .Select(file => Path.GetFileNameWithoutExtension(file))
            .Order(StringComparer.Ordinal)];

        Assert.Equal(expected, handlers);
        Assert.DoesNotContain(
            SourceFiles("Lyria.Api"),
            file => File.ReadAllText(file).Contains("IAdministrativeWriter", StringComparison.Ordinal));
    }

    [Fact]
    public void TheAuthorizeDeclarations_AreExactlyThoseOfTheTwentyOneEndpointsAndTheTwoOwnOnes()
    {
        string[] controllers = [.. Directory.EnumerateFiles(
            Path.Combine(Root, "src", "Lyria.Api", "Controllers"), "*.cs", SearchOption.AllDirectories)];

        // Users: /me, /me/restrictions y /me/password (3) + GetById y Update (2) + 3 contenidas + List y ChangeStatus (2) = 9;
        // UserRestrictions, UserRoles y Roles: una declaracion de clase cada uno (12 en la entrega 6). Entrega 7: 44 mas
        // (catalogos, establecimientos, sedes y contenido, incluidas las lecturas contenidas). Total: 56. Entrega 8.2.2: +1 (PATCH /users/me/password) = 57.
        // Entrega 8.2.3: +2 (POST /users/me/email-change/request y /confirm) = 59.
        // Carga de imágenes: +2 (POST /branches/{id}/images/upload y PUT /establishments/{id}/logo) = 61.
        // Los publicos, autenticacion, verificacion y registro movil no declaran nada.
        Assert.Equal(61, controllers.Sum(file => Regex.Count(File.ReadAllText(file), @"\[Authorize\b")));
    }

    [Fact]
    public void ThereAreNoMigrationsBeyondAddImageStorageMetadata_WhichFollowsAddPasswordResetRequests_AddEmailChangeRequests_AddSecurityVersionToUsers_AndAddAuthorizationPermissions()
    {
        string[] migrations = [.. Directory.EnumerateFiles(
                Path.Combine(Root, "src", "Lyria.Infrastructure", "Persistence", "Migrations"), "*.cs")
            .Select(Path.GetFileName)
            .Where(name => name is not null && char.IsDigit(name[0])
                           && !name.EndsWith(".Designer.cs", StringComparison.Ordinal)
                           && !name.StartsWith("LyriaDbContextModelSnapshot", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)!];

        // Entrega 8.2.1: la migracion posterior a la de permisos es la de la version de seguridad. Entrega 8.2.3: la unica
        // posterior a esa es la del cambio de correo (CambiosCorreo). No hay ninguna mas y el orden se conserva.
        // Cierre del backend: la ultima es la de restablecimiento de contrasena (RestablecimientosContrasena); el resto del
        // orden se conserva y no hay ninguna posterior.
        // Carga de imágenes: la última es la de metadatos de almacenamiento (AddImageStorageMetadata); el orden anterior se conserva.
        Assert.EndsWith("_AddImageStorageMetadata.cs", migrations[^1], StringComparison.Ordinal);
        Assert.EndsWith("_AddPasswordResetRequests.cs", migrations[^2], StringComparison.Ordinal);
        Assert.EndsWith("_AddEmailChangeRequests.cs", migrations[^3], StringComparison.Ordinal);
        Assert.EndsWith("_AddSecurityVersionToUsers.cs", migrations[^4], StringComparison.Ordinal);
        Assert.EndsWith("_AddAuthorizationPermissions.cs", migrations[^5], StringComparison.Ordinal);
    }

    // --- Procedimiento de aprovisionamiento (análisis del texto; NO se ejecuta) ---

    private static string Script => Read("docs", "operations", "provision-initial-admin.sql");

    [Fact]
    public void TheProvisioningScript_UsesTheCommonLock_AndATransaction()
    {
        Assert.Contains("sp_getapplock", Script, StringComparison.Ordinal);
        Assert.Contains("@LockOwner = 'Transaction'", Script, StringComparison.Ordinal);
        Assert.Contains("'Exclusive'", Script, StringComparison.Ordinal);
        Assert.Contains("@LockResource   sysname = N'Lyria.AdminCapacity'", Script, StringComparison.Ordinal);
        Assert.Contains("BEGIN TRANSACTION", Script, StringComparison.Ordinal);
        Assert.Contains("COMMIT TRANSACTION", Script, StringComparison.Ordinal);
        Assert.Contains("ROLLBACK", Script, StringComparison.Ordinal);
        Assert.Contains("SET XACT_ABORT ON", Script, StringComparison.Ordinal);
        Assert.Contains("@LockTimeout = 10000", Script, StringComparison.Ordinal);
    }

    [Fact]
    public void TheProvisioningScript_IsDryRunByDefault_AndNeedsAnExplicitConfirmation()
    {
        Assert.Contains("@Execute             bit              = 0", Script, StringComparison.Ordinal);
        Assert.Contains("@ConfirmEmail", Script, StringComparison.Ordinal);
        Assert.Contains("@ConfirmationCode", Script, StringComparison.Ordinal);
        Assert.Contains("IF @Execute = 0", Script, StringComparison.Ordinal);
    }

    [Fact]
    public void TheProvisioningScript_ContainsNoRealEmailsNorIdentifiers_OnlyOperatorPlaceholders()
    {
        Assert.DoesNotMatch(@"[A-Za-z0-9._-]+@[A-Za-z0-9-]+\.[A-Za-z]{2,}", Script);
        Assert.DoesNotMatch(
            @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", Script);
        Assert.Contains("<correo-del-administrador>", Script, StringComparison.Ordinal);
        Assert.Contains("<nombre-del-rol-nuevo>", Script, StringComparison.Ordinal);
        Assert.Contains("@MobileDefaultRoleId", Script, StringComparison.Ordinal);
    }

    [Fact]
    public void TheProvisioningScript_WritesOnlyTheAuthorizedTables_AndNeverDeletesOrAltersSchema()
    {
        string[] targets = [.. InsertTarget().Matches(Script).Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal)];

        Assert.Equal(["EventosSeguridad", "RolPermisos", "Roles", "UsuarioRoles"], targets);
        Assert.DoesNotMatch(@"(?im)^\s*(DELETE|DROP|TRUNCATE|ALTER|UPDATE|MERGE)\b", Script);
    }

    [Fact]
    public void TheProvisioningScript_GrantsExactlyTheThreeApprovedPermissions_WithAProvisioningGlobalAssignment()
    {
        Assert.Contains("'admin:manage-users', 'admin:manage-roles', 'admin:assign-roles'", Script, StringComparison.Ordinal);
        Assert.DoesNotContain("admin:manage-catalogs", Script, StringComparison.Ordinal);
        Assert.Contains("'Global', NULL, NULL, 1", Script, StringComparison.Ordinal);
        Assert.Contains("'Provisioning'", Script, StringComparison.Ordinal);
        Assert.Contains("NULL, NULL, 'Provisioning'", Script, StringComparison.Ordinal);
        Assert.Contains("SUSER_SNAME()", Script, StringComparison.Ordinal);
        Assert.Contains("'AdminProvisioned'", Script, StringComparison.Ordinal);
    }

    [Fact]
    public void TheProvisioningScript_ValidatesUserRoleMobileRoleAndAdministratorsBeforeWriting()
    {
        int firstInsert = Script.IndexOf("INSERT INTO", StringComparison.Ordinal);

        foreach (string check in new[]
                 {
                     "El usuario no esta en estado Active", "El correo del usuario no esta verificado",
                     "Ya existe un rol con ese nombre", "rol predeterminado del registro movil",
                     "Ya existen administradores efectivos", "Comprobacion posterior fallida"
                 })
        {
            Assert.Contains(check, Script, StringComparison.Ordinal);
        }

        Assert.True(Script.IndexOf("El usuario no esta en estado Active", StringComparison.Ordinal) < firstInsert);
        Assert.True(Script.IndexOf("Ya existen administradores efectivos", StringComparison.Ordinal) < firstInsert);
        Assert.True(Script.IndexOf("rol predeterminado del registro movil", StringComparison.Ordinal) < firstInsert);
        Assert.True(Script.IndexOf("Comprobacion posterior fallida", StringComparison.Ordinal) > firstInsert);
    }

    [GeneratedRegex(@"INSERT INTO \[(\w+)\]")]
    private static partial Regex InsertTarget();
}
