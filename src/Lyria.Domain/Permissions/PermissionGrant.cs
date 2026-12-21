using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Users.UserRoles;

namespace Lyria.Domain.Permissions;

/// <summary>
/// Concesión de un permiso a un usuario: un permiso de un rol, tal como lo otorga una
/// asignación concreta con su alcance. Cada concesión conserva el alcance de la asignación
/// que la originó, por lo que los permisos de una asignación nunca se combinan con el
/// alcance de otra.
/// </summary>
/// <param name="PermissionCode">Código <c>area:accion</c> del permiso.</param>
/// <param name="ScopeType">Alcance de la asignación que concede el permiso.</param>
/// <param name="EstablishmentId">Establecimiento de la asignación, si lo tiene.</param>
/// <param name="BranchId">Sede de la asignación, si la tiene.</param>
public sealed record PermissionGrant(
    string PermissionCode,
    ScopeType ScopeType,
    EstablishmentId? EstablishmentId,
    EstablishmentBranchId? BranchId);
