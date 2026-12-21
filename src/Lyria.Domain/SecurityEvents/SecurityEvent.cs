using Lyria.Domain.Abstractions;
using Lyria.Domain.Users;

namespace Lyria.Domain.SecurityEvents;

/// <summary>
/// Evento del log de seguridad. Es de solo anexado (append-only): una vez creado no se
/// modifica ni expone operaciones de cambio.
/// </summary>
/// <remarks>
/// No debe contener contraseñas, tokens, códigos de verificación ni secretos, ni los valores
/// completos de la entrada de una operación: <see cref="Detail"/> solo guarda la información
/// estrictamente necesaria para identificarla.
/// </remarks>
public sealed class SecurityEvent : Entity<SecurityEventId>
{
    public const int EventTypeMaxLength = 100;
    public const int DatabaseOperatorMaxLength = 128;
    public const int ResourceTypeMaxLength = 100;
    public const int CodeMaxLength = 100;
    public const int DetailMaxLength = 1000;
    public const int CorrelationIdMaxLength = 64;

    public DateTime OccurredAtUtc { get; private set; }
    public string EventType { get; private set; } = null!;
    public SecurityEventOutcome Outcome { get; private set; }

    /// <summary>
    /// Usuario que ejecutó la operación; <see langword="null"/> cuando no existe.
    /// </summary>
    public UserId? ActorUserId { get; private set; }

    /// <summary>
    /// Identidad de base de datos del operador, cuando la operación proviene de un
    /// procedimiento operativo y no de la API.
    /// </summary>
    public string? DatabaseOperator { get; private set; }

    public string? ResourceType { get; private set; }
    public Guid? ResourceId { get; private set; }
    public string? Code { get; private set; }
    public string? Detail { get; private set; }
    public string? CorrelationId { get; private set; }

    private SecurityEvent()
    {
    }

    private SecurityEvent(
        SecurityEventId id,
        DateTime occurredAtUtc,
        string eventType,
        SecurityEventOutcome outcome,
        UserId? actorUserId,
        string? databaseOperator,
        string? resourceType,
        Guid? resourceId,
        string? code,
        string? detail,
        string? correlationId)
        : base(id)
    {
        OccurredAtUtc = occurredAtUtc;
        EventType = eventType;
        Outcome = outcome;
        ActorUserId = actorUserId;
        DatabaseOperator = databaseOperator;
        ResourceType = resourceType;
        ResourceId = resourceId;
        Code = code;
        Detail = detail;
        CorrelationId = correlationId;
    }

    public static SecurityEvent Create(
        SecurityEventId id,
        DateTime occurredAtUtc,
        string eventType,
        SecurityEventOutcome outcome,
        UserId? actorUserId = null,
        string? databaseOperator = null,
        string? resourceType = null,
        Guid? resourceId = null,
        string? code = null,
        string? detail = null,
        string? correlationId = null)
    {
        if (id.Value == Guid.Empty)
        {
            throw new SecurityEventException("El identificador del evento es obligatorio.");
        }

        string normalizedEventType = Normalize(eventType) ?? string.Empty;

        if (normalizedEventType.Length == 0)
        {
            throw new SecurityEventException("El tipo de evento es obligatorio.");
        }

        ValidateLength(normalizedEventType, EventTypeMaxLength, "El tipo de evento");

        if (!Enum.IsDefined(outcome))
        {
            throw new SecurityEventException($"El resultado '{outcome}' no es válido.");
        }

        if (actorUserId is { } actor && actor.Value == Guid.Empty)
        {
            throw new SecurityEventException("El usuario actor no es válido.");
        }

        string? normalizedOperator = Normalize(databaseOperator);
        string? normalizedResourceType = Normalize(resourceType);
        string? normalizedCode = Normalize(code);
        string? normalizedDetail = Normalize(detail);
        string? normalizedCorrelationId = Normalize(correlationId);

        ValidateLength(normalizedOperator, DatabaseOperatorMaxLength, "El operador de base de datos");
        ValidateLength(normalizedResourceType, ResourceTypeMaxLength, "El tipo de recurso");
        ValidateLength(normalizedCode, CodeMaxLength, "El código");
        ValidateLength(normalizedDetail, DetailMaxLength, "El detalle");
        ValidateLength(normalizedCorrelationId, CorrelationIdMaxLength, "El identificador de correlación");

        return new SecurityEvent(
            id,
            occurredAtUtc,
            normalizedEventType,
            outcome,
            actorUserId,
            normalizedOperator,
            normalizedResourceType,
            resourceId,
            normalizedCode,
            normalizedDetail,
            normalizedCorrelationId);
    }

    private static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim();
    }

    private static void ValidateLength(string? value, int maxLength, string field)
    {
        if (value is not null && value.Length > maxLength)
        {
            throw new SecurityEventException(
                $"{field} no puede superar los {maxLength} caracteres.");
        }
    }
}
