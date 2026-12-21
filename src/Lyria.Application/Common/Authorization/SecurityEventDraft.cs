using System.Text.RegularExpressions;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;

namespace Lyria.Application.Common.Authorization;

/// <summary>
/// Evento de seguridad pendiente de registrarse. Se construye solo con códigos controlados y
/// plantillas: no admite texto libre, de modo que no puede transportar contraseñas, tokens,
/// correos, cadenas de conexión ni cuerpos de solicitudes.
/// </summary>
public sealed partial record SecurityEventDraft
{
    private SecurityEventDraft(
        string eventType,
        SecurityEventOutcome outcome,
        UserId? actorUserId,
        string? resourceType,
        Guid? resourceId,
        string? code,
        string? detail)
    {
        EventType = eventType;
        Outcome = outcome;
        ActorUserId = actorUserId;
        ResourceType = resourceType;
        ResourceId = resourceId;
        Code = code;
        Detail = detail;
    }

    public string EventType { get; }

    public SecurityEventOutcome Outcome { get; }

    public UserId? ActorUserId { get; }

    public string? ResourceType { get; }

    public Guid? ResourceId { get; }

    public string? Code { get; }

    public string? Detail { get; }

    /// <summary>
    /// Crea un borrador. El tipo debe pertenecer a <see cref="SecurityEventTypes"/>; el código, el
    /// tipo de recurso y el detalle solo admiten un alfabeto restringido: sin espacios, arrobas,
    /// comillas, barras ni otros caracteres de texto libre o de cadenas de conexión.
    /// </summary>
    public static SecurityEventDraft Create(
        string eventType,
        SecurityEventOutcome outcome,
        UserId? actorUserId = null,
        string? resourceType = null,
        Guid? resourceId = null,
        string? code = null,
        string? detail = null)
    {
        if (!SecurityEventTypes.All.Contains(eventType))
        {
            throw new ArgumentException("El tipo de evento no es un código controlado.", nameof(eventType));
        }

        Validate(resourceType, SecurityEvent.ResourceTypeMaxLength, nameof(resourceType));
        Validate(code, SecurityEvent.CodeMaxLength, nameof(code));
        Validate(detail, SecurityEvent.DetailMaxLength, nameof(detail));

        return new SecurityEventDraft(
            eventType, outcome, actorUserId, resourceType, resourceId, code, detail);
    }

    private static void Validate(string? value, int maxLength, string name)
    {
        if (value is null)
        {
            return;
        }

        if (value.Length > maxLength || !AllowedCharacters().IsMatch(value))
        {
            throw new ArgumentException(
                "El valor no cumple la plantilla controlada de eventos de seguridad.", name);
        }
    }

    // Letras, dígitos y los separadores de las plantillas (clave=valor separados por ';').
    [GeneratedRegex(@"^[A-Za-z0-9_.:=;,\-]*$")]
    private static partial Regex AllowedCharacters();
}
