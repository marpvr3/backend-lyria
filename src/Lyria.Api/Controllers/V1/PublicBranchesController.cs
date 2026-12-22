using Lyria.Api.Extensions;
using Lyria.Application.Common;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.BranchSpecialSchedules;
using Lyria.Application.Features.BranchSpecialSchedules.GetOpenStatus;
using Lyria.Application.Features.PublicCatalog;
using Lyria.Application.Features.PublicCatalog.GetBranchById;
using Lyria.Application.Features.PublicCatalog.GetBranchesMap;
using Mediator;
using Microsoft.AspNetCore.Mvc;

namespace Lyria.Api.Controllers.V1;

/// <summary>
/// Consulta pública de sedes de establecimientos.
/// </summary>
[ApiController]
[Route("api/v1/public/branches")]
[Produces("application/json")]
[Tags("Catálogo público de sedes")]
public sealed class PublicBranchesController(IMediator mediator) : ControllerBase
{
    /// <summary>
    /// Lista sedes activas con coordenadas para mostrarlas en un mapa.
    /// </summary>
    /// <param name="search">Texto libre para buscar por nombre del establecimiento o de la sede.</param>
    /// <param name="categoryId">Filtrar por identificador de categoría.</param>
    /// <param name="city">Filtrar por ciudad.</param>
    /// <param name="restrictionIds">Restricciones alimentarias; se repite el parámetro por cada una (máximo 10, sin duplicados).</param>
    /// <param name="restrictionMatch">all (por defecto): la sede debe cumplir todas las restricciones; any: al menos una.</param>
    /// <param name="complianceLevel">Nivel de cumplimiento (1=Garantizado, 2=Parcial, 3=Bajo solicitud) de la restricción de la sede.</param>
    /// <param name="isCertified">Certificación de la restricción de la sede.</param>
    /// <param name="openNow">true = sedes abiertas ahora; false = sedes no abiertas ahora.</param>
    /// <param name="lat">Latitud de referencia del usuario (requiere lng).</param>
    /// <param name="lng">Longitud de referencia del usuario (requiere lat).</param>
    /// <param name="radiusKm">Distancia máxima en kilómetros, mayor que 0 y hasta 100 (requiere lat y lng).</param>
    /// <param name="minLat">Latitud mínima de los límites visibles (requiere minLng, maxLat y maxLng).</param>
    /// <param name="minLng">Longitud mínima de los límites visibles.</param>
    /// <param name="maxLat">Latitud máxima de los límites visibles.</param>
    /// <param name="maxLng">Longitud máxima de los límites visibles.</param>
    /// <param name="page">Número de página (por defecto 1).</param>
    /// <param name="pageSize">Cantidad de elementos por página (por defecto 20, máximo 100).</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>Lista paginada con una entrada por sede.</returns>
    /// <remarks>
    /// Incluye solo sedes activas de establecimientos y categorías activos, con coordenadas completas y válidas.
    /// Con lat y lng se calcula distanceKm (Haversine) y se ordena por distancia; sin ellos, por establecimiento,
    /// sede e identificador. Los límites visibles no admiten cruzar el antimeridiano (minLng no puede superar maxLng).
    /// Las restricciones, el nivel de cumplimiento y la certificación se evalúan sobre las mismas filas de la sede.
    /// </remarks>
    /// <response code="200">Lista paginada de sedes.</response>
    /// <response code="400">Parámetros de consulta inválidos.</response>
    [HttpGet("map")]
    [ProducesResponseType<PagedResponse<PublicBranchMapItemResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetMap(
        [FromQuery] string? search,
        [FromQuery] Guid? categoryId,
        [FromQuery] string? city,
        [FromQuery] Guid[]? restrictionIds,
        [FromQuery] string? restrictionMatch,
        [FromQuery] int? complianceLevel,
        [FromQuery] bool? isCertified,
        [FromQuery] bool? openNow,
        [FromQuery] decimal? lat,
        [FromQuery] decimal? lng,
        [FromQuery] double? radiusKm,
        [FromQuery] decimal? minLat,
        [FromQuery] decimal? minLng,
        [FromQuery] decimal? maxLat,
        [FromQuery] decimal? maxLng,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var query = new GetPublicBranchesMapQuery(
            search, categoryId, city, restrictionIds, restrictionMatch,
            complianceLevel, isCertified, openNow,
            lat, lng, radiusKm, minLat, minLng, maxLat, maxLng,
            page, pageSize);

        Result<PagedResponse<PublicBranchMapItemResponse>> result =
            await mediator.Send(query, cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : result.ToProblemResult();
    }

    /// <summary>
    /// Obtiene el detalle público de una sede por su identificador.
    /// </summary>
    /// <param name="branchId">Identificador único de la sede.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>Detalle consolidado de la sede con información del establecimiento padre.</returns>
    /// <response code="200">Sede encontrada.</response>
    /// <response code="400">Identificador con formato inválido.</response>
    /// <response code="404">No se encontró la sede.</response>
    [HttpGet("{branchId}")]
    [ProducesResponseType<PublicBranchFullDetailResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(
        Guid branchId,
        CancellationToken cancellationToken)
    {
        var query = new GetPublicBranchByIdQuery(branchId);

        Result<PublicBranchFullDetailResponse> result =
            await mediator.Send(query, cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : result.ToProblemResult();
    }

    /// <summary>
    /// Consulta si la sede está abierta en este instante.
    /// </summary>
    /// <param name="branchId">Identificador de la sede.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>Estado de apertura actual de la sede.</returns>
    /// <remarks>
    /// Evalúa horarios especiales (prioridad) y semanales para determinar
    /// si la sede está abierta, cerrada, o si no se encontró programación.
    /// </remarks>
    /// <response code="200">Estado de apertura actual.</response>
    /// <response code="400">Identificador con formato inválido.</response>
    /// <response code="404">No se encontró la sede indicada.</response>
    [HttpGet("{branchId}/open-status")]
    [ProducesResponseType<BranchOpenStatusResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetOpenStatus(
        Guid branchId,
        CancellationToken cancellationToken)
    {
        var query = new GetBranchOpenStatusQuery(branchId);

        Result<BranchOpenStatusResponse> result =
            await mediator.Send(query, cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : result.ToProblemResult();
    }
}
