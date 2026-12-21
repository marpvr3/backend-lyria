using Lyria.Application.Abstractions.Persistence;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Permissions;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;

namespace Lyria.Application.UnitTests.Fakes;

/// <summary>
/// Lectura de concesiones simulada. Cuenta las consultas y registra los tokens de cancelación
/// recibidos.
/// </summary>
internal sealed class FakeAuthorizationReadService : IAuthorizationReadService
{
    private readonly Dictionary<UserId, UserPermissionGrants> _users = [];
    private readonly Dictionary<EstablishmentBranchId, EstablishmentId> _branches = [];

    public int GrantReads { get; private set; }

    public int BranchReads { get; private set; }

    public List<CancellationToken> GrantTokens { get; } = [];

    public List<CancellationToken> BranchTokens { get; } = [];

    /// <summary>Si se define, toda lectura de concesiones lanza esta excepción.</summary>
    public Exception? GrantFailure { get; set; }

    public Exception? BranchFailure { get; set; }

    public void SetUser(UserId userId, bool isActive, params PermissionGrant[] grants) =>
        _users[userId] = new UserPermissionGrants(isActive, grants);

    public void SetSecurityVersion(UserId userId, int securityVersion) =>
        _users[userId] = _users[userId] with { SecurityVersion = securityVersion };

    public void AddBranch(EstablishmentBranchId branchId, EstablishmentId establishmentId) =>
        _branches[branchId] = establishmentId;

    public static PermissionGrant GlobalGrant(string code) =>
        new(code, ScopeType.Global, null, null);

    public static PermissionGrant EstablishmentGrant(string code, EstablishmentId id) =>
        new(code, ScopeType.Establishment, id, null);

    public static PermissionGrant BranchGrant(
        string code,
        EstablishmentBranchId branchId,
        EstablishmentId? establishmentId = null) =>
        new(code, ScopeType.Branch, establishmentId, branchId);

    public Task<UserPermissionGrants> GetUserGrantsAsync(
        UserId userId,
        CancellationToken cancellationToken)
    {
        GrantReads++;
        GrantTokens.Add(cancellationToken);

        if (GrantFailure is not null)
        {
            throw GrantFailure;
        }

        return Task.FromResult(
            _users.TryGetValue(userId, out UserPermissionGrants? user)
                ? user
                : UserPermissionGrants.None);
    }

    public Task<EstablishmentId?> FindBranchEstablishmentIdAsync(
        EstablishmentBranchId branchId,
        CancellationToken cancellationToken)
    {
        BranchReads++;
        BranchTokens.Add(cancellationToken);

        if (BranchFailure is not null)
        {
            throw BranchFailure;
        }

        return Task.FromResult<EstablishmentId?>(
            _branches.TryGetValue(branchId, out EstablishmentId establishmentId)
                ? establishmentId
                : null);
    }
}
