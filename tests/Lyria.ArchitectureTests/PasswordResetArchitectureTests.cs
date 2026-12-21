using System.Reflection;
using Lyria.Application.Abstractions.Notifications;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users.PasswordResets;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Lyria.ArchitectureTests;

/// <summary>
/// Protege la entrega 8.2.4 (recuperación y restablecimiento de contraseña): los dos endpoints son anónimos, limitados por IP
/// y no emiten tokens; la contraseña solo cambia por la confirmación transaccional que reutiliza la guarda de cuenta y el
/// invalidador de sesiones; el código usa el generador criptográfico y el hasher existentes con separación de propósito; los
/// límites persistidos se evalúan dentro de la transacción; el envío SMTP nunca ocurre dentro de la transacción.
/// </summary>
public class PasswordResetArchitectureTests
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

    private static string Source(params string[] relative) =>
        File.ReadAllText(Path.Combine([Root, "src", .. relative]));

    /// <summary>El código de producción sin líneas de comentario: las reglas se comprueban sobre el código, no sobre su documentación.</summary>
    private static string Code(string source) =>
        string.Join('\n', source.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static string Handler(string name) =>
        Source("Lyria.Application", "Features", "Authentication", "PasswordReset", name);

    private static string Writer() =>
        Source("Lyria.Infrastructure", "Persistence", "Repositories", "PasswordResetWriter.cs");

    private static MethodInfo[] ControllerActions() =>
        [.. typeof(Api.Controllers.V1.PasswordResetController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)];

    // --- Endpoints ---

    [Theory]
    [InlineData("request", "RequestCode", "LyriaPasswordResetRequestRateLimit")]
    [InlineData("confirm", "Confirm", "LyriaPasswordResetConfirmRateLimit")]
    public void TheEndpoints_AreASingleAnonymousPost_WithTheirOwnIpRateLimit_AndNoIdentifierFromTheClient(
        string template, string actionName, string policy)
    {
        MethodInfo action = Assert.Single(ControllerActions(), m => m.Name == actionName);

        HttpPostAttribute post = Assert.Single(action.GetCustomAttributes<HttpPostAttribute>());
        Assert.Equal(template, post.Template);
        Assert.Equal(policy, Assert.Single(action.GetCustomAttributes<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>()).PolicyName);
        Assert.DoesNotContain(action.GetParameters(), p => p.ParameterType == typeof(Guid));
        Assert.Empty(action.GetCustomAttributes<AuthorizeAttribute>());

        Type controller = typeof(Api.Controllers.V1.PasswordResetController);
        Assert.NotEmpty(controller.GetCustomAttributes<AllowAnonymousAttribute>());
        Assert.Empty(controller.GetCustomAttributes<AuthorizeAttribute>());
        Assert.Equal("api/v1/auth/password-reset", Assert.Single(controller.GetCustomAttributes<RouteAttribute>()).Template);
        Assert.Equal(2, ControllerActions().Length);
    }

    [Fact]
    public void TheEndpointInventory_IsExactlyEightyNine_TheTwoOfTheImageUploadAddedToTheEightySeven()
    {
        int endpoints = ApiAssembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Count(m => m.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>().Any());

        Assert.Equal(89, endpoints);
    }

    [Fact]
    public void TheHandlers_IssueNoTokens_UseNoPersistenceDirectly_AndNeverChangeThePasswordOrTheVersion()
    {
        foreach (string handler in new[] { "RequestPasswordResetCommandHandler.cs", "ConfirmPasswordResetCommandHandler.cs" })
        {
            string source = Handler(handler);

            Assert.DoesNotContain("IAccessTokenService", source, StringComparison.Ordinal);
            Assert.DoesNotContain("IRefreshTokenGenerator", source, StringComparison.Ordinal);
            Assert.DoesNotContain("SaveChangesAsync", source, StringComparison.Ordinal);
            Assert.DoesNotContain("BeginTransaction", source, StringComparison.Ordinal);
            Assert.DoesNotContain("DbContext", source, StringComparison.Ordinal);
            Assert.DoesNotContain(".ChangePasswordHash(", source, StringComparison.Ordinal);
            Assert.DoesNotContain(".ChangeEmail(", source, StringComparison.Ordinal);
            Assert.DoesNotContain("UserSessionInvalidator", source, StringComparison.Ordinal);
            Assert.DoesNotContain("CodeSecret", source, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"\.SecurityVersion\s*=(?!=)", source);
        }
    }

    [Fact]
    public void TheRequestHandler_NeverFailsPublicly_SoNoCauseOfRejectionIsObservable()
    {
        string source = Handler("RequestPasswordResetCommandHandler.cs");

        Assert.DoesNotContain("Result.Failure", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Error.", source, StringComparison.Ordinal);
        Assert.Contains("user.Status != UserStatus.Active || !user.IsEmailVerified", source, StringComparison.Ordinal);
    }

    // --- Escritor transaccional ---

    [Fact]
    public void TheWriter_TakesTheAccountGuardFirst_EvaluatesTheLimitsInsideTheTransaction_AndNeverSendsMail()
    {
        string writer = Code(Writer());

        int request = writer.IndexOf("public async Task<PasswordResetRequestOutcome> RequestAsync", StringComparison.Ordinal);
        int begin = writer.IndexOf("BeginTransactionAsync", request, StringComparison.Ordinal);
        int guard = writer.IndexOf("AccountSecurityGuard.TouchAsync", request, StringComparison.Ordinal);
        int limits = writer.IndexOf("LimitReachedAsync(userId", request, StringComparison.Ordinal);
        int revoke = writer.IndexOf("RevokedAtUtc, now", request, StringComparison.Ordinal);
        int insert = writer.IndexOf(".Add(created)", request, StringComparison.Ordinal);
        int commit = writer.IndexOf("CommitAsync", request, StringComparison.Ordinal);

        Assert.True(request >= 0 && begin < guard && guard < limits && limits < revoke && revoke < insert && insert < commit);

        Assert.DoesNotContain("IEmailSender", writer, StringComparison.Ordinal);
        Assert.DoesNotContain("SendPasswordReset", writer, StringComparison.Ordinal);
        Assert.DoesNotContain("AdminCapacity", writer, StringComparison.Ordinal);
    }

    [Fact]
    public void TheConfirmation_FollowsTheApprovedOrder_AndReusesTheSessionInvalidator()
    {
        string writer = Writer();

        int confirm = writer.IndexOf("public async Task<PasswordResetConfirmationOutcome> ConfirmAsync", StringComparison.Ordinal);
        int begin = writer.IndexOf("BeginTransactionAsync", confirm, StringComparison.Ordinal);
        int guard = writer.IndexOf("AccountSecurityGuard.TouchAsync", confirm, StringComparison.Ordinal);
        int consume = writer.IndexOf("SetProperty(r => r.UsedAtUtc, now)", confirm, StringComparison.Ordinal);
        int revokeOthers = writer.IndexOf("r.Id != requestId", confirm, StringComparison.Ordinal);
        int changeHash = writer.IndexOf("user.ChangePasswordHash(newPasswordHash)", confirm, StringComparison.Ordinal);
        int invalidate = writer.IndexOf("sessionInvalidator.InvalidateAsync(", confirm, StringComparison.Ordinal);
        int audit = writer.IndexOf("SecurityEventTypes.PasswordReset,", confirm, StringComparison.Ordinal);
        int save = writer.IndexOf("SaveChangesAsync", confirm, StringComparison.Ordinal);
        int commit = writer.IndexOf("CommitAsync", confirm, StringComparison.Ordinal);

        Assert.True(confirm >= 0
                    && begin < guard
                    && guard < consume
                    && consume < revokeOthers
                    && revokeOthers < changeHash
                    && changeHash < invalidate
                    && invalidate < audit
                    && audit < save
                    && save < commit);

        // La versión solo la sube el invalidador comun, y la consumicion es una sola sentencia condicionada.
        Assert.DoesNotMatch(@"\.SecurityVersion\s*=(?!=)", writer);
        Assert.Contains("r.SecurityVersion == expectedSecurityVersion", writer, StringComparison.Ordinal);
        Assert.Contains("r.FailedAttempts < maximumFailedAttempts", writer, StringComparison.Ordinal);
        Assert.Contains("r.ExpiresAtUtc > now", writer, StringComparison.Ordinal);
    }

    [Fact]
    public void TheWriter_IsTheOnlyPlaceWhereAResetTouchesThePasswordHash_AndNoOtherCodeConsumesAResetRequest()
    {
        string[] files = [.. Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];

        string[] consumers = [.. files
            .Where(f => File.ReadAllText(f).Contains("PasswordResetRequest>()", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f)!)
            .Order(StringComparer.Ordinal)];

        // Solo el escritor y el repositorio de lectura acceden a la tabla.
        Assert.Equal(["PasswordResetRequestRepository.cs", "PasswordResetWriter.cs"], consumers);
    }

    // --- Criptografía ---

    [Fact]
    public void TheCode_ReusesTheExistingGeneratorAndHasher_WithAPurposeBoundBinding_AndNoNewSecret()
    {
        string request = Handler("RequestPasswordResetCommandHandler.cs");
        string confirm = Handler("ConfirmPasswordResetCommandHandler.cs");
        string binding = Handler("PasswordResetBinding.cs");

        Assert.Contains("codeGenerator.Generate()", request, StringComparison.Ordinal);
        Assert.Contains("codeHasher.ComputeHash(PasswordResetBinding.Bind(user.Id, requestId, user.Email, code))", request, StringComparison.Ordinal);
        Assert.Contains("codeHasher.Matches(", confirm, StringComparison.Ordinal);
        Assert.Contains("PasswordResetBinding.Bind(user.Id, request.Id, user.Email, command.Code)", confirm, StringComparison.Ordinal);
        Assert.DoesNotContain("== command.Code", confirm, StringComparison.Ordinal);
        Assert.DoesNotContain("string.Equals(request.CodeHash", confirm, StringComparison.Ordinal);
        Assert.Contains("password-reset|", binding, StringComparison.Ordinal);
        Assert.Contains("{userId.Value:N}", binding, StringComparison.Ordinal);
        Assert.Contains("{requestId.Value:N}", binding, StringComparison.Ordinal);

        string options = Source("Lyria.Infrastructure", "Security", "PasswordResetOptions.cs");
        Assert.DoesNotContain("Secret", options, StringComparison.Ordinal);
        Assert.DoesNotContain("Password =", options, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePurposeDomains_AreDistinct_AndTheOtherFeaturesKeepTheirOwn()
    {
        string reset = Code(Handler("PasswordResetBinding.cs"));
        string emailChange = Code(Source("Lyria.Application", "Features", "Users", "ChangeOwnEmail", "EmailChangeBinding.cs"));

        Assert.Contains("\"password-reset|", reset.Replace("$\"", "\"", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("email-change|", emailChange, StringComparison.Ordinal);
        Assert.DoesNotContain("email-change|", reset, StringComparison.Ordinal);
        Assert.DoesNotContain("password-reset|", emailChange, StringComparison.Ordinal);
    }

    // --- Entidad y esquema ---

    [Fact]
    public void TheEntity_IsEncapsulated_AndStoresOnlyTheHash()
    {
        Type entity = typeof(PasswordResetRequest);

        Assert.DoesNotContain(entity.GetProperties(), p => p.SetMethod is { IsPublic: true });
        Assert.Equal(64, PasswordResetRequest.CodeHashLength);
        Assert.DoesNotContain(entity.GetProperties(), p => p.Name is "Code" or "PlainCode" or "Email" or "Password" or "NewPassword");
        Assert.Contains(entity.GetProperties(), p => p.Name == nameof(PasswordResetRequest.SecurityVersion));
        Assert.Contains(entity.GetProperties(), p => p.Name == nameof(PasswordResetRequest.FailedAttempts));
    }

    [Fact]
    public void TheConfiguration_ProtectsTheLiveRequest_WithAFilteredUniqueIndex_ChecksAndARestrictForeignKey()
    {
        string source = Source("Lyria.Infrastructure", "Persistence", "Configurations", "PasswordResetRequestConfiguration.cs");

        Assert.Contains("\"RestablecimientosContrasena\"", source, StringComparison.Ordinal);
        Assert.Contains(".IsUnique()", source, StringComparison.Ordinal);
        Assert.Contains("UX_RestablecimientosContrasena_UsuarioId_Vigente", source, StringComparison.Ordinal);
        Assert.Contains("[FechaUso] IS NULL AND [FechaRevocacion] IS NULL", source, StringComparison.Ordinal);
        Assert.Contains("IX_RestablecimientosContrasena_UsuarioId_FechaCreacion", source, StringComparison.Ordinal);
        Assert.Contains("CK_RestablecimientosContrasena_IntentosFallidos", source, StringComparison.Ordinal);
        Assert.Contains("CK_RestablecimientosContrasena_VersionCuentaSolicitud", source, StringComparison.Ordinal);
        Assert.Contains("DeleteBehavior.Restrict", source, StringComparison.Ordinal);
        Assert.Contains("HasMaxLength(PasswordResetRequest.CodeHashLength)", source, StringComparison.Ordinal);
        Assert.Contains("IsUnicode(false)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("VersionSeguridad", source, StringComparison.Ordinal);
    }

    // --- Notificaciones ---

    [Fact]
    public void TheNotifications_NeverCarryPasswords_AndTheNoticeNeverCarriesTheCode()
    {
        string template = Source("Lyria.Infrastructure", "Notifications", "PasswordResetMessageTemplate.cs");
        string notice = template[template.IndexOf("BuildNoticeTextBody", StringComparison.Ordinal)..template.IndexOf("FormatExpiration(DateTime", StringComparison.Ordinal)];

        Assert.DoesNotContain("{code}", notice, StringComparison.Ordinal);
        Assert.DoesNotContain("{safeCode}", notice, StringComparison.Ordinal);
        Assert.DoesNotContain("assword", notice.Replace("contraseña", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);

        MethodInfo[] methods = [.. typeof(IEmailSender).GetMethods().Where(m => m.Name.StartsWith("SendPasswordReset", StringComparison.Ordinal))];

        Assert.Equal(2, methods.Length);
        Assert.DoesNotContain(methods.SelectMany(m => m.GetParameters()), p => p.Name!.Contains("assword", StringComparison.Ordinal));
    }

    [Fact]
    public void TheSecurityEvents_AreRegistered_AndCarryNoSecretsInTheirDetail()
    {
        Assert.Contains(SecurityEventTypes.PasswordResetRequested, SecurityEventTypes.All);
        Assert.Contains(SecurityEventTypes.PasswordReset, SecurityEventTypes.All);

        string writer = Writer();
        string confirm = Handler("ConfirmPasswordResetCommandHandler.cs");

        Assert.DoesNotContain("detail: $\"{", confirm, StringComparison.Ordinal);
        Assert.Contains("detail: $\"previousRequestsRevoked={revoked}\"", writer, StringComparison.Ordinal);
        Assert.Contains("detail: $\"sessionsRevoked={invalidation.RevokedRefreshTokens}\"", writer, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePasswordReset_ReusesTheExistingPolicies_NotACopyOfThem()
    {
        string validator = Handler("ConfirmPasswordResetCommandValidator.cs");

        Assert.Contains("RegisterMobileUserCommandValidator.PasswordMinLength", validator, StringComparison.Ordinal);
        Assert.Contains("RegisterMobileUserCommandValidator.PasswordMaxLength", validator, StringComparison.Ordinal);
        Assert.Contains(typeof(IPasswordHasher), ApplicationAssembly.GetTypes()
            .Single(t => t.Name == "ConfirmPasswordResetCommandHandler").GetConstructors()[0].GetParameters().Select(p => p.ParameterType));
        Assert.Contains(typeof(IPasswordResetWriter), ApplicationAssembly.GetTypes()
            .Single(t => t.Name == "ConfirmPasswordResetCommandHandler").GetConstructors()[0].GetParameters().Select(p => p.ParameterType));
    }
}
