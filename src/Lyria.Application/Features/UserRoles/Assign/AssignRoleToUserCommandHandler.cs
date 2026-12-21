using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.Authentication;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Roles;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;

namespace Lyria.Application.Features.UserRoles.Assign;

public sealed class AssignRoleToUserCommandHandler(
    IUserRepository userRepository,
    IRoleRepository roleRepository,
    IEstablishmentReadService establishmentReadService,
    IEstablishmentBranchReadService branchReadService,
    IAdministrativeWriter administrativeWriter,
    ICurrentUser currentUser)
    : ICommandHandler<AssignRoleToUserCommand, UserRoleId>
{
    public async ValueTask<Result<UserRoleId>> Handle(
        AssignRoleToUserCommand command,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } actor)
        {
            return Result.Failure<UserRoleId>(AuthenticationErrors.NotAuthenticated());
        }

        var userId = new UserId(command.UserId);

        User? user = await userRepository.GetByIdAsync(userId, cancellationToken);

        if (user is null)
        {
            return Result.Failure<UserRoleId>(
                UserRoleErrors.UserNotFound(command.UserId));
        }

        var roleId = new RoleId(command.RoleId);

        Role? role = await roleRepository.GetByIdAsync(roleId, cancellationToken);

        if (role is null)
        {
            return Result.Failure<UserRoleId>(
                UserRoleErrors.RoleNotFound(command.RoleId));
        }

        if (!Enum.TryParse<ScopeType>(command.ScopeType, ignoreCase: true, out var scopeType))
        {
            return Result.Failure<UserRoleId>(UserRoleErrors.InvalidScope());
        }

        EstablishmentId? establishmentId = null;
        EstablishmentBranchId? branchId = null;

        if (command.EstablishmentId.HasValue)
        {
            establishmentId = new EstablishmentId(command.EstablishmentId.Value);

            var establishment = await establishmentReadService.GetByIdAsync(
                establishmentId.Value, cancellationToken);

            if (establishment is null)
            {
                return Result.Failure<UserRoleId>(
                    UserRoleErrors.EstablishmentNotFound(command.EstablishmentId.Value));
            }
        }

        if (command.BranchId.HasValue)
        {
            branchId = new EstablishmentBranchId(command.BranchId.Value);

            var branch = await branchReadService.GetByIdAsync(
                branchId.Value, cancellationToken);

            if (branch is null)
            {
                return Result.Failure<UserRoleId>(
                    UserRoleErrors.BranchNotFound(command.BranchId.Value));
            }

            if (scopeType == ScopeType.Branch &&
                command.EstablishmentId.HasValue &&
                branch.EstablishmentId != command.EstablishmentId.Value)
            {
                return Result.Failure<UserRoleId>(
                    UserRoleErrors.BranchDoesNotBelongToEstablishment());
            }
        }

        // La asignacion no se escribe aqui: el escritor administrativo aplica el bloqueo, las guardas
        // contra el escalamiento, el registro del actor y el evento de seguridad en una transaccion.
        return await administrativeWriter.AssignRoleAsync(
            new AssignRoleRequest(actor, userId, roleId, scopeType, establishmentId, branchId),
            cancellationToken);
    }
}
