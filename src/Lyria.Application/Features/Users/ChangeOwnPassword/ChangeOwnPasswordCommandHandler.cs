using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.Authentication;
using Lyria.Domain.Permissions;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;

namespace Lyria.Application.Features.Users.ChangeOwnPassword;

/// <summary>
/// Cambia la contraseña de la persona autenticada y cierra todas sus sesiones.
/// </summary>
/// <remarks>
/// La identidad procede de <see cref="ICurrentUser"/> y la decisión de autenticidad (cuenta activa y versión de
/// seguridad vigente) la toma el motor de autorización: una cuenta no activa o un token desactualizado reciben 401.
/// No se emiten tokens nuevos: la persona debe autenticarse de nuevo. La verificación de la contraseña actual se hace
/// FUERA de la transacción (el hashing es costoso y no debe mantener bloqueos) y el escritor la revalida con una
/// escritura condicionada al hash leído y a la versión que acredita el token, así que una lectura obsoleta no puede
/// autorizar el cambio. Una contraseña actual incorrecta registra un evento de denegación (sin contraseñas ni hashes).
/// </remarks>
public sealed class ChangeOwnPasswordCommandHandler(
    ICurrentUser currentUser,
    IPermissionEvaluator evaluator,
    IUserRepository userRepository,
    IPasswordHasher passwordHasher,
    IPasswordChangeWriter writer,
    ISecurityEventRecorder eventRecorder)
    : ICommandHandler<ChangeOwnPasswordCommand>
{
    public async ValueTask<Result> Handle(
        ChangeOwnPasswordCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        UserId? userId = currentUser.UserId;
        int? tokenVersion = currentUser.SecurityVersion.AcceptedVersion;

        if (userId is null || tokenVersion is null)
        {
            return Result.Failure(AuthenticationErrors.NotAuthenticated());
        }

        // Cuenta activa y versión de seguridad vigente: la decide el motor, igual que en /users/me.
        AuthorizationOutcome outcome = await evaluator.EvaluateAsync(
            new AccessRequirement(PermissionCodes.ProfilesUpdateOwn, AuthorizationTarget.ForOwner(userId.Value)),
            cancellationToken);

        if (outcome != AuthorizationOutcome.Allowed)
        {
            return Result.Failure(AuthenticationErrors.NotAuthenticated());
        }

        User? user = await userRepository.GetByIdAsync(userId.Value, cancellationToken);

        if (user is null)
        {
            return Result.Failure(AuthenticationErrors.NotAuthenticated());
        }

        if (passwordHasher.Verify(user.PasswordHash, command.CurrentPassword) == PasswordVerificationOutcome.Failed)
        {
            await eventRecorder.RecordAsync(
                SecurityEventDraft.Create(
                    SecurityEventTypes.PasswordChanged,
                    SecurityEventOutcome.Denied,
                    userId,
                    "User",
                    userId.Value.Value,
                    code: "InvalidCurrentPassword"),
                cancellationToken);

            return Result.Failure(UserErrors.CurrentPasswordIncorrect());
        }

        // La nueva contraseña no puede ser equivalente a la actual (misma cadena o mismo resultado de verificación).
        if (string.Equals(command.CurrentPassword, command.NewPassword, StringComparison.Ordinal)
            || passwordHasher.Verify(user.PasswordHash, command.NewPassword) != PasswordVerificationOutcome.Failed)
        {
            return Result.Failure(UserErrors.NewPasswordMustDiffer());
        }

        string newHash = passwordHasher.Hash(command.NewPassword);

        PasswordChangeOutcome written = await writer.ChangeAsync(user, newHash, tokenVersion.Value, cancellationToken);

        return written == PasswordChangeOutcome.Changed
            ? Result.Success()
            : Result.Failure(UserErrors.PasswordChangeConflict());
    }
}
