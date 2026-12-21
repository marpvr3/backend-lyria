using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Notifications;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Abstractions.Services;
using Lyria.Application.Common.Results;
using Lyria.Domain.Users;
using Lyria.Domain.Users.PasswordResets;
using Microsoft.Extensions.Logging;

namespace Lyria.Application.Features.Authentication.PasswordReset;

/// <summary>
/// Emite un código de restablecimiento de contraseña y lo envía al correo verificado de la cuenta.
/// </summary>
/// <remarks>
/// La respuesta es SIEMPRE la misma —éxito con un mensaje genérico— sin importar si el correo no existe, la cuenta está
/// suspendida, eliminada o sin verificar, se alcanzó un límite persistido o el proveedor de correo falló: no revela si la
/// cuenta existe ni su estado. Solo una cuenta ACTIVA con correo verificado recibe un código. La solicitud no modifica la
/// contraseña, el estado ni la versión de seguridad, no cierra sesiones y no bloquea la cuenta.
///
/// El orden es estricto: los límites persistidos (intervalo y tope por ventana), la revocación de las solicitudes anteriores
/// y la inserción de la nueva ocurren dentro de la transacción del escritor, tras la guarda de la cuenta; el envío ocurre
/// DESPUÉS del commit, sin transacción abierta. Un fallo de envío se registra sin datos sensibles y no cambia la respuesta
/// pública. Residual conocido: la ruta de una cuenta elegible hace más trabajo (escritura y envío) que la de una inexistente,
/// de modo que un atacante con mediciones finas de tiempo podría distinguirlas; está acotado por el límite por IP y por los
/// límites persistidos, y se documenta en el diseño de seguridad de cuentas.
/// </remarks>
public sealed class RequestPasswordResetCommandHandler(
    IUserRepository userRepository,
    IPasswordResetWriter writer,
    IEmailVerificationCodeGenerator codeGenerator,
    IEmailVerificationCodeHasher codeHasher,
    IPasswordResetDefaults defaults,
    IEmailSender emailSender,
    TimeProvider timeProvider,
    ILogger<RequestPasswordResetCommandHandler> logger)
    : ICommandHandler<RequestPasswordResetCommand, PasswordResetRequestedResponse>
{
    public async ValueTask<Result<PasswordResetRequestedResponse>> Handle(
        RequestPasswordResetCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        Result<PasswordResetRequestedResponse> generic = Result.Success(PasswordResetRequestedResponse.Generic());

        // 1. Normalización con las mismas reglas que el registro y el inicio de sesión.
        string normalizedEmail = User.NormalizeEmail(command.Email);

        User? user = await userRepository.GetByEmailAsync(normalizedEmail, cancellationToken);

        // 2. Solo una cuenta activa con correo verificado puede recuperarse. Cualquier otra situación es indistinguible.
        if (user is null || user.Status != UserStatus.Active || !user.IsEmailVerified)
        {
            PasswordResetLog.RequestIgnored(logger);

            return generic;
        }

        DateTime utcNow = timeProvider.GetUtcNow().UtcDateTime;
        int version = user.SecurityVersion;

        // 3. Código criptográficamente seguro; solo su HMAC (ligado al propósito, usuario, solicitud y correo) se persiste.
        string code = codeGenerator.Generate();
        var requestId = PasswordResetRequestId.New();

        var created = PasswordResetRequest.Create(
            requestId,
            user.Id,
            codeHasher.ComputeHash(PasswordResetBinding.Bind(user.Id, requestId, user.Email, code)),
            version,
            utcNow,
            utcNow.AddMinutes(defaults.ExpirationMinutes));

        PasswordResetRequestOutcome written = await writer.RequestAsync(user, created, version, cancellationToken);

        if (written != PasswordResetRequestOutcome.Created)
        {
            PasswordResetLog.RequestIgnored(logger);

            return generic;
        }

        PasswordResetLog.CodeIssued(logger, user.Id.Value);

        // 4. Envío posterior al commit. Un fallo del proveedor no revierte nada ni cambia la respuesta pública.
        try
        {
            await emailSender.SendPasswordResetCodeAsync(
                user.Email, user.Name, code, created.ExpiresAtUtc, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            PasswordResetLog.CodeDeliveryFailed(logger, user.Id.Value, exception);
        }

        return generic;
    }
}
