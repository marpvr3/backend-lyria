using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.Authentication;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;

namespace Lyria.Application.Features.UserRoles.Finalize;

/// <summary>
/// Finaliza una asignación. La escritura la realiza el escritor administrativo, que aplica el
/// bloqueo, la protección del último administrador y el evento de seguridad, y registra quién
/// la finalizó; este manejador no tiene otro camino de escritura.
/// </summary>
public sealed class FinalizeUserRoleCommandHandler(
    IAdministrativeWriter administrativeWriter,
    ICurrentUser currentUser)
    : ICommandHandler<FinalizeUserRoleCommand>
{
    public async ValueTask<Result> Handle(
        FinalizeUserRoleCommand command,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } actor)
        {
            return Result.Failure(AuthenticationErrors.NotAuthenticated());
        }

        return await administrativeWriter.FinalizeAssignmentAsync(
            actor,
            new UserId(command.UserId),
            new UserRoleId(command.UserRoleId),
            cancellationToken);
    }
}
