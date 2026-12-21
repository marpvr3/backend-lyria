using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Lyria.Api.Extensions;

/// <summary>
/// Opciones de limitación de solicitudes de los endpoints de autenticación.
/// Se configura bajo la sección "RateLimiting:Authentication".
/// </summary>
public sealed class AuthenticationRateLimitOptions
{
    /// <summary>
    /// Nombre de la sección en la configuración.
    /// </summary>
    public const string SectionName = "RateLimiting:Authentication";

    /// <summary>
    /// Solicitudes permitidas por ventana y por cliente.
    /// </summary>
    [Range(1, int.MaxValue, ErrorMessage =
        "El límite de solicitudes (RateLimiting:Authentication:PermitLimit) debe ser mayor que cero.")]
    public int PermitLimit { get; set; } = 10;

    /// <summary>
    /// Duración de la ventana, en segundos.
    /// </summary>
    [Range(1, int.MaxValue, ErrorMessage =
        "La ventana (RateLimiting:Authentication:WindowSeconds) debe ser mayor que cero.")]
    public int WindowSeconds { get; set; } = 60;
}

/// <summary>
/// Opciones de limitación de solicitudes del reenvío de códigos de verificación.
/// Se configura bajo la sección "RateLimiting:EmailVerificationResend".
/// </summary>
/// <remarks>
/// Es el límite por dirección IP. Se suma —no sustituye— al intervalo mínimo persistido
/// por usuario, que sobrevive a un cambio de dirección del solicitante.
/// </remarks>
public sealed class EmailVerificationResendRateLimitOptions
{
    /// <summary>
    /// Nombre de la sección en la configuración.
    /// </summary>
    public const string SectionName = "RateLimiting:EmailVerificationResend";

    /// <summary>
    /// Solicitudes permitidas por ventana y por cliente.
    /// </summary>
    [Range(1, int.MaxValue, ErrorMessage =
        "El límite de solicitudes (RateLimiting:EmailVerificationResend:PermitLimit) debe ser mayor que cero.")]
    public int PermitLimit { get; set; } = 3;

    /// <summary>
    /// Duración de la ventana, en segundos.
    /// </summary>
    [Range(1, int.MaxValue, ErrorMessage =
        "La ventana (RateLimiting:EmailVerificationResend:WindowSeconds) debe ser mayor que cero.")]
    public int WindowSeconds { get; set; } = 900;
}

/// <summary>
/// Opciones de limitación de solicitudes de la confirmación de códigos.
/// Se configura bajo la sección "RateLimiting:EmailVerificationConfirm".
/// </summary>
/// <remarks>
/// Es el límite por dirección IP. Se suma al máximo de intentos fallidos que admite cada
/// código, que es la defensa real contra el recorrido del espacio de seis dígitos.
/// </remarks>
public sealed class EmailVerificationConfirmRateLimitOptions
{
    /// <summary>
    /// Nombre de la sección en la configuración.
    /// </summary>
    public const string SectionName = "RateLimiting:EmailVerificationConfirm";

    /// <summary>
    /// Solicitudes permitidas por ventana y por cliente.
    /// </summary>
    [Range(1, int.MaxValue, ErrorMessage =
        "El límite de solicitudes (RateLimiting:EmailVerificationConfirm:PermitLimit) debe ser mayor que cero.")]
    public int PermitLimit { get; set; } = 10;

    /// <summary>
    /// Duración de la ventana, en segundos.
    /// </summary>
    [Range(1, int.MaxValue, ErrorMessage =
        "La ventana (RateLimiting:EmailVerificationConfirm:WindowSeconds) debe ser mayor que cero.")]
    public int WindowSeconds { get; set; } = 900;
}

/// <summary>
/// Opciones de limitación de solicitudes del cambio de contraseña propio.
/// Se configura bajo la sección "RateLimiting:PasswordChange"; sin configuración se usan estos valores.
/// </summary>
/// <remarks>
/// Es el límite por PERSONA AUTENTICADA (claim <c>sub</c> de un access token ya validado, nunca un valor del cliente).
/// Cada solicitud cuenta, también las exitosas. Es un limitador en memoria por instancia, como el resto: se reinicia
/// con el proceso y no se comparte entre instancias.
/// </remarks>
public sealed class PasswordChangeRateLimitOptions
{
    /// <summary>
    /// Nombre de la sección en la configuración.
    /// </summary>
    public const string SectionName = "RateLimiting:PasswordChange";

