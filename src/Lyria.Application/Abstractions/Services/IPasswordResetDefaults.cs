namespace Lyria.Application.Abstractions.Services;

/// <summary>
/// Parámetros de política del restablecimiento de contraseña. El secreto con el que se calcula el HMAC del código es el de
/// la verificación de correo y no forma parte de este contrato.
/// </summary>
public interface IPasswordResetDefaults
{
    /// <summary>Minutos de vigencia del código.</summary>
    int ExpirationMinutes { get; }

    /// <summary>Intentos fallidos que invalidan una solicitud.</summary>
    int MaximumFailedAttempts { get; }

    /// <summary>Segundos mínimos entre dos solicitudes de la misma cuenta (persistido, no se elude cambiando de IP).</summary>
    int RequestCooldownSeconds { get; }

    /// <summary>Solicitudes máximas por cuenta dentro de <see cref="RequestWindowHours"/> (persistido).</summary>
    int MaximumRequestsPerWindow { get; }

    /// <summary>Horas de la ventana del tope de solicitudes.</summary>
    int RequestWindowHours { get; }
}
