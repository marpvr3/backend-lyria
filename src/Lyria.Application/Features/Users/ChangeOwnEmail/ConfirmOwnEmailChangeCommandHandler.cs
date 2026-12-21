using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Notifications;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Abstractions.Services;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.Authentication;
using Lyria.Domain.Permissions;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Domain.Users.EmailChanges;
using Microsoft.Extensions.Logging;

namespace Lyria.Application.Features.Users.ChangeOwnEmail;

/// <summary>
/// Confirma el cambio de correo de la persona autenticada con el código recibido en el nuevo correo.
/// </summary>
/// <remarks>
/// Todos los rechazos de la solicitud (inexistente, ajena —solo se resuelve la propia—, vencida, agotada, emitida con otra
/// versión de seguridad o con código incorrecto) devuelven el mismo error genérico. Un código incorrecto contabiliza el
/// intento de forma persistente (atómica, aunque la confirmación se deniegue) y registra un evento de denegación sin el
/// código. La escritura efectiva (<see cref="IEmailChangeWriter.ConfirmAsync"/>) revalida cuenta activa, versión,
/// unicidad y vigencia dentro de la transacción. No se emiten tokens: la persona debe iniciar sesión de nuevo. El aviso al
/// correo anterior se envía DESPUÉS del commit y su fallo no cambia la respuesta (el cambio ya es efectivo).
/// </remarks>
public sealed class ConfirmOwnEmailChangeCommandHandler(
    ICurrentUser currentUser,
    IPermissionEvaluator evaluator,
    IUserRepository userRepository,
    IEmailChangeRequestRepository requestRepository,
    IEmailChangeWriter writer,
    IEmailVerificationCodeHasher codeHasher,
    IEmailChangeDefaults defaults,
    IEmailSender emailSender,
    ISecurityEventRecorder eventRecorder,
    TimeProvider timeProvider,
    ILogger<ConfirmOwnEmailChangeCommandHandler> logger)
    : ICommandHandler<ConfirmOwnEmailChangeCommand>
{
    public async ValueTask<Result> Handle(
        ConfirmOwnEmailChangeCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        UserId? userId = currentUser.UserId;
        int? tokenVersion = currentUser.SecurityVersion.AcceptedVersion;

        if (userId is null || tokenVersion is null)
        {
            return Result.Failure(AuthenticationErrors.NotAuthenticated());
        }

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

        Result invalidCode = Result.Failure(UserErrors.EmailChangeCodeInvalid());

        EmailChangeRequest? request = await requestRepository.GetPendingAsync(userId.Value, cancellationToken);
        DateTime utcNow = timeProvider.GetUtcNow().UtcDateTime;

        // Sin solicitud canjeable (también si la emitió otra versión de seguridad): no admite intentos ni los cuenta.
        if (request is null || !request.IsRedeemable(utcNow, tokenVersion.Value, defaults.MaximumFailedAttempts))
        {
            EmailChangeLog.ConfirmationRejected(logger);

            return invalidCode;
        }

        if (!codeHasher.Matches(
                request.CodeHash,
                EmailChangeBinding.Bind(userId.Value, request.Id, request.NewEmail, command.Code)))
        {
            // El intento se contabiliza de forma persistente aunque la confirmación sea denegada.
            await writer.RegisterFailedAttemptAsync(request.Id, defaults.MaximumFailedAttempts, cancellationToken);

            await eventRecorder.RecordAsync(
                SecurityEventDraft.Create(
                    SecurityEventTypes.EmailChanged,
                    SecurityEventOutcome.Denied,
                    userId,
                    "User",
                    userId.Value.Value,
                    code: "InvalidCode"),
                cancellationToken);

            EmailChangeLog.ConfirmationRejected(logger);

            return invalidCode;
        }

        string previousEmail = user.Email;
        string userName = user.Name;
        string newEmail = request.NewEmail;

        EmailChangeConfirmationOutcome written = await writer.ConfirmAsync(
            user, request, tokenVersion.Value, defaults.MaximumFailedAttempts, cancellationToken);

        switch (written)
        {
            case EmailChangeConfirmationOutcome.Changed:
                break;
            case EmailChangeConfirmationOutcome.EmailTaken:
                return Result.Failure(UserErrors.EmailAlreadyExists());
            case EmailChangeConfirmationOutcome.RequestNoLongerValid:
                EmailChangeLog.ConfirmationRejected(logger);

                return invalidCode;
            default:
                return Result.Failure(UserErrors.EmailChangeConflict());
        }

        EmailChangeLog.Confirmed(logger, userId.Value.Value);

        // Aviso al correo anterior, ya sin transacción y con el cambio confirmado: ningún fallo, tampoco una cancelación
        // (cliente desconectado o tiempo de espera del proveedor), puede convertir en error un cambio ya efectivo.
        try
        {
            await emailSender.SendEmailChangedNoticeAsync(
                previousEmail, userName, EmailChangeBinding.Mask(newEmail), cancellationToken);
        }
        catch (Exception exception)
        {
            EmailChangeLog.NoticeDeliveryFailed(logger, userId.Value.Value, exception);
        }

        return Result.Success();
    }
}