    /// <summary>
    /// Solicitudes permitidas por ventana y por persona.
    /// </summary>
    [Range(1, int.MaxValue, ErrorMessage =
        "El límite de solicitudes (RateLimiting:PasswordChange:PermitLimit) debe ser mayor que cero.")]
    public int PermitLimit { get; set; } = 5;

    /// <summary>
    /// Duración de la ventana, en segundos.
    /// </summary>
    [Range(1, int.MaxValue, ErrorMessage =
        "La ventana (RateLimiting:PasswordChange:WindowSeconds) debe ser mayor que cero.")]
    public int WindowSeconds { get; set; } = 900;
}

/// <summary>
/// Opciones de limitación de la SOLICITUD de cambio de correo propio (sección "RateLimiting:EmailChangeRequest").
/// </summary>
/// <remarks>
/// Por persona autenticada. Es una capa en memoria por instancia; el límite real es el persistido por cuenta (intervalo
/// mínimo y tope por ventana en <c>CambiosCorreo</c>), que no se elude cambiando de instancia o reiniciando el proceso.
/// 3 por 15 minutos: cada solicitud verifica una contraseña y envía un correo.
/// </remarks>
public sealed class EmailChangeRequestRateLimitOptions
{
    public const string SectionName = "RateLimiting:EmailChangeRequest";

    [Range(1, int.MaxValue, ErrorMessage =
        "El límite de solicitudes (RateLimiting:EmailChangeRequest:PermitLimit) debe ser mayor que cero.")]
    public int PermitLimit { get; set; } = 3;

    [Range(1, int.MaxValue, ErrorMessage =
        "La ventana (RateLimiting:EmailChangeRequest:WindowSeconds) debe ser mayor que cero.")]
    public int WindowSeconds { get; set; } = 900;
}

/// <summary>
/// Opciones de limitación de la CONFIRMACIÓN de cambio de correo propio (sección "RateLimiting:EmailChangeConfirm").
/// </summary>
/// <remarks>
/// Por persona autenticada. Se suma al máximo de intentos fallidos persistido por solicitud, que es la defensa real
/// contra el recorrido del espacio de seis dígitos. 10 por 15 minutos.
/// </remarks>
public sealed class EmailChangeConfirmRateLimitOptions
{
    public const string SectionName = "RateLimiting:EmailChangeConfirm";

    [Range(1, int.MaxValue, ErrorMessage =
        "El límite de solicitudes (RateLimiting:EmailChangeConfirm:PermitLimit) debe ser mayor que cero.")]
    public int PermitLimit { get; set; } = 10;

    [Range(1, int.MaxValue, ErrorMessage =
        "La ventana (RateLimiting:EmailChangeConfirm:WindowSeconds) debe ser mayor que cero.")]
    public int WindowSeconds { get; set; } = 900;
}

/// <summary>
/// Opciones de limitación de la SOLICITUD de restablecimiento de contraseña (sección "RateLimiting:PasswordResetRequest").
/// </summary>
/// <remarks>
/// Por dirección IP (el endpoint es anónimo). Es una capa en memoria por instancia que NO depende de la existencia de la
/// cuenta: el 429 llega igual para cualquier correo. El límite por cuenta es el persistido (intervalo y tope por ventana en
/// <c>RestablecimientosContrasena</c>), que se aplica de forma silenciosa (la respuesta pública no cambia) para no revelar si
/// la cuenta existe. 5 por 15 minutos: cada solicitud elegible provoca un correo.
/// </remarks>
public sealed class PasswordResetRequestRateLimitOptions
{
    public const string SectionName = "RateLimiting:PasswordResetRequest";

    [Range(1, int.MaxValue, ErrorMessage =
        "El límite de solicitudes (RateLimiting:PasswordResetRequest:PermitLimit) debe ser mayor que cero.")]
    public int PermitLimit { get; set; } = 5;

