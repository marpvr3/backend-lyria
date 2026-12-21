using Lyria.Application.Features.Media;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Serilog;

namespace Lyria.Api.Extensions;

public static class ImageStorageExtensions
{
    /// <summary>
    /// Publica por HTTP únicamente la carpeta <c>public</c> del almacenamiento de imágenes, en la ruta de
    /// <c>ImageStorage:PublicBaseUrl</c>. Si el almacenamiento no está configurado no publica nada.
    /// </summary>
    /// <remarks>
    /// Solo se sirven archivos de imagen (JPEG, PNG y WebP): cualquier otra extensión responde 404. No hay
    /// listado de directorios ni ejecución de código, y cada respuesta lleva <c>nosniff</c> y una política
    /// de contenido que prohíbe cualquier recurso. El directorio temporal está fuera de la carpeta publicada.
    /// </remarks>
    public static WebApplication UseLyriaImageStorage(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        ImageStorageOptions options = app.Services.GetRequiredService<IOptions<ImageStorageOptions>>().Value;

        if (!ImageStorageSettings.TryResolve(options, out ImageStorageSettings? settings, out string? problem))
        {
            Log.Information(
                "La carga de imágenes está deshabilitada: {Problem} No se publicarán archivos estáticos.",
                problem);

            return app;
        }

        if (!settings.IsServedByApi)
        {
            Log.Information(
                "ImageStorage:PublicBaseUrl no tiene una ruta propia: la API no publica archivos; " +
                "deben servirlos otro host o una CDN.");

            return app;
        }

        try
        {
            Directory.CreateDirectory(settings.PublicDirectory);
            Directory.CreateDirectory(settings.TemporaryDirectory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning(
                exception,
                "No se pudo preparar el directorio de almacenamiento de imágenes. Las cargas fallarán hasta corregirlo.");

            return app;
        }

        var contentTypes = new FileExtensionContentTypeProvider();
        contentTypes.Mappings.Clear();
        contentTypes.Mappings[".jpg"] = "image/jpeg";
        contentTypes.Mappings[".png"] = "image/png";
        contentTypes.Mappings[".webp"] = "image/webp";

        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(settings.PublicDirectory, Microsoft.Extensions.FileProviders.Physical.ExclusionFilters.Sensitive),
            RequestPath = settings.RequestPath,
            ContentTypeProvider = contentTypes,
            ServeUnknownFileTypes = false,
            OnPrepareResponse = context =>
            {
                IHeaderDictionary headers = context.Context.Response.Headers;
                headers["X-Content-Type-Options"] = "nosniff";
                headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
                headers["Cache-Control"] = "public, max-age=86400";
            }
        });

        Log.Information("Se publica el almacenamiento de imágenes en {RequestPath}.", settings.RequestPath);

        return app;
    }
}
