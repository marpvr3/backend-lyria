using System.ComponentModel.DataAnnotations;

namespace Lyria.Infrastructure.Security;

/// <summary>
/// Política del restablecimiento de contraseña, bajo la sección "PasswordReset". Todos los valores tienen un valor por
/// defecto: no se requiere configuración nueva ni se modifica <c>appsettings.json</c>. El HMAC del código reutiliza el secreto
/// de la verificación de correo (<see cref="EmailVerificationOptions"/>, ya obligatorio al arrancar), con separación de
/// dominio (<c>password-reset|…</c>).
/// </summary>
/// <remarks>
/// Justificación de los valores: 15 minutos de vigencia y 5 intentos por solicitud, como la verificación y el cambio de
/// correo (un código de seis dígitos con 5 intentos tiene una probabilidad de acierto de 5 entre un millón por solicitud).
/// Intervalo de 60 s entre solicitudes y tope de 5 solicitudes por 24 h por cuenta, PERSISTIDOS: acotan los intentos totales
/// a 25 por día y por cuenta aunque se pidan códigos nuevos (cada solicitud nueva solo reinicia el contador de ESA solicitud,
/// no el tope) y limitan el volumen de correos que una tercera persona puede provocar hacia la víctima.
/// </remarks>
public sealed class PasswordResetOptions
{
    public const string SectionName = "PasswordReset";

    [Range(1, int.MaxValue, ErrorMessage = "La vigencia (PasswordReset:ExpirationMinutes) debe ser mayor que cero.")]
    public int ExpirationMinutes { get; set; } = 15;

    [Range(1, int.MaxValue, ErrorMessage = "El máximo de intentos (PasswordReset:MaximumFailedAttempts) debe ser mayor que cero.")]
    public int MaximumFailedAttempts { get; set; } = 5;

    [Range(1, int.MaxValue, ErrorMessage = "El intervalo (PasswordReset:RequestCooldownSeconds) debe ser mayor que cero.")]
    public int RequestCooldownSeconds { get; set; } = 60;

    [Range(1, int.MaxValue, ErrorMessage = "El tope (PasswordReset:MaximumRequestsPerWindow) debe ser mayor que cero.")]
    public int MaximumRequestsPerWindow { get; set; } = 5;

    [Range(1, int.MaxValue, ErrorMessage = "La ventana (PasswordReset:RequestWindowHours) debe ser mayor que cero.")]
    public int RequestWindowHours { get; set; } = 24;
}
