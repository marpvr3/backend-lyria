using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Behaviors;
using Lyria.Domain.Permissions;
using Mediator;
using Xunit;

namespace Lyria.ArchitectureTests;

/// <summary>
/// Protege las decisiones de ADR-024 sobre el motor de autorización: permisos evaluados en el
/// backend, sin roles ni permisos en el JWT, sin nombres de rol, sin política global, sin caché
/// entre solicitudes y con las capas respetando la dirección de dependencias.
/// </summary>
public class AuthorizationEngineArchitectureTests
{
    private static readonly Assembly ApplicationAssembly = typeof(PermissionEvaluator).Assembly;
    private static readonly Assembly ApiAssembly = typeof(Api.Program).Assembly;
    private static readonly Assembly InfrastructureAssembly = typeof(Infrastructure.DependencyInjection).Assembly;

    // --- Capas ---

    [Fact]
    public void TheEvaluatorContract_LivesInApplication_AsAnInterface()
    {
        Assert.True(typeof(IPermissionEvaluator).IsInterface);
        Assert.Equal(ApplicationAssembly, typeof(IPermissionEvaluator).Assembly);
        Assert.True(typeof(IAuthorizationReadService).IsInterface);
        Assert.Equal(ApplicationAssembly, typeof(IAuthorizationReadService).Assembly);
    }

    [Fact]
    public void TheEvaluator_DependsOnlyOnTheIdentityAndTheReadAbstraction()
    {
        ConstructorInfo constructor = Assert.Single(typeof(PermissionEvaluator).GetConstructors());

        Assert.Equal(
            [typeof(ICurrentUser), typeof(IAuthorizationReadService)],
            constructor.GetParameters().Select(p => p.ParameterType));
    }

    [Fact]
    public void TheEvaluator_HoldsNoStaticState_AndNoCrossRequestCache()
    {
        FieldInfo[] staticFields = [.. typeof(PermissionEvaluator)
            .GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)];

        Assert.Empty(staticFields);

