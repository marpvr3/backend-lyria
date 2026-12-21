using Lyria.Application.Common.Results;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Roles;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;

namespace Lyria.Application.Abstractions.Persistence;

/// <summary>
/// Datos para asignar un rol a un usuario con un alcance.
/// </summary>
public sealed record AssignRoleRequest(
    UserId Actor,
    UserId UserId,
    RoleId RoleId,
    ScopeType ScopeType,
    EstablishmentId? EstablishmentId,
    EstablishmentBranchId? BranchId);

/// <summary>
/// Escritor transaccional de las operaciones que otorgan o reducen privilegios. Es el único
/// punto por el que deben pasar (entregas 6 y 7): cada operación adquiere el bloqueo común de
/// coordinación, vuelve a leer en su transacción las concesiones del actor, aplica las guardas
/// contra el escalamiento y la del último administrador, y registra el evento de seguridad.
/// </summary>
/// <remarks>
/// Ninguna operación de esta interfaz está conectada a un endpoint todavía. Los errores de las
/// guardas usan <c>Authorization.*</c> (403 o 409); una cuenta del actor no activa responde 401.
/// Los eventos de operaciones exitosas se escriben en la misma transacción; los de denegación y
/// fallo, después del rollback, mediante <c>ISecurityEventRecorder</c>.
/// </remarks>
public interface IAdministrativeWriter
{
    /// <summary>Asigna un rol. Exige <c>admin:assign-roles</c> y el subconjunto de permisos.</summary>
    Task<Result<UserRoleId>> AssignRoleAsync(AssignRoleRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Activa (reactivación, que revalida todos los permisos) o desactiva una asignación. Exige
    /// <c>admin:assign-roles</c>. Desactivar está sujeto a la protección del último administrador.
    /// </summary>
    Task<Result> SetAssignmentActiveAsync(
        UserId actor,
        UserId userId,
        UserRoleId userRoleId,
        bool isActive,
        CancellationToken cancellationToken);

    /// <summary>Finaliza una asignación. Exige <c>admin:assign-roles</c> y protege al último administrador.</summary>
    Task<Result> FinalizeAssignmentAsync(
        UserId actor,
        UserId userId,
        UserRoleId userRoleId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Activa (revalida los permisos de cada asignación) o desactiva un rol. Exige
    /// <c>admin:manage-roles</c>. Desactivar protege al último administrador.
    /// </summary>
    Task<Result> SetRoleActiveAsync(
        UserId actor,
        RoleId roleId,
        bool isActive,
        CancellationToken cancellationToken);

    /// <summary>
    /// Cambia el estado de un usuario. Exige <c>admin:manage-users</c>. Suspender o eliminar
    /// protege al último administrador.
    /// </summary>
    Task<Result> SetUserStatusAsync(
        UserId actor,
        UserId userId,
        UserStatus newStatus,
        CancellationToken cancellationToken);

    /// <summary>
    /// Añade un permiso a un rol. Exige <c>admin:manage-roles</c>, poseer el permiso con cobertura
    /// de cada asignación del rol, no poseer el rol y que el rol no sea el predeterminado móvil.
    /// </summary>
    Task<Result> AddRolePermissionAsync(
        UserId actor,
        RoleId roleId,
        string permissionCode,
        CancellationToken cancellationToken);

    /// <summary>Quita un permiso de un rol. Exige <c>admin:manage-roles</c> y protege al último administrador.</summary>
    Task<Result> RemoveRolePermissionAsync(
        UserId actor,
        RoleId roleId,
        string permissionCode,
        CancellationToken cancellationToken);
}
