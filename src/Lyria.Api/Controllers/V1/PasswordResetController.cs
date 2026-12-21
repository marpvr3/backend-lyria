using Lyria.Api.Extensions;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.Authentication.PasswordReset;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Lyria.Api.Controllers.V1;

/// <summary>
/// Recuperación y restablecimiento de la contraseña de una persona que la olvidó.
/// </summary>
/// <remarks>
/// Los dos endpoints son anónimos por definición: la persona no puede iniciar sesión, así que no dispone de un access token.
/// Ambos están sujetos a limitación de solicitudes por dirección IP, además de los límites persistidos por cuenta y por
/// solicitud.
///
/// Ninguno emite tokens ni inicia sesión: tras restablecer la contraseña, la persona debe autenticarse de nuevo con
/// <c>POST /api/v1/auth/login</c>. El código viaja en el cuerpo de la solicitud, por lo que la API debe exponerse siempre
/// sobre HTTPS.
/// </remarks>
[ApiController]
[Route("api/v1/auth/password-reset")]
[Produces("application/json")]
[Tags("Restablecimiento de Contraseña")]
[AllowAnonymous]
public sealed class PasswordResetController(IMediator mediator) : ControllerBase
{
    /// <summary>
    /// Solicita un código para restablecer la contraseña.
    /// </summary>
    /// <param name="request">Correo electrónico de la cuenta.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>Mensaje genérico de confirmación de la solicitud.</returns>
    /// <remarks>
    /// La respuesta es siempre 202 con el mismo mensaje, exista o no la cuenta y sea cual sea su estado o el resultado del
    /// envío: no revela si el correo está registrado. Solo una cuenta activa con correo verificado recibe realmente un
    /// código, y solo si no se alcanzaron los límites persistidos (intervalo mínimo y tope por 24 horas).
    ///
    /// Emitir un código invalida los anteriores. La solicitud no modifica la contraseña, no cierra sesiones y no bloquea la
    /// cuenta.
    /// </remarks>
    /// <response code="202">Solicitud aceptada.</response>
    /// <response code="400">Datos de entrada inválidos.</response>
    /// <response code="429">Se superó el límite de solicitudes permitidas.</response>
    /// <response code="500">Error interno del servidor.</response>
    [HttpPost("request")]
    [Consumes("application/json")]
    [EnableRateLimiting(RateLimitingExtensions.PasswordResetRequestPolicyName)]
    [ProducesResponseType<PasswordResetRequestedResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> RequestCode(
        [FromBody] RequestPasswordResetRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        Result<PasswordResetRequestedResponse> result =
            await mediator.Send(new RequestPasswordResetCommand(request.Email), cancellationToken);

        if (result.IsFailure)
        {
            return result.ToProblemResult();
        }

        return Accepted(result.Value);
    }

    /// <summary>
    /// Restablece la contraseña con el código recibido.
    /// </summary>
    /// <param name="request">Correo de la cuenta, código de seis dígitos y nueva contraseña.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <remarks>
    /// Al restablecer, se invalidan TODAS las sesiones de la cuenta (access y refresh tokens) y las demás solicitudes de
    /// recuperación o cambio de correo pendientes. El código es de un solo uso. No se emite ningún token: la persona debe
    /// iniciar sesión de nuevo con la nueva contraseña.
    ///
    /// Todos los rechazos devuelven exactamente la misma respuesta 400 con el código <c>PasswordReset.InvalidCode</c>: un
    /// correo inexistente, una cuenta no activa o sin correo verificado, y un código incorrecto, vencido, revocado, usado o
    /// con los intentos agotados son indistinguibles entre sí. Una nueva contraseña que incumple la política recibe un 400
    /// de validación, independiente del estado de la cuenta.
    /// </remarks>
    /// <response code="204">Contraseña restablecida y sesiones anteriores invalidadas.</response>
    /// <response code="400">El código no es válido o ha vencido, o los datos de entrada son inválidos.</response>
    /// <response code="429">Se superó el límite de solicitudes permitidas.</response>
    /// <response code="500">Error interno del servidor.</response>
    [HttpPost("confirm")]
    [Consumes("application/json")]
    [EnableRateLimiting(RateLimitingExtensions.PasswordResetConfirmPolicyName)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Confirm(
        [FromBody] ConfirmPasswordResetRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        Result result = await mediator.Send(
            new ConfirmPasswordResetCommand(request.Email, request.Code, request.NewPassword),
            cancellationToken);

        if (result.IsFailure)
        {
            return result.ToProblemResult();
        }

        return NoContent();
    }
}

/// <summary>
/// Solicitud de código de restablecimiento de contraseña.
/// </summary>
/// <param name="Email">Correo electrónico de la cuenta.</param>
public sealed record RequestPasswordResetRequest(string Email);

/// <summary>
/// Confirmación del restablecimiento de contraseña.
/// </summary>
/// <param name="Email">Correo electrónico de la cuenta.</param>
/// <param name="Code">Código de seis dígitos recibido por correo. Puede comenzar por cero. Nunca se almacena en claro ni se registra.</param>
/// <param name="NewPassword">Nueva contraseña. Nunca se almacena en claro ni se registra.</param>
public sealed record ConfirmPasswordResetRequest(string Email, string Code, string NewPassword);
