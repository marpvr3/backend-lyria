using System.Net.Http.Headers;
using System.Text;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Permissions;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Lyria.Api.FunctionalTests;

/// <summary>
/// Contexto de autenticación de las pruebas funcionales de los endpoints protegidos: un JWT real
/// firmado con la clave de pruebas y una lectura de concesiones en memoria. No sustituye al
/// Gate, a las políticas ni al Behavior: solo reemplaza la lectura de la base de datos.
/// </summary>
internal sealed class TestAccess
{
    private readonly Dictionary<UserId, UserPermissionGrants> _users = [];

    public TestAccess(UserId mainUser, bool administrator)
    {
        MainUser = mainUser;
        Reader = new GrantReader(_users);

        SetUser(mainUser, true, administrator ? AdministratorGrants() : []);
    }

    public TestAccess(UserId mainUser, PermissionGrant[] grants)
    {
        MainUser = mainUser;
        Reader = new GrantReader(_users);

        SetUser(mainUser, true, grants);
    }

    /// <summary>Usuario activo con todos los permisos del catálogo concedidos con alcance Global.</summary>
    public static TestAccess Everything() =>
        new(UserId.New(), [.. PermissionCatalog.Stored.Select(definition => Global(definition.Code))]);

    public UserId MainUser { get; }

    public GrantReader Reader { get; }

    public static PermissionGrant[] AdministratorGrants() =>
    [
        Global(PermissionCodes.AdminManageUsers),
        Global(PermissionCodes.AdminManageRoles),
        Global(PermissionCodes.AdminAssignRoles)
    ];

    public static PermissionGrant Global(string code) => new(code, ScopeType.Global, null, null);

    public void SetUser(UserId userId, bool isActive, params PermissionGrant[] grants) =>
        _users[userId] = new UserPermissionGrants(isActive, grants);

    /// <summary>Fija la version de seguridad VIGENTE de la cuenta (la que el token debe acreditar).</summary>
    public void SetSecurityVersion(UserId userId, int securityVersion) =>
        _users[userId] = _users[userId] with { SecurityVersion = securityVersion };

    /// <summary>Eventos de seguridad que el escritor (sustituido) habria registrado.</summary>
    public RecordingSecurityEvents Events { get; } = new();

    public void Install(IServiceCollection services)
    {
        services.AddSingleton<IAuthorizationReadService>(Reader);

        // El escritor real abriria una conexion propia a la base: en las pruebas funcionales se sustituye.
        services.AddSingleton<ISecurityEventRecorder>(Events);
    }

    /// <summary>Crea el cliente autenticado como el usuario principal (puede cambiarse por petición).</summary>
    public HttpClient CreateClient(WebApplicationFactory<Program> factory, UserId? asUser = null)
    {
        HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", CreateToken(factory.Services.GetRequiredService<IConfiguration>(), asUser ?? MainUser));

        return client;
    }

    public static string CreateToken(
        IConfiguration configuration,
        UserId userId,
        DateTime? expiresAtUtc = null,
        string? signingKey = null,
        int securityVersion = 0,
        object? rawSecurityVersion = null,
        bool omitSecurityVersion = false)
    {
        var claims = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [JwtRegisteredClaimNames.Sub] = userId.Value.ToString(),
            [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString()
        };

        if (!omitSecurityVersion)
        {
            claims["sv"] = rawSecurityVersion ?? securityVersion;
        }

        DateTime now = DateTime.UtcNow;

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = configuration["Jwt:Issuer"],
            Audience = configuration["Jwt:Audience"],
            IssuedAt = now.AddMinutes(-2),
            NotBefore = now.AddMinutes(-2),
            Expires = expiresAtUtc ?? now.AddMinutes(15),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey ?? configuration["Jwt:SigningKey"]!)),
                SecurityAlgorithms.HmacSha256),
            Claims = claims
        };

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    internal sealed class RecordingSecurityEvents : ISecurityEventRecorder
    {
        private readonly List<SecurityEventDraft> _drafts = [];

        public IReadOnlyList<SecurityEventDraft> Drafts
        {
            get
            {
                lock (_drafts)
                {
                    return [.. _drafts];
                }
            }
        }

        public Task RecordAsync(SecurityEventDraft draft, CancellationToken cancellationToken)
        {
            lock (_drafts)
            {
                _drafts.Add(draft);
            }

            return Task.CompletedTask;
        }
    }

    internal sealed class GrantReader(Dictionary<UserId, UserPermissionGrants> users) : IAuthorizationReadService
    {
        private int _reads;

        public int GrantReads => Volatile.Read(ref _reads);

        public Exception? GrantFailure { get; set; }

        private readonly Dictionary<Domain.Establishments.Branches.EstablishmentBranchId, Domain.Establishments.EstablishmentId> _branches = [];

        public void AddBranch(
            Domain.Establishments.Branches.EstablishmentBranchId branchId,
            Domain.Establishments.EstablishmentId establishmentId) => _branches[branchId] = establishmentId;

        public Task<UserPermissionGrants> GetUserGrantsAsync(UserId userId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _reads);

            if (GrantFailure is not null)
            {
                throw GrantFailure;
            }

            return Task.FromResult(users.TryGetValue(userId, out UserPermissionGrants? found)
                ? found
                : UserPermissionGrants.None);
        }

        public Task<Domain.Establishments.EstablishmentId?> FindBranchEstablishmentIdAsync(
            Domain.Establishments.Branches.EstablishmentBranchId branchId,
            CancellationToken cancellationToken) =>
            Task.FromResult<Domain.Establishments.EstablishmentId?>(
                _branches.TryGetValue(branchId, out Domain.Establishments.EstablishmentId found) ? found : null);
    }
}

/// <summary>
/// Lectura de concesiones respaldada por un repositorio de usuarios en memoria: la cuenta está activa si el
/// usuario existe y su estado es <c>Active</c>. Sin concesiones de rol. Refleja los cambios de estado que
/// haga la prueba sobre el repositorio.
/// </summary>
internal sealed class UserRepositoryBackedGrantReader(IUserRepository users) : IAuthorizationReadService
{
    /// <summary>Si se define, la lectura falla (simula una caida de infraestructura).</summary>
    public Exception? Failure { get; set; }

    public async Task<UserPermissionGrants> GetUserGrantsAsync(UserId userId, CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        Domain.Users.User? user = await users.GetByIdAsync(userId, cancellationToken);

        return user is { Status: UserStatus.Active } ? new UserPermissionGrants(true, [], user.SecurityVersion) : UserPermissionGrants.None;
    }

    public Task<Domain.Establishments.EstablishmentId?> FindBranchEstablishmentIdAsync(
        Domain.Establishments.Branches.EstablishmentBranchId branchId,
        CancellationToken cancellationToken) =>
        Task.FromResult<Domain.Establishments.EstablishmentId?>(null);
}
