using System.ComponentModel.DataAnnotations;

namespace Lyria.Infrastructure.Security;

/// <summary>
/// Política del cambio de correo propio, bajo la sección "EmailChange". Todos los valores tienen un valor por defecto: no
/// se requiere configuración nueva ni se modifica <c>appsettings.json</c>. El HMAC del código reutiliza el secreto de la
/// verificación de correo (<see cref="EmailVerificationOptions"/>, ya obligatorio al arrancar), con separación de dominio.
/// </summary>
/// <remarks>
/// Justificación de los valores: 15 minutos de vigencia y 5 intentos por solicitud, como la verificación de correo; el
/// código se envía al nuevo correo y una persona legítima lo recibe en segundos. Intervalo de 60 s entre solicitudes y
/// tope de 5 solicitudes por 24 h por cuenta, PERSISTIDOS: acotan los intentos totales a 25 por día y por cuenta aunque se
/// pidan códigos nuevos (cada solicitud nueva solo reinicia el contador de ESA solicitud, no el tope).
/// </remarks>
public sealed class EmailChangeOptions
{
    public const string SectionName = "EmailChange";

    [Range(1, int.MaxValue, ErrorMessage = "La vigencia (EmailChange:ExpirationMinutes) debe ser mayor que cero.")]
    public int ExpirationMinutes { get; set; } = 15;

    [Range(1, int.MaxValue, ErrorMessage = "El máximo de intentos (EmailChange:MaximumFailedAttempts) debe ser mayor que cero.")]
    public int MaximumFailedAttempts { get; set; } = 5;

    [Range(1, int.MaxValue, ErrorMessage = "El intervalo (EmailChange:RequestCooldownSeconds) debe ser mayor que cero.")]
    public int RequestCooldownSeconds { get; set; } = 60;

    [Range(1, int.MaxValue, ErrorMessage = "El tope (EmailChange:MaximumRequestsPerWindow) debe ser mayor que cero.")]
    public int MaximumRequestsPerWindow { get; set; } = 5;

    [Range(1, int.MaxValue, ErrorMessage = "La ventana (EmailChange:RequestWindowHours) debe ser mayor que cero.")]
    public int RequestWindowHours { get; set; } = 24;
}
