using Microsoft.Extensions.Logging;

namespace Lyria.Application.Features.MobileRegistrations;

/// <summary>
/// Mensajes de registro del registro móvil, generados con <see cref="LoggerMessageAttribute"/>.
/// </summary>
/// <remarks>
/// No se registran datos del usuario ni el identificador del rol configurado.
/// </remarks>
internal static partial class MobileRegistrationLog
{
    [LoggerMessage(
        EventId = 1320,
        Level = LogLevel.Error,
        Message = "El registro móvil fue rechazado: el rol predeterminado contiene permisos privilegiados " +
                  "o hay una operación administrativa en curso.")]
    public static partial void RoleNotSafe(ILogger logger);
}
