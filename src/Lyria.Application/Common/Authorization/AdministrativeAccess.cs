using Lyria.Application.Abstractions.Security;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Permissions;
using Lyria.Domain.Users;

namespace Lyria.Application.Common.Authorization;

/// <summary>
/// Requisitos de acceso declarados por los mensajes de usuarios, restricciones personales, roles
/// y asignaciones (matriz de endpoints, nivel 1). Basta con satisfacer cualquiera de los de una
/// lista; una lista vacía no autoriza nada.
/// </summary>
public static class AdministrativeAccess
{
    private static readonly IReadOnlyList<AccessRequirement> ManageUsersRequirement =
        [new(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)];

    private static readonly IReadOnlyList<AccessRequirement> ManageRolesRequirement =
        [new(PermissionCodes.AdminManageRoles, AuthorizationTarget.Global)];

    private static readonly IReadOnlyList<AccessRequirement> AssignRolesRequirement =
        [new(PermissionCodes.AdminAssignRoles, AuthorizationTarget.Global)];

    /// <summary>Operación contenida: ninguna regla la autoriza, por lo que nunca se ejecuta.</summary>
    public static IReadOnlyList<AccessRequirement> Contained { get; } = [];

    /// <summary><c>admin:manage-users</c> con alcance Global.</summary>
    public static IReadOnlyList<AccessRequirement> ManageUsers => ManageUsersRequirement;

    /// <summary><c>admin:manage-roles</c> con alcance Global.</summary>
    public static IReadOnlyList<AccessRequirement> ManageRoles => ManageRolesRequirement;

    /// <summary><c>admin:assign-roles</c> con alcance Global.</summary>
    public static IReadOnlyList<AccessRequirement> AssignRoles => AssignRolesRequirement;

    /// <summary>El propio usuario (<c>profiles:read-own</c>) o un administrador de usuarios.</summary>
    public static IReadOnlyList<AccessRequirement> ReadUserOwnOrAdmin(Guid userId) =>
    [
        new(PermissionCodes.ProfilesReadOwn, AuthorizationTarget.ForOwner(new UserId(userId))),
        new(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)
    ];

    /// <summary>
    /// Solo el propio usuario (<c>profiles:update-own</c>). La modificación del perfil de un tercero por un
    /// administrador queda pendiente de decisión (matriz, fila 18: «P admin») y no se habilita.
    /// </summary>
    public static IReadOnlyList<AccessRequirement> UpdateOwnProfile(Guid userId) =>
        [new(PermissionCodes.ProfilesUpdateOwn, AuthorizationTarget.ForOwner(new UserId(userId)))];

    /// <summary>Solo el propietario, para leer restricciones personales (privacidad).</summary>
    public static IReadOnlyList<AccessRequirement> ReadOwnRestrictions(Guid userId) =>
        [new(PermissionCodes.ProfilesReadOwn, AuthorizationTarget.ForOwner(new UserId(userId)))];

    /// <summary>Solo el propietario, para gestionar sus restricciones personales.</summary>
    public static IReadOnlyList<AccessRequirement> ManageOwnRestrictions(Guid userId) =>
        [new(PermissionCodes.ProfilesManageDietaryNeeds, AuthorizationTarget.ForOwner(new UserId(userId)))];

    private static readonly IReadOnlyList<AccessRequirement> ManageCatalogsRequirement =
        [new(PermissionCodes.AdminManageCatalogs, AuthorizationTarget.Global)];

    private static readonly IReadOnlyList<AccessRequirement> CreateEstablishmentRequirement =
        [new(PermissionCodes.EstablishmentsCreate, AuthorizationTarget.Global)];

    private static readonly IReadOnlyList<AccessRequirement> ChangeEstablishmentStatusRequirement =
        [new(PermissionCodes.EstablishmentsChangeStatus, AuthorizationTarget.Global)];

    private static readonly IReadOnlyList<AccessRequirement> ChangeBranchStatusRequirement =
        [new(PermissionCodes.BranchesChangeStatus, AuthorizationTarget.Global)];

    /// <summary><c>admin:manage-catalogs</c> con alcance Global (restricciones, servicios y categorías).</summary>
    public static IReadOnlyList<AccessRequirement> ManageCatalogs => ManageCatalogsRequirement;

    /// <summary><c>establishments:create</c>: solo Global.</summary>
    public static IReadOnlyList<AccessRequirement> CreateEstablishment => CreateEstablishmentRequirement;

    /// <summary><c>establishments:change-status</c>: solo Global.</summary>
    public static IReadOnlyList<AccessRequirement> ChangeEstablishmentStatus => ChangeEstablishmentStatusRequirement;

    /// <summary><c>branches:change-status</c>: solo Global.</summary>
    public static IReadOnlyList<AccessRequirement> ChangeBranchStatus => ChangeBranchStatusRequirement;

    /// <summary>
    /// <c>establishments:update</c> con cobertura del establecimiento concreto (Global, o Establishment sobre ese
    /// establecimiento). Una asignación Branch no lo cubre.
    /// </summary>
    public static IReadOnlyList<AccessRequirement> UpdateEstablishment(Guid establishmentId) =>
        [new(PermissionCodes.EstablishmentsUpdate, AuthorizationTarget.ForEstablishment(new EstablishmentId(establishmentId)))];

    /// <summary>
    /// <c>branches:create</c> con cobertura del establecimiento padre. Una asignación limitada a una sede no
    /// autoriza crear otras sedes.
    /// </summary>
    public static IReadOnlyList<AccessRequirement> CreateBranch(Guid establishmentId) =>
        [new(PermissionCodes.BranchesCreate, AuthorizationTarget.ForEstablishment(new EstablishmentId(establishmentId)))];

    /// <summary>
    /// Permiso con alcance sobre una sede concreta: cubre Global, el establecimiento de la sede o la propia sede
    /// (el evaluador resuelve el establecimiento de la sede dentro de la solicitud).
    /// </summary>
    public static IReadOnlyList<AccessRequirement> ForBranch(string permissionCode, Guid branchId) =>
        [new(permissionCode, AuthorizationTarget.ForBranch(new EstablishmentBranchId(branchId)))];
}
