using System.Reflection;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Users;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Lyria.ArchitectureTests;

/// <summary>
/// Protege la entrega 8.2.1: la versión de seguridad solo la modifica el mecanismo transaccional común, toda
/// suspensión o eliminación lo utiliza, y todo camino que acepta un access token pasa por el motor que la compara.
/// </summary>
public class SecurityVersionArchitectureTests
{
    private static readonly Assembly ApplicationAssembly = typeof(PermissionEvaluator).Assembly;
    private static readonly Assembly ApiAssembly = typeof(Api.Program).Assembly;

    private static string Root => FindRoot();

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

    private static readonly string[] Projects = ["Lyria.Domain", "Lyria.Application", "Lyria.Infrastructure", "Lyria.Api"];

    private static IEnumerable<string> ProductionFiles() =>
        Projects
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(Root, "src", project), "*.cs", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    // --- Quién escribe la versión ---

    [Fact]
    public void TheVersion_HasNoPublicSetter()
    {
        PropertyInfo property = typeof(User).GetProperty(nameof(User.SecurityVersion))!;

        Assert.False(property.SetMethod is { IsPublic: true });
    }

    [Fact]
    public void OnlyTheCommonMechanism_IncrementsTheVersion()
    {
        string[] writers = [.. ProductionFiles()
            .Where(file => File.ReadAllText(file).Contains("SetProperty(user => user.SecurityVersion", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)!];

        // UserSessionInvalidator incrementa; AccountSecurityGuard (compartida por login, rotacion y cambio de contrasena)
        // solo la «toca» (asigna la misma version).
        Assert.Equal(["AccountSecurityGuard.cs", "UserSessionInvalidator.cs"], writers);

        string guard = File.ReadAllText(Path.Combine(
            Root, "src", "Lyria.Infrastructure", "Persistence", "Repositories", "AccountSecurityGuard.cs"));

        Assert.Contains("SetProperty(user => user.SecurityVersion, user => user.SecurityVersion)", guard, StringComparison.Ordinal);
        Assert.DoesNotContain("SecurityVersion + 1", guard, StringComparison.Ordinal);

        string invalidator = File.ReadAllText(Path.Combine(
            Root, "src", "Lyria.Infrastructure", "Persistence", "Administration", "UserSessionInvalidator.cs"));

        Assert.Contains("user.SecurityVersion + 1", invalidator, StringComparison.Ordinal);
        Assert.Contains("user.SecurityVersion < int.MaxValue", invalidator, StringComparison.Ordinal);
    }

    [Fact]
    public void NoOtherCode_AssignsTheVersion_NorWritesTheColumnByRawSql()
    {
        foreach (string file in ProductionFiles())
        {
            string source = File.ReadAllText(file);
            string name = Path.GetFileName(file);

            Assert.False(
                System.Text.RegularExpressions.Regex.IsMatch(source, @"\buser\.SecurityVersion\s*=(?!=)"),
                $"{name} asigna la version de seguridad de un usuario.");

            if (name != "UserConfiguration.cs")
            {
                Assert.DoesNotContain("VersionSeguridad", source, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void TheInvalidator_IsInternalToInfrastructure_AndRequiresAnOpenTransaction()
    {
        Type invalidator = Assert.Single(
            typeof(Infrastructure.DependencyInjection).Assembly.GetTypes(), t => t.Name == "UserSessionInvalidator");

        Assert.False(invalidator.IsPublic);

        string source = File.ReadAllText(Path.Combine(
            Root, "src", "Lyria.Infrastructure", "Persistence", "Administration", "UserSessionInvalidator.cs"));

        Assert.Contains("CurrentTransaction is null", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SaveChangesAsync(", source, StringComparison.Ordinal);
    }

    // --- Quién usa el mecanismo ---

    [Fact]
    public void TheOnlyCodeThatChangesTheStatusOfAnAccount_IsTheAdministrativeWriter_AndTheEmailConfirmation()
    {
        string[] callers = [.. ProductionFiles()
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}Lyria.Domain{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && File.ReadAllText(file).Contains(".ChangeStatus(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)!];

        Assert.Equal(["AdministrativeWriter.cs", "ConfirmEmailVerificationCommandHandler.cs"], callers);
    }

    [Fact]
    public void Suspending_OrDeleting_GoesThroughTheCommonMechanism_InsideTheAdministrativeTransaction()
    {
        string writer = File.ReadAllText(Path.Combine(
            Root, "src", "Lyria.Infrastructure", "Persistence", "Administration", "AdministrativeWriter.cs"));

        Assert.Contains("sessionInvalidator.InvalidateAsync", writer, StringComparison.Ordinal);
        Assert.Contains("UserStatus.Suspended or UserStatus.Deleted", writer, StringComparison.Ordinal);

        // El orden: cambio de estado, invalidacion y despues la comprobacion del ultimo administrador (que guarda).
        Assert.True(
            writer.IndexOf("user.ChangeStatus(newStatus)", StringComparison.Ordinal)
            < writer.IndexOf("sessionInvalidator.InvalidateAsync", StringComparison.Ordinal));
    }

    [Fact]
    public void TheEmailConfirmation_OnlyMovesFromUnverifiedToActive_SoItNeedsNoInvalidation()
    {
        string source = File.ReadAllText(Path.Combine(
            Root, "src", "Lyria.Application", "Features", "EmailVerifications", "Confirm", "ConfirmEmailVerificationCommandHandler.cs"));

        Assert.Contains("user.ChangeStatus(UserStatus.Active)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("UserStatus.Suspended", source, StringComparison.Ordinal);
        Assert.DoesNotContain("UserStatus.Deleted", source, StringComparison.Ordinal);
    }

    // --- Emisión ---

    [Fact]
    public void EveryAccessTokenIssued_CarriesTheCurrentVersionOfTheAccount_AndOnlyLoginAndRefreshIssueThem()
    {
        string[] issuers = [.. ProductionFiles()
            .Where(file => File.ReadAllText(file).Contains("accessTokenService.Issue(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)!];

        Assert.Equal(["LoginCommandHandler.cs", "RefreshAuthenticationCommandHandler.cs"], issuers);

        foreach (string handler in new[] { "Login/LoginCommandHandler.cs", "Refresh/RefreshAuthenticationCommandHandler.cs" })
        {
            string source = File.ReadAllText(Path.Combine(
                Root, "src", "Lyria.Application", "Features", "Authentication", handler));

            Assert.Contains("accessTokenService.Issue(user.Id, user.SecurityVersion)", source, StringComparison.Ordinal);
            Assert.Contains("SessionWriteOutcome.Committed", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheJwt_CarriesOnlyTheVersionClaimAsNewData_NeverRolesNorPermissions()
    {
        string source = File.ReadAllText(Path.Combine(
            Root, "src", "Lyria.Infrastructure", "Security", "JwtAccessTokenService.cs"));

        Assert.Contains("[SecurityVersionPolicy.ClaimName] = securityVersion", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ClaimTypes.Role", source, StringComparison.Ordinal);
        Assert.DoesNotContain("[\"role", source, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[\"permission", source, StringComparison.OrdinalIgnoreCase);
    }

    // --- Todo camino que acepta un access token compara la versión ---

    [Fact]
    public void TheEvaluator_ComparesTheVersion_InEveryDecision()
    {
        string source = File.ReadAllText(Path.Combine(
            Root, "src", "Lyria.Application", "Common", "Authorization", "PermissionEvaluator.cs"));

        Assert.Equal(2, System.Text.RegularExpressions.Regex.Count(source, @"if \(!IsAuthenticAndCurrent\(user\)\)"));
        Assert.DoesNotContain("if (!user.IsActive)", source, StringComparison.Ordinal);
        Assert.Contains("currentUser.SecurityVersion.Accepts(user.SecurityVersion)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyOneImplementationOfCurrentUser_Exists_AndItIsTheOneThatReadsTheClaim()
    {
        Type[] implementations = [.. ApiAssembly.GetTypes()
            .Concat(typeof(Infrastructure.DependencyInjection).Assembly.GetTypes())
            .Concat(ApplicationAssembly.GetTypes())
            .Where(t => typeof(ICurrentUser).IsAssignableFrom(t) && t.IsClass)];

        Assert.Equal("CurrentUser", Assert.Single(implementations).Name);
    }

    [Fact]
    public void EveryApplicationTypeThatDependsOnTheIdentity_GoesThroughTheEvaluator()
    {
        foreach (Type type in ApplicationAssembly.GetTypes().Where(t => t.IsClass && !t.IsAbstract))
        {
            ConstructorInfo[] constructors = type.GetConstructors();

            if (constructors.Length == 0 || !constructors[0].GetParameters().Any(p => p.ParameterType == typeof(ICurrentUser)))
            {
                continue;
            }

            if (type.Name is "PermissionEvaluator" or "AccessAudit")
            {
                continue;
            }

            bool usesEvaluator = constructors[0].GetParameters().Any(p => p.ParameterType == typeof(IPermissionEvaluator));
            Type? message = type.GetInterfaces()
                .Where(i => i.IsGenericType && i.GetGenericArguments().Length > 0)
                .Select(i => i.GetGenericArguments()[0])
                .FirstOrDefault(argument => argument.Name.EndsWith("Command", StringComparison.Ordinal)
                                            || argument.Name.EndsWith("Query", StringComparison.Ordinal));
            bool protectedByTheBehavior = message is not null && typeof(IAuthorizedRequest).IsAssignableFrom(message);

            Assert.True(
                usesEvaluator || protectedByTheBehavior,
                $"{type.Name} depende de la identidad sin pasar por el evaluador ni por el Behavior.");
        }
    }

    [Fact]
    public void EveryEndpointWithPlainAuthorize_IsCoveredByTheBehaviorOrByTheEvaluatorInItsHandler()
    {
        // [Authorize] sin política no consulta nada en el Gate: la comprobación de la versión la hace el Behavior
        // (mensaje IAuthorizedRequest) o el propio manejador con el evaluador (/me). La lista es exacta.
        string[] plain = [.. ApiAssembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>().Any())
                .Where(m => m.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
                                .Concat(t.GetCustomAttributes<AuthorizeAttribute>(inherit: true))
                                .Any(a => a.Policy is null))
                .Select(m => $"{t.Name}.{m.Name}"))
            .Order(StringComparer.Ordinal)];

        Assert.Equal(
            [
                "UserRestrictionsController.Assign", "UserRestrictionsController.GetById",
                "UserRestrictionsController.GetByUserId", "UserRestrictionsController.Remove",
                "UserRestrictionsController.Update", "UsersController.ChangeCurrentPassword", "UsersController.ConfirmEmailChange",
                "UsersController.GetById", "UsersController.GetCurrent", "UsersController.GetCurrentRestrictions",
                "UsersController.RequestEmailChange", "UsersController.Update"
            ],
            plain);

        foreach (string messageName in new[]
                 {
                     "AssignRestrictionToUserCommand", "GetUserRestrictionByIdQuery", "GetUserRestrictionsQuery",
                     "RemoveRestrictionFromUserCommand", "UpdateUserRestrictionCommand", "GetUserByIdQuery",
                     "UpdateUserCommand"
                 })
        {
            Type message = Assert.Single(ApplicationAssembly.GetTypes(), t => t.Name == messageName);

            Assert.True(typeof(IAuthorizedRequest).IsAssignableFrom(message), messageName);
        }

        foreach (string handlerName in new[]
                 {
                     "GetCurrentUserQueryHandler", "GetCurrentUserRestrictionsQueryHandler", "ChangeOwnPasswordCommandHandler",
                     "RequestOwnEmailChangeCommandHandler", "ConfirmOwnEmailChangeCommandHandler"
                 })
        {
            Type handler = Assert.Single(ApplicationAssembly.GetTypes(), t => t.Name == handlerName);

            Assert.Contains(
                handler.GetConstructors()[0].GetParameters(), p => p.ParameterType == typeof(IPermissionEvaluator));
        }
    }

    [Fact]
    public void Logout_DoesNotAcceptAnAccessToken_ItOnlyReceivesTheRefreshTokenInTheBody()
    {
        Type logout = Assert.Single(ApplicationAssembly.GetTypes(), t => t.Name == "LogoutCommandHandler");

        Assert.DoesNotContain(logout.GetConstructors()[0].GetParameters(), p => p.ParameterType == typeof(ICurrentUser));
    }

    // --- Migración incorporada (cierre de la entrega 8.2.1) ---

    private static string MigrationsDirectory =>
        Path.Combine(Root, "src", "Lyria.Infrastructure", "Persistence", "Migrations");

    [Fact]
    public void TheSecurityVersionMigration_IsFollowedOnlyByTheApprovedEmailChangeAndPasswordResetMigrations_AndTheirIdsOrderAfterThePreviousOnes()
    {
        string[] migrations = [.. Directory.EnumerateFiles(MigrationsDirectory, "*.cs")
            .Select(Path.GetFileName)
            .Where(name => name is not null && char.IsDigit(name[0])
                           && !name.EndsWith(".Designer.cs", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)!];

        // Tras la de la version de seguridad solo existen las dos migraciones aprobadas: cambio de correo (8.2.3) y
        // restablecimiento de contrasena (8.2.4).
        // Carga de imágenes: tras ellas solo existe la migración de metadatos de almacenamiento (AddImageStorageMetadata).
        Assert.Equal("20261221021117_AddImageStorageMetadata.cs", migrations[^1]);
        Assert.Equal("20261219090619_AddPasswordResetRequests.cs", migrations[^2]);
        Assert.Equal("20261216162620_AddEmailChangeRequests.cs", migrations[^3]);
        Assert.Equal("20261215232343_AddSecurityVersionToUsers.cs", migrations[^4]);
        Assert.Equal("20261214170125_AddAuthorizationPermissions.cs", migrations[^5]);
    }

    [Fact]
    public void TheSecurityVersionMigration_OnlyAddsTheColumnAndTheCheck_NothingDestructiveInUp()
    {
        string source = File.ReadAllText(Path.Combine(MigrationsDirectory, "20261215232343_AddSecurityVersionToUsers.cs"));
        string up = source[source.IndexOf("void Up(", StringComparison.Ordinal)..source.IndexOf("void Down(", StringComparison.Ordinal)];

        Assert.Equal(2, System.Text.RegularExpressions.Regex.Count(up, @"migrationBuilder\."));
        Assert.Contains("migrationBuilder.AddColumn<int>", up, StringComparison.Ordinal);
        Assert.Contains("name: \"VersionSeguridad\"", up, StringComparison.Ordinal);
        Assert.Contains("defaultValue: 0", up, StringComparison.Ordinal);
        Assert.Contains("nullable: false", up, StringComparison.Ordinal);
        Assert.Contains("migrationBuilder.AddCheckConstraint", up, StringComparison.Ordinal);
        Assert.Contains("[VersionSeguridad] >= 0", up, StringComparison.Ordinal);

        foreach (string forbidden in new[] { "Drop", "CreateTable", "CreateIndex", "Sql(", "RenameColumn", "AlterColumn" })
        {
            Assert.DoesNotContain(forbidden, up, StringComparison.Ordinal);
        }
    }

    // --- Coordinación de la concurrencia (inspección del código; no sustituye la validación en SQL Server) ---

    private static string Source(params string[] relative) => File.ReadAllText(Path.Combine([Root, "src", .. relative]));

    [Fact]
    public void LoginAndRotation_TakeTheUserRowFirst_BeforeAnyWriteOnRefreshTokens()
    {
        string writer = Source("Lyria.Infrastructure", "Persistence", "Repositories", "AuthenticationSessionWriter.cs");

        foreach (string method in new[] { "CompleteLoginAsync", "RotateAsync" })
        {
            string body = writer[writer.IndexOf($"Task<SessionWriteOutcome> {method}(", StringComparison.Ordinal)..];
            int guard = body.IndexOf("TouchCurrentAccountAsync(", StringComparison.Ordinal);
            int tokenWrite = body.IndexOf("Set<UserRefreshToken>()", StringComparison.Ordinal);

            Assert.True(guard >= 0 && tokenWrite > guard, $"{method}: la guarda de la fila del usuario debe ir primero.");
        }

        Assert.Contains("touched == 1", Source("Lyria.Infrastructure", "Persistence", "Repositories", "AccountSecurityGuard.cs"), StringComparison.Ordinal);
        Assert.Contains("revoked != 1", writer, StringComparison.Ordinal);
        Assert.Contains("BeginTransactionAsync(cancellationToken)", writer, StringComparison.Ordinal);
        Assert.Contains("CreateExecutionStrategy()", writer, StringComparison.Ordinal);
    }

    [Fact]
    public void TheInvalidator_RaisesTheVersionFirst_ThenRevokesTheTokens_ThenRecordsTheEvent_OnTheSameContext()
    {
        string source = Source("Lyria.Infrastructure", "Persistence", "Administration", "UserSessionInvalidator.cs");

        int version = source.IndexOf("user.SecurityVersion + 1", StringComparison.Ordinal);
        int tokens = source.IndexOf("Set<UserRefreshToken>()", StringComparison.Ordinal);
        int audit = source.IndexOf("SecurityEventTypes.SessionsRevoked", StringComparison.Ordinal);

        Assert.True(version > 0 && tokens > version && audit > tokens);
        Assert.Contains("token.UserId == userId && token.RevokedAtUtc == null", source, StringComparison.Ordinal);
        Assert.DoesNotContain(".Take(", source, StringComparison.Ordinal);
        Assert.DoesNotContain(".Skip(", source, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyTheAdministrativePath_UsesTheGlobalAdminLock_TheAuthenticationPathNever()
    {
        string[] withLock = [.. ProductionFiles()
            .Where(file => File.ReadAllText(file).Contains("IAdministrativeLock", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)!];

        Assert.DoesNotContain("AuthenticationSessionWriter.cs", withLock);
        Assert.DoesNotContain("UserSessionInvalidator.cs", withLock);
        Assert.DoesNotContain("LoginCommandHandler.cs", withLock);
        Assert.DoesNotContain("RefreshAuthenticationCommandHandler.cs", withLock);
    }

    [Fact]
    public void BulkRevocationOfRefreshTokens_ExistsOnlyInTheInvalidator_AndTheOtherWritersAreSingleTokenConditional()
    {
        string[] bulkWriters = [.. ProductionFiles()
            .Where(file => File.ReadAllText(file).Contains("SetProperty(token => token.RevokedAtUtc", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)!];

        Assert.Equal(["AuthenticationSessionWriter.cs", "UserSessionInvalidator.cs"], bulkWriters);

        string writer = Source("Lyria.Infrastructure", "Persistence", "Repositories", "AuthenticationSessionWriter.cs");

        Assert.Contains("token.Id == revokedSession.Id && token.RevokedAtUtc == null", writer, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSecurityVersionIsNeverDecreased_NorSetToAnArbitraryValue()
    {
        foreach (string file in ProductionFiles())
        {
            string source = File.ReadAllText(file);
            string name = Path.GetFileName(file);

            Assert.DoesNotContain("SecurityVersion - 1", source, StringComparison.Ordinal);
            Assert.DoesNotContain("SecurityVersion -= ", source, StringComparison.Ordinal);
            Assert.DoesNotContain("SecurityVersion--", source, StringComparison.Ordinal);

            if (name is not ("UserSessionInvalidator.cs" or "AccountSecurityGuard.cs"))
            {
                Assert.DoesNotContain("SetProperty(user => user.SecurityVersion", source, StringComparison.Ordinal);
            }
        }
    }

    // --- Entrega 8.2.2: cambio de contraseña propio ---

    [Fact]
    public void ThePasswordChange_RunsGuardThenHashThenCommonInvalidatorThenAuditThenSave_InOneTransaction()
    {
        string source = Source("Lyria.Infrastructure", "Persistence", "Repositories", "PasswordChangeWriter.cs");

        int transaction = source.IndexOf("BeginTransactionAsync(cancellationToken)", StringComparison.Ordinal);
        int guard = source.IndexOf("AccountSecurityGuard.TouchAsync(", StringComparison.Ordinal);
        int hash = source.IndexOf("user.ChangePasswordHash(newPasswordHash)", StringComparison.Ordinal);
        int invalidate = source.IndexOf("sessionInvalidator.InvalidateAsync(", StringComparison.Ordinal);
        int audit = source.IndexOf("SecurityEventTypes.PasswordChanged", StringComparison.Ordinal);
        int save = source.IndexOf("SaveChangesAsync(cancellationToken)", StringComparison.Ordinal);
        int commit = source.IndexOf("CommitAsync(cancellationToken)", StringComparison.Ordinal);

        Assert.True(0 < transaction && transaction < guard && guard < hash && hash < invalidate
                    && invalidate < audit && audit < save && save < commit);
        Assert.Contains("expectedPasswordHash", source, StringComparison.Ordinal);
        Assert.Contains("RollbackAsync(cancellationToken)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("IAdministrativeLock", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SetProperty", source, StringComparison.Ordinal);
        Assert.DoesNotContain("RevokedAtUtc", source, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyTheKnownPaths_ChangeAPasswordHash()
    {
        string[] callers = [.. ProductionFiles()
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}Lyria.Domain{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && File.ReadAllText(file).Contains(".ChangePasswordHash(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)!];

        // Rehash del login (protegido por la guarda de version), el comando administrativo CONTENIDO (403 para todos),
        // el cambio propio y el restablecimiento (8.2.4): estos dos escritores son los unicos que cambian el hash e
        // invalidan sesiones en la misma transaccion.
        Assert.Equal(
            [
                "ChangeUserPasswordCommandHandler.cs",
                "LoginCommandHandler.cs",
                "PasswordChangeWriter.cs",
                "PasswordResetWriter.cs"
            ],
            callers);
    }

    [Fact]
    public void RateLimitPolicies_PerEndpoint_AreExactlyTheApprovedOnes_AndTheirLimitsAreUnchanged()
    {
        (string Action, string Policy)[] actual = [.. ApiAssembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .SelectMany(m => m.GetCustomAttributes<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>()
                .Select(a => ($"{m.DeclaringType!.Name}.{m.Name}", a.PolicyName ?? string.Empty)))
            .Order()];

        (string Action, string Policy)[] approved =
        [
            ("AuthenticationController.Login", "LyriaAuthenticationRateLimit"),
            ("AuthenticationController.Refresh", "LyriaAuthenticationRateLimit"),
            ("BranchImagesController.Upload", "LyriaImageUploadRateLimit"),
            ("EmailVerificationController.Confirm", "LyriaEmailVerificationConfirmRateLimit"),
            ("EstablishmentsController.UploadLogo", "LyriaImageUploadRateLimit"),
            ("EmailVerificationController.Resend", "LyriaEmailVerificationResendRateLimit"),
            ("PasswordResetController.Confirm", "LyriaPasswordResetConfirmRateLimit"),
            ("PasswordResetController.RequestCode", "LyriaPasswordResetRequestRateLimit"),
            ("UsersController.ChangeCurrentPassword", "LyriaPasswordChangeRateLimit"),
            ("UsersController.ConfirmEmailChange", "LyriaEmailChangeConfirmRateLimit"),
            ("UsersController.RequestEmailChange", "LyriaEmailChangeRequestRateLimit")
        ];

        // El registro movil y el resto de endpoints no tienen limitador: no se anade ni se retira ninguno.
        Assert.Equal(approved.Order(), actual);

        var authentication = new Api.Extensions.AuthenticationRateLimitOptions();
        var resend = new Api.Extensions.EmailVerificationResendRateLimitOptions();
        var confirm = new Api.Extensions.EmailVerificationConfirmRateLimitOptions();
        var passwordChange = new Api.Extensions.PasswordChangeRateLimitOptions();
        var emailChangeRequest = new Api.Extensions.EmailChangeRequestRateLimitOptions();
        var emailChangeConfirm = new Api.Extensions.EmailChangeConfirmRateLimitOptions();
        var passwordResetRequest = new Api.Extensions.PasswordResetRequestRateLimitOptions();
        var passwordResetConfirm = new Api.Extensions.PasswordResetConfirmRateLimitOptions();
        var imageUpload = new Api.Extensions.ImageUploadRateLimitOptions();

        Assert.Equal((10, 60), (authentication.PermitLimit, authentication.WindowSeconds));
        Assert.Equal((3, 900), (resend.PermitLimit, resend.WindowSeconds));
        Assert.Equal((10, 900), (confirm.PermitLimit, confirm.WindowSeconds));
        Assert.Equal((5, 900), (passwordChange.PermitLimit, passwordChange.WindowSeconds));
        Assert.Equal((3, 900), (emailChangeRequest.PermitLimit, emailChangeRequest.WindowSeconds));
        Assert.Equal((10, 900), (emailChangeConfirm.PermitLimit, emailChangeConfirm.WindowSeconds));
        Assert.Equal((5, 900), (passwordResetRequest.PermitLimit, passwordResetRequest.WindowSeconds));
        Assert.Equal((10, 900), (passwordResetConfirm.PermitLimit, passwordResetConfirm.WindowSeconds));
        Assert.Equal((10, 900), (imageUpload.PermitLimit, imageUpload.WindowSeconds));

        // Las politicas de cambio de contrasena y de correo propios (3) y la de carga de imagenes particionan por la
        // persona autenticada; las demas siguen por IP.
        string source = Source("Lyria.Api", "Extensions", "RateLimitingExtensions.cs");

        Assert.Equal(4, System.Text.RegularExpressions.Regex.Count(source, "ResolveAuthenticatedPartitionKey\\(httpContext\\)"));
    }

    [Fact]
    public void TheLegacyAdministrativePasswordRoute_MustStayContained_WhileItsHandlerWritesTheHashWithoutInvalidatingSessions()
    {
        string handler = Source("Lyria.Application", "Features", "Users", "ChangePassword", "ChangeUserPasswordCommandHandler.cs");

        bool writesTheHashDirectly = handler.Contains(".ChangePasswordHash(", StringComparison.Ordinal);
        bool invalidatesSessions = handler.Contains("IPasswordChangeWriter", StringComparison.Ordinal)
                                   || handler.Contains("UserSessionInvalidator", StringComparison.Ordinal);

        MethodInfo[] actions = [.. ApiAssembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttributes<HttpPatchAttribute>().Any(a => a.Template == "{userId:guid}/password"))];

        MethodInfo action = Assert.Single(actions);

        AuthorizeAttribute[] authorize = [.. action.GetCustomAttributes<AuthorizeAttribute>()];
        bool contained = authorize.Length == 1 && authorize[0].Policy == Api.Authorization.PermissionPolicies.ContainedPolicyName;

        // Deuda tecnica: mientras el handler escriba el hash sin invalidar sesiones, la ruta DEBE seguir contenida.
        // Habilitarla exige antes rehacer el handler sobre UserSessionInvalidator (version, revocacion y auditoria en una
        // transaccion) y una autorizacion especifica aprobada; ver account-security-design.md.
        Assert.True(
            contained || !writesTheHashDirectly || invalidatesSessions,
            "PATCH users/{userId}/password escribe el hash sin invalidar sesiones: debe conservar Lyria.Contained.");
    }

    [Fact]
    public void TheOwnPasswordHandler_UsesTheCurrentUserAndTheEngine_PersistsOnlyThroughTheWriter_AndIssuesNoTokens()
    {
        Type handler = Assert.Single(ApplicationAssembly.GetTypes(), t => t.Name == "ChangeOwnPasswordCommandHandler");
        Type[] dependencies = [.. handler.GetConstructors()[0].GetParameters().Select(p => p.ParameterType)];

        Assert.Contains(typeof(ICurrentUser), dependencies);
        Assert.Contains(typeof(IPermissionEvaluator), dependencies);
        Assert.Contains(typeof(Application.Abstractions.Persistence.IPasswordChangeWriter), dependencies);
        Assert.DoesNotContain(typeof(IAccessTokenService), dependencies);
        Assert.DoesNotContain(typeof(IRefreshTokenGenerator), dependencies);
        Assert.DoesNotContain(typeof(Application.Abstractions.Persistence.IAuthenticationSessionWriter), dependencies);

        string source = Source("Lyria.Application", "Features", "Users", "ChangeOwnPassword", "ChangeOwnPasswordCommandHandler.cs");

        Assert.DoesNotContain("ChangePasswordHash", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SaveChangesAsync", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SecurityVersion =", source, StringComparison.Ordinal);
        Assert.Contains("currentUser.SecurityVersion.AcceptedVersion", source, StringComparison.Ordinal);
        Assert.Contains("PermissionCodes.ProfilesUpdateOwn", source, StringComparison.Ordinal);

        Type command = Assert.Single(ApplicationAssembly.GetTypes(), t => t.Name == "ChangeOwnPasswordCommand");

        Assert.DoesNotContain(command.GetProperties(), p => p.PropertyType == typeof(Guid) || p.PropertyType == typeof(UserId));
    }

    [Fact]
    public void TheOwnPasswordEndpoint_IsASinglePatchOnMe_WithPlainAuthorize_AndItsOwnRateLimit_AndNoUserIdFromTheClient()
    {
        MethodInfo[] actions = [.. ApiAssembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>()
                .Any(a => a.Template == "me/password"))];

        MethodInfo action = Assert.Single(actions);

        Assert.Equal("PATCH", Assert.Single(action.GetCustomAttributes<HttpPatchAttribute>()).HttpMethods.Single());
        Assert.Contains(action.GetCustomAttributes<AuthorizeAttribute>(), a => a.Policy is null);
        Assert.Equal(
            "LyriaPasswordChangeRateLimit",
            Assert.Single(action.GetCustomAttributes<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>()).PolicyName);
        Assert.DoesNotContain(action.GetParameters(), p => p.ParameterType == typeof(Guid));

        Type request = Assert.Single(ApiAssembly.GetTypes(), t => t.Name == "ChangeOwnPasswordRequest");

        Assert.Equal(["CurrentPassword", "NewPassword"], request.GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ThePasswordRateLimit_PartitionsByTheValidatedPrincipal_NeverByClientControlledHeaders_AndIsNotGlobal()
    {
        string source = Source("Lyria.Api", "Extensions", "RateLimitingExtensions.cs");

        Assert.Contains("ResolveAuthenticatedPartitionKey(httpContext)", source, StringComparison.Ordinal);
        Assert.Contains("httpContext.User.Identity is { IsAuthenticated: true }", source, StringComparison.Ordinal);
        Assert.DoesNotContain("X-Forwarded-For", source.Replace("<b>No</b> se particiona por\n    /// <c>X-Forwarded-For</c>", string.Empty, StringComparison.Ordinal)
            .Replace("<c>X-Forwarded-For</c>", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("Request.Headers", source, StringComparison.Ordinal);
        Assert.DoesNotContain("GlobalLimiter", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePasswordChangedEvent_IsAControlledType()
    {
        Assert.Contains(Domain.SecurityEvents.SecurityEventTypes.PasswordChanged, Domain.SecurityEvents.SecurityEventTypes.All);
    }
}