    [Range(1, int.MaxValue, ErrorMessage =
        "La ventana (RateLimiting:PasswordResetRequest:WindowSeconds) debe ser mayor que cero.")]
    public int WindowSeconds { get; set; } = 900;
}

/// <summary>
/// Opciones de limitación de la CONFIRMACIÓN de restablecimiento de contraseña (sección "RateLimiting:PasswordResetConfirm").
/// </summary>
/// <remarks>
/// Por dirección IP. Se suma al máximo de intentos fallidos persistido por solicitud, que es la defensa real contra el
/// recorrido del espacio de seis dígitos. 10 por 15 minutos.
/// </remarks>
public sealed class PasswordResetConfirmRateLimitOptions
{
    public const string SectionName = "RateLimiting:PasswordResetConfirm";

    [Range(1, int.MaxValue, ErrorMessage =
        "El límite de solicitudes (RateLimiting:PasswordResetConfirm:PermitLimit) debe ser mayor que cero.")]
    public int PermitLimit { get; set; } = 10;

    [Range(1, int.MaxValue, ErrorMessage =
        "La ventana (RateLimiting:PasswordResetConfirm:WindowSeconds) debe ser mayor que cero.")]
    public int WindowSeconds { get; set; } = 900;
}

/// <summary>
/// Opciones de limitación de las CARGAS de imagen (sección "RateLimiting:ImageUpload"): logotipo y galería de sede.
/// </summary>
/// <remarks>
/// Por PERSONA AUTENTICADA (claim <c>sub</c> de un access token ya validado, nunca un valor del cliente). Cada solicitud
/// cuenta, también las rechazadas por formato, tamaño o contenido: así probar archivos inválidos no es una forma de
/// eludir el límite. 10 por 15 minutos (40 por hora, como máximo 200 MB por persona y hora con el tamaño
/// predeterminado de 5 MB). Es un limitador en memoria por instancia, como el resto: se reinicia con el proceso y no se
/// comparte entre instancias; el máximo de imágenes activas por sede se comprueba contra la base de datos.
/// </remarks>
public sealed class ImageUploadRateLimitOptions
{
    public const string SectionName = "RateLimiting:ImageUpload";

    [Range(1, int.MaxValue, ErrorMessage =
        "El límite de solicitudes (RateLimiting:ImageUpload:PermitLimit) debe ser mayor que cero.")]
    public int PermitLimit { get; set; } = 10;

    [Range(1, int.MaxValue, ErrorMessage =
        "La ventana (RateLimiting:ImageUpload:WindowSeconds) debe ser mayor que cero.")]
    public int WindowSeconds { get; set; } = 900;
}

/// <summary>
/// Registro de las políticas de limitación de solicitudes.
/// </summary>
/// <remarks>
/// Todas las políticas son <b>nombradas y de aplicación explícita</b>: solo las usan los
/// endpoints que las declaran con <c>[EnableRateLimiting]</c>. No existe límite global,
/// de modo que health, Swagger, el catálogo público y el registro móvil no se ven
/// afectados.
/// </remarks>
public static class RateLimitingExtensions
{
    /// <summary>
    /// Política de limitación del inicio de sesión y la renovación de tokens.
    /// </summary>
    public const string AuthenticationPolicyName = "LyriaAuthenticationRateLimit";

    /// <summary>
    /// Política de limitación del reenvío de códigos de verificación.
    /// </summary>
    public const string EmailVerificationResendPolicyName =
        "LyriaEmailVerificationResendRateLimit";

    /// <summary>
    /// Política de limitación de la confirmación de códigos de verificación.
    /// </summary>
    public const string EmailVerificationConfirmPolicyName =
        "LyriaEmailVerificationConfirmRateLimit";

    /// <summary>
    /// Política de limitación del cambio de contraseña propio (por persona autenticada).
    /// </summary>
    public const string PasswordChangePolicyName = "LyriaPasswordChangeRateLimit";

    /// <summary>
    /// Política de limitación de la solicitud de cambio de correo propio (por persona autenticada).
    /// </summary>
    public const string EmailChangeRequestPolicyName = "LyriaEmailChangeRequestRateLimit";

