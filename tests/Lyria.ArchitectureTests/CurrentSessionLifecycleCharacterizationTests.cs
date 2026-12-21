using System.Reflection;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Common.Authorization;
using Xunit;

namespace Lyria.ArchitectureTests;

/// <summary>
/// CARACTERIZACIÓN del ciclo de vida de sesiones. Entrega 8.1: hechos del código. Entrega 8.2.1: se SUSTITUYEN las
/// garantías que dejaron de ser ciertas (revocar todas las sesiones, efecto de suspender o eliminar) por las nuevas, sin
/// eliminar cobertura; las que siguen siendo ciertas (cambio de contraseña y de correo no tocan sesiones) se conservan
/// hasta la entrega 8.2.2 (<c>docs/architecture/account-security-design.md</c>).
/// </summary>
public class CurrentSessionLifecycleCharacterizationTests
{
    private static readonly Assembly ApplicationAssembly = typeof(PermissionEvaluator).Assembly;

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

    private static Type Handler(string name) =>
        Assert.Single(ApplicationAssembly.GetTypes(), t => t.Name == name);

    private static Type[] Dependencies(string handlerName) =>
        [.. Assert.Single(Handler(handlerName).GetConstructors()).GetParameters().Select(p => p.ParameterType)];

    [Fact]
    public void NoPublicContractRevokesAllTheSessions_OnlyTheInternalInvalidatorDoes()
    {
        // Sustituye a «no hay forma de revocar todas las sesiones»: ahora existe, pero solo como mecanismo interno
        // de Infrastructure (UserSessionInvalidator); los contratos publicos siguen revocando un token a la vez.
        Type invalidator = Assert.Single(
            typeof(Infrastructure.DependencyInjection).Assembly.GetTypes(), t => t.Name == "UserSessionInvalidator");
        Assert.False(invalidator.IsPublic);

        string[] repository = [.. typeof(IUserRefreshTokenRepository).GetMethods().Select(m => m.Name)];
        string[] writer = [.. typeof(IAuthenticationSessionWriter).GetMethods().Select(m => m.Name)];

        Assert.Equal(["GetByTokenHashAsync"], repository);
        Assert.Equal(["CompleteLoginAsync", "RevokeAsync", "RotateAsync"], writer.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ChangingThePassword_OrTheEmail_DoesNotTouchSessionsNorTokens()
    {
        foreach (string handler in new[] { "ChangeUserPasswordCommandHandler", "ChangeUserEmailCommandHandler" })
        {
            Type[] dependencies = Dependencies(handler);

            Assert.DoesNotContain(typeof(IUserRefreshTokenRepository), dependencies);
            Assert.DoesNotContain(typeof(IAuthenticationSessionWriter), dependencies);
        }
    }

    [Fact]
    public void SuspendingOrDeletingAUser_InvalidatesTheSessions_AndRefreshStillRejectsNonActiveAccounts()
    {
        // Sustituye a «suspender o eliminar no revoca refresh tokens» (8.1): desde la 8.2.1 los revoca y sube la version.
        string writer = File.ReadAllText(Path.Combine(
            Root, "src", "Lyria.Infrastructure", "Persistence", "Administration", "AdministrativeWriter.cs"));
        string refresh = File.ReadAllText(Path.Combine(
            Root, "src", "Lyria.Application", "Features", "Authentication", "Refresh", "RefreshAuthenticationCommandHandler.cs"));

        Assert.Contains("sessionInvalidator.InvalidateAsync", writer, StringComparison.Ordinal);
        Assert.Contains("AuthenticationPolicy.AllowsAuthentication(user.Status)", refresh, StringComparison.Ordinal);
    }

    [Fact]
    public void TheAccessTokenValidation_DoesNotConsultTheSessionNorTheUser()
    {
        string source = File.ReadAllText(Path.Combine(
            Root, "src", "Lyria.Api", "Extensions", "AuthenticationExtensions.cs"));

        // Solo valida firma, emisor, audiencia y vigencia: no hay eventos que consulten la base de datos.
        Assert.DoesNotContain("OnTokenValidated", source, StringComparison.Ordinal);
        Assert.DoesNotContain("IUserRefreshTokenRepository", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TheAccountStateIsCheckedOnEveryProtectedRequest_ByTheAuthorizationEngine_NotByTheJwt()
    {
        string evaluator = File.ReadAllText(Path.Combine(
            Root, "src", "Lyria.Application", "Common", "Authorization", "PermissionEvaluator.cs"));

        Assert.Contains("IAuthorizationReadService", evaluator, StringComparison.Ordinal);
        Assert.Contains("IsActive", evaluator, StringComparison.Ordinal);
    }
}
