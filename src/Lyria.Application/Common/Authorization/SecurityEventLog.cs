using Microsoft.Extensions.Logging;

namespace Lyria.Application.Common.Authorization;

/// <summary>
/// Mensajes de registro del escritor de eventos de seguridad.
/// </summary>
/// <remarks>
/// Respaldo cuando <c>EventosSeguridad</c> no puede escribirse: repite el contenido del evento,
/// que solo contiene códigos y plantillas. No se registra la excepción ni su mensaje, que podrían
/// incluir datos de conexión; solo su tipo.
/// </remarks>
public static partial class SecurityEventLog
{
    [LoggerMessage(
        EventId = 1310,
        Level = LogLevel.Error,
        Message = "No se pudo registrar el evento de seguridad {EventType} ({Outcome}) del actor {ActorUserId} " +
                  "sobre {ResourceType} {ResourceId}. Código {Code}. Detalle {Detail}. Causa {ExceptionType}.")]
    public static partial void WriteFailed(
        ILogger logger,
        string eventType,
        string outcome,
        Guid? actorUserId,
        string? resourceType,
        Guid? resourceId,
        string? code,
        string? detail,
        string exceptionType);

    [LoggerMessage(
        EventId = 1311,
        Level = LogLevel.Warning,
        Message = "Denegación de seguridad {EventType} del actor {ActorUserId} omitida por límite de tasa.")]
    public static partial void Throttled(ILogger logger, string eventType, Guid? actorUserId);
}
