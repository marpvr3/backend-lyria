using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Notifications;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Abstractions.Services;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Results;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Domain.Users.PasswordResets;
using Microsoft.Extensions.Logging;

namespace Lyria.Application.Features.Authentication.PasswordReset;

/// <summary>
/// Restablece la contraseña con el código recibido en el correo verificado de la cuenta.
/// </summary>
/// <remarks>
/// Todos los rechazos (correo inexistente, cuenta no activa o sin correo verificado, solicitud inexistente, ajena, vencida,
/// usada, revocada, agotada, emitida bajo otra versión de seguridad o con código incorrecto) devuelven el mismo error
/// genérico. Un código incorrecto sobre una solicitud aplicable contabiliza el intento de forma persistente (atómica,
/// aunque la confirmación se deniegue) y registra un evento de denegación sin el código. La escritura efectiva
/// (<see cref="IPasswordResetWriter.ConfirmAsync"/>) revalida cuenta activa, versión y vigencia dentro de la transacción,
/// cambia el hash mediante el dominio e invalida todas las sesiones con el mecanismo común. No se emiten tokens ni se
/// inicia sesión: la persona debe autenticarse de nuevo. El aviso posterior se envía DESPUÉS del commit y su fallo o
/// cancelación no cambia la respuesta (el cambio ya es efectivo).
/// </remarks>
public sealed class ConfirmPasswordResetCommandHandler(
    IUserRepository userRepository,
    IPasswordResetRequestRepository requestRepository,
    IPasswordResetWriter writer,
    IEmailVerificationCodeHasher codeHasher,
    IPasswordHasher passwordHasher,
    IPasswordResetDefaults defaults,
    IEmailSender emailSender,
    ISecurityEventRecorder eventRecorder,
    TimeProvider timeProvider,
    ILogger<ConfirmPasswordResetCommandHandler> logger)
    : ICommandHandler<ConfirmPasswordResetCommand>
{
    public async ValueTask<Result> Handle(
        ConfirmPasswordResetCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        Result invalidCode = Result.Failure(PasswordResetErrors.InvalidCode());

        string normalizedEmail = User.NormalizeEmail(command.Email);

        User? user = await userRepository.GetByEmailAsync(normalizedEmail, cancellationToken);

        if (user is null || user.Status != UserStatus.Active || !user.IsEmailVerified)
        {
            PasswordResetLog.ConfirmationRejected(logger);

            return invalidCode;
        }

        PasswordResetRequest? request = await requestRepository.GetPendingAsync(user.Id, cancellationToken);
        DateTime utcNow = timeProvider.GetUtcNow().UtcDateTime;
        int version = user.SecurityVersion;

        // Sin solicitud canjeable (también si la emitió otra versión de seguridad): no admite intentos ni los cuenta.
        if (request is null || !request.IsRedeemable(utcNow, version, defaults.MaximumFailedAttempts))
        {
            PasswordResetLog.ConfirmationRejected(logger);

            return invalidCode;
        }

        if (!codeHasher.Matches(
                request.CodeHash,
                PasswordResetBinding.Bind(user.Id, request.Id, user.Email, command.Code)))
        {
            // El intento se contabiliza de forma persistente aunque la confirmación sea denegada.
            await writer.RegisterFailedAttemptAsync(request.Id, defaults.MaximumFailedAttempts, cancellationToken);

            await eventRecorder.RecordAsync(
                SecurityEventDraft.Create(
                    SecurityEventTypes.PasswordReset,
                    SecurityEventOutcome.Denied,
                    user.Id,
                    "User",
                    user.Id.Value,
                    code: "InvalidCode"),
                cancellationToken);

            PasswordResetLog.ConfirmationRejected(logger);

            return invalidCode;
        }

        // El hashing es costoso: solo se hace con el código ya demostrado y fuera de la transacción.
        string newHash = passwordHasher.Hash(command.NewPassword);
        string email = user.Email;
        string name = user.Name;

        PasswordResetConfirmationOutcome written = await writer.ConfirmAsync(
            user, request, newHash, version, defaults.MaximumFailedAttempts, cancellationToken);

        if (written != PasswordResetConfirmationOutcome.Reset)
        {
            PasswordResetLog.ConfirmationRejected(logger);

            return invalidCode;
        }

        PasswordResetLog.Confirmed(logger, user.Id.Value);

        // Aviso al correo de la cuenta, ya sin transacción y con el cambio confirmado: ningún fallo, tampoco una
        // cancelación, puede convertir en error un restablecimiento ya efectivo.
        try
        {
            await emailSender.SendPasswordResetNoticeAsync(email, name, cancellationToken);
        }
        catch (Exception exception)
        {
            PasswordResetLog.NoticeDeliveryFailed(logger, user.Id.Value, exception);
        }

        return Result.Success();
    }
}
