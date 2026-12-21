using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Permissions;
using Lyria.Domain.Users;

namespace Lyria.Application.Common.Authorization;

/// <summary>
/// Evaluador de permisos. Se registra con ciclo de vida Scoped: la lectura de las concesiones
/// del usuario y la resolución de la sede de cada recurso se hacen una sola vez por solicitud y
/// se reutilizan entre la comprobación previa (Gate) y la del recurso (Behavior).
/// </summary>
/// <remarks>
/// La identidad procede únicamente de <see cref="ICurrentUser"/>. No se usan nombres de rol, no
/// hay identificadores de administradores en el código y nada se conserva entre solicitudes. Una
/// excepción de la lectura se propaga y no se almacena: nunca se traduce en autorización.
/// </remarks>
public sealed class PermissionEvaluator(
    ICurrentUser currentUser,
    IAuthorizationReadService readService) : IPermissionEvaluator
{
    private readonly Dictionary<EstablishmentBranchId, EstablishmentId?> _branchEstablishments = [];

    private UserId? _loadedFor;
    private Task<UserPermissionGrants>? _grants;

    public async ValueTask<AuthorizationOutcome> EvaluateAccessAsync(
        string permissionCode,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId)
        {
            return AuthorizationOutcome.Unauthenticated;
        }

        UserPermissionGrants user = await GetGrantsAsync(userId, cancellationToken);

        if (!IsAuthenticAndCurrent(user))
        {
            return AuthorizationOutcome.Unauthenticated;
        }

        PermissionDefinition? definition = PermissionCatalog.Find(permissionCode);

        if (definition is null)
        {
            return AuthorizationOutcome.Denied;
        }

        // Los permisos base se resuelven por identidad, cuenta activa y propiedad; la propiedad
        // se comprueba contra el recurso en EvaluateAsync.
        if (definition.Kind == PermissionKind.Base)
        {
            return AuthorizationOutcome.Allowed;
        }

        return PermissionGrantRules.HasEffectiveGrant(user.Grants, definition)
            ? AuthorizationOutcome.Allowed
            : AuthorizationOutcome.Denied;
    }

    public async ValueTask<AuthorizationOutcome> EvaluateAsync(
        AccessRequirement required,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(required);

        if (currentUser.UserId is not { } userId)
        {
            return AuthorizationOutcome.Unauthenticated;
        }

        UserPermissionGrants user = await GetGrantsAsync(userId, cancellationToken);

        if (!IsAuthenticAndCurrent(user))
        {
            return AuthorizationOutcome.Unauthenticated;
        }

        PermissionDefinition? definition = PermissionCatalog.Find(required.PermissionCode);

        if (definition is null)
        {
            return AuthorizationOutcome.Denied;
        }

        if (definition.Kind == PermissionKind.Base)
        {
            return required.Target is { Kind: AuthorizationTargetKind.Owner, OwnerId: { } ownerId }
                   && ownerId == userId
                ? AuthorizationOutcome.Allowed
                : AuthorizationOutcome.Denied;
        }

        ResourceScope? resource = await ResolveResourceAsync(required.Target, cancellationToken);

        if (resource is null)
        {
            return AuthorizationOutcome.Denied;
        }

        return PermissionGrantRules.Covers(user.Grants, definition, resource)
            ? AuthorizationOutcome.Allowed
            : AuthorizationOutcome.Denied;
    }

    private async Task<ResourceScope?> ResolveResourceAsync(
        AuthorizationTarget target,
        CancellationToken cancellationToken)
    {
        switch (target.Kind)
        {
            case AuthorizationTargetKind.Global:
                return ResourceScope.Global;

            case AuthorizationTargetKind.Establishment when target.EstablishmentId is { } establishmentId:
                return ResourceScope.ForEstablishment(establishmentId);

            case AuthorizationTargetKind.Branch when target.BranchId is { } branchId:
                if (!_branchEstablishments.TryGetValue(branchId, out EstablishmentId? establishment))
                {
                    establishment = await readService.FindBranchEstablishmentIdAsync(
                        branchId, cancellationToken);
                    _branchEstablishments[branchId] = establishment;
                }

                return ResourceScope.ForBranch(branchId, establishment);

            // Un recurso propiedad de un usuario no es válido para un permiso privilegiado, y un
            // objetivo incompleto nunca concede acceso.
            default:
                return null;
        }
    }

    /// <summary>
    /// La identidad es válida si la cuenta está activa Y el access token acredita su versión de seguridad vigente
    /// (claim <c>sv</c>). Una versión desactualizada, ausente fuera de la ventana de compatibilidad o malformada es
    /// una identidad no válida: 401, igual que una cuenta no activa y sin revelar la versión.
    /// </summary>
    private bool IsAuthenticAndCurrent(UserPermissionGrants user) =>
        user.IsActive && currentUser.SecurityVersion.Accepts(user.SecurityVersion);

    private async Task<UserPermissionGrants> GetGrantsAsync(
        UserId userId,
        CancellationToken cancellationToken)
    {
        if (_grants is null || _loadedFor != userId)
        {
            // Nunca se conserva el resultado de otro usuario, ni siquiera si la lectura falla
            // de forma síncrona.
            _grants = null;
            _loadedFor = null;

            Task<UserPermissionGrants> load = readService.GetUserGrantsAsync(userId, cancellationToken);

            _loadedFor = userId;
            _grants = load;
        }

        try
        {
            return await _grants;
        }
        catch
        {
            // No se reutiliza una lectura fallida ni cancelada: la siguiente evaluación consulta
            // de nuevo. El fallo se propaga y la operación no se autoriza.
            _grants = null;
            _loadedFor = null;
            throw;
        }
    }
}
