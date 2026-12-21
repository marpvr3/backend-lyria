using Lyria.Infrastructure.Notifications;
using Lyria.Infrastructure.Persistence;
using Microsoft.Extensions.Options;
using Serilog;

namespace Lyria.Api.Extensions;

public static class WebApplicationExtensions
{
    private const string MigrationsSettingKey =
        $"{DatabaseStartupOptions.SectionName}:{nameof(DatabaseStartupOptions.ApplyMigrationsOnStartup)}";

    /// <summary>
    /// Aplica las migraciones EF Core pendientes antes de que la API acepte solicitudes,
    /// siempre que <c>Database:ApplyMigrationsOnStartup</c> esté habilitado.
    /// Si está deshabilitado (valor predeterminado) no se toca la base de datos.
    /// </summary>
    public static async Task<WebApplication> ApplyPendingMigrationsAsync(
        this WebApplication app,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);

        DatabaseStartupOptions options = app.Services
            .GetRequiredService<IOptions<DatabaseStartupOptions>>()
            .Value;

        if (!options.ApplyMigrationsOnStartup)
        {
            Log.Information(
                "La aplicación automática de migraciones está deshabilitada ({SettingKey}=false). " +
                "No se modificará la base de datos durante el inicio.",
                MigrationsSettingKey);

            return app;
        }

        Log.Information(
            "La aplicación automática de migraciones está habilitada ({SettingKey}=true). " +
            "Verificando migraciones pendientes.",
            MigrationsSettingKey);

        await DatabaseMigrator.ApplyPendingMigrationsAsync(app.Services, cancellationToken);

        return app;
    }

    /// <summary>
    /// Advierte al arrancar si la configuración SMTP está incompleta.
    /// </summary>
    /// <remarks>
    /// La configuración de correo no se valida al iniciar para no impedir el arranque de un
    /// ambiente que no envía mensajes. Por eso el problema solo aparecía al primer envío y
    /// quedaba absorbido por el registro de usuario. Este aviso lo hace visible en cuanto
    /// arranca la API. Solo se mencionan las claves, nunca sus valores.
    /// </remarks>
    public static WebApplication LogEmailConfigurationStatus(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        IReadOnlyList<string> missing = app.Services
            .GetRequiredService<IOptions<EmailOptions>>()
            .Value
            .GetMissingSettings();

        if (missing.Count == 0)
        {
            Log.Information("La configuración SMTP está completa.");

            return app;
        }

        Log.Warning(
            "La configuración SMTP está incompleta: falta definir {MissingSettings}. " +
            "Los correos de verificación no se enviarán hasta corregirlo. En IIS defínalas " +
            "como variables de entorno con doble guion bajo (por ejemplo Email__SmtpHost).",
            string.Join(", ", missing));

        return app;
    }

    public static WebApplication UseLyriaPipeline(this WebApplication app)
    {
        app.UseMiddleware<HttpFailureLoggingMiddleware>();

        app.UseExceptionHandler();

        app.UseSerilogRequestLogging(options =>
        {
            options.MessageTemplate =
                "HTTP {RequestMethod} {RequestPath} respondió {StatusCode} en {Elapsed:0.###} ms";

            options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
            {
                diagnosticContext.Set("TraceId", httpContext.TraceIdentifier);
                diagnosticContext.Set("RequestHost", httpContext.Request.Host.Value);
                diagnosticContext.Set("RequestScheme", httpContext.Request.Scheme);
            };
        });

        // Los archivos de imagen cargados se publican antes del enrutamiento: son anónimos y no pasan por
        // autenticación, autorización ni limitador.
        app.UseLyriaImageStorage();

        app.UseRouting();

        // CORS debe ejecutarse después de UseRouting y antes de la autorización.
        app.UseCors(CorsExtensions.PolicyName);

        // La autenticación debe preceder a la autorización, y ambas a MapControllers.
        app.UseAuthentication();

        // El limitador se ejecuta después de UseRouting para poder leer del endpoint seleccionado la política
        // nombrada que declara, y (desde la entrega 8.2.2) DESPUÉS de la autenticación: el cambio de contraseña
        // se limita por persona autenticada y necesita el principal ya validado. Las políticas anteriores se
        // particionan por IP y no cambian de comportamiento; el coste es validar la firma del bearer (HMAC) antes
        // de rechazar con 429. Se mantiene antes de la autorización. Solo afecta a los endpoints que declaran
        // [EnableRateLimiting]: no hay límite global.
        app.UseRateLimiter();
        app.UseAuthorization();

        app.UseSwagger();

        app.UseSwaggerUI(options =>
        {
            options.SwaggerEndpoint(
                "/swagger/v1/swagger.json",
                "Lyria API v1");

            options.RoutePrefix = "swagger";
        });

        app.MapGet("/", () => Results.Redirect("/swagger"));

        app.MapControllers();

        return app;
    }
}
