using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Common.Errors;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.UserRoles;
using Lyria.Application.Features.Users;
using Lyria.Domain.Roles;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;
using RoleErrors = Lyria.Application.Features.Roles.RoleErrors;

namespace Lyria.Application.UnitTests.Fakes;

/// <summary>
/// Escritor administrativo en memoria. Aplica las mismas operaciones de dominio y devuelve los
/// mismos errores que producían los manejadores antes de la entrega 6, SIN guardas ni bloqueo:
/// las guardas se prueban con el escritor real (SQLite) y las pruebas de arquitectura. Registra
/// el actor con el que se invocó cada operación.
/// </summary>
internal sealed class FakeAdministrativeWriter(
    IUserRepository users,
    IRoleRepository roles,
    IUserRoleRepository userRoles,
    TimeProvider timeProvider) : IAdministrativeWriter
{
    public List<(string Operation, UserId Actor)> Calls { get; } = [];

    /// <summary>Si se define, la operación devuelve este error sin tocar nada (simula una guarda).</summary>
    public Error? Rejection { get; set; }

    public async Task<Result<UserRoleId>> AssignRoleAsync(AssignRoleRequest request, CancellationToken cancellationToken)
    {
        Calls.Add((nameof(AssignRoleAsync), request.Actor));

        if (Rejection is not null)
        {
            return Result.Failure<UserRoleId>(Rejection);
        }

        if (await users.GetByIdAsync(request.UserId, cancellationToken) is null)
        {
            return Result.Failure<UserRoleId>(UserRoleErrors.UserNotFound(request.UserId.Value));
        }

        if (await roles.GetByIdAsync(request.RoleId, cancellationToken) is null)
        {
            return Result.Failure<UserRoleId>(UserRoleErrors.RoleNotFound(request.RoleId.Value));
        }

        var userRole = UserRole.Assign(
            UserRoleId.New(),
            request.UserId,
            request.RoleId,
            request.ScopeType,
            request.EstablishmentId,
            request.BranchId,
            timeProvider.GetUtcNow().UtcDateTime,
            UserRoleOrigin.Administrative,
            request.Actor);

        await userRoles.AddAsync(userRole, cancellationToken);
        await userRoles.SaveChangesAsync(cancellationToken);

        return Result.Success(userRole.Id);
    }

    public Task<Result> SetAssignmentActiveAsync(
        UserId actor, UserId userId, UserRoleId userRoleId, bool isActive, CancellationToken cancellationToken) =>
        ChangeAssignmentAsync(
            nameof(SetAssignmentActiveAsync),
            actor,
            userId,
            userRoleId,
            userRole =>
            {
                if (isActive)
                {
                    userRole.Activate();
                }
                else
                {
                    userRole.Deactivate();
                }
            },
            "UserRoles.InvalidStatusChange",
            cancellationToken);

    public Task<Result> FinalizeAssignmentAsync(
        UserId actor, UserId userId, UserRoleId userRoleId, CancellationToken cancellationToken) =>
        ChangeAssignmentAsync(
            nameof(FinalizeAssignmentAsync),
            actor,
            userId,
            userRoleId,
            userRole => userRole.Finalize(timeProvider.GetUtcNow().UtcDateTime, actor),
            "UserRoles.InvalidFinalization",
            cancellationToken);

    public async Task<Result> SetRoleActiveAsync(
        UserId actor, RoleId roleId, bool isActive, CancellationToken cancellationToken)
    {
        Calls.Add((nameof(SetRoleActiveAsync), actor));

        if (Rejection is not null)
        {
            return Result.Failure(Rejection);
        }

        Role? role = await roles.GetByIdAsync(roleId, cancellationToken);

        if (role is null)
        {
            return Result.Failure(RoleErrors.NotFound(roleId.Value));
        }

        try
        {
            if (isActive)
            {
                role.Activate();
            }
            else
            {
                role.Deactivate();
            }
        }
        catch (RoleException exception)
        {
            return Result.Failure(Error.Validation("Roles.InvalidStatusChange", exception.Message));
        }

        await roles.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }

    public async Task<Result> SetUserStatusAsync(
        UserId actor, UserId userId, UserStatus newStatus, CancellationToken cancellationToken)
    {
        Calls.Add((nameof(SetUserStatusAsync), actor));

        if (Rejection is not null)
        {
            return Result.Failure(Rejection);
        }

        User? user = await users.GetByIdAsync(userId, cancellationToken);

        if (user is null)
        {
            return Result.Failure(UserErrors.NotFound(userId.Value));
        }

        try
        {
            user.ChangeStatus(newStatus);
        }
        catch (UserException exception)
        {
            return Result.Failure(Error.Validation("Users.InvalidStatusTransition", exception.Message));
        }

        await users.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }

    public Task<Result> AddRolePermissionAsync(
        UserId actor, RoleId roleId, string permissionCode, CancellationToken cancellationToken) =>
        throw new NotSupportedException("No hay endpoint de permisos de rol todavía.");

    public Task<Result> RemoveRolePermissionAsync(
        UserId actor, RoleId roleId, string permissionCode, CancellationToken cancellationToken) =>
        throw new NotSupportedException("No hay endpoint de permisos de rol todavía.");

    private async Task<Result> ChangeAssignmentAsync(
        string operation,
        UserId actor,
        UserId userId,
        UserRoleId userRoleId,
        Action<UserRole> change,
        string errorCode,
        CancellationToken cancellationToken)
    {
        Calls.Add((operation, actor));

        if (Rejection is not null)
        {
            return Result.Failure(Rejection);
        }

        UserRole? userRole = await userRoles.GetByIdAsync(userRoleId, cancellationToken);

        if (userRole is null || userRole.UserId != userId)
        {
            return Result.Failure(UserRoleErrors.NotFound(userRoleId.Value));
        }

        try
        {
            change(userRole);
        }
        catch (UserRoleException exception)
        {
            return Result.Failure(Error.Validation(errorCode, exception.Message));
        }

        await userRoles.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}