    /// <summary>
    /// Política de limitación de la confirmación de cambio de correo propio (por persona autenticada).
    /// </summary>
    public const string EmailChangeConfirmPolicyName = "LyriaEmailChangeConfirmRateLimit";

    /// <summary>
    /// Política de limitación de la solicitud de restablecimiento de contraseña (por dirección IP).
    /// </summary>
    public const string PasswordResetRequestPolicyName = "LyriaPasswordResetRequestRateLimit";

    /// <summary>
    /// Política de limitación de la confirmación de restablecimiento de contraseña (por dirección IP).
    /// </summary>
    public const string PasswordResetConfirmPolicyName = "LyriaPasswordResetConfirmRateLimit";

    /// <summary>
    /// Política de limitación de las cargas de imagen (por persona autenticada).
    /// </summary>
    public const string ImageUploadPolicyName = "LyriaImageUploadRateLimit";

    /// <summary>
    /// Registra las políticas nombradas de autenticación y verificación de correo.
    /// </summary>
    public static IServiceCollection AddLyriaRateLimiting(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<AuthenticationRateLimitOptions>()
            .Bind(configuration.GetSection(AuthenticationRateLimitOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<EmailVerificationResendRateLimitOptions>()
            .Bind(configuration.GetSection(EmailVerificationResendRateLimitOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<EmailVerificationConfirmRateLimitOptions>()
            .Bind(configuration.GetSection(EmailVerificationConfirmRateLimitOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<PasswordChangeRateLimitOptions>()
            .Bind(configuration.GetSection(PasswordChangeRateLimitOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<EmailChangeRequestRateLimitOptions>()
            .Bind(configuration.GetSection(EmailChangeRequestRateLimitOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<EmailChangeConfirmRateLimitOptions>()
            .Bind(configuration.GetSection(EmailChangeConfirmRateLimitOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<PasswordResetRequestRateLimitOptions>()
            .Bind(configuration.GetSection(PasswordResetRequestRateLimitOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<PasswordResetConfirmRateLimitOptions>()
            .Bind(configuration.GetSection(PasswordResetConfirmRateLimitOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<ImageUploadRateLimitOptions>()
            .Bind(configuration.GetSection(ImageUploadRateLimitOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.OnRejected = static (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(
                        MetadataName.RetryAfter, out TimeSpan retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(retryAfter.TotalSeconds))
                        .ToString(NumberFormatInfo.InvariantInfo);
                }

                // Sin cuerpo detallado: la respuesta no debe revelar el estado interno
                // del contador ni ninguna información de la cuenta.
                return ValueTask.CompletedTask;
            };

            options.AddPolicy(AuthenticationPolicyName, httpContext =>
            {
                AuthenticationRateLimitOptions limits = Resolve<AuthenticationRateLimitOptions>(
                    httpContext);

                return CreatePartition(
                    httpContext, limits.PermitLimit, limits.WindowSeconds);
            });

            options.AddPolicy(EmailVerificationResendPolicyName, httpContext =>
            {
                EmailVerificationResendRateLimitOptions limits =
                    Resolve<EmailVerificationResendRateLimitOptions>(httpContext);

                return CreatePartition(
                    httpContext, limits.PermitLimit, limits.WindowSeconds);
            });

            options.AddPolicy(EmailVerificationConfirmPolicyName, httpContext =>
            {
                EmailVerificationConfirmRateLimitOptions limits =
                    Resolve<EmailVerificationConfirmRateLimitOptions>(httpContext);

                return CreatePartition(
                    httpContext, limits.PermitLimit, limits.WindowSeconds);
            });

            options.AddPolicy(PasswordChangePolicyName, httpContext =>
            {
                PasswordChangeRateLimitOptions limits = Resolve<PasswordChangeRateLimitOptions>(httpContext);

                return CreatePartition(
                    httpContext, limits.PermitLimit, limits.WindowSeconds, ResolveAuthenticatedPartitionKey(httpContext));
            });

            options.AddPolicy(EmailChangeRequestPolicyName, httpContext =>
            {
                EmailChangeRequestRateLimitOptions limits = Resolve<EmailChangeRequestRateLimitOptions>(httpContext);

                return CreatePartition(
                    httpContext, limits.PermitLimit, limits.WindowSeconds, ResolveAuthenticatedPartitionKey(httpContext));
            });

            options.AddPolicy(EmailChangeConfirmPolicyName, httpContext =>
            {
                EmailChangeConfirmRateLimitOptions limits = Resolve<EmailChangeConfirmRateLimitOptions>(httpContext);

                return CreatePartition(
                    httpContext, limits.PermitLimit, limits.WindowSeconds, ResolveAuthenticatedPartitionKey(httpContext));
            });

            options.AddPolicy(PasswordResetRequestPolicyName, httpContext =>
            {
                PasswordResetRequestRateLimitOptions limits = Resolve<PasswordResetRequestRateLimitOptions>(httpContext);

                return CreatePartition(httpContext, limits.PermitLimit, limits.WindowSeconds);
            });

            options.AddPolicy(PasswordResetConfirmPolicyName, httpContext =>
            {
                PasswordResetConfirmRateLimitOptions limits = Resolve<PasswordResetConfirmRateLimitOptions>(httpContext);

                return CreatePartition(httpContext, limits.PermitLimit, limits.WindowSeconds);
            });

            options.AddPolicy(ImageUploadPolicyName, httpContext =>
            {
                ImageUploadRateLimitOptions limits = Resolve<ImageUploadRateLimitOptions>(httpContext);

                return CreatePartition(
                    httpContext, limits.PermitLimit, limits.WindowSeconds, ResolveAuthenticatedPartitionKey(httpContext));
            });
        });

        return services;
    }

    private static TOptions Resolve<TOptions>(HttpContext httpContext)
        where TOptions : class =>
        httpContext.RequestServices
            .GetRequiredService<Microsoft.Extensions.Options.IOptions<TOptions>>()
            .Value;

    /// <summary>
    /// Ventana fija particionada por cliente, común a todas las políticas.
    /// </summary>
    private static RateLimitPartition<string> CreatePartition(
        HttpContext httpContext,
        int permitLimit,
        int windowSeconds,
        string? partitionKey = null) =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey ?? ResolvePartitionKey(httpContext),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = TimeSpan.FromSeconds(windowSeconds),

                // Sin cola: el exceso se rechaza de inmediato con 429 en lugar
                // de mantener abiertas conexiones de un posible ataque.
                QueueLimit = 0,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                AutoReplenishment = true
            });

    /// <summary>
    /// Clave de partición por persona AUTENTICADA: el claim <c>sub</c> del principal que ya validó JwtBearer (firma,
    /// emisor, audiencia y vigencia). Nunca se lee del cuerpo, la ruta ni una cabecera sin validar: de lo contrario
    /// cualquiera podría consumir la cuota de otra persona. Sin identidad válida se recurre a la dirección remota.
    /// Requiere que el limitador se ejecute DESPUÉS de <c>UseAuthentication</c>.
    /// </summary>
    private static string ResolveAuthenticatedPartitionKey(HttpContext httpContext)
    {
        string? subject = httpContext.User.Identity is { IsAuthenticated: true }
            ? httpContext.User.FindFirst("sub")?.Value
            : null;

        return Guid.TryParse(subject, out Guid userId) && userId != Guid.Empty
            ? $"user:{userId:N}"
            : $"ip:{ResolvePartitionKey(httpContext)}";
    }

    /// <summary>
    /// Clave de partición del limitador.
    /// </summary>
    /// <remarks>
    /// Se usa la dirección remota real de la conexión. <b>No</b> se particiona por
    /// <c>X-Forwarded-For</c>: esa cabecera la puede falsificar cualquier cliente y hoy
    /// la aplicación no tiene configurado <c>ForwardedHeaders</c> con una lista de
    /// proxies de confianza. Cuando se despliegue detrás de un proxy con TLS habrá que
    /// configurar <c>ForwardedHeaders</c> y revisar esta partición.
    /// </remarks>
    private static string ResolvePartitionKey(HttpContext httpContext)
    {
        return httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }
}
