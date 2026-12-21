using Lyria.Domain.Users.UserRoles;

namespace Lyria.Domain.Permissions;

/// <summary>
/// Reglas puras de cobertura de las concesiones de permisos. No acceden a datos: operan solo
/// sobre las concesiones, la definición del permiso y el alcance del recurso.
/// </summary>
/// <remarks>
/// Ante información incompleta, inconsistente o desconocida el resultado es siempre "no
/// concedido": un permiso ausente del catálogo, un permiso base, una concesión con un alcance
/// que el permiso no admite o con identificadores incoherentes nunca otorgan acceso.
/// </remarks>
public static class PermissionGrantRules
{
    /// <summary>
    /// Indica si el usuario posee el permiso en algún alcance válido para él. Es la
    /// comprobación previa a la del recurso concreto. Un permiso solo Global exige una
    /// concesión Global.
    /// </summary>
    public static bool HasEffectiveGrant(
        IEnumerable<PermissionGrant> grants,
        PermissionDefinition? definition)
    {
        ArgumentNullException.ThrowIfNull(grants);

        if (definition is null || !definition.IsPrivileged)
        {
            return false;
        }

        return grants.Any(grant => IsEffective(grant, definition));
    }

    /// <summary>
    /// Indica si alguna concesión efectiva del permiso cubre el recurso. Cada concesión se
    /// evalúa con su propio alcance.
    /// </summary>
    public static bool Covers(
        IEnumerable<PermissionGrant> grants,
        PermissionDefinition? definition,
        ResourceScope resource)
    {
        ArgumentNullException.ThrowIfNull(grants);
        ArgumentNullException.ThrowIfNull(resource);

        if (definition is null || !definition.IsPrivileged)
        {
            return false;
        }

        return grants.Any(grant => IsEffective(grant, definition) && CoversResource(grant, resource));
    }

    private static bool IsEffective(PermissionGrant grant, PermissionDefinition definition) =>
        grant.PermissionCode == definition.Code
        && definition.AllowsScope(grant.ScopeType)
        && IsStructurallyValid(grant);

    // Replica las invariantes de UserRole: una concesión incoherente no otorga nada.
    private static bool IsStructurallyValid(PermissionGrant grant) => grant.ScopeType switch
    {
        ScopeType.Global => grant.EstablishmentId is null && grant.BranchId is null,
        ScopeType.Establishment => grant.EstablishmentId is not null && grant.BranchId is null,
        ScopeType.Branch => grant.BranchId is not null,
        _ => false
    };

    private static bool CoversResource(PermissionGrant grant, ResourceScope resource) =>
        grant.ScopeType switch
        {
            // Global cubre todos los recursos del permiso.
            ScopeType.Global => true,

            // Establishment cubre el establecimiento asignado y sus sedes.
            ScopeType.Establishment =>
                resource.EstablishmentId is not null
                && resource.EstablishmentId == grant.EstablishmentId,

            // Branch cubre únicamente la sede asignada, si se pudo comprobar su establecimiento
            // y es coherente con el de la asignación.
            ScopeType.Branch =>
                resource.Type == ScopeType.Branch
                && resource.BranchId == grant.BranchId
                && resource.EstablishmentId is not null
                && (grant.EstablishmentId is null || grant.EstablishmentId == resource.EstablishmentId),

            _ => false
        };
}