        foreach (FieldInfo field in typeof(PermissionEvaluator)
                     .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            Assert.DoesNotContain("Cache", field.FieldType.Name, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void AuthorizationBehavior_IsAMediatorPipelineBehavior_ForAnyMessage()
    {
        Type behavior = typeof(AuthorizationBehavior<,>);

        Assert.Contains(
            behavior.GetInterfaces(),
            i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IPipelineBehavior<,>));
        Assert.Equal(ApplicationAssembly, behavior.Assembly);
    }

    [Fact]
    public void TheGate_LivesInApi_AndDependsOnApplicationNotOnInfrastructure()
    {
        Type handler = ApiAssembly.GetType("Lyria.Api.Authorization.PermissionAuthorizationHandler")!;

        Assert.NotNull(handler);

        Type[] parameters = [.. Assert.Single(handler.GetConstructors())
            .GetParameters().Select(p => p.ParameterType)];

        Assert.Contains(typeof(IPermissionEvaluator), parameters);
        Assert.DoesNotContain(parameters, t => t.Assembly == InfrastructureAssembly);
    }

    [Fact]
    public void ThePureRules_AreStatic_InDomain()
    {
        Type rules = typeof(PermissionGrantRules);

        Assert.True(rules.IsAbstract && rules.IsSealed, "PermissionGrantRules debe ser una clase estática.");
        Assert.Equal(typeof(PermissionCatalog).Assembly, rules.Assembly);
    }

    // --- Registro ---

    [Fact]
    public void TheEvaluator_IsRegisteredAsScoped_AndAuthorizationRunsBeforeValidation()
    {
        string source = ReadSourceFile("src", "Lyria.Application", "DependencyInjection.cs");

        Assert.Contains("AddScoped<IPermissionEvaluator, PermissionEvaluator>()", source, StringComparison.Ordinal);

        int authorization = source.IndexOf("typeof(AuthorizationBehavior<,>)", StringComparison.Ordinal);
        int validation = source.IndexOf("typeof(ValidationBehavior<,>)", StringComparison.Ordinal);

        Assert.True(authorization >= 0 && validation >= 0);
        Assert.True(authorization < validation);
    }

    [Fact]
    public void TheReadService_IsRegisteredAsScoped_InInfrastructure()
    {
        string source = ReadSourceFile("src", "Lyria.Infrastructure", "DependencyInjection.cs");

        Assert.Contains(
            "AddScoped<IAuthorizationReadService, AuthorizationReadService>()",
            source,
            StringComparison.Ordinal);
    }

    // --- Sin roles, sin política global, sin caché ---

    [Fact]
    public void NoProductionCode_DefinesAGlobalAuthorizationPolicy()
    {
        foreach (string path in ProductionSourceFiles())
        {
            string source = File.ReadAllText(path);

            Assert.DoesNotContain("FallbackPolicy", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NoProductionCode_AuthorizesByRoleName()
    {
        Regex roleBased = new(
            @"IsInRole\(|\[Authorize\([^)]*Roles\s*=|RequireRole\(|AuthorizeRoles|ClaimTypes\.Role",
            RegexOptions.CultureInvariant);

        foreach (string path in ProductionSourceFiles())
        {
            Assert.False(
                roleBased.IsMatch(File.ReadAllText(path)),
                $"Autorización basada en roles en {Path.GetFileName(path)}.");
        }
    }

    [Fact]
    public void TheAuthorizationEngine_NeverReadsRoleNames()
    {
        string[] files =
        [
            .. SourceFilesIn("src", "Lyria.Application", "Common", "Authorization"),
            Path.Combine(SourceDirectory(), "src", "Lyria.Application", "Common", "Behaviors", "AuthorizationBehavior.cs"),
            .. SourceFilesIn("src", "Lyria.Api", "Authorization"),
            Path.Combine(SourceDirectory(), "src", "Lyria.Infrastructure", "Persistence", "ReadServices", "AuthorizationReadService.cs"),
            .. SourceFilesIn("src", "Lyria.Domain", "Permissions")
        ];

        Assert.NotEmpty(files);

        foreach (string path in files)
        {
            string source = File.ReadAllText(path);

            Assert.DoesNotMatch(@"\b[rR]ole\.Name\b|\bRoleName\b|\.Name\s*==", source);
        }
    }

    [Fact]
    public void NoProductionCode_UsesACrossRequestCache()
    {
        Regex cache = new(
            @"IMemoryCache|MemoryCache|IDistributedCache|StackExchange\.Redis|ConcurrentDictionary<[^>]*Grant",
            RegexOptions.CultureInvariant);

        foreach (string path in ProductionSourceFiles())
        {
            Assert.False(
                cache.IsMatch(File.ReadAllText(path)),
                $"Caché entre solicitudes en {Path.GetFileName(path)}.");
        }
    }

    // --- JWT y configuración ---

    [Fact]
    public void TheAccessToken_CarriesNeitherRolesNorPermissions()
    {
        string source = ReadSourceFile(
            "src", "Lyria.Infrastructure", "Security", "JwtAccessTokenService.cs");

        Assert.DoesNotMatch(@"(?i)ClaimTypes\.Role|""role""|""roles""|""permissions?""|""perm""|PermissionCatalog|PermissionCodes", source);
    }

    [Fact]
    public void TheAppSettings_DoNotDeclareAdministratorIdentifiers()
    {
        foreach (string file in new[] { "appsettings.json", "appsettings.Development.json" })
        {
            string path = Path.Combine(SourceDirectory(), "src", "Lyria.Api", file);

            if (!File.Exists(path))
            {
                continue;
            }

            using JsonDocument document = JsonDocument.Parse(
                File.ReadAllText(path),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

            // Solo se examinan los nombres de las claves, nunca sus valores.
            foreach (string name in PropertyNames(document.RootElement))
            {
                Assert.DoesNotContain("admin", name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("superuser", name, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void ThePermissionEngine_DoesNotLogSecrets()
    {
        string source = ReadSourceFile(
            "src", "Lyria.Application", "Common", "Authorization", "AuthorizationLog.cs");

        string[] messages = [.. Regex.Matches(source, @"Message\s*=\s*""([^""]*)""")
            .Select(m => m.Groups[1].Value)];

        Assert.NotEmpty(messages);

        foreach (string message in messages)
        {
            Assert.DoesNotMatch(@"(?i)token|contraseña|password|secret|código de verificación|correo", message);
        }
    }

    // --- Políticas ---

    [Fact]
    public void EveryPolicyNameUsedByAnEndpoint_IsAPermissionOfTheCatalog()
    {
        Regex literal = new(@"Policy\s*=\s*""([^""]+)""", RegexOptions.CultureInvariant);
        Regex constant = new(@"Policy\s*=\s*PermissionCodes\.(\w+)", RegexOptions.CultureInvariant);
        string[] codes = [.. typeof(PermissionCodes).GetFields()
            .Where(f => f.IsLiteral).Select(f => f.Name)];

        foreach (string path in SourceFilesIn("src", "Lyria.Api", "Controllers"))
        {
            string source = File.ReadAllText(path);

            foreach (Match match in literal.Matches(source))
            {
                Assert.True(
                    PermissionCatalog.Contains(match.Groups[1].Value),
                    $"Política desconocida '{match.Groups[1].Value}' en {Path.GetFileName(path)}.");
            }

            foreach (Match match in constant.Matches(source))
            {
                Assert.Contains(match.Groups[1].Value, codes);
            }
        }
    }

    // --- Utilidades ---

    private static IEnumerable<string> PropertyNames(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in element.EnumerateObject())
            {
                yield return property.Name;

                foreach (string nested in PropertyNames(property.Value))
                {
                    yield return nested;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                foreach (string nested in PropertyNames(item))
                {
                    yield return nested;
                }
            }
        }
    }

    private static string[] ProductionSourceFiles() =>
    [
        .. Directory.EnumerateFiles(
                Path.Combine(SourceDirectory(), "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !path.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
    ];

    private static string[] SourceFilesIn(params string[] segments)
    {
        string directory = Path.Combine([SourceDirectory(), .. segments]);

        Assert.True(Directory.Exists(directory), $"No se encontró el directorio: {directory}");

        return [.. Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)];
    }

    private static string ReadSourceFile(params string[] segments)
    {
        string path = Path.Combine([SourceDirectory(), .. segments]);

        Assert.True(File.Exists(path), $"No se encontró el archivo: {path}");

        return File.ReadAllText(path);
    }

    private static string SourceDirectory()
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
