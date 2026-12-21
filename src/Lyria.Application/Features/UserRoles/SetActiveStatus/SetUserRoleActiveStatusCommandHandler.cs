using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.Authentication;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;

namespace Lyria.Application.Features.UserRoles.SetActiveStatus;

/// <summary>
/// Activa o desactiva una asignación. La escritura la realiza el escritor administrativo, que
/// aplica el bloqueo, las guardas (autoactivación, escalamiento, último administrador) y el
/// evento de seguridad; este manejador no tiene otro camino de escritura.
/// </summary>
public sealed class SetUserRoleActiveStatusCommandHandler(
    IAdministrativeWriter administrativeWriter,
    ICurrentUser currentUser)
    : ICommandHandler<SetUserRoleActiveStatusCommand>
{
    public async ValueTask<Result> Handle(
        SetUserRoleActiveStatusCommand command,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } actor)
        {
            return Result.Failure(AuthenticationErrors.NotAuthenticated());
        }

        return await administrativeWriter.SetAssignmentActiveAsync(
            actor,
            new UserId(command.UserId),
            new UserRoleId(command.UserRoleId),
            command.IsActive,
            cancellationToken);
    }
}
