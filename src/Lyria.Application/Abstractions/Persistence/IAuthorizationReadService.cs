using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Permissions;
using Lyria.Domain.Users;

namespace Lyria.Application.Abstractions.Persistence;

/// <summary>
/// Concesiones de permisos vigentes de un usuario.
/// </summary>
/// <param name="IsActive">El usuario existe y su cuenta está activa.</param>
/// <param name="Grants">
/// Permisos de roles activos concedidos por asignaciones activas y no finalizadas. Vacío si la
/// cuenta no está activa.
/// </param>
/// <param name="SecurityVersion">
/// Versión de seguridad vigente de la cuenta (0 si no está activa). Nunca se devuelve al cliente: el motor la compara
/// con el claim <c>sv</c> del access token.
/// </param>
public sealed record UserPermissionGrants(
    bool IsActive,
    IReadOnlyList<PermissionGrant> Grants,
    int SecurityVersion = 0)
{
    public static UserPermissionGrants None { get; } = new(false, []);
}

/// <summary>
/// Lecturas de solo consulta que necesita el evaluador de permisos.
/// </summary>
public interface IAuthorizationReadService
{
    /// <summary>
    /// Concesiones vigentes del usuario. Incluye la comprobación de que la cuenta esté activa.
    /// </summary>
    Task<UserPermissionGrants> GetUserGrantsAsync(
        UserId userId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Establecimiento al que pertenece una sede, o <see langword="null"/> si la sede no existe.
    /// </summary>
    Task<EstablishmentId?> FindBranchEstablishmentIdAsync(
        EstablishmentBranchId branchId,
        CancellationToken cancellationToken);
}
