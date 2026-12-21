using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.Authentication;
using Lyria.Domain.Users;

namespace Lyria.Application.Features.Users.ChangeStatus;

/// <summary>
/// Cambia el estado de un usuario. La escritura la realiza el escritor administrativo, que aplica
/// el bloqueo, la protección del último administrador y el evento de seguridad; este manejador
/// no tiene otro camino de escritura.
/// </summary>
public sealed class ChangeUserStatusCommandHandler(
    IAdministrativeWriter administrativeWriter,
    ICurrentUser currentUser)
    : ICommandHandler<ChangeUserStatusCommand>
{
    public async ValueTask<Result> Handle(
        ChangeUserStatusCommand command,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } actor)
        {
            return Result.Failure(AuthenticationErrors.NotAuthenticated());
        }

        if (!Enum.TryParse<UserStatus>(command.Status, ignoreCase: true, out var newStatus)
            || !Enum.IsDefined(newStatus))
        {
            return Result.Failure(UserErrors.InvalidStatus());
        }

        return await administrativeWriter.SetUserStatusAsync(
            actor,
            new UserId(command.UserId),
            newStatus,
            cancellationToken);
    }
}
