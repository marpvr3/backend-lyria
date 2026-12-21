using Lyria.Domain.Users.UserRoles;

namespace Lyria.Domain.Permissions;

/// <summary>
/// Definición en código de un permiso del catálogo.
/// </summary>
/// <param name="Code">Código <c>area:accion</c>.</param>
/// <param name="Kind">Clasificación del permiso.</param>
/// <param name="Id">
/// Identificador estable con el que se siembra el permiso. Es <see langword="null"/> para los
/// permisos base, que no se almacenan en la base de datos.
/// </param>
/// <param name="AllowedScopes">
/// Alcances de asignación en los que el permiso es válido. Vacío para los permisos base.
/// </param>
public sealed record PermissionDefinition(
    string Code,
    PermissionKind Kind,
    PermissionId? Id,
    IReadOnlyList<ScopeType> AllowedScopes)
{
    /// <summary>
    /// Indica si el permiso es privilegiado, es decir, cualquiera que no sea base.
    /// </summary>
    public bool IsPrivileged => Kind != PermissionKind.Base;

    /// <summary>
    /// Indica si el permiso se almacena en la tabla de permisos y puede asociarse a un rol.
    /// </summary>
    public bool IsStored => Id is not null;

    /// <summary>
    /// Indica si el permiso es válido en una asignación del alcance indicado.
    /// </summary>
    public bool AllowsScope(ScopeType scopeType) => AllowedScopes.Contains(scopeType);
}
