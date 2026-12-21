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
/// Solicita el cambio de correo de la persona autenticada: valida identidad, cuenta activa, versión de seguridad,
/// contraseña actual y correo nuevo (distinto y único); registra la solicitud (el correo actual NO
/// cambia) y envía el código al NUEVO correo.
/// </summary>
/// <remarks>
/// El orden es estricto: el envío ocurre DESPUÉS de confirmar la transacción, sin transacción abierta. Si el envío falla,
/// la solicitud ya está registrada y no se revierte (vence sola y la siguiente solicitud la revoca): la respuesta es 503
/// con un mensaje que indica que el código no se envió, nunca un éxito engañoso. Los límites (intervalo y tope por
/// ventana) se calculan sobre las solicitudes PERSISTIDAS de cualquier estado, dentro de la transacción del escritor y tras
/// la guarda de la cuenta: reenviar o crear solicitudes nuevas no los elude y las simultáneas no los superan. Antes del
/// código, y sin él, se avisa al correo ANTERIOR (OWASP: avisar al titular al solicitar, no solo al confirmar). La contraseña actual se verifica FUERA de la transacción; la escritura exige
/// además la versión que acredita el token, así que una lectura obsoleta no autoriza el registro.
/// </remarks>
public sealed class RequestOwnEmailChangeCommandHandler(
    ICurrentUser currentUser,
    IPermissionEvaluator evaluator,
    IUserRepository userRepository,
    IPasswordHasher passwordHasher,
    IEmailChangeWriter writer,
    IEmailVerificationCodeGenerator codeGenerator,
    IEmailVerificationCodeHasher codeHasher,
    IEmailChangeDefaults defaults,
    IEmailSender emailSender,
    ISecurityEventRecorder eventRecorder,
    TimeProvider timeProvider,
    ILogger<RequestOwnEmailChangeCommandHandler> logger)
    : ICommandHandler<RequestOwnEmailChangeCommand, OwnEmailChangeRequestedResponse>
{
    public async ValueTask<Result<OwnEmailChangeRequestedResponse>> Handle(
        RequestOwnEmailChangeCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        UserId? userId = currentUser.UserId;
        int? tokenVersion = currentUser.SecurityVersion.AcceptedVersion;

        if (userId is null || tokenVersion is null)
        {
            return Result.Failure<OwnEmailChangeRequestedResponse>(AuthenticationErrors.NotAuthenticated());
        }

        // Cuenta activa y versión vigente: la decide el motor, igual que en /users/me.
        AuthorizationOutcome outcome = await evaluator.EvaluateAsync(
            new AccessRequirement(PermissionCodes.ProfilesUpdateOwn, AuthorizationTarget.ForOwner(userId.Value)),
            cancellationToken);

        if (outcome != AuthorizationOutcome.Allowed)
        {
            return Result.Failure<OwnEmailChangeRequestedResponse>(AuthenticationErrors.NotAuthenticated());
        }

        User? user = await userRepository.GetByIdAsync(userId.Value, cancellationToken);

        if (user is null)
        {
            return Result.Failure<OwnEmailChangeRequestedResponse>(AuthenticationErrors.NotAuthenticated());
        }

        if (passwordHasher.Verify(user.PasswordHash, command.CurrentPassword) == PasswordVerificationOutcome.Failed)
        {
            await eventRecorder.RecordAsync(
                SecurityEventDraft.Create(
                    SecurityEventTypes.EmailChangeRequested,
                    SecurityEventOutcome.Denied,
                    userId,
                    "User",
                    userId.Value.Value,
                    code: "InvalidCurrentPassword"),
                cancellationToken);

            return Result.Failure<OwnEmailChangeRequestedResponse>(UserErrors.CurrentPasswordIncorrect());
        }

        string newEmail = User.NormalizeEmail(command.NewEmail);

        if (string.Equals(newEmail, user.Email, StringComparison.Ordinal))
        {
            return Result.Failure<OwnEmailChangeRequestedResponse>(UserErrors.NewEmailMustDiffer());
        }

        // Unicidad con las reglas existentes. La confirmación la revalida dentro de la transacción.
        if (await userRepository.ExistsByEmailAsync(newEmail, userId, cancellationToken))
        {
            return Result.Failure<OwnEmailChangeRequestedResponse>(UserErrors.EmailAlreadyExists());
        }

        DateTime utcNow = timeProvider.GetUtcNow().UtcDateTime;

        // Código criptográficamente seguro; solo su HMAC (ligado al usuario, a ESTA solicitud y al correo nuevo) llega a
        // la base de datos. Los límites persistidos (intervalo y tope por ventana) los evalúa el escritor dentro de la
        // transacción, tras la guarda de la cuenta.
        string code = codeGenerator.Generate();
        EmailChangeRequestId requestId = EmailChangeRequestId.New();

        var created = EmailChangeRequest.Create(
            requestId,
            userId.Value,
            newEmail,
            codeHasher.ComputeHash(EmailChangeBinding.Bind(userId.Value, requestId, newEmail, code)),
            tokenVersion.Value,
            utcNow,
            utcNow.AddMinutes(defaults.ExpirationMinutes));

        EmailChangeRequestOutcome written = await writer.RequestAsync(user, created, tokenVersion.Value, cancellationToken);

        if (written == EmailChangeRequestOutcome.RateLimited)
        {
            return Result.Failure<OwnEmailChangeRequestedResponse>(UserErrors.EmailChangeTooManyRequests());
        }

        if (written != EmailChangeRequestOutcome.Created)
        {
            return Result.Failure<OwnEmailChangeRequestedResponse>(UserErrors.EmailChangeConflict());
        }

        EmailChangeLog.Requested(logger, userId.Value.Value);

        // Aviso preventivo al correo ANTERIOR (sin código): la persona titular se entera de que alguien pidió el cambio
        // aunque la solicitud aún no se haya confirmado. Su fallo, o su cancelación, no cambia la respuesta.
        try
        {
            await emailSender.SendEmailChangeRequestedNoticeAsync(
                user.Email, user.Name, EmailChangeBinding.Mask(newEmail), created.ExpiresAtUtc, cancellationToken);
        }
        catch (Exception exception)
        {
            EmailChangeLog.RequestNoticeDeliveryFailed(logger, userId.Value.Value, exception);
        }

        // Envío del código posterior a la confirmación de la transacción, al NUEVO correo.
        try
        {
            await emailSender.SendEmailChangeCodeAsync(
                newEmail, user.Name, code, created.ExpiresAtUtc, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            EmailChangeLog.CodeDeliveryFailed(logger, userId.Value.Value, exception);

            return Result.Failure<OwnEmailChangeRequestedResponse>(UserErrors.EmailChangeDeliveryFailed());
        }

        return Result.Success(new OwnEmailChangeRequestedResponse(created.ExpiresAtUtc));
    }
}
