using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Common;
using Lyria.Application.Features.EstablishmentCategories;
using Lyria.Application.Features.Establishments;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Categories;

namespace Lyria.Api.FunctionalTests;

/// <summary>
/// Servicio de lectura de categorías sin base de datos: siempre devuelve un catálogo vacío.
/// </summary>
/// <remarks>
/// Lo usan las pruebas que verifican que la API sigue respondiendo con una configuración
/// determinada (Serilog, logging en base de datos, migraciones). Esas pruebas no deben
/// depender de que exista un SQL Server con el esquema de Lyria: lo que comprueban es la
/// configuración, no la consulta.
/// </remarks>
internal sealed class EmptyEstablishmentCategoryReadService : IEstablishmentCategoryReadService
{
    public Task<EstablishmentCategoryResponse?> GetActiveByIdAsync(
        EstablishmentCategoryId id, CancellationToken cancellationToken)
        => Task.FromResult<EstablishmentCategoryResponse?>(null);

    public Task<IReadOnlyList<EstablishmentCategoryResponse>> ListActiveAsync(
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<EstablishmentCategoryResponse>>([]);
}

/// <summary>
/// Servicio de lectura de establecimientos sin base de datos: no encuentra ninguno.
/// </summary>
internal sealed class EmptyEstablishmentReadService : IEstablishmentReadService
{
    public Task<EstablishmentResponse?> GetByIdAsync(
        EstablishmentId id, CancellationToken cancellationToken)
        => Task.FromResult<EstablishmentResponse?>(null);

    public Task<PagedResponse<EstablishmentListItemResponse>> ListAsync(
        EstablishmentListFilter filter, CancellationToken cancellationToken)
        => Task.FromResult(new PagedResponse<EstablishmentListItemResponse>(
            [], filter.Page, filter.PageSize, 0));
}
