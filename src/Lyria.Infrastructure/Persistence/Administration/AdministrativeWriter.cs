using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Services;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Errors;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.UserRoles;
using Lyria.Application.Features.Users;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Permissions;
using Lyria.Domain.Roles;
using Lyria.Domain.Roles.RolePermissions;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;
using Microsoft.EntityFrameworkCore;
using RoleErrors = Lyria.Application.Features.Roles.RoleErrors;

namespace Lyria.Infrastructure.Persistence.Administration;

/// <summary>
/// Implementación transaccional de <see cref="IAdministrativeWriter"/>. Toda operación pasa por
/// <see cref="AdministrativeOperationRunner"/>, que adquiere el bloqueo común y vuelve a leer en
/// la transacción las concesiones del actor; aquí se aplican las guardas del diseño aprobado.
/// </summary>
internal sealed class AdministrativeWriter(
    LyriaDbContext dbContext,
    AdministrativeOperationRunner runner,
    UserSessionInvalidator sessionInvalidator,
    IMobileRegistrationDefaults mobileDefaults,
    TimeProvider timeProvider)
    : IAdministrativeWriter
{
    public Task<Result<UserRoleId>> AssignRoleAsync(
        AssignRoleRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return runner.RunAsync(
            new OperationDescriptor(SecurityEventTypes.RoleAssigned, "UserRole", null),
            request.Actor,
            PermissionCodes.AdminAssignRoles,
            async context =>
            {
                // 1. Sin autoasignación.
                if (request.UserId == context.Actor)
                {
                    return Result.Failure<UserRoleId>(AuthorizationErrors.SelfAssignment());
                }

                if (!await dbContext.Set<User>().AnyAsync(user => user.Id == request.UserId, context.CancellationToken))
                {
                    return Result.Failure<UserRoleId>(UserRoleErrors.UserNotFound(request.UserId.Value));
                }

                if (!await dbContext.Set<Role>().AnyAsync(role => role.Id == request.RoleId, context.CancellationToken))
                {
                    return Result.Failure<UserRoleId>(UserRoleErrors.RoleNotFound(request.RoleId.Value));
                }

                // 2. Subconjunto y rol móvil, con los permisos del rol leídos en la transacción.
                Error? rejection = await CheckRoleCanBeGrantedAsync(
                    context,
                    request.RoleId,
                    request.ScopeType,
                    request.EstablishmentId,
                    request.BranchId);

                if (rejection is not null)
                {
                    return Result.Failure<UserRoleId>(rejection);
                }

                UserRole userRole;

                try
                {
                    userRole = UserRole.Assign(
                        UserRoleId.New(),
                        request.UserId,
                        request.RoleId,
                        request.ScopeType,
                        request.EstablishmentId,
                        request.BranchId,
                        timeProvider.GetUtcNow().UtcDateTime,
                        UserRoleOrigin.Administrative,
                        context.Actor);
                }
                catch (UserRoleException exception)
                {
                    return Result.Failure<UserRoleId>(
                        Error.Validation("UserRoles.InvalidAssignment", exception.Message));
                }

                try
                {
                    await dbContext.Set<UserRole>().AddAsync(userRole, context.CancellationToken);
                    await dbContext.SaveChangesAsync(context.CancellationToken);
                }
                catch (DbUpdateException exception) when (UniqueConstraintViolation.IsActiveAssignment(exception))
                {
                    // Solo UX_UsuarioRoles_Vigente: cualquier otra restriccion o fallo conserva su tratamiento.
                    return Result.Failure<UserRoleId>(UserRoleErrors.AlreadyAssigned());
                }

                context.ResourceId = userRole.Id.Value;
                context.Detail =
                    $"targetUser={request.UserId.Value};role={request.RoleId.Value};scope={request.ScopeType}";

                return Result.Success(userRole.Id);
            },
            cancellationToken);
    }

    public async Task<Result> SetAssignmentActiveAsync(
        UserId actor,
        UserId userId,
        UserRoleId userRoleId,
        bool isActive,
        CancellationToken cancellationToken)
    {
        Result<bool> result = await runner.RunAsync(
            new OperationDescriptor(
                isActive ? SecurityEventTypes.AssignmentActivated : SecurityEventTypes.AssignmentDeactivated,
                "UserRole",
                userRoleId.Value),
            actor,
            PermissionCodes.AdminAssignRoles,
            async context =>
            {
                UserRole? userRole = await FindAssignmentAsync(userRoleId, userId, context.CancellationToken);

                if (userRole is null)
                {
                    return Result.Failure<bool>(UserRoleErrors.NotFound(userRoleId.Value));
                }

                context.Detail = $"targetUser={userId.Value};assignment={userRoleId.Value}";

                if (isActive)
                {
                    // Sin autoactivación ni reactivación de asignaciones propias.
                    if (userRole.UserId == context.Actor)
                    {
                        return Result.Failure<bool>(AuthorizationErrors.SelfAssignment());
                    }

                    try
                    {
                        userRole.Activate();
                    }
                    catch (UserRoleException exception)
                    {
                        return Result.Failure<bool>(
                            Error.Validation("UserRoles.InvalidStatusChange", exception.Message));
                    }

                    // La reactivación vuelve a validar todos los permisos que la asignación concede.
                    Error? rejection = await CheckRoleCanBeGrantedAsync(
                        context,
                        userRole.RoleId,
                        userRole.ScopeType,
                        userRole.EstablishmentId,
                        userRole.BranchId);

                    if (rejection is not null)
                    {
                        return Result.Failure<bool>(rejection);
                    }

                    try
                    {
                        await dbContext.SaveChangesAsync(context.CancellationToken);
                    }
                    catch (DbUpdateException exception) when (UniqueConstraintViolation.IsActiveAssignment(exception))
                    {
                        // Reactivar duplicaria otra asignacion vigente del mismo usuario, rol y alcance.
                        return Result.Failure<bool>(UserRoleErrors.AlreadyAssigned());
                    }

                    return Result.Success(true);
                }

                return await WithCapacityGuardAsync(
                    context,
                    () =>
                    {
                        try
                        {
                            userRole.Deactivate();
                        }
                        catch (UserRoleException exception)
                        {
                            return Task.FromResult(Result.Failure<bool>(
                                Error.Validation("UserRoles.InvalidStatusChange", exception.Message)));
                        }

                        return Task.FromResult(Result.Success(true));
                    });
            },
            cancellationToken);

        return ToResult(result);
    }

    public async Task<Result> FinalizeAssignmentAsync(
        UserId actor,
        UserId userId,
        UserRoleId userRoleId,
        CancellationToken cancellationToken)
    {
        Result<bool> result = await runner.RunAsync(
            new OperationDescriptor(SecurityEventTypes.AssignmentFinalized, "UserRole", userRoleId.Value),
            actor,
            PermissionCodes.AdminAssignRoles,
            async context =>
            {
                UserRole? userRole = await FindAssignmentAsync(userRoleId, userId, context.CancellationToken);

                if (userRole is null)
                {
                    return Result.Failure<bool>(UserRoleErrors.NotFound(userRoleId.Value));
                }

                context.Detail = $"targetUser={userId.Value};assignment={userRoleId.Value}";

                return await WithCapacityGuardAsync(
                    context,
                    () =>
                    {
                        try
                        {
                            userRole.Finalize(timeProvider.GetUtcNow().UtcDateTime, context.Actor);
                        }
                        catch (UserRoleException exception)
                        {
                            return Task.FromResult(Result.Failure<bool>(
                                Error.Validation("UserRoles.InvalidFinalization", exception.Message)));
                        }

                        return Task.FromResult(Result.Success(true));
                    });
            },
            cancellationToken);

        return ToResult(result);
    }

    public async Task<Result> SetRoleActiveAsync(
        UserId actor,
        RoleId roleId,
        bool isActive,
        CancellationToken cancellationToken)
    {
        Result<bool> result = await runner.RunAsync(
            new OperationDescriptor(
                isActive ? SecurityEventTypes.RoleActivated : SecurityEventTypes.RoleDeactivated,
                "Role",
                roleId.Value),
            actor,
            PermissionCodes.AdminManageRoles,
            async context =>
            {
                Role? role = await dbContext.Set<Role>()
                    .FirstOrDefaultAsync(candidate => candidate.Id == roleId, context.CancellationToken);

                if (role is null)
                {
                    return Result.Failure<bool>(RoleErrors.NotFound(roleId.Value));
                }

                context.Detail = $"role={roleId.Value}";

                if (isActive)
                {
                    // La reactivación no puede devolver privilegios que el actor no puede conceder, ni
                    // ampliar el rol que el propio actor posee.
                    if (await ActorHoldsRoleAsync(context, roleId))
                    {
                        return Result.Failure<bool>(AuthorizationErrors.SelfRoleModification());
                    }

                    try
                    {
                        role.Activate();
                    }
                    catch (RoleException exception)
                    {
                        return Result.Failure<bool>(
                            Error.Validation("Roles.InvalidStatusChange", exception.Message));
                    }

                    Error? rejection = await CheckRoleAgainstItsAssignmentsAsync(context, roleId);

                    if (rejection is not null)
                    {
                        return Result.Failure<bool>(rejection);
                    }

                    await dbContext.SaveChangesAsync(context.CancellationToken);

                    return Result.Success(true);
                }

                return await WithCapacityGuardAsync(
                    context,
                    () =>
                    {
                        try
                        {
                            role.Deactivate();
                        }
                        catch (RoleException exception)
                        {
                            return Task.FromResult(Result.Failure<bool>(
                                Error.Validation("Roles.InvalidStatusChange", exception.Message)));
                        }

                        return Task.FromResult(Result.Success(true));
                    });
            },
            cancellationToken);

        return ToResult(result);
    }

    public async Task<Result> SetUserStatusAsync(
        UserId actor,
        UserId userId,
        UserStatus newStatus,
        CancellationToken cancellationToken)
    {
        Result<bool> result = await runner.RunAsync(
            new OperationDescriptor(SecurityEventTypes.UserStatusChanged, "User", userId.Value),
            actor,
            PermissionCodes.AdminManageUsers,
            async context =>
            {
                User? user = await dbContext.Set<User>()
                    .FirstOrDefaultAsync(candidate => candidate.Id == userId, context.CancellationToken);

                if (user is null)
                {
                    return Result.Failure<bool>(UserErrors.NotFound(userId.Value));
                }

                context.Detail = $"targetUser={userId.Value};status={newStatus}";

                return await WithCapacityGuardAsync(
                    context,
                    async () =>
                    {
                        try
                        {
                            user.ChangeStatus(newStatus);
                        }
                        catch (UserException exception)
                        {
                            return Result.Failure<bool>(
                                Error.Validation("Users.InvalidStatusTransition", exception.Message));
                        }

                        // Suspender o eliminar invalida las sesiones: sube la version de seguridad (los access
                        // tokens anteriores dejan de valer, tambien si la cuenta volviera a estar activa) y revoca
                        // todos los refresh tokens, en esta misma transaccion. Activar una cuenta sin verificar
                        // (Unverified -> Active) no la requiere: una cuenta sin verificar no puede tener sesiones.
                        if (newStatus is UserStatus.Suspended or UserStatus.Deleted)
                        {
                            await sessionInvalidator.InvalidateAsync(userId, context.Actor, context.CancellationToken);
                        }

                        return Result.Success(true);
                    });
            },
            cancellationToken);

        return ToResult(result);
    }

    public async Task<Result> AddRolePermissionAsync(
        UserId actor,
        RoleId roleId,
        string permissionCode,
        CancellationToken cancellationToken)
    {
        Result<bool> result = await runner.RunAsync(
            new OperationDescriptor(SecurityEventTypes.RolePermissionAdded, "Role", roleId.Value),
            actor,
            PermissionCodes.AdminManageRoles,
            async context =>
            {
                PermissionDefinition? definition = PermissionCatalog.Find(permissionCode);

                // Un permiso desconocido o no almacenable (base) nunca se otorga.
                if (definition is not { IsStored: true })
                {
                    return Result.Failure<bool>(AuthorizationErrors.UnknownPermission());
                }

                if (!await dbContext.Set<Role>().AnyAsync(role => role.Id == roleId, context.CancellationToken))
                {
                    return Result.Failure<bool>(RoleErrors.NotFound(roleId.Value));
                }

                context.Detail = $"role={roleId.Value};permission={definition.Code}";

                // Sin ampliar un rol que el actor posee (ampliación indirecta de privilegios).
                if (await ActorHoldsRoleAsync(context, roleId))
                {
                    return Result.Failure<bool>(AuthorizationErrors.SelfRoleModification());
                }

                // El rol predeterminado del registro móvil no puede recibir permisos privilegiados.
                if (IsMobileDefaultRole(roleId))
                {
                    return Result.Failure<bool>(AuthorizationErrors.MobileRoleProtected());
                }

                if (await dbContext.Set<RolePermission>().AnyAsync(
                        rp => rp.RoleId == roleId && rp.PermissionId == definition.Id!.Value,
                        context.CancellationToken))
                {
                    return Result.Failure<bool>(Error.Conflict(
                        "Roles.PermissionAlreadyAssigned", "El rol ya tiene ese permiso."));
                }

                // El permiso pasa a ser efectivo en cada asignación del rol: el actor debe poseerlo con
                // cobertura de todas ellas (incluso las inactivas, que podrían reactivarse). Un rol
                // sin asignaciones solo exige poseer el permiso.
                IReadOnlyList<ResourceScope> scopes = await AssignmentScopesAsync(context, roleId);

                bool allowed = scopes.Count == 0
                    ? PrivilegeEscalationRules.HoldsCode(context.ActorGrants.Grants, definition.Code)
                    : scopes.All(scope => PrivilegeEscalationRules.CanGrantCode(
                        context.ActorGrants.Grants, definition.Code, scope) == EscalationVerdict.Allowed);

                if (!allowed)
                {
                    return Result.Failure<bool>(AuthorizationErrors.PrivilegeEscalation());
                }

                dbContext.Set<RolePermission>().Add(RolePermission.Create(
                    roleId, definition.Id!.Value, timeProvider.GetUtcNow().UtcDateTime));
                await dbContext.SaveChangesAsync(context.CancellationToken);

                return Result.Success(true);
            },
            cancellationToken);

        return ToResult(result);
    }

    public async Task<Result> RemoveRolePermissionAsync(
        UserId actor,
        RoleId roleId,
        string permissionCode,
        CancellationToken cancellationToken)
    {
        Result<bool> result = await runner.RunAsync(
            new OperationDescriptor(SecurityEventTypes.RolePermissionRemoved, "Role", roleId.Value),
            actor,
            PermissionCodes.AdminManageRoles,
            async context =>
            {
                PermissionDefinition? definition = PermissionCatalog.Find(permissionCode);

                if (definition is not { IsStored: true })
                {
                    return Result.Failure<bool>(AuthorizationErrors.UnknownPermission());
                }

                RolePermission? rolePermission = await dbContext.Set<RolePermission>()
                    .FirstOrDefaultAsync(
                        rp => rp.RoleId == roleId && rp.PermissionId == definition.Id!.Value,
                        context.CancellationToken);

                if (rolePermission is null)
                {
                    return Result.Failure<bool>(Error.NotFound(
                        "Roles.PermissionNotAssigned", "El rol no tiene ese permiso."));
                }

                context.Detail = $"role={roleId.Value};permission={definition.Code}";

                return await WithCapacityGuardAsync(
                    context,
                    () =>
                    {
                        dbContext.Set<RolePermission>().Remove(rolePermission);

                        return Task.FromResult(Result.Success(true));
                    });
            },
            cancellationToken);

        return ToResult(result);
    }

    // --- Guardas ---

    /// <summary>
    /// Último administrador: cuenta los administradores efectivos antes del cambio, aplica el
    /// cambio, lo escribe en la transacción y vuelve a contar. Si existía al menos uno y ya no
    /// queda ninguno, devuelve un conflicto y la transacción se revierte. Sin administradores
    /// previos (sistema sin aprovisionar) no se rechaza nada: debe poder inicializarse.
    /// </summary>
    private async Task<Result<bool>> WithCapacityGuardAsync(
        OperationContext context,
        Func<Task<Result<bool>>> change)
    {
        int before = await AdministratorCapacityQuery.CountAsync(dbContext, context.CancellationToken);

        Result<bool> applied = await change();

        if (applied.IsFailure)
        {
            return applied;
        }

        await dbContext.SaveChangesAsync(context.CancellationToken);

        int after = await AdministratorCapacityQuery.CountAsync(dbContext, context.CancellationToken);

        return AdministratorCapacityRules.LeavesNoAdministrator(before, after)
            ? Result.Failure<bool>(AuthorizationErrors.LastAdministrator())
            : applied;
    }

    /// <summary>
    /// Subconjunto: el actor debe poseer cada permiso del rol con cobertura del alcance destino, y
    /// el rol predeterminado del registro móvil no puede tener permisos privilegiados.
    /// </summary>
    private async Task<Error?> CheckRoleCanBeGrantedAsync(
        OperationContext context,
        RoleId roleId,
        ScopeType scopeType,
        EstablishmentId? establishmentId,
        EstablishmentBranchId? branchId)
    {
        List<PermissionId> permissionIds = await RolePermissionIdsAsync(roleId, context.CancellationToken);

        if (permissionIds.Count > 0 && IsMobileDefaultRole(roleId))
        {
            return AuthorizationErrors.MobileRoleProtected();
        }

        ResourceScope target = await ResolveScopeAsync(
            scopeType, establishmentId, branchId, context.CancellationToken);

        return PrivilegeEscalationRules.CanGrant(context.ActorGrants.Grants, permissionIds, target) switch
        {
            EscalationVerdict.Allowed => null,
            EscalationVerdict.UnknownPermission => AuthorizationErrors.UnknownPermission(),
            _ => AuthorizationErrors.PrivilegeEscalation()
        };
    }

    /// <summary>
    /// Reactivar un rol vuelve a otorgar sus permisos en cada asignación vigente o reactivable:
    /// el actor debe poder conceder cada uno con cobertura de cada alcance.
    /// </summary>
    private async Task<Error?> CheckRoleAgainstItsAssignmentsAsync(OperationContext context, RoleId roleId)
    {
        List<PermissionId> permissionIds = await RolePermissionIdsAsync(roleId, context.CancellationToken);

        if (permissionIds.Count > 0 && IsMobileDefaultRole(roleId))
        {
            return AuthorizationErrors.MobileRoleProtected();
        }

        foreach (ResourceScope scope in await AssignmentScopesAsync(context, roleId))
        {
            EscalationVerdict verdict =
                PrivilegeEscalationRules.CanGrant(context.ActorGrants.Grants, permissionIds, scope);

            if (verdict == EscalationVerdict.UnknownPermission)
            {
                return AuthorizationErrors.UnknownPermission();
            }

            if (verdict != EscalationVerdict.Allowed)
            {
                return AuthorizationErrors.PrivilegeEscalation();
            }
        }

        return null;
    }

    private bool IsMobileDefaultRole(RoleId roleId) =>
        Guid.TryParse(mobileDefaults.DefaultRoleId, out Guid configured) && configured == roleId.Value;

    private Task<bool> ActorHoldsRoleAsync(OperationContext context, RoleId roleId) =>
        dbContext.Set<UserRole>().AnyAsync(
            assignment => assignment.UserId == context.Actor
                          && assignment.RoleId == roleId
                          && assignment.EndedAtUtc == null,
            context.CancellationToken);

    // --- Lecturas dentro de la transacción ---

    private Task<List<PermissionId>> RolePermissionIdsAsync(RoleId roleId, CancellationToken cancellationToken) =>
        dbContext.Set<RolePermission>()
            .AsNoTracking()
            .Where(rp => rp.RoleId == roleId)
            .Select(rp => rp.PermissionId)
            .ToListAsync(cancellationToken);

    private async Task<UserRole?> FindAssignmentAsync(
        UserRoleId userRoleId,
        UserId userId,
        CancellationToken cancellationToken)
    {
        UserRole? userRole = await dbContext.Set<UserRole>()
            .FirstOrDefaultAsync(assignment => assignment.Id == userRoleId, cancellationToken);

        return userRole is not null && userRole.UserId == userId ? userRole : null;
    }

    private async Task<IReadOnlyList<ResourceScope>> AssignmentScopesAsync(
        OperationContext context,
        RoleId roleId)
    {
        var rows = await dbContext.Set<UserRole>()
            .AsNoTracking()
            .Where(assignment => assignment.RoleId == roleId && assignment.EndedAtUtc == null)
            .Select(assignment => new { assignment.ScopeType, assignment.EstablishmentId, assignment.BranchId })
            .Distinct()
            .ToListAsync(context.CancellationToken);

        var scopes = new List<ResourceScope>(rows.Count);

        foreach (var row in rows)
        {
            scopes.Add(await ResolveScopeAsync(
                row.ScopeType, row.EstablishmentId, row.BranchId, context.CancellationToken));
        }

        return scopes;
    }

    /// <summary>
    /// Convierte el alcance de una asignación en el recurso que cubre. El establecimiento de una
    /// sede se resuelve en la transacción; si no existe, solo una concesión Global la cubre.
    /// </summary>
    private async Task<ResourceScope> ResolveScopeAsync(
        ScopeType scopeType,
        EstablishmentId? establishmentId,
        EstablishmentBranchId? branchId,
        CancellationToken cancellationToken)
    {
        switch (scopeType)
        {
            case ScopeType.Establishment when establishmentId is { } establishment:
                return ResourceScope.ForEstablishment(establishment);

            case ScopeType.Branch when branchId is { } branch:
                var row = await dbContext.Set<EstablishmentBranch>()
                    .AsNoTracking()
                    .Where(candidate => candidate.Id == branch)
                    .Select(candidate => new { candidate.EstablishmentId })
                    .FirstOrDefaultAsync(cancellationToken);

                return ResourceScope.ForBranch(branch, row?.EstablishmentId);

            default:
                // Global, o un alcance incompleto: solo una concesión Global lo cubre (lo exige el
                // alcance Global; para uno incoherente no existe cobertura posible).
                return scopeType == ScopeType.Global
                    ? ResourceScope.Global
                    : ResourceScope.ForBranch(new EstablishmentBranchId(Guid.Empty), null);
        }
    }

    private static Result ToResult(Result<bool> result) =>
        result.IsSuccess ? Result.Success() : Result.Failure(result.Error);
}
