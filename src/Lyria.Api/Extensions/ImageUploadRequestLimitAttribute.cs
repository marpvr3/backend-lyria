using Lyria.Application.Abstractions.Services;
using Lyria.Application.Features.Media;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Lyria.Api.Extensions;

/// <summary>
/// Acota el tamaño de la solicitud multipart de una carga de imagen al máximo configurado, antes de
/// que se lea el cuerpo. Se ejecuta tras la autorización y antes del enlace del formulario: quien
/// no tiene permiso nunca llega a enviar el archivo, y nadie puede enviar uno mayor que el límite.
/// </summary>
/// <remarks>
/// El límite es configurable (<c>ImageStorage:MaxFileSizeBytes</c>), por lo que no puede expresarse con
/// <c>[RequestSizeLimit]</c>, que solo admite constantes.
/// </remarks>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ImageUploadRequestLimitAttribute : Attribute, IAsyncResourceFilter
{
    /// <summary>Margen para los campos de texto y los delimitadores del multipart.</summary>
    internal const long MultipartOverheadBytes = 256 * 1024;

    public async Task OnResourceExecutionAsync(
        ResourceExecutingContext context,
        ResourceExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        HttpContext http = context.HttpContext;
        IImageUploadPolicy policy = http.RequestServices.GetRequiredService<IImageUploadPolicy>();
        long limit = policy.MaxFileSizeBytes + MultipartOverheadBytes;

        if (http.Request.ContentLength is long declared && declared > limit)
        {
            var problem = new ProblemDetails
            {
                Status = StatusCodes.Status413PayloadTooLarge,
                Title = "Archivo demasiado grande",
                Detail = ImageUploadErrors.TooLarge(policy.MaxFileSizeBytes).Description,
                Extensions = { ["code"] = ImageUploadErrors.TooLarge(policy.MaxFileSizeBytes).Code }
            };

            context.Result = new ObjectResult(problem) { StatusCode = StatusCodes.Status413PayloadTooLarge };
            return;
        }

        // Sin Content-Length (transferencia fragmentada) el servidor corta la lectura en el límite.
        IHttpMaxRequestBodySizeFeature? maxBody = http.Features.Get<IHttpMaxRequestBodySizeFeature>();

        if (maxBody is { IsReadOnly: false })
        {
            maxBody.MaxRequestBodySize = limit;
        }

        http.Features.Set<IFormFeature>(new FormFeature(
            http.Request,
            new FormOptions { MultipartBodyLengthLimit = limit, ValueCountLimit = 16 }));

        await next();
    }
}
