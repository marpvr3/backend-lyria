using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.Authentication;
using Lyria.Domain.Roles;

namespace Lyria.Application.Features.Roles.SetActiveStatus;

/// <summary>
/// Activa o desactiva un rol. La escritura la realiza el escritor administrativo, que aplica el
/// bloqueo, las guardas (reactivación, rol móvil, último administrador) y el evento de
/// seguridad; este manejador no tiene otro camino de escritura.
/// </summary>
public sealed class SetRoleActiveStatusCommandHandler(
    IAdministrativeWriter administrativeWriter,
    ICurrentUser currentUser)
    : ICommandHandler<SetRoleActiveStatusCommand>
{
    public async ValueTask<Result> Handle(
        SetRoleActiveStatusCommand command,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } actor)
        {
            return Result.Failure(AuthenticationErrors.NotAuthenticated());
        }

        return await administrativeWriter.SetRoleActiveAsync(
            actor,
            new RoleId(command.Id),
            command.IsActive,
            cancellationToken);
    }
}
