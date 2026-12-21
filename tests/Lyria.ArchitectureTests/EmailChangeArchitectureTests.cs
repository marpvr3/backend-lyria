using System.Reflection;
using Lyria.Application.Abstractions.Notifications;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Errors;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Domain.Users.EmailChanges;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Lyria.ArchitectureTests;

/// <summary>
/// Protege la entrega 8.2.3 (cambio seguro de correo propio): el correo solo cambia por la confirmación transaccional que
/// reutiliza la guarda y el invalidador de sesiones, el camino administrativo sigue contenido mientras escriba el correo sin
/// verificar, el envío SMTP nunca ocurre dentro de la transacción y el secreto del código no se duplica.
/// </summary>
public class EmailChangeArchitectureTests
{
    private static readonly Assembly ApplicationAssembly = typeof(PermissionEvaluator).Assembly;
    private static readonly Assembly ApiAssembly = typeof(Api.Program).Assembly;
    private static readonly string[] Projects = ["Lyria.Domain", "Lyria.Application", "Lyria.Infrastructure", "Lyria.Api"];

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

    private static IEnumerable<string> ProductionFiles() =>
        Projects
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(Root, "src", project), "*.cs", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static MethodInfo[] Actions(string template, Type httpMethod) =>
        [.. ApiAssembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>()
                .Any(a => a.Template == template && a.GetType() == httpMethod))];

    // --- Quién modifica el correo ---

    [Fact]
    public void OnlyTheKnownPaths_ChangeAnEmail()
    {
        string[] plain = ProductionFiles()
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}Lyria.Domain{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && File.ReadAllText(file).Contains(".ChangeEmail(", StringComparison.Ordinal))
            .Select(file => Path.GetFileName(file))
            .Order(StringComparer.Ordinal)
            .ToArray();

        string[] confirmed = ProductionFiles()
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}Lyria.Domain{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && File.ReadAllText(file).Contains(".ConfirmEmailChange(", StringComparison.Ordinal))
            .Select(file => Path.GetFileName(file))
            .Order(StringComparer.Ordinal)
            .ToArray();

        // El comando administrativo CONTENIDO (403 para todos) es el unico que usa la operacion sin verificar; la
        // operacion que deja el correo verificado solo la invoca la confirmacion transaccional.
        Assert.Equal(["ChangeUserEmailCommandHandler.cs"], plain);
        Assert.Equal(["EmailChangeWriter.cs"], confirmed);
    }

    [Fact]
    public void TheLegacyAdministrativeEmailRoute_MustStayContained_WhileItsHandlerWritesTheEmailWithoutTheApprovedFlow()
    {
        string handler = Source("Lyria.Application", "Features", "Users", "ChangeEmail", "ChangeUserEmailCommandHandler.cs");

        bool writesTheEmailDirectly = handler.Contains(".ChangeEmail(", StringComparison.Ordinal);
        bool usesTheApprovedFlow = handler.Contains("IEmailChangeWriter", StringComparison.Ordinal)
                                   || handler.Contains("UserSessionInvalidator", StringComparison.Ordinal);

        MethodInfo[] actions = Actions("{userId:guid}/email", typeof(HttpPatchAttribute));
        MethodInfo action = Assert.Single(actions);

        AuthorizeAttribute[] authorize = [.. action.GetCustomAttributes<AuthorizeAttribute>()];
        bool contained = authorize.Length == 1 && authorize[0].Policy == Api.Authorization.PermissionPolicies.ContainedPolicyName;

        // Deuda tecnica: mientras el handler escriba el correo sin pasar por la solicitud con codigo, la verificacion del
        // nuevo correo y la invalidacion de sesiones, la ruta DEBE seguir contenida. Un tercero (administrador) nunca debe
        // poder cambiar el correo de otra cuenta: habilitarla exige autorizacion expresa y rehacer el handler.
        Assert.True(
            contained || !writesTheEmailDirectly || usesTheApprovedFlow,
            "PATCH users/{userId}/email escribe el correo sin el flujo aprobado: debe conservar Lyria.Contained.");
    }

    // --- Transacción y orden ---

    private static string Section(string source, string startMarker, string? endMarker = null)
    {
        int start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, startMarker);
        int end = endMarker is null ? source.Length : source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);

        return source[start..(end < 0 ? source.Length : end)];
    }

    [Fact]
    public void TheWriter_ConfirmsInTheApprovedOrder_ReusesTheGuardAndTheInvalidator_AndNeverSendsEmail()
    {
        string source = Source("Lyria.Infrastructure", "Persistence", "Repositories", "EmailChangeWriter.cs");
        string confirm = Section(source, "public async Task<EmailChangeConfirmationOutcome> ConfirmAsync", "public async Task RegisterFailedAttemptAsync");

        int transaction = confirm.IndexOf("BeginTransactionAsync(cancellationToken)", StringComparison.Ordinal);
        int guard = confirm.IndexOf("AccountSecurityGuard.TouchAsync(", StringComparison.Ordinal);
        int unique = confirm.IndexOf("EmailInUseByAnotherAsync(userId, newEmail", StringComparison.Ordinal);
        int domain = confirm.IndexOf("user.ConfirmEmailChange(newEmail)", StringComparison.Ordinal);
        int consume = confirm.IndexOf("SetProperty(r => r.UsedAtUtc, now)", StringComparison.Ordinal);
        int invalidate = confirm.IndexOf("sessionInvalidator.InvalidateAsync(", StringComparison.Ordinal);
        int audit = confirm.IndexOf("SecurityEventTypes.EmailChanged", StringComparison.Ordinal);
        int save = confirm.IndexOf("SaveChangesAsync(cancellationToken)", StringComparison.Ordinal);
        int commit = confirm.IndexOf("CommitAsync(cancellationToken)", StringComparison.Ordinal);

        Assert.True(
            0 < transaction && transaction < guard && guard < unique && unique < domain && domain < consume
            && consume < invalidate && invalidate < audit && audit < save && save < commit);

        string request = Section(source, "public async Task<EmailChangeRequestOutcome> RequestAsync", "public async Task<EmailChangeConfirmationOutcome> ConfirmAsync");

        Assert.True(
            request.IndexOf("BeginTransactionAsync(", StringComparison.Ordinal)
            < request.IndexOf("AccountSecurityGuard.TouchAsync(", StringComparison.Ordinal));
        Assert.True(
            request.IndexOf("AccountSecurityGuard.TouchAsync(", StringComparison.Ordinal)
            < request.IndexOf("SaveChangesAsync(cancellationToken)", StringComparison.Ordinal));

        // Sin SMTP dentro de la transaccion, sin la capacidad administrativa y sin una segunda via de subir la version.
        Assert.DoesNotContain("IEmailSender", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Smtp", source, StringComparison.Ordinal);
        Assert.DoesNotContain("IAdministrativeLock", source, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\.SecurityVersion\s*=(?!=)", source);
    }

    [Fact]
    public void TheHandlers_PersistOnlyThroughTheWriter_AndSendEmailOnlyAfterItReturns()
    {
        string request = Source("Lyria.Application", "Features", "Users", "ChangeOwnEmail", "RequestOwnEmailChangeCommandHandler.cs");
        string confirm = Source("Lyria.Application", "Features", "Users", "ChangeOwnEmail", "ConfirmOwnEmailChangeCommandHandler.cs");

        foreach (string source in new[] { request, confirm })
        {
            Assert.DoesNotContain("SaveChangesAsync", source, StringComparison.Ordinal);
            Assert.DoesNotContain("BeginTransaction", source, StringComparison.Ordinal);
            Assert.DoesNotContain("DbContext", source, StringComparison.Ordinal);
            Assert.DoesNotContain(".ChangeEmail(", source, StringComparison.Ordinal);
            Assert.DoesNotContain(".ConfirmEmailChange(", source, StringComparison.Ordinal);
            Assert.DoesNotContain("SecurityVersion =", source, StringComparison.Ordinal);
            Assert.DoesNotContain("CodeSecret", source, StringComparison.Ordinal);
            Assert.Contains("currentUser.SecurityVersion.AcceptedVersion", source, StringComparison.Ordinal);
            Assert.Contains("PermissionCodes.ProfilesUpdateOwn", source, StringComparison.Ordinal);
        }

        Assert.True(
            request.IndexOf("writer.RequestAsync(", StringComparison.Ordinal)
            < request.IndexOf("SendEmailChangeCodeAsync(", StringComparison.Ordinal));
        Assert.True(
            confirm.IndexOf("writer.ConfirmAsync(", StringComparison.Ordinal)
            < confirm.IndexOf("SendEmailChangedNoticeAsync(", StringComparison.Ordinal));

        // El HMAC reutiliza el hasher y el generador existentes (sin secreto ni criptografia nuevos).
        Assert.Contains("codeGenerator.Generate()", request, StringComparison.Ordinal);
        Assert.Contains("codeHasher.ComputeHash(EmailChangeBinding.Bind(", request, StringComparison.Ordinal);
        Assert.Contains("codeHasher.Matches(", confirm, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("RequestOwnEmailChangeCommandHandler")]
    [InlineData("ConfirmOwnEmailChangeCommandHandler")]
    public void TheHandlers_UseTheCurrentUserAndTheEngine_AndIssueNoTokens(string handlerName)
    {
        Type handler = Assert.Single(ApplicationAssembly.GetTypes(), t => t.Name == handlerName);
        Type[] dependencies = [.. handler.GetConstructors()[0].GetParameters().Select(p => p.ParameterType)];

        Assert.Contains(typeof(ICurrentUser), dependencies);
        Assert.Contains(typeof(IPermissionEvaluator), dependencies);
        Assert.Contains(typeof(IEmailChangeWriter), dependencies);
        Assert.Contains(typeof(IEmailSender), dependencies);
        Assert.DoesNotContain(typeof(IAccessTokenService), dependencies);
        Assert.DoesNotContain(typeof(IRefreshTokenGenerator), dependencies);
        Assert.DoesNotContain(typeof(IAuthenticationSessionWriter), dependencies);
    }

    [Theory]
    [InlineData("RequestOwnEmailChangeCommand")]
    [InlineData("ConfirmOwnEmailChangeCommand")]
    public void TheCommands_CarryNoUserOrRequestIdentifier(string commandName)
    {
        Type command = Assert.Single(ApplicationAssembly.GetTypes(), t => t.Name == commandName);

        Assert.DoesNotContain(
            command.GetProperties(),
            p => p.PropertyType == typeof(Guid) || p.PropertyType == typeof(UserId) || p.PropertyType == typeof(EmailChangeRequestId));
    }

    // --- Endpoints ---

    [Theory]
    [InlineData("me/email-change/request", "RequestEmailChange", "LyriaEmailChangeRequestRateLimit")]
    [InlineData("me/email-change/confirm", "ConfirmEmailChange", "LyriaEmailChangeConfirmRateLimit")]
    public void TheEmailChangeEndpoints_AreASinglePost_WithPlainAuthorize_AndTheirOwnRateLimit_AndNoIdentifierFromTheClient(
        string template, string actionName, string policy)
    {
        MethodInfo action = Assert.Single(Actions(template, typeof(HttpPostAttribute)));

        Assert.Equal(actionName, action.Name);
        Assert.Equal("UsersController", action.DeclaringType!.Name);
        Assert.Null(Assert.Single(action.GetCustomAttributes<AuthorizeAttribute>()).Policy);
        Assert.Equal(policy, Assert.Single(action.GetCustomAttributes<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>()).PolicyName);
        Assert.Equal(
            [typeof(CancellationToken).FullName],
            action.GetParameters().Where(p => p.ParameterType == typeof(CancellationToken)).Select(p => p.ParameterType.FullName));
        Assert.DoesNotContain(action.GetParameters(), p => p.ParameterType == typeof(Guid));
        Assert.All(
            action.GetParameters().Where(p => p.ParameterType != typeof(CancellationToken)),
            p => Assert.Contains(p.GetCustomAttributes(), a => a is FromBodyAttribute));
    }

    // --- Entidad y esquema ---

    [Fact]
    public void TheEntity_IsEncapsulated_AndStoresOnlyTheHash()
    {
        Type entity = typeof(EmailChangeRequest);

        Assert.DoesNotContain(entity.GetProperties(), p => p.SetMethod is { IsPublic: true });
        Assert.Equal(64, EmailChangeRequest.CodeHashLength);
        Assert.DoesNotContain(entity.GetProperties(), p => p.Name is "Code" or "PlainCode" or "Email" or "Password");
        Assert.Contains(entity.GetProperties(), p => p.Name == nameof(EmailChangeRequest.SecurityVersion));
        Assert.Contains(entity.GetProperties(), p => p.Name == nameof(EmailChangeRequest.FailedAttempts));
    }

    [Fact]
    public void TheConfiguration_ProtectsTheLiveRequest_WithAFilteredUniqueIndex_AndAnIndexForTheLimits()
    {
        string source = Source("Lyria.Infrastructure", "Persistence", "Configurations", "EmailChangeRequestConfiguration.cs");

        Assert.Contains("\"CambiosCorreo\"", source, StringComparison.Ordinal);
        Assert.Contains(".IsUnique()", source, StringComparison.Ordinal);
        Assert.Contains("[FechaUso] IS NULL AND [FechaRevocacion] IS NULL", source, StringComparison.Ordinal);
        Assert.Contains("IX_CambiosCorreo_UsuarioId_FechaCreacion", source, StringComparison.Ordinal);
        Assert.Contains("DeleteBehavior.Restrict", source, StringComparison.Ordinal);
        Assert.Contains("HasMaxLength(EmailChangeRequest.CodeHashLength)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSecurityEventSchema_IsUnchanged_OnlyNewEventTypesAreAdded()
    {
        Assert.Contains(SecurityEventTypes.EmailChangeRequested, SecurityEventTypes.All);
        Assert.Contains(SecurityEventTypes.EmailChanged, SecurityEventTypes.All);
        Assert.Equal(SecurityEventTypes.All.Count, SecurityEventTypes.All.Distinct(StringComparer.Ordinal).Count());
        Assert.All(SecurityEventTypes.All, type => Assert.True(type.Length <= SecurityEvent.EventTypeMaxLength));
    }

    // --- Correo y secretos ---

    [Fact]
    public void TheSmtpAdapter_IsTheOnlyEmailSender_AndTheContractAddsOnlyTheAuthorizedMethods()
    {
        Type[] implementations = [.. typeof(Infrastructure.DependencyInjection).Assembly.GetTypes()
            .Where(t => typeof(IEmailSender).IsAssignableFrom(t) && t is { IsClass: true, IsAbstract: false })];

        Assert.Equal("SmtpEmailSender", Assert.Single(implementations).Name);
        Assert.Equal(
            [
                "SendEmailChangeCodeAsync",
                "SendEmailChangeRequestedNoticeAsync",
                "SendEmailChangedNoticeAsync",
                "SendEmailVerificationCodeAsync",
                "SendPasswordResetCodeAsync",
                "SendPasswordResetNoticeAsync"
            ],
            [.. typeof(IEmailSender).GetMethods().Select(m => m.Name).Order(StringComparer.Ordinal)]);
    }

    [Fact]
    public void TheEmailChangeCode_ReusesTheExistingSecret_NoCodeOrSecretIsDuplicated()
    {
        string[] files =
        [
            .. ProductionFiles().Where(file => Path.GetFileName(file).StartsWith("EmailChange", StringComparison.Ordinal)
                                               || file.Contains($"{Path.DirectorySeparatorChar}ChangeOwnEmail{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
        ];

        Assert.NotEmpty(files);

        foreach (string file in files)
        {
            string source = File.ReadAllText(file);

            Assert.DoesNotContain("CodeSecret", source, StringComparison.Ordinal);
            Assert.DoesNotContain("HMACSHA256", source, StringComparison.Ordinal);
            Assert.DoesNotContain("RandomNumberGenerator", source, StringComparison.Ordinal);
        }

        // La unica configuracion nueva son politicas con valores por defecto: ningun secreto ni valor sensible.
        string options = Source("Lyria.Infrastructure", "Security", "EmailChangeOptions.cs");

        Assert.DoesNotContain("Secret", options, StringComparison.Ordinal);
        Assert.DoesNotContain("Password", options, StringComparison.Ordinal);
    }

    [Fact]
    public void TheCodeIsGeneratedWithTheCryptographicSource_AndComparedInConstantTime()
    {
        string generator = Source("Lyria.Infrastructure", "Security", "EmailVerificationCodeGenerator.cs");
        string hasher = Source("Lyria.Infrastructure", "Security", "EmailVerificationCodeHasher.cs");

        Assert.Contains("RandomNumberGenerator.GetInt32(", generator, StringComparison.Ordinal);
        Assert.DoesNotContain("new Random", generator, StringComparison.Ordinal);
        Assert.Contains("CryptographicOperations.FixedTimeEquals(", hasher, StringComparison.Ordinal);
        Assert.Contains("HMACSHA256.HashData(", hasher, StringComparison.Ordinal);

        // El cambio de correo no compara codigos por su cuenta: solo a traves del hasher existente.
        string confirm = Source("Lyria.Application", "Features", "Users", "ChangeOwnEmail", "ConfirmOwnEmailChangeCommandHandler.cs");

        Assert.DoesNotContain("== command.Code", confirm, StringComparison.Ordinal);
        Assert.DoesNotContain("string.Equals(request.CodeHash", confirm, StringComparison.Ordinal);
    }

    [Fact]
    public void TheNewErrorTypes_AreAppendedAtTheEnd_SoExistingOrdinalsDoNotChange()
    {
        Assert.Equal(0, (int)ErrorType.Validation);
        Assert.Equal(4, (int)ErrorType.Failure);
        Assert.Equal(5, (int)ErrorType.Unauthorized);
        Assert.Equal(6, (int)ErrorType.TooManyRequests);
        Assert.Equal(7, (int)ErrorType.Unavailable);
    }

    [Fact]
    public void ThePersistedRequestLimits_AreEvaluatedInsideTheWriterTransaction_AfterTheAccountGuard_NotInTheHandler()
    {
        string writer = Source("Lyria.Infrastructure", "Persistence", "Repositories", "EmailChangeWriter.cs");
        string request = Source("Lyria.Application", "Features", "Users", "ChangeOwnEmail", "RequestOwnEmailChangeCommandHandler.cs");

        int requestMethod = writer.IndexOf("public async Task<EmailChangeRequestOutcome> RequestAsync", StringComparison.Ordinal);
        int guard = writer.IndexOf("AccountSecurityGuard.TouchAsync", requestMethod, StringComparison.Ordinal);
        int limits = writer.IndexOf("LimitReachedAsync(userId", requestMethod, StringComparison.Ordinal);
        int begin = writer.IndexOf("BeginTransactionAsync", requestMethod, StringComparison.Ordinal);
        int insert = writer.IndexOf(".Add(created)", requestMethod, StringComparison.Ordinal);

        Assert.True(requestMethod >= 0 && begin < guard && guard < limits && limits < insert);

        // El manejador ya no decide los limites con una lectura previa (era comprobar-y-escribir fuera de la transaccion).
        Assert.DoesNotContain("GetLastCreatedAtUtcAsync", request, StringComparison.Ordinal);
        Assert.DoesNotContain("CountCreatedSinceAsync", request, StringComparison.Ordinal);
        Assert.DoesNotContain("RequestCooldownSeconds", request, StringComparison.Ordinal);
    }

    [Fact]
    public void TheCodeBinding_IncludesTheRequestId_AndThePreventiveNotice_GoesToTheCurrentAddressWithoutTheCode()
    {
        string binding = Source("Lyria.Application", "Features", "Users", "ChangeOwnEmail", "EmailChangeBinding.cs");
        string request = Source("Lyria.Application", "Features", "Users", "ChangeOwnEmail", "RequestOwnEmailChangeCommandHandler.cs");
        string confirm = Source("Lyria.Application", "Features", "Users", "ChangeOwnEmail", "ConfirmOwnEmailChangeCommandHandler.cs");
        string template = Source("Lyria.Infrastructure", "Notifications", "EmailChangeMessageTemplate.cs");

        Assert.Contains("{requestId.Value:N}", binding, StringComparison.Ordinal);
        Assert.Contains("EmailChangeBinding.Bind(userId.Value, requestId,", request, StringComparison.Ordinal);
        Assert.Contains("EmailChangeBinding.Bind(userId.Value, request.Id,", confirm, StringComparison.Ordinal);

        // Aviso preventivo antes del codigo, al correo ACTUAL, sin pasar el codigo.
        int notice = request.IndexOf("SendEmailChangeRequestedNoticeAsync(", StringComparison.Ordinal);
        int code = request.IndexOf("SendEmailChangeCodeAsync(", StringComparison.Ordinal);

        Assert.True(notice > 0 && notice < code);
        Assert.Contains("user.Email, user.Name, EmailChangeBinding.Mask(newEmail)", request, StringComparison.Ordinal);

        string requestedNotice = template[template.IndexOf("BuildRequestedNoticeTextBody", StringComparison.Ordinal)..template.IndexOf("BuildCodeTextBody", StringComparison.Ordinal)];

        Assert.DoesNotContain("{code}", requestedNotice, StringComparison.Ordinal);
        Assert.DoesNotContain("{safeCode}", requestedNotice, StringComparison.Ordinal);
        Assert.DoesNotContain("string code", requestedNotice, StringComparison.Ordinal);
    }
}
