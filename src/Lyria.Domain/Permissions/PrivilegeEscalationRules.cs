namespace Lyria.Domain.Permissions;

/// <summary>
/// Veredicto de la regla de subconjunto de permisos.
/// </summary>
public enum EscalationVerdict
{
    /// <summary>El actor posee todos los permisos con cobertura del alcance destino.</summary>
    Allowed = 0,

    /// <summary>Algún permiso no pertenece al catálogo almacenado: se deniega.</summary>
    UnknownPermission = 1,

    /// <summary>El actor no posee algún permiso con cobertura del alcance destino.</summary>
    NotHeld = 2
}

/// <summary>
/// Reglas puras contra el escalamiento de privilegios: un actor solo puede otorgar permisos que
/// posee con cobertura del alcance destino. Cada concesión conserva su propio alcance: el permiso
/// de una concesión nunca se combina con el alcance de otra.
/// </summary>
public static class PrivilegeEscalationRules
{
    /// <summary>
    /// Valida que el actor posea cada permiso indicado con cobertura del alcance destino. Un rol
    /// sin permisos no exige ninguno.
    /// </summary>
    public static EscalationVerdict CanGrant(
        IReadOnlyCollection<PermissionGrant> actorGrants,
        IEnumerable<PermissionId> permissionIds,
        ResourceScope target)
    {
        ArgumentNullException.ThrowIfNull(actorGrants);
        ArgumentNullException.ThrowIfNull(permissionIds);
        ArgumentNullException.ThrowIfNull(target);

        var verdict = EscalationVerdict.Allowed;

        foreach (PermissionId id in permissionIds)
        {
            PermissionDefinition? definition =
                PermissionCatalog.Stored.FirstOrDefault(candidate => candidate.Id == id);

            if (definition is null)
            {
                return EscalationVerdict.UnknownPermission;
            }

            if (!PermissionGrantRules.Covers(actorGrants, definition, target))
            {
                verdict = EscalationVerdict.NotHeld;
            }
        }

        return verdict;
    }

    /// <summary>
    /// Igual que <see cref="CanGrant"/> para un permiso identificado por su código.
    /// </summary>
    public static EscalationVerdict CanGrantCode(
        IReadOnlyCollection<PermissionGrant> actorGrants,
        string permissionCode,
        ResourceScope target)
    {
        ArgumentNullException.ThrowIfNull(actorGrants);
        ArgumentNullException.ThrowIfNull(target);

        PermissionDefinition? definition = PermissionCatalog.Find(permissionCode);

        if (definition is null || !definition.IsStored)
        {
            return EscalationVerdict.UnknownPermission;
        }

        return PermissionGrantRules.Covers(actorGrants, definition, target)
            ? EscalationVerdict.Allowed
            : EscalationVerdict.NotHeld;
    }

    /// <summary>
    /// Verdadero si el actor posee el permiso en algún alcance válido (sin recurso concreto). Se
    /// usa para un rol que todavía no tiene asignaciones.
    /// </summary>
    public static bool HoldsCode(IReadOnlyCollection<PermissionGrant> actorGrants, string permissionCode)
    {
        ArgumentNullException.ThrowIfNull(actorGrants);

        PermissionDefinition? definition = PermissionCatalog.Find(permissionCode);

        return definition is { IsStored: true }
               && PermissionGrantRules.HasEffectiveGrant(actorGrants, definition);
    }
}
