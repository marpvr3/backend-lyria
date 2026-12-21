using Lyria.Api.Authorization;
using Lyria.Api.Extensions;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.BranchImages;
using Lyria.Application.Features.BranchImages.Create;
using Lyria.Application.Features.BranchImages.GetByBranch;
using Lyria.Application.Features.BranchImages.Reorder;
using Lyria.Application.Features.BranchImages.SetPrimary;
using Lyria.Application.Features.BranchImages.UpdateMetadata;
using Lyria.Application.Features.BranchImages.UpdateStatus;
using Lyria.Application.Features.BranchImages.Upload;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Permissions;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Lyria.Api.Controllers.V1;

/// <summary>
/// Administra las imágenes de cada sede.
/// </summary>
[ApiController]
[Produces("application/json")]
[Tags("Imágenes de sedes")]
public sealed class BranchImagesController(IMediator mediator) : ControllerBase
{
    /// <summary>
    /// Obtiene las imágenes activas de una sede.
    /// </summary>
    /// <param name="branchId">Identificador de la sede.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>Lista de imágenes de la sede ordenadas.</returns>
    /// <response code="200">Imágenes de la sede.</response>
    /// <response code="400">Identificador con formato inválido.</response>
    /// <response code="404">No se encontró la sede indicada.</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    /// <response code="403">El usuario autenticado no tiene el permiso o el alcance necesarios.</response>
    [HttpGet("api/v1/branches/{branchId}/images")]
    [Authorize(Policy = PermissionCodes.BranchesManageImages)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<BranchImagesResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetByBranch(
        Guid branchId,
        CancellationToken cancellationToken)
    {
        var query = new GetBranchImagesQuery(branchId);

        Result<BranchImagesResponse> result =
            await mediator.Send(query, cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : result.ToProblemResult();
    }

    /// <summary>
    /// Registra una imagen para una sede.
    /// </summary>
    /// <param name="branchId">Identificador de la sede.</param>
    /// <param name="request">Datos de la imagen a registrar.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>Identificador de la imagen creada.</returns>
    /// <remarks>
    /// La imagen se crea con estado activo por defecto.
    /// Si se marca como principal, cualquier imagen principal activa anterior
    /// de la misma sede dejará de serlo en la misma transacción.
    /// </remarks>
    /// <response code="201">Imagen registrada correctamente.</response>
    /// <response code="400">Datos de entrada inválidos.</response>
    /// <response code="404">No se encontró la sede indicada.</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    /// <response code="403">El usuario autenticado no tiene el permiso o el alcance necesarios.</response>
    [HttpPost("api/v1/branches/{branchId}/images")]
    [Authorize(Policy = PermissionCodes.BranchesManageImages)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Create(
        Guid branchId,
        [FromBody] CreateBranchImageRequest request,
        CancellationToken cancellationToken)
    {
        var command = new CreateBranchImageCommand(
            branchId,
            request.Url,
            request.FileName,
            request.AlternativeText,
            request.IsPrimary,
            request.SortOrder);

        Result<BranchImageId> result = await mediator.Send(command, cancellationToken);

        if (result.IsFailure)
        {
            return result.ToProblemResult();
        }

        return CreatedAtAction(
            nameof(GetByBranch),
            new { branchId },
            new { id = result.Value.Value });
    }

    /// <summary>
    /// Carga un archivo de imagen para la galería de una sede.
    /// </summary>
    /// <param name="branchId">Identificador de la sede.</param>
    /// <param name="form">Archivo y metadatos de la imagen.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>La imagen registrada, con su URL pública.</returns>
    /// <remarks>
    /// Se envía como <c>multipart/form-data</c> con el campo <c>file</c> (JPEG, PNG o WebP). El servidor
    /// valida la extensión, la firma y el contenido real del archivo, genera el nombre con el que se
    /// almacena y la URL pública; no usa el nombre ni el tipo de contenido del cliente.
    /// Cualquier persona autenticada con cuenta activa (y por tanto con el correo verificado) puede cargar imágenes:
    /// no hace falta ningún permiso administrativo. Hay un límite de cargas por persona (429). Cada carga queda
    /// registrada con quien la hizo.
    /// Quien administra la sede (<c>branches:manage-images</c> con cobertura de la sede) además puede marcarla como
    /// principal (<c>isPrimary</c>), elegir su posición (<c>sortOrder</c>) y, si la sede no tenía imagen principal,
    /// esta pasa a serlo. Para el resto, <c>isPrimary</c> y <c>sortOrder</c> se ignoran: la imagen se agrega al final y
    /// no es la principal. Editar, reordenar, desactivar o cambiar la principal sigue reservado a quien administra la sede.
    /// Para registrar una imagen que ya está alojada en otro sitio se usa <c>POST …/images</c> con JSON.
    /// </remarks>
    /// <response code="201">Imagen cargada correctamente.</response>
    /// <response code="400">Datos inválidos o archivo dañado.</response>
    /// <response code="404">No se encontró la sede indicada.</response>
    /// <response code="409">La sede ya tiene el máximo de imágenes activas.</response>
    /// <response code="413">El archivo supera el tamaño máximo permitido.</response>
    /// <response code="415">El archivo no es una imagen JPEG, PNG o WebP.</response>
    /// <response code="429">Se superó el límite de cargas por persona. Ver la cabecera <c>Retry-After</c>.</response>
    /// <response code="503">El almacenamiento no está disponible o la galería está ocupada.</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    [HttpPost("api/v1/branches/{branchId}/images/upload")]
    [Authorize(Policy = PermissionCodes.MediaUploadImages)]
    [EnableRateLimiting(RateLimitingExtensions.ImageUploadPolicyName)]
    [ImageUploadRequestLimit]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [Consumes("multipart/form-data")]
    [ProducesResponseType<BranchImageResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Upload(
        Guid branchId,
        [FromForm] UploadBranchImageForm form,
        CancellationToken cancellationToken)
    {
        await using Stream? content = form.File?.OpenReadStream();

        var command = new UploadBranchImageCommand(
            branchId,
            content,
            form.File?.FileName,
            form.AlternativeText,
            form.IsPrimary,
            form.SortOrder);

        Result<BranchImageResponse> result = await mediator.Send(command, cancellationToken);

        if (result.IsFailure)
        {
            return result.ToProblemResult();
        }

        return CreatedAtAction(
            nameof(GetByBranch),
            new { branchId },
            result.Value);
    }

    /// <summary>
    /// Actualiza los metadatos de una imagen de sede.
    /// </summary>
    /// <param name="branchId">Identificador de la sede.</param>
    /// <param name="imageId">Identificador de la imagen.</param>
    /// <param name="request">Nuevos metadatos de la imagen.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <remarks>
    /// No permite cambiar si la imagen es principal ni su estado activo/inactivo.
    /// </remarks>
    /// <response code="204">Metadatos actualizados correctamente.</response>
    /// <response code="400">Datos de entrada inválidos.</response>
    /// <response code="404">No se encontró la sede o la imagen.</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    /// <response code="403">El usuario autenticado no tiene el permiso o el alcance necesarios.</response>
    [HttpPut("api/v1/branches/{branchId}/images/{imageId}")]
    [Authorize(Policy = PermissionCodes.BranchesManageImages)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateMetadata(
        Guid branchId,
        Guid imageId,
        [FromBody] UpdateBranchImageMetadataRequest request,
        CancellationToken cancellationToken)
    {
        var command = new UpdateBranchImageMetadataCommand(
            branchId,
            imageId,
            request.Url,
            request.FileName,
            request.AlternativeText,
            request.SortOrder);

        Result result = await mediator.Send(command, cancellationToken);

        return result.IsSuccess
            ? NoContent()
            : result.ToProblemResult();
    }

    /// <summary>
    /// Establece una imagen como la principal de la sede.
    /// </summary>
    /// <param name="branchId">Identificador de la sede.</param>
    /// <param name="imageId">Identificador de la imagen.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <remarks>
    /// La imagen debe estar activa. Cualquier imagen principal anterior de la misma
    /// sede dejará de serlo en la misma transacción. La operación es idempotente.
    /// </remarks>
    /// <response code="204">Imagen marcada como principal correctamente.</response>
    /// <response code="400">Identificador con formato inválido.</response>
    /// <response code="404">No se encontró la sede o la imagen.</response>
    /// <response code="409">La imagen está inactiva y no puede ser principal.</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    /// <response code="403">El usuario autenticado no tiene el permiso o el alcance necesarios.</response>
    [HttpPatch("api/v1/branches/{branchId}/images/{imageId}/primary")]
    [Authorize(Policy = PermissionCodes.BranchesManageImages)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetPrimary(
        Guid branchId,
        Guid imageId,
        CancellationToken cancellationToken)
    {
        var command = new SetBranchImagePrimaryCommand(branchId, imageId);

        Result result = await mediator.Send(command, cancellationToken);

        return result.IsSuccess
            ? NoContent()
            : result.ToProblemResult();
    }

    /// <summary>
    /// Activa o desactiva una imagen de sede.
    /// </summary>
    /// <param name="branchId">Identificador de la sede.</param>
    /// <param name="imageId">Identificador de la imagen.</param>
    /// <param name="request">Estado deseado.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <remarks>
    /// La operación es idempotente. Si se desactiva una imagen principal,
    /// también dejará de ser principal. No selecciona automáticamente otra imagen.
    /// </remarks>
    /// <response code="204">Estado actualizado correctamente.</response>
    /// <response code="400">Datos de entrada inválidos.</response>
    /// <response code="404">No se encontró la sede o la imagen.</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    /// <response code="403">El usuario autenticado no tiene el permiso o el alcance necesarios.</response>
    [HttpPatch("api/v1/branches/{branchId}/images/{imageId}/status")]
    [Authorize(Policy = PermissionCodes.BranchesManageImages)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateStatus(
        Guid branchId,
        Guid imageId,
        [FromBody] UpdateBranchImageStatusRequest request,
        CancellationToken cancellationToken)
    {
        var command = new UpdateBranchImageStatusCommand(branchId, imageId, request.IsActive);

        Result result = await mediator.Send(command, cancellationToken);

        return result.IsSuccess
            ? NoContent()
            : result.ToProblemResult();
    }

    /// <summary>
    /// Reordena las imágenes de una sede.
    /// </summary>
    /// <param name="branchId">Identificador de la sede.</param>
    /// <param name="request">Nuevo orden de las imágenes.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <remarks>
    /// Reemplaza el orden de las imágenes indicadas en una sola transacción.
    /// No modifica el estado principal ni activo de ninguna imagen.
    /// </remarks>
    /// <response code="204">Orden actualizado correctamente.</response>
    /// <response code="400">Datos de entrada inválidos.</response>
    /// <response code="404">No se encontró la sede o alguna imagen.</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    /// <response code="403">El usuario autenticado no tiene el permiso o el alcance necesarios.</response>
    [HttpPut("api/v1/branches/{branchId}/images/order")]
    [Authorize(Policy = PermissionCodes.BranchesManageImages)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Reorder(
        Guid branchId,
        [FromBody] ReorderBranchImagesRequest request,
        CancellationToken cancellationToken)
    {
        var items = request.Images
            .Select(i => new ImageOrderItem(i.ImageId, i.SortOrder))
            .ToList();

        var command = new ReorderBranchImagesCommand(branchId, items);

        Result result = await mediator.Send(command, cancellationToken);

        return result.IsSuccess
            ? NoContent()
            : result.ToProblemResult();
    }
}

/// <summary>
/// Datos para registrar una imagen de sede.
/// </summary>
/// <param name="Url">URL de la imagen.</param>
/// <param name="FileName">Nombre del archivo.</param>
/// <param name="AlternativeText">Texto alternativo.</param>
/// <param name="IsPrimary">Indica si es la imagen principal.</param>
/// <param name="SortOrder">Orden de presentación.</param>
public sealed record CreateBranchImageRequest(
    string Url,
    string FileName,
    string? AlternativeText,
    bool IsPrimary,
    int SortOrder);

/// <summary>
/// Datos para cargar un archivo de imagen en la galería de una sede.
/// </summary>
public sealed class UploadBranchImageForm
{
    /// <summary>Archivo de imagen (JPEG, PNG o WebP).</summary>
    public IFormFile? File { get; set; }

    /// <summary>Texto alternativo de la imagen.</summary>
    public string? AlternativeText { get; set; }

    /// <summary>Indica si debe ser la imagen principal de la sede.</summary>
    public bool IsPrimary { get; set; }

    /// <summary>Orden de presentación; si se omite se agrega al final.</summary>
    public int? SortOrder { get; set; }
}

/// <summary>
/// Datos para actualizar los metadatos de una imagen de sede.
/// </summary>
/// <param name="Url">URL de la imagen.</param>
/// <param name="FileName">Nombre del archivo.</param>
/// <param name="AlternativeText">Texto alternativo.</param>
/// <param name="SortOrder">Orden de presentación.</param>
public sealed record UpdateBranchImageMetadataRequest(
    string Url,
    string FileName,
    string? AlternativeText,
    int SortOrder);

/// <summary>
/// Datos para activar o desactivar una imagen de sede.
/// </summary>
/// <param name="IsActive">true para activar, false para desactivar.</param>
public sealed record UpdateBranchImageStatusRequest(bool IsActive);

/// <summary>
/// Datos para reordenar las imágenes de una sede.
/// </summary>
/// <param name="Images">Lista de imágenes con su nuevo orden.</param>
public sealed record ReorderBranchImagesRequest(
    IReadOnlyList<ImageOrderItemRequest> Images);

/// <summary>
/// Imagen con su nuevo orden de presentación.
/// </summary>
/// <param name="ImageId">Identificador de la imagen.</param>
/// <param name="SortOrder">Nuevo orden.</param>
public sealed record ImageOrderItemRequest(
    Guid ImageId,
    int SortOrder);
