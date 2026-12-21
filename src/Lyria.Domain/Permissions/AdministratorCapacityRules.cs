using Lyria.Domain.Users.UserRoles;

namespace Lyria.Domain.Permissions;

/// <summary>
/// Reglas puras de la capacidad administrativa: qué es un administrador efectivo y cuándo
/// una operación deja el sistema sin ninguno.
/// </summary>
public static class AdministratorCapacityRules
{
    /// <summary>
    /// Permisos cuya unión, en concesiones Global vigentes, define a un administrador efectivo.
    /// </summary>
    public static IReadOnlyList<string> RequiredPermissionCodes { get; } =
    [
        PermissionCodes.AdminManageUsers,
        PermissionCodes.AdminManageRoles,
        PermissionCodes.AdminAssignRoles
    ];

    /// <summary>
    /// Un usuario es administrador efectivo si su cuenta está activa y la unión de sus
    /// concesiones Global vigentes (de uno o de varios roles) incluye los tres permisos
    /// administrativos. Las concesiones de otro alcance no cuentan.
    /// </summary>
    public static bool IsEffectiveAdministrator(
        bool isAccountActive,
        IReadOnlyCollection<PermissionGrant> grants)
    {
        ArgumentNullException.ThrowIfNull(grants);

        if (!isAccountActive)
        {
            return false;
        }

        PermissionGrant[] globalGrants =
            [.. grants.Where(grant => grant.ScopeType == ScopeType.Global)];

        return RequiredPermissionCodes.All(code =>
            PermissionGrantRules.HasEffectiveGrant(globalGrants, PermissionCatalog.Find(code)));
    }

    /// <summary>
    /// Una operación viola la protección cuando existía al menos un administrador efectivo y
    /// ya no queda ninguno. Si no había ninguno antes (sistema sin aprovisionar), la operación
    /// no empeora el estado y no se rechaza: el sistema debe poder inicializarse.
    /// </summary>
    public static bool LeavesNoAdministrator(int countBefore, int countAfter) =>
        countBefore >= 1 && countAfter < 1;
}
